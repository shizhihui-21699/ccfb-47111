using Pawnshop.Application.Commands;
using Pawnshop.Domain.Exceptions;
using Pawnshop.Domain.Sales;
using Pawnshop.Domain.Tickets;

namespace Pawnshop.Tests;

/// <summary>
/// 房产绝当票：估价 1,800,000，当金分摊 1,200,000，月费率 27‰，年利率 4.35%，
/// 2026-12-03 出票 1 期 → 届满 2027-01-03，宽限至 01-08；01-09 认定绝当；
/// 01-20 公开拍卖，成交价 1,900,000、拍卖费用 45,000。
/// 债权（算至处置日）：本金 1,200,000 + 综合费 32,400 + 利息 4,350 + 逾期罚息 3,646.85 = 1,240,396.85；
/// 净收入 1,855,000 → 应退余款 614,603.15。
/// </summary>
public class DeadPledgeDisposalTests
{
    private const string PropertyNo = "DP-PROP-001";
    private static readonly DateOnly DeadDate = new(2027, 1, 9);
    private static readonly DateOnly DisposalDate = new(2027, 1, 20);

    private async Task<PawnTestHarness> CreateDeadPropertyTicketAsync()
    {
        var h = new PawnTestHarness();
        await h.AddCustomerAsync();

        var cmd = new CreatePawnTicketCommand(
            "C0001",
            [new PawnItemInput(CollateralKind.RealEstateCertificate, "XX路XX号房屋",
                AppraisedValue: 1_800_000m, PrincipalShare: 1_200_000m, MonthlyComprehensiveRate: 0.027m,
                Specification: "房地产权证号 沪房地浦字第20260001号")],
            TermMonths: 1,
            IssueDate: PawnTestHarness.Issue,
            TicketNo: PropertyNo);
        await h.Service.CreateTicketAsync(cmd);
        await h.Service.SweepDeadPledgesAsync(new SweepDeadPledgesCommand(DeadDate));
        return h;
    }

    [Fact]
    public async Task High_Appraisal_Self_Disposal_Is_Forbidden_Public_Sale_Required()
    {
        using var h = await CreateDeadPropertyTicketAsync();

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            h.Service.DisposeDeadPledgeAsync(new DisposeDeadPledgeCommand(
                PropertyNo, DisposalMethod.SelfDisposal, 1_900_000m, 0m, DisposalDate)));
        Assert.Equal("PUBLIC_DISPOSAL_REQUIRED", ex.ErrorCode);
        Assert.Contains("第四十三条", ex.Message);

        // 处置失败不应改变票状态
        var t = await h.ReloadAsync(PropertyNo);
        Assert.Equal(TicketStatus.DeadPledged, t.Status);
        Assert.Null(t.Disposal);
    }

    [Fact]
    public async Task Public_Auction_Deducts_Costs_And_Claims_Refunds_Surplus_To_Customer()
    {
        using var h = await CreateDeadPropertyTicketAsync();

        var result = await h.Service.DisposeDeadPledgeAsync(new DisposeDeadPledgeCommand(
            PropertyNo, DisposalMethod.PublicAuction,
            SalePrice: 1_900_000m, DisposalCosts: 45_000m, DisposalDate: DisposalDate));

        var w = result.Waterfall;
        Assert.Equal(1_855_000m, w.NetProceeds);
        Assert.Equal(1_200_000m, w.ClaimPrincipal);
        Assert.Equal(32_400m, w.ClaimComprehensiveFee);       // 1,200,000 × 27‰ × 1 月
        Assert.Equal(4_350m, w.ClaimInterest);                  // 1,200,000 × 4.35% / 12
        Assert.Equal(3_646.85m, w.ClaimOverduePenalty);        // 17 天罚息
        Assert.Equal(1_240_396.85m, w.TotalClaims);
        Assert.Equal(614_603.15m, w.SurplusRefund);
        Assert.Equal(0m, w.DeficiencyClaim);
        Assert.False(w.ShopBearsProfitOrLoss);

        var ticket = result.Ticket;
        Assert.Equal(TicketStatus.Disposed, ticket.Status);
        Assert.All(ticket.Items, i => Assert.Equal(ItemStatus.Sold, i.Status));

        var refund = ticket.Disposal!.SurplusRefund!;
        Assert.Equal(614_603.15m, refund.Amount);
        Assert.Equal(RefundStatus.Pending, refund.Status);

        // 支付余款给客户
        var paid = await h.Service.PaySurplusRefundAsync(
            new PaySurplusRefundCommand(PropertyNo, new DateOnly(2027, 1, 21), "拍卖余款转账退还当户"));
        Assert.Equal(RefundStatus.Paid, paid.Refund.Status);
        Assert.Equal(new DateOnly(2027, 1, 21), paid.Refund.PaidDate);
    }

    [Fact]
    public async Task Public_Sale_With_Proceeds_Shortfall_Records_Deficiency_Claim()
    {
        using var h = await CreateDeadPropertyTicketAsync();

        var result = await h.Service.DisposeDeadPledgeAsync(new DisposeDeadPledgeCommand(
            PropertyNo, DisposalMethod.PublicSale,
            SalePrice: 1_100_000m, DisposalCosts: 20_000m, DisposalDate: DisposalDate));

        var w = result.Waterfall;
        Assert.Equal(1_080_000m, w.NetProceeds);
        Assert.Equal(0m, w.SurplusRefund);
        Assert.Equal(160_396.85m, w.DeficiencyClaim); // 1,240,396.85 - 1,080,000
        Assert.Null(result.Ticket.Disposal!.SurplusRefund); // 无余款可退，形成追索
        Assert.Equal(TicketStatus.Disposed, result.Ticket.Status);
    }

    [Fact]
    public async Task Low_Appraisal_Item_Can_Be_Self_Disposed_With_Profit_Loss_Borne_By_Shop()
    {
        using var h = new PawnTestHarness();
        await h.AddCustomerAsync();

        // 名表估价 8,000（< 30,000 阈值），当金分摊 4,000（LTV 55% 上限 4,400）
        var cmd = new CreatePawnTicketCommand(
            "C0001",
            [new PawnItemInput(CollateralKind.LuxuryWatch, "二手名表",
                AppraisedValue: 8_000m, PrincipalShare: 4_000m, MonthlyComprehensiveRate: 0.04m)],
            TermMonths: 1,
            IssueDate: PawnTestHarness.Issue,
            TicketNo: "DP-WATCH-001");
        await h.Service.CreateTicketAsync(cmd);
        await h.Service.SweepDeadPledgesAsync(new SweepDeadPledgesCommand(DeadDate));

        var result = await h.Service.DisposeDeadPledgeAsync(new DisposeDeadPledgeCommand(
            "DP-WATCH-001", DisposalMethod.SelfDisposal,
            SalePrice: 7_000m, DisposalCosts: 300m, DisposalDate: DisposalDate));

        var w = result.Waterfall;
        Assert.True(w.ShopBearsProfitOrLoss);
        Assert.Equal(0m, w.SurplusRefund);
        Assert.Equal(0m, w.DeficiencyClaim);
        Assert.Null(result.Ticket.Disposal!.SurplusRefund);
        Assert.Equal(TicketStatus.Disposed, result.Ticket.Status);
    }

    [Fact]
    public async Task Dispose_Before_Dead_Pledge_Is_Rejected()
    {
        using var h = new PawnTestHarness();
        await h.AddCustomerAsync();
        await h.CreateStandardGoldTicketAsync(ticketNo: "DP-GOLD-001");

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            h.Service.DisposeDeadPledgeAsync(new DisposeDeadPledgeCommand(
                "DP-GOLD-001", DisposalMethod.PublicAuction, 100_000m, 1_000m, DisposalDate)));
        Assert.Equal("TICKET_NOT_DEAD_PLEDGED", ex.ErrorCode);
    }

    [Fact]
    public async Task Gold_Revalue_Before_Disposal_Can_Update_Threshold_Basis()
    {
        using var h = new PawnTestHarness();
        await h.AddCustomerAsync();

        // 收当估价（780 元/g）= 30 × 780 × 0.999 = 23,376.60（低于 3 万）
        var cmd = new CreatePawnTicketCommand(
            "C0001",
            [new PawnItemInput(CollateralKind.GoldJewelry, "金饰",
                WeightGrams: 30m, Purity: 0.999m, PrincipalShare: 15_000m, MonthlyComprehensiveRate: 0.042m)],
            TermMonths: 1,
            IssueDate: PawnTestHarness.Issue,
            TicketNo: "DP-GOLD-HIGH");
        var created = await h.Service.CreateTicketAsync(cmd);
        Assert.Equal(23_376.60m, created.Ticket.TotalAppraised);

        await h.Service.SweepDeadPledgesAsync(new SweepDeadPledgesCommand(DeadDate));

        // 处置日金价大涨到 1005 元/g → 重估 30×1005×0.999 = 30,119.85，越过 3 万阈值
        h.Gold.SetPrice(DisposalDate, 1_005m);

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            h.Service.DisposeDeadPledgeAsync(new DisposeDeadPledgeCommand(
                "DP-GOLD-HIGH", DisposalMethod.SelfDisposal, 30_000m, 0m, DisposalDate,
                RevalueGoldBeforeDisposal: true)));
        Assert.Equal("PUBLIC_DISPOSAL_REQUIRED", ex.ErrorCode);

        var reloaded = await h.ReloadAsync("DP-GOLD-HIGH");
        Assert.Equal(30_119.85m, reloaded.TotalAppraised);
        Assert.Equal(2, reloaded.Items[0].ValuationHistory.Count);
    }
}
