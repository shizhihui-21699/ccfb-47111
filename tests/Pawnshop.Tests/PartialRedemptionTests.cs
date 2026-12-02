using Pawnshop.Application.Commands;
using Pawnshop.Domain.Exceptions;
using Pawnshop.Domain.Tickets;

namespace Pawnshop.Tests;

/// <summary>
/// 部分赎当场景：一张票含两件金饰——
/// A 足金项链 80g×成色0.999（收当价 780 → 估价 62,337.60，分摊当金 45,000，月费率 42‰）；
/// B 18K 戒指 10g×成色0.75（估价 5,850，分摊当金 4,000）。
/// 2027-01-05（届满后第 2 天、宽限期内，当日金价 820）赎回 B，A 重估后重开新票：
/// A 新估价 = 80 × 820 × 0.999 = 65,577.60；
/// 旧票应结 = 本期费用（综合费 2,058 + 利息 177.63 + 逾期罚息 17.52 = 2,253.15）+ B 分摊本金 4,000 = 6,253.15。
/// </summary>
public class PartialRedemptionTests
{
    private const string OldNo = "DP-PARTIAL-001";
    private static readonly DateOnly PartialDate = new(2027, 1, 5);

    private async Task<PawnTestHarness> CreateTwoGoldTicketAsync()
    {
        var h = new PawnTestHarness();
        await h.AddCustomerAsync();

        var cmd = new CreatePawnTicketCommand(
            "C0001",
            [
                new PawnItemInput(CollateralKind.GoldJewelry, "足金999项链",
                    WeightGrams: 80m, Purity: 0.999m, PrincipalShare: 45_000m, MonthlyComprehensiveRate: 0.042m,
                    Specification: "A-项链"),
                new PawnItemInput(CollateralKind.GoldJewelry, "18K金戒指",
                    WeightGrams: 10m, Purity: 0.75m, PrincipalShare: 4_000m, MonthlyComprehensiveRate: 0.042m,
                    Specification: "B-戒指")
            ],
            TermMonths: 1,
            IssueDate: PawnTestHarness.Issue,
            TicketNo: OldNo);

        var created = await h.Service.CreateTicketAsync(cmd);
        Assert.Equal(62_337.60m, created.Ticket.Items[0].AppraisedValue);
        Assert.Equal(5_850m, created.Ticket.Items[1].AppraisedValue);
        return h;
    }

    [Fact]
    public async Task Partial_Redeem_One_Item_Closes_Old_Ticket_And_Reopens_New_Ticket_For_Remainder_With_Gold_Revalue()
    {
        using var h = await CreateTwoGoldTicketAsync();
        var oldTicket = await h.ReloadAsync(OldNo);
        var ringId = oldTicket.Items[1].Id; // B 戒指

        var quote = await h.Service.QuotePeriodSettlementAsync(OldNo, PartialDate);
        Assert.Equal(2_058m, quote.ComprehensiveFee);       // (45000+4000)×42‰
        Assert.Equal(177.63m, quote.Interest);
        Assert.Equal(17.52m, quote.OverduePenalty);
        Assert.Equal(2_253.15m, quote.FeeTotal);

        var totalDue = quote.FeeTotal + 4_000m;
        Assert.Equal(6_253.15m, totalDue);

        var result = await h.Service.PartialRedeemAsync(new PartialRedeemCommand(
            OldNo, [ringId], NewTermMonths: 3, PaidAmount: totalDue, Today: PartialDate));

        // ---- 旧票关闭留痕 ----
        var old = result.OldTicket;
        Assert.Equal(TicketStatus.PartiallyRedeemed, old.Status);
        Assert.Equal(PaymentKind.PartialRedemption, result.Payment.Kind);
        Assert.Equal(6_253.15m, result.Payment.Amount);
        Assert.Equal(4_000m, result.RedeemedPrincipal);
        Assert.Single(result.RedeemedItems);
        Assert.Equal(ringId, result.RedeemedItems[0].Id);
        Assert.Equal(ItemStatus.Redeemed, old.Items[1].Status);  // 戒指已归还
        Assert.Equal(ItemStatus.Reissued, old.Items[0].Status);  // 项链转入新票

        // ---- 新票：剩余项链按当天金价 + 成色重估 ----
        var next = result.NewTicket;
        Assert.NotEqual(OldNo, next.TicketNo);
        Assert.Equal(OldNo, next.ReopenedFromTicketNo);
        Assert.Equal(TicketStatus.Active, next.Status);
        Assert.Single(next.Items);
        var necklace = next.Items[0];
        Assert.Equal(oldTicket.Items[0].Id, necklace.Id); // 实物 Id 保持
        Assert.Equal("足金999项链", necklace.Name);
        Assert.Equal(65_534.40m, necklace.AppraisedValue); // 80 × 820 × 0.999 = 65,534.40
        Assert.Equal(820m, necklace.ValuationHistory[^1].GoldPricePerGram);
        Assert.Equal(2, necklace.ValuationHistory.Count);  // 收当快照 + 重估快照
        Assert.Equal(45_000m, necklace.PrincipalShare);    // 剩余当金沿用
        Assert.Equal(0.042m, necklace.MonthlyComprehensiveRate);

        // 新账期自重开日起 3 个月
        Assert.Equal(PartialDate, next.CurrentPeriod.StartDate);
        Assert.Equal(new DateOnly(2027, 4, 5), next.DueDate);

        // 重估结果留痕
        var rev = Assert.Single(result.Revaluations);
        Assert.Equal(65_534.40m, rev.AppraisedValue);
        Assert.Equal("GoldByDayPriceAndPurity", rev.Method);

        // ---- 仓储中两张票都在，且新票可查 ----
        var reloadedNew = await h.ReloadAsync(next.TicketNo);
        Assert.Equal(OldNo, reloadedNew.ReopenedFromTicketNo);
        var all = await h.Service.ListTicketsAsync();
        Assert.Equal(2, all.Count);
    }

    [Fact]
    public async Task Partial_Redeem_Underpayment_Is_Rejected_And_No_New_Ticket_Created()
    {
        using var h = await CreateTwoGoldTicketAsync();
        var oldTicket = await h.ReloadAsync(OldNo);
        var ringId = oldTicket.Items[1].Id;

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            h.Service.PartialRedeemAsync(new PartialRedeemCommand(
                OldNo, [ringId], 3, 100m, PartialDate)));
        Assert.Equal("PARTIAL_REDEEM_PAYMENT_INSUFFICIENT", ex.ErrorCode);

        var old = await h.ReloadAsync(OldNo);
        Assert.Equal(TicketStatus.Active, old.Status);
        Assert.Empty(old.Payments);
        Assert.Single(await h.Service.ListTicketsAsync()); // 没有产生新票
    }

    [Fact]
    public async Task Partial_Redeem_When_Gold_Price_Crashes_Below_Ltv_Is_Rejected()
    {
        using var h = await CreateTwoGoldTicketAsync();
        // 重开当日金价暴跌到 400 元/g：项链重估 31,968，LTV 上限 25,574.4 < 剩余分摊 45,000
        h.Gold.SetPrice(PartialDate, 400m);
        var oldTicket = await h.ReloadAsync(OldNo);
        var ringId = oldTicket.Items[1].Id;

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            h.Service.PartialRedeemAsync(new PartialRedeemCommand(
                OldNo, [ringId], 3, 100_000m, PartialDate)));
        Assert.Equal("REVALUATION_LTV_EXCEEDED", ex.ErrorCode);
        Assert.Contains("补还差额", ex.Message);

        // 旧票保持存续，未关闭、未收款、未开新票
        var old = await h.ReloadAsync(OldNo);
        Assert.Equal(TicketStatus.Active, old.Status);
        Assert.Empty(old.Payments);
        Assert.Single(await h.Service.ListTicketsAsync());
    }

    [Fact]
    public async Task Partial_Redeem_After_Grace_Is_Rejected()
    {
        using var h = await CreateTwoGoldTicketAsync();
        var oldTicket = await h.ReloadAsync(OldNo);
        var ringId = oldTicket.Items[1].Id;

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            h.Service.PartialRedeemAsync(new PartialRedeemCommand(
                OldNo, [ringId], 3, 100_000m, new DateOnly(2027, 1, 9))));
        Assert.Equal("GRACE_PERIOD_EXPIRED", ex.ErrorCode);
    }

    [Fact]
    public async Task Partial_Redeem_All_Items_Must_Use_Full_Redemption()
    {
        using var h = await CreateTwoGoldTicketAsync();
        var oldTicket = await h.ReloadAsync(OldNo);
        var ids = oldTicket.Items.Select(i => i.Id).ToList();

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            h.Service.PartialRedeemAsync(new PartialRedeemCommand(
                OldNo, ids, 3, 200_000m, PawnTestHarness.DueOneMonth)));
        Assert.Equal("PARTIAL_REDEEM_ALL_ITEMS", ex.ErrorCode);
    }

    [Fact]
    public async Task Partial_Redeem_Watch_Uses_Appraiser_Override_For_Reopening()
    {
        using var h = new PawnTestHarness();
        await h.AddCustomerAsync();

        var cmd = new CreatePawnTicketCommand(
            "C0001",
            [
                new PawnItemInput(CollateralKind.LuxuryWatch, "名表A", AppraisedValue: 100_000m,
                    PrincipalShare: 50_000m, MonthlyComprehensiveRate: 0.04m),
                new PawnItemInput(CollateralKind.LuxuryWatch, "名表B", AppraisedValue: 80_000m,
                    PrincipalShare: 30_000m, MonthlyComprehensiveRate: 0.04m)
            ],
            TermMonths: 1,
            IssueDate: PawnTestHarness.Issue,
            TicketNo: "DP-WATCH-PART");
        var created = await h.Service.CreateTicketAsync(cmd);
        var watchB = created.Ticket.Items[1].Id; // 赎回 B，留下 A

        var date = PawnTestHarness.DueOneMonth; // 到期日，无罚息
        var quote = await h.Service.QuotePeriodSettlementAsync("DP-WATCH-PART", date);
        // 综合费 = 80000×4% = 3200；利息 = 80000×4.35%/12 = 290；赎回 B 分摊 30000
        var due = quote.FeeTotal + 30_000m;
        Assert.Equal(3_490m, quote.FeeTotal);

        // A 最新评估价上调到 120,000（LTV 55% → 66,000 ≥ 50,000 ✓）
        var result = await h.Service.PartialRedeemAsync(new PartialRedeemCommand(
            "DP-WATCH-PART", [watchB], 1, due, date,
            AppraiserValues: new Dictionary<string, decimal> { [created.Ticket.Items[0].Id] = 120_000m }));

        var remaining = Assert.Single(result.NewTicket.Items);
        Assert.Equal(120_000m, remaining.AppraisedValue);
        Assert.Equal("WatchAppraisal", remaining.ValuationHistory[^1].Method);
        Assert.Equal(50_000m, remaining.PrincipalShare);
        // 重开日 2027-01-03 + 1 个月 → 2027-02-03
        Assert.Equal(new DateOnly(2027, 2, 3), result.NewTicket.DueDate);
    }
}
