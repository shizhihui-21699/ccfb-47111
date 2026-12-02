using Pawnshop.Domain.Customers;
using Pawnshop.Domain.Exceptions;
using Pawnshop.Domain.Policy;
using Pawnshop.Domain.Sales;

namespace Pawnshop.Domain.Tickets;

/// <summary>
/// 当票聚合根。当票是典当行与当户之间的借贷契约与付款凭证（《办法》第三十条），
/// 承载：当物清单与估价、当金、利率/综合费率、账期、续当记录、收付款、
/// 赎当/部分赎当/绝当/处置全生命周期状态与不变量。
/// </summary>
public sealed class PawnTicket
{
    /// <summary>当票号码（业务唯一，如 DP20261203-0001）。</summary>
    public required string TicketNo { get; init; }

    public required string CustomerId { get; init; }

    /// <summary>当户姓名快照（当票打印/列表展示用）。</summary>
    public string? CustomerName { get; init; }

    /// <summary>当物清单（至少一件）。</summary>
    public required List<PawnItem> Items { get; init; }

    /// <summary>约定当金年利率（默认取《办法》第三十七条参照的 6 个月期基准 4.35%）。</summary>
    public decimal AnnualInterestRate { get; private set; } = PawnRegulation.DefaultAnnualInterestRate;

    /// <summary>收当/出票日期（首期账期起算日）。</summary>
    public DateOnly IssueDate { get; private set; }

    public TicketStatus Status { get; private set; } = TicketStatus.Active;

    /// <summary>已续当次数（首期不计）。</summary>
    public int RenewalCount { get; private set; }

    /// <summary>账期序列（首期 + 每次续当一期）。</summary>
    public List<BillingPeriod> Periods { get; } = [];

    /// <summary>本票项下全部收款记录。</summary>
    public List<PaymentRecord> Payments { get; } = [];

    /// <summary>绝当认定日期。</summary>
    public DateOnly? DeadPledgedDate { get; private set; }

    /// <summary>绝当处置记录（拍卖/变卖完成后存在）。</summary>
    public DeadPledgeDisposal? Disposal { get; private set; }

    /// <summary>若本票由部分赎当后的剩余当物重开而来，记录原当票号。</summary>
    public string? ReopenedFromTicketNo { get; init; }

    public string? Remarks { get; set; }

    // ---------- 派生金额/日期 ----------

    /// <summary>当金总额 = 各当物当金分摊之和。</summary>
    public decimal Principal => Common.Money.Round(Items.Sum(i => i.PrincipalShare));

    /// <summary>估价总额（绝当 3 万元阈值判断基数）。</summary>
    public decimal TotalAppraised => Common.Money.Round(Items.Sum(i => i.AppraisedValue));

    public BillingPeriod CurrentPeriod => Periods[^1];

    /// <summary>当前账期届满日。</summary>
    public DateOnly DueDate => CurrentPeriod.DueDate;

    /// <summary>宽限期届满日 = 届满日 + 5 日（第四十条）；该日仍可赎当/续当。</summary>
    public DateOnly GraceEndDate => DueDate.AddDays(PawnRegulation.GraceDaysAfterMaturity);

    // ---------- 工厂 ----------

    /// <summary>开具新当票（收当）。注意：当金按 <see cref="Principal"/> 全额交付当户，利息不得预扣。</summary>
    public static PawnTicket Open(
        string ticketNo,
        Customer customer,
        IReadOnlyList<PawnItem> items,
        DateOnly issueDate,
        int termMonths,
        decimal? annualInterestRate = null,
        string? remarks = null,
        string? reopenedFromTicketNo = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ticketNo);
        ArgumentNullException.ThrowIfNull(customer);
        if (items is null || items.Count == 0)
            throw new BusinessRuleException("TICKET_ITEMS_EMPTY", "开具当票至少需要一件当物。");

        PawnRegulation.EnsureTermWithinLimit(termMonths, PawnRegulation.MaxTermMonths, "TERM_MONTHS_INVALID");

        var rate = annualInterestRate ?? PawnRegulation.DefaultAnnualInterestRate;
        if (rate <= 0 || rate > 1m)
            throw new BusinessRuleException("INTEREST_RATE_INVALID", $"当金年利率必须在 (0,1] 之间，实际 {rate}。");

        foreach (var item in items)
        {
            if (item.PrincipalShare <= 0)
                throw new BusinessRuleException("PRINCIPAL_NOT_ALLOCATED", $"当物 {item.Name} 尚未设定当金分摊，不能出票。");
            if (item.MonthlyComprehensiveRate < 0)
                throw new BusinessRuleException("FEE_RATE_INVALID", $"当物 {item.Name} 月综合费率不能为负。");
        }

        var ticket = new PawnTicket
        {
            TicketNo = ticketNo,
            CustomerId = customer.Id,
            CustomerName = customer.Name,
            Items = items.ToList(),
            AnnualInterestRate = rate,
            IssueDate = issueDate,
            Remarks = remarks,
            ReopenedFromTicketNo = reopenedFromTicketNo
        };

        ticket.Periods.Add(new BillingPeriod
        {
            Index = 1,
            StartDate = issueDate,
            DueDate = issueDate.AddMonths(termMonths),
            TermMonths = termMonths
        });

        return ticket;
    }

    /// <summary>部分赎当后为剩余当物重开的新票工厂（账期自重开日起算）。</summary>
    public static PawnTicket OpenReissued(
        string ticketNo,
        PawnTicket oldTicket,
        Customer customer,
        IReadOnlyList<PawnItem> remainingItems,
        DateOnly reopenDate,
        int newTermMonths)
    {
        PawnRegulation.EnsureTermWithinLimit(newTermMonths, PawnRegulation.MaxTermMonths, "REOPEN_TERM_INVALID");
        if (remainingItems.Count == 0)
            throw new BusinessRuleException("REOPEN_ITEMS_EMPTY", "重开当票必须仍有剩余当物。");

        return Open(ticketNo, customer, remainingItems, reopenDate, newTermMonths,
            oldTicket.AnnualInterestRate,
            remarks: $"由原当票 {oldTicket.TicketNo} 部分赎当后重开",
            reopenedFromTicketNo: oldTicket.TicketNo);
    }

    // ---------- 状态守卫 ----------

    /// <summary>是否处于届满后的 5 日宽限期内（不含当期内）。</summary>
    public bool IsInGrace(DateOnly date)
        => Status == TicketStatus.Active && date > DueDate && date <= GraceEndDate;

    /// <summary>
    /// 校验当票在指定日期仍可办理赎当/续当：状态为存续且未过宽限期。
    /// 过了宽限仍未办理的，必须先走绝当认定。
    /// </summary>
    public void EnsureActiveAndWithinGrace(DateOnly date)
    {
        if (Status != TicketStatus.Active)
        {
            throw new BusinessRuleException(
                "TICKET_STATUS_NOT_ACTIVE",
                $"当票 {TicketNo} 当前状态为「{Status.GetDisplayName()}」，不能办理赎当或续当。",
                new { ticketNo = TicketNo, status = Status.ToString() });
        }

        if (date > GraceEndDate)
        {
            throw new BusinessRuleException(
                "GRACE_PERIOD_EXPIRED",
                $"当票 {TicketNo} 当期届满日 {DueDate:yyyy-MM-dd}，5 日宽限期至 {GraceEndDate:yyyy-MM-dd}；" +
                $"今日 {date:yyyy-MM-dd} 已超过宽限期，应认定绝当并按绝当流程处置，不能再赎当/续当。",
                new { ticketNo = TicketNo, dueDate = DueDate, graceEnd = GraceEndDate, today = date });
        }
    }

    // ---------- 用例状态迁移 ----------

    /// <summary>
    /// 续当落账：结清当前账期费用（应用层已校验足额收款），追加新账期。
    /// 新账期起算日 = 原账期届满日（第三十九条）。
    /// </summary>
    public void ApplyRenewal(DateOnly today, int renewMonths, FeeBreakdown settlement, PaymentRecord payment)
    {
        EnsureActiveAndWithinGrace(today);
        PawnRegulation.EnsureTermWithinLimit(renewMonths, PawnRegulation.MaxRenewalMonths, "RENEWAL_TERM_INVALID");

        var current = CurrentPeriod;
        current.MarkSettled(settlement, payment);
        Payments.Add(payment);

        Periods.Add(new BillingPeriod
        {
            Index = Periods.Count + 1,
            StartDate = current.DueDate,
            DueDate = current.DueDate.AddMonths(renewMonths),
            TermMonths = renewMonths
        });
        RenewalCount++;
    }

    /// <summary>全额赎当落账：结清当前账期、全部当物归还、当票终结。</summary>
    public void ApplyFullRedemption(DateOnly today, FeeBreakdown settlement, PaymentRecord payment)
    {
        EnsureActiveAndWithinGrace(today);

        CurrentPeriod.MarkSettled(settlement, payment);
        Payments.Add(payment);
        foreach (var item in Items) item.MarkRedeemed();
        Status = TicketStatus.Redeemed;
    }

    /// <summary>
    /// 部分赎当关闭旧票：指定当物标记归还，其余当物标记「已重开」；
    /// 剩余当物由应用层克隆重估后另开新票。
    /// </summary>
    public void CloseAfterPartialRedemption(
        DateOnly today,
        FeeBreakdown settlement,
        PaymentRecord payment,
        IReadOnlyCollection<string> redeemedItemIds)
    {
        EnsureActiveAndWithinGrace(today);
        if (redeemedItemIds.Count == 0)
            throw new BusinessRuleException("PARTIAL_REDEEM_ITEMS_EMPTY", "部分赎当至少要选择一件赎回当物。");
        if (redeemedItemIds.Count >= Items.Count)
            throw new BusinessRuleException("PARTIAL_REDEEM_ALL_ITEMS",
                "全部当物赎回应办理全额赎当，而非部分赎当。");

        var idSet = new HashSet<string>(redeemedItemIds);
        var unknown = idSet.Where(id => !Items.Any(i => i.Id == id)).ToList();
        if (unknown.Count > 0)
            throw new BusinessRuleException("REDEEM_ITEM_NOT_FOUND", $"当票 {TicketNo} 不含当物：{string.Join(",", unknown)}");

        CurrentPeriod.MarkSettled(settlement, payment);
        Payments.Add(payment);

        foreach (var item in Items)
        {
            if (idSet.Contains(item.Id)) item.MarkRedeemed();
            else item.MarkReissued();
        }
        Status = TicketStatus.PartiallyRedeemed;
    }

    /// <summary>绝当认定：仅当宽限期已届满。</summary>
    public void MarkDeadPledged(DateOnly today)
    {
        if (Status != TicketStatus.Active)
            throw new BusinessRuleException("TICKET_STATUS_NOT_ACTIVE",
                $"当票 {TicketNo} 状态为 {Status}，无需重复认定绝当。");
        if (today <= GraceEndDate)
            throw new BusinessRuleException("NOT_YET_DEAD_PLEDGE",
                $"当票 {TicketNo} 宽限期至 {GraceEndDate:yyyy-MM-dd}，{today:yyyy-MM-dd} 仍在可赎/可续期限内，不能认定绝当。",
                new { graceEnd = GraceEndDate, today });

        Status = TicketStatus.DeadPledged;
        DeadPledgedDate = today;
    }

    /// <summary>绝当物处置完成落账（拍卖/变卖/自行处置），当票终结。</summary>
    public void ApplyDisposal(DeadPledgeDisposal disposal)
    {
        if (Status != TicketStatus.DeadPledged)
            throw new BusinessRuleException("TICKET_NOT_DEAD_PLEDGED",
                $"当票 {TicketNo} 尚未认定绝当（当前状态 {Status.GetDisplayName()}），不能办理绝当处置。");
        if (Disposal is not null)
            throw new BusinessRuleException("DISPOSAL_ALREADY_DONE", $"当票 {TicketNo} 已完成处置。");

        Disposal = disposal;
        foreach (var item in Items) item.MarkSold();
        Status = TicketStatus.Disposed;
    }

    /// <summary>公开处置产生的余款退还客户。</summary>
    public void MarkSurplusRefundPaid(DateOnly date, string? note = null)
    {
        if (Disposal?.SurplusRefund is null)
            throw new BusinessRuleException("NO_SURPLUS_REFUND", $"当票 {TicketNo} 没有待退还的处置余款。");
        Disposal.MarkSurplusRefundPaid(date, note);
    }
}

public static class TicketStatusDisplay
{
    public static string GetDisplayName(this TicketStatus status) => status switch
    {
        TicketStatus.Active => "存续",
        TicketStatus.Redeemed => "已全额赎当",
        TicketStatus.PartiallyRedeemed => "部分赎当（已重开新票）",
        TicketStatus.DeadPledged => "绝当",
        TicketStatus.Disposed => "绝当已处置",
        _ => status.ToString()
    };
}
