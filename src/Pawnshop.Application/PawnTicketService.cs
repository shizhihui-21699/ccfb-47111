using Pawnshop.Application.Abstractions;
using Pawnshop.Application.Commands;
using Pawnshop.Application.Results;
using Pawnshop.Domain.Common;
using Pawnshop.Domain.Customers;
using Pawnshop.Domain.Exceptions;
using Pawnshop.Domain.Billing;
using Pawnshop.Domain.Policy;
using Pawnshop.Domain.Pricing;
using Pawnshop.Domain.Sales;
using Pawnshop.Domain.Tickets;

namespace Pawnshop.Application;

/// <summary>
/// 当票业务应用服务：编排收当、续当（先结清本期综合费）、全额赎当、
/// 部分赎当（剩余当物按当天金价/成色重估并重开当票）、
/// 逾期宽限→绝当认定、绝当物公开处置与余款退还的完整用例。
/// 所有金额与费率均由领域层按《典当管理办法》规则计算与校验，客户端只传录入与实付金额。
/// </summary>
public sealed class PawnTicketService
{
    private readonly IPawnTicketRepository _tickets;
    private readonly ICustomerRepository _customers;
    private readonly IClock _clock;
    private readonly IGoldPriceProvider _goldPrices;
    private readonly ITicketNoGenerator _ticketNumbers;
    private readonly ValuationService _valuation;
    private readonly FeeCalculator _feeCalculator;

    public PawnTicketService(
        IPawnTicketRepository tickets,
        ICustomerRepository customers,
        IClock clock,
        IGoldPriceProvider goldPrices,
        ITicketNoGenerator ticketNumbers,
        ValuationService? valuation = null,
        FeeCalculator? feeCalculator = null)
    {
        _tickets = tickets ?? throw new ArgumentNullException(nameof(tickets));
        _customers = customers ?? throw new ArgumentNullException(nameof(customers));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _goldPrices = goldPrices ?? throw new ArgumentNullException(nameof(goldPrices));
        _ticketNumbers = ticketNumbers ?? throw new ArgumentNullException(nameof(ticketNumbers));
        _valuation = valuation ?? new ValuationService();
        _feeCalculator = feeCalculator ?? new FeeCalculator();
    }

    // ---------------- 当户 ----------------

    public async Task<Customer> CreateCustomerAsync(CreateCustomerCommand command, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(command.Name))
            throw new BusinessRuleException("CUSTOMER_NAME_REQUIRED", "当户姓名/名称不能为空。");
        if (string.IsNullOrWhiteSpace(command.IdNumber))
            throw new BusinessRuleException("CUSTOMER_ID_REQUIRED", "当户证件号码不能为空。");

        var id = string.IsNullOrWhiteSpace(command.CustomerId) ? _ticketNumbers.NextCustomerId() : command.CustomerId;
        if (await _customers.FindByIdAsync(id, ct) is not null)
            throw new BusinessRuleException("CUSTOMER_DUPLICATE", $"客户号 {id} 已存在。");

        var customer = new Customer(id, command.Name.Trim(), command.IdType, command.IdNumber.Trim(), command.Phone);
        await _customers.AddAsync(customer, ct);
        return customer;
    }

    public Task<IReadOnlyList<Customer>> ListCustomersAsync(CancellationToken ct = default)
        => _customers.ListAsync(ct);

    // ---------------- 收当（开票） ----------------

    public async Task<CreateTicketResult> CreateTicketAsync(CreatePawnTicketCommand command, CancellationToken ct = default)
    {
        var customer = await _customers.FindByIdAsync(command.CustomerId, ct)
            ?? throw new EntityNotFoundException(nameof(Customer), command.CustomerId);

        if (command.Items is null || command.Items.Count == 0)
            throw new BusinessRuleException("TICKET_ITEMS_EMPTY", "至少录入一件当物。");

        var issueDate = command.IssueDate ?? _clock.Today;
        var ticketNo = string.IsNullOrWhiteSpace(command.TicketNo) ? _ticketNumbers.NextTicketNo() : command.TicketNo.Trim();
        if (await _tickets.FindByTicketNoAsync(ticketNo, ct) is not null)
            throw new BusinessRuleException("TICKET_NO_DUPLICATE", $"当票号 {ticketNo} 已存在。");

        // 1) 估价：金饰按当天金价 × 成色；名表/房产按评估价
        var items = new List<PawnItem>(command.Items.Count);
        foreach (var input in command.Items)
        {
            var itemId = Guid.NewGuid().ToString("N");
            var item = input.Kind switch
            {
                CollateralKind.GoldJewelry => BuildGoldItem(input, itemId, issueDate),
                CollateralKind.LuxuryWatch => BuildAppraisedItem(
                    PawnItem.CreateWatch(itemId, input.Name, RequireAppraisedValue(input), issueDate, input.Specification, input.AppraisalNote),
                    input),
                CollateralKind.RealEstateCertificate => BuildAppraisedItem(
                    PawnItem.CreateRealEstate(itemId, input.Name, RequireAppraisedValue(input), issueDate, input.Specification, input.AppraisalNote),
                    input),
                _ => throw new BusinessRuleException("COLLATERAL_KIND_INVALID", $"不支持的当物类型：{input.Kind}")
            };
            items.Add(item);
        }

        // 2) 当金分摊与费率（逐件 SetLoanTerms 内含法定费率上限 + 行内 LTV 校验）
        var anyShareGiven = command.Items.Any(i => i.PrincipalShare is not null);
        var allSharesGiven = command.Items.All(i => i.PrincipalShare is not null);

        if (!anyShareGiven)
        {
            if (command.Principal is null or <= 0)
                throw new BusinessRuleException("PRINCIPAL_REQUIRED",
                    "未逐件指定当金分摊时，必须提供当金总额 Principal，系统按各当物可贷额（估价×质押率）比例分摊。");
            AllocatePrincipalByLoanableValue(items, command.Principal.Value);
            foreach (var (item, input) in items.Zip(command.Items))
                item.SetLoanTerms(item.PrincipalShare, ResolveRate(input));
        }
        else if (allSharesGiven)
        {
            foreach (var (item, input) in items.Zip(command.Items))
                item.SetLoanTerms(input.PrincipalShare!.Value, ResolveRate(input));

            if (command.Principal is { } declared && Money.Round(declared) != itemPrincipalSum(items))
                throw new BusinessRuleException("PRINCIPAL_MISMATCH",
                    $"命令声明当金总额 {declared:F2} 与各当物分摊之和 {itemPrincipalSum(items):F2} 不一致。");
        }
        else
        {
            throw new BusinessRuleException("PRINCIPAL_SHARE_INCOMPLETE",
                "当金分摊必须要么为所有当物分别指定，要么全部留空并提供当金总额由系统分摊。");
        }

        // 3) 出票（当金全额交付，利息不得预扣——本服务不在放款时扣息）
        var ticket = PawnTicket.Open(ticketNo, customer, items, issueDate, command.TermMonths,
            command.AnnualInterestRate, command.Remarks);

        await _tickets.AddAsync(ticket, ct);

        var valuations = items.SelectMany(i => i.ValuationHistory).ToList();
        return new CreateTicketResult(ticket, valuations);
    }

    private PawnItem BuildGoldItem(PawnItemInput input, string itemId, DateOnly issueDate)
    {
        if (input.WeightGrams is null or <= 0)
            throw new BusinessRuleException("GOLD_WEIGHT_REQUIRED", $"金饰「{input.Name}」必须提供重量（克）。");
        if (input.Purity is null or <= 0 or > 1)
            throw new BusinessRuleException("GOLD_PURITY_REQUIRED",
                $"金饰「{input.Name}」必须提供成色系数（(0,1]，如足金 0.999、18K 0.75）。");

        var quote = _goldPrices.GetQuote(issueDate);
        return PawnItem.CreateGold(itemId, input.Name, input.WeightGrams.Value, input.Purity.Value,
            quote, issueDate, input.Specification);
    }

    private static PawnItem BuildAppraisedItem(PawnItem item, PawnItemInput input) => item;

    private static decimal RequireAppraisedValue(PawnItemInput input)
        => input.AppraisedValue is null or <= 0
            ? throw new BusinessRuleException("APPRAISAL_REQUIRED",
                $"当物「{input.Name}」（{input.Kind.DisplayName()}）必须提供鉴定/评估价 AppraisedValue。")
            : input.AppraisedValue.Value;

    private static decimal ResolveRate(PawnItemInput input)
        => input.MonthlyComprehensiveRate ?? PawnRegulation.MaxMonthlyComprehensiveRate(input.Kind);

    private static decimal itemPrincipalSum(IReadOnlyList<PawnItem> items)
        => Money.Round(items.Sum(i => i.PrincipalShare));

    /// <summary>按各当物「估价 × LTV」可贷额比例分摊当金总额，尾差计入最后一件。</summary>
    private static void AllocatePrincipalByLoanableValue(IReadOnlyList<PawnItem> items, decimal principal)
    {
        var caps = items.Select(i => Money.Round(i.AppraisedValue * PawnRegulation.LoanToValueRatio(i.Kind))).ToList();
        var capSum = Money.Round(caps.Sum());
        if (capSum <= 0)
            throw new BusinessRuleException("LOANABLE_VALUE_INVALID", "当物可贷额合计为 0，无法分摊当金。");
        if (principal > capSum + 0.01m)
            throw new BusinessRuleException("LOAN_TO_VALUE_EXCEEDED",
                $"当金总额 {principal:F2} 超过各当物按质押率计算的可贷额合计 {capSum:F2}（金饰 {PawnRegulation.GoldLoanToValue:P0}、" +
                $"名表 {PawnRegulation.WatchLoanToValue:P0}、房产 {PawnRegulation.RealEstateLoanToValue:P0}）。");

        var allocated = 0m;
        for (var k = 0; k < items.Count - 1; k++)
        {
            var share = Money.Round(principal * caps[k] / capSum);
            items[k].AllocateShare(share);
            allocated += share;
        }
        items[^1].AllocateShare(Money.Round(principal - allocated));
    }

    // ---------------- 查询 / 试算 ----------------

    public async Task<PawnTicket> GetTicketAsync(string ticketNo, CancellationToken ct = default)
        => await RequireTicketAsync(ticketNo, ct);

    public async Task<IReadOnlyList<PawnTicket>> ListTicketsAsync(TicketStatus? status = null, CancellationToken ct = default)
        => await _tickets.ListAsync(status, ct);

    /// <summary>试算当前账期在指定日期的费用明细（续当/赎当前给客户的报价单）。</summary>
    public async Task<FeeBreakdown> QuotePeriodSettlementAsync(string ticketNo, DateOnly? today = null, CancellationToken ct = default)
    {
        var ticket = await RequireTicketAsync(ticketNo, ct);
        return _feeCalculator.CalculatePeriodSettlement(ticket, today ?? _clock.Today);
    }

    // ---------------- 续当 ----------------

    public async Task<RenewalResult> RenewAsync(RenewTicketCommand command, CancellationToken ct = default)
    {
        var ticket = await RequireTicketAsync(command.TicketNo, ct);
        var today = command.Today ?? _clock.Today;

        // 状态与宽限期守卫（过期票必须先走绝当认定）
        ticket.EnsureActiveAndWithinGrace(today);

        var settlement = _feeCalculator.CalculatePeriodSettlement(ticket, today);

        // 核心规则：续当前必须先结清本期综合费（及前期利息、逾期费用）；续当不偿还当金本金。
        var due = settlement.FeeTotal;
        if (command.PaidAmount < due)
        {
            throw new BusinessRuleException(
                "RENEWAL_FEE_NOT_SETTLED",
                $"续当被拒绝：续当前必须结清本期综合费及利息。本次应结费用 {due:F2} 元" +
                $"（综合费 {settlement.ComprehensiveFee:F2}、利息 {settlement.Interest:F2}" +
                (settlement.OverduePenalty > 0 ? $"、逾期罚息 {settlement.OverduePenalty:F2}" : "") +
                $"），实付 {command.PaidAmount:F2} 元，尚差 {Money.Round(due - command.PaidAmount):F2} 元。",
                new
                {
                    ticketNo = ticket.TicketNo,
                    due,
                    paid = command.PaidAmount,
                    shortfall = Money.Round(due - command.PaidAmount),
                    comprehensiveFee = settlement.ComprehensiveFee,
                    interest = settlement.Interest,
                    overduePenalty = settlement.OverduePenalty,
                    chargeDays = settlement.ChargeDays,
                    overdueDays = settlement.OverdueDays
                });
        }

        var payment = PaymentRecord.Create(today, command.PaidAmount, PaymentKind.RenewalFeeSettlement,
            $"续当 {command.RenewMonths} 个月，结清第 {ticket.CurrentPeriod.Index} 期费用");

        ticket.ApplyRenewal(today, command.RenewMonths, settlement, payment);
        await _tickets.UpdateAsync(ticket, ct);

        return new RenewalResult(ticket, settlement, payment, Money.Round(command.PaidAmount - due));
    }

    // ---------------- 全额赎当 ----------------

    public async Task<RedemptionResult> RedeemAsync(RedeemTicketCommand command, CancellationToken ct = default)
    {
        var ticket = await RequireTicketAsync(command.TicketNo, ct);
        var today = command.Today ?? _clock.Today;

        ticket.EnsureActiveAndWithinGrace(today);

        var settlement = _feeCalculator.CalculatePeriodSettlement(ticket, today);
        var due = settlement.TotalDueWithPrincipal;

        if (command.PaidAmount < due)
        {
            throw new BusinessRuleException(
                "REDEMPTION_PAYMENT_INSUFFICIENT",
                $"赎当付款不足：应付当金本息及费用合计 {due:F2} 元（当金 {settlement.Principal:F2}、" +
                $"综合费 {settlement.ComprehensiveFee:F2}、利息 {settlement.Interest:F2}" +
                (settlement.OverduePenalty > 0 ? $"、逾期罚息 {settlement.OverduePenalty:F2}" : "") +
                $"），实付 {command.PaidAmount:F2} 元，尚差 {Money.Round(due - command.PaidAmount):F2} 元。",
                new { ticketNo = ticket.TicketNo, due, paid = command.PaidAmount, shortfall = Money.Round(due - command.PaidAmount) });
        }

        var payment = PaymentRecord.Create(today, command.PaidAmount, PaymentKind.FullRedemption,
            "全额赎当：偿还当金并结清综合费/利息/罚息，当物全部返还");

        ticket.ApplyFullRedemption(today, settlement, payment);
        await _tickets.UpdateAsync(ticket, ct);

        return new RedemptionResult(ticket, settlement, payment, Money.Round(command.PaidAmount - due));
    }

    // ---------------- 部分赎当 + 剩余当物重开当票 ----------------

    public async Task<PartialRedemptionResult> PartialRedeemAsync(PartialRedeemCommand command, CancellationToken ct = default)
    {
        var oldTicket = await RequireTicketAsync(command.TicketNo, ct);
        var customer = await _customers.FindByIdAsync(oldTicket.CustomerId, ct)
            ?? throw new EntityNotFoundException(nameof(Customer), oldTicket.CustomerId);
        var today = command.Today ?? _clock.Today;

        oldTicket.EnsureActiveAndWithinGrace(today);

        var redeemIds = command.RedeemItemIds?.Distinct(StringComparer.Ordinal).ToList()
            ?? throw new BusinessRuleException("PARTIAL_REDEEM_ITEMS_EMPTY", "请选择要赎回的当物。");
        if (redeemIds.Count == 0)
            throw new BusinessRuleException("PARTIAL_REDEEM_ITEMS_EMPTY", "部分赎当至少选择一件当物。");
        if (redeemIds.Count >= oldTicket.Items.Count)
            throw new BusinessRuleException("PARTIAL_REDEEM_ALL_ITEMS", "全部当物赎回请办理全额赎当。");

        var idSet = new HashSet<string>(redeemIds, StringComparer.Ordinal);
        var unknown = redeemIds.Where(id => oldTicket.Items.All(i => i.Id != id)).ToList();
        if (unknown.Count > 0)
            throw new BusinessRuleException("REDEEM_ITEM_NOT_FOUND", $"当票 {oldTicket.TicketNo} 不含当物：{string.Join(",", unknown)}");

        // 截至当日的本期费用（与赎当同一口径；宽限期内含逾期罚息）
        var settlement = _feeCalculator.CalculatePeriodSettlement(oldTicket, today);
        var redeemedItems = oldTicket.Items.Where(i => idSet.Contains(i.Id)).ToList();
        var redeemedPrincipal = Money.Round(redeemedItems.Sum(i => i.PrincipalShare));
        var totalDue = Money.Round(settlement.FeeTotal + redeemedPrincipal);

        if (command.PaidAmount < totalDue)
        {
            throw new BusinessRuleException(
                "PARTIAL_REDEEM_PAYMENT_INSUFFICIENT",
                $"部分赎当付款不足：应结费用 {settlement.FeeTotal:F2} + 赎回当物对应当金 {redeemedPrincipal:F2} " +
                $"= {totalDue:F2} 元，实付 {command.PaidAmount:F2} 元，尚差 {Money.Round(totalDue - command.PaidAmount):F2} 元。",
                new { ticketNo = oldTicket.TicketNo, totalDue, feeTotal = settlement.FeeTotal, redeemedPrincipal, paid = command.PaidAmount });
        }

        // 先做重估与新票构建（全部为纯计算，不修改旧聚合），任何规则失败都不会留下半成品
        var remainingOldItems = oldTicket.Items.Where(i => !idSet.Contains(i.Id)).ToList();
        var revaluations = new List<ValuationSnapshot>();
        var newItems = new List<PawnItem>(remainingOldItems.Count);

        foreach (var item in remainingOldItems)
        {
            GoldPriceQuote? quote = item.Kind == CollateralKind.GoldJewelry ? _goldPrices.GetQuote(today) : null;
            decimal? appraiserValue = command.AppraiserValues is not null && command.AppraiserValues.TryGetValue(item.Id, out var v)
                ? v
                : null;

            var snapshot = _valuation.Revalue(item, today, quote, appraiserValue);
            revaluations.Add(snapshot);

            // 重开前按当日重估价值复核质押率：剩余当金分摊不得超过新可贷额
            var newLtvCap = Money.Round(snapshot.AppraisedValue * PawnRegulation.LoanToValueRatio(item.Kind));
            if (item.PrincipalShare > newLtvCap + 0.01m)
            {
                throw new BusinessRuleException(
                    "REVALUATION_LTV_EXCEEDED",
                    $"剩余当物「{item.Name}」按 {today:yyyy-MM-dd} 重估价值 {snapshot.AppraisedValue:F2} 元，" +
                    $"按本行质押率 {PawnRegulation.LoanToValueRatio(item.Kind):P0} 仅可承载当金 {newLtvCap:F2} 元，" +
                    $"而剩余当金分摊为 {item.PrincipalShare:F2} 元；请当户补还差额 {Money.Round(item.PrincipalShare - newLtvCap):F2} 元后再重开当票。",
                    new
                    {
                        itemId = item.Id,
                        itemName = item.Name,
                        revalued = snapshot.AppraisedValue,
                        ltvCap = newLtvCap,
                        carriedShare = item.PrincipalShare,
                        shortfall = Money.Round(item.PrincipalShare - newLtvCap)
                    });
            }

            newItems.Add(item.CloneForReopening(snapshot, item.PrincipalShare));
        }

        // 全部校验通过：旧票关闭落账
        var payment = PaymentRecord.Create(today, command.PaidAmount, PaymentKind.PartialRedemption,
            $"部分赎当赎回 {redeemedItems.Count} 件；剩余 {newItems.Count} 件重开新当票");
        oldTicket.CloseAfterPartialRedemption(today, settlement, payment, redeemIds);

        // 重开新当票（新票号、新账期自重开日起算；来源票号留痕）
        var newTicketNo = _ticketNumbers.NextTicketNo();
        if (await _tickets.FindByTicketNoAsync(newTicketNo, ct) is not null)
            throw new BusinessRuleException("TICKET_NO_DUPLICATE", $"重开当票号 {newTicketNo} 已存在，请检查号段生成器。");

        var newTicket = PawnTicket.OpenReissued(newTicketNo, oldTicket, customer, newItems, today, command.NewTermMonths);

        await _tickets.UpdateAsync(oldTicket, ct);
        await _tickets.AddAsync(newTicket, ct);

        return new PartialRedemptionResult(
            oldTicket, newTicket, settlement, payment,
            redeemedItems, redeemedPrincipal, totalDue,
            Money.Round(command.PaidAmount - totalDue), revaluations);
    }

    // ---------------- 绝当认定 ----------------

    public async Task<DeadPledgeSweepResult> SweepDeadPledgesAsync(SweepDeadPledgesCommand command, CancellationToken ct = default)
    {
        var today = command.Today ?? _clock.Today;
        var active = await _tickets.ListAsync(TicketStatus.Active, ct);

        var dead = new List<PawnTicket>();
        foreach (var ticket in active)
        {
            if (today > ticket.GraceEndDate)
            {
                ticket.MarkDeadPledged(today);
                await _tickets.UpdateAsync(ticket, ct);
                dead.Add(ticket);
            }
        }
        return new DeadPledgeSweepResult(dead, today);
    }

    public async Task<DeadPledgeResult> DeclareDeadPledgedAsync(DeclareDeadPledgeCommand command, CancellationToken ct = default)
    {
        var ticket = await RequireTicketAsync(command.TicketNo, ct);
        ticket.MarkDeadPledged(command.Today ?? _clock.Today);
        await _tickets.UpdateAsync(ticket, ct);
        return new DeadPledgeResult(ticket);
    }

    // ---------------- 绝当处置（公开拍卖/变卖 + 余款退还） ----------------

    public async Task<DisposalResult> DisposeDeadPledgeAsync(DisposeDeadPledgeCommand command, CancellationToken ct = default)
    {
        var ticket = await RequireTicketAsync(command.TicketNo, ct);
        var disposalDate = command.DisposalDate ?? _clock.Today;

        // 可选：处置前按当日金价对金饰重新估价（阈值判断与拍卖保留价参考）
        if (command.RevalueGoldBeforeDisposal)
        {
            foreach (var item in ticket.Items.Where(i => i.Kind == CollateralKind.GoldJewelry && i.Status == ItemStatus.Pledged))
            {
                var quote = _goldPrices.GetQuote(disposalDate);
                var snapshot = _valuation.Revalue(item, disposalDate, quote);
                item.ApplyValuation(snapshot);
            }
        }

        // 处置日债权清算：当金 + 截至处置日的综合费/利息/逾期罚息
        var claims = _feeCalculator.CalculatePeriodSettlement(ticket, disposalDate);

        // 工厂内部执行：估价 ≥ 3 万强制公开处置；瀑布计算余款退还/不足追索/小额损溢自负
        var disposal = DeadPledgeDisposal.Create(
            ticket.TicketNo, disposalDate, command.Method, ticket.TotalAppraised,
            command.SalePrice, command.DisposalCosts, claims);

        ticket.ApplyDisposal(disposal);
        await _tickets.UpdateAsync(ticket, ct);

        return new DisposalResult(ticket, disposal, disposal.Waterfall);
    }

    public async Task<SurplusRefundResult> PaySurplusRefundAsync(PaySurplusRefundCommand command, CancellationToken ct = default)
    {
        var ticket = await RequireTicketAsync(command.TicketNo, ct);
        var date = command.Today ?? _clock.Today;
        ticket.MarkSurplusRefundPaid(date, command.Note);
        await _tickets.UpdateAsync(ticket, ct);
        return new SurplusRefundResult(ticket, ticket.Disposal!.SurplusRefund!);
    }

    // ---------------- 内部 ----------------

    private async Task<PawnTicket> RequireTicketAsync(string ticketNo, CancellationToken ct)
        => await _tickets.FindByTicketNoAsync(ticketNo, ct)
           ?? throw new EntityNotFoundException(nameof(PawnTicket), ticketNo);
}
