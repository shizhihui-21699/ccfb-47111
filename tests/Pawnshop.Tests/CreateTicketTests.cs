using Pawnshop.Application.Commands;
using Pawnshop.Domain.Exceptions;
using Pawnshop.Domain.Tickets;

namespace Pawnshop.Tests;

public class CreateTicketTests
{
    [Fact]
    public async Task Create_Mixed_Gold_And_Watch_Ticket_Full_Principal_Is_Disbursed_No_Fee_PreDeduction()
    {
        using var h = new PawnTestHarness();
        await h.AddCustomerAsync();

        var cmd = new CreatePawnTicketCommand(
            "C0001",
            [
                new PawnItemInput(CollateralKind.GoldJewelry, "足金999项链",
                    WeightGrams: 100m, Purity: 0.999m, PrincipalShare: 60_000m, MonthlyComprehensiveRate: 0.042m),
                new PawnItemInput(CollateralKind.LuxuryWatch, "劳力士潜航者",
                    AppraisedValue: 180_000m, PrincipalShare: 90_000m, MonthlyComprehensiveRate: 0.038m,
                    Specification: "型号126610LN")
            ],
            TermMonths: 1,
            IssueDate: PawnTestHarness.Issue,
            TicketNo: "DP-TEST-001");

        var result = await h.Service.CreateTicketAsync(cmd);
        var t = result.Ticket;

        Assert.Equal("DP-TEST-001", t.TicketNo);
        Assert.Equal(TicketStatus.Active, t.Status);
        Assert.Equal(150_000m, t.Principal);                 // 60,000 + 90,000
        Assert.Equal(77_922m + 180_000m, t.TotalAppraised); // 金饰 100×780×0.999
        Assert.Single(t.Periods);
        Assert.Equal(PawnTestHarness.Issue, t.Periods[0].StartDate);
        Assert.Equal(PawnTestHarness.DueOneMonth, t.Periods[0].DueDate);
        Assert.Equal(1, t.Periods[0].TermMonths);

        // 第三十七条：当金利息不得预扣；出票时不产生任何收款/扣费记录，当金全额交付
        Assert.Empty(t.Payments);
        Assert.All(t.Items, i => Assert.Equal(ItemStatus.Pledged, i.Status));

        // 金饰估价快照来自当天金价
        var gold = t.Items.Single(i => i.Kind == CollateralKind.GoldJewelry);
        Assert.Equal(77_922m, gold.AppraisedValue);
        Assert.Equal(780m, gold.ValuationHistory[0].GoldPricePerGram);
    }

    [Fact]
    public async Task Create_Property_Ticket_Uses_27_Permille_Cap_And_Ltv()
    {
        using var h = new PawnTestHarness();
        await h.AddCustomerAsync();

        var cmd = new CreatePawnTicketCommand(
            "C0001",
            [new PawnItemInput(CollateralKind.RealEstateCertificate, "XX路XX号房产",
                AppraisedValue: 2_000_000m, PrincipalShare: 1_200_000m, MonthlyComprehensiveRate: 0.027m,
                Specification: "沪房地浦字第XXXX号")],
            TermMonths: 3,
            IssueDate: PawnTestHarness.Issue);

        var result = await h.Service.CreateTicketAsync(cmd);
        Assert.Equal(1_200_000m, result.Ticket.Principal);
        Assert.Equal(new DateOnly(2027, 3, 3), result.Ticket.DueDate); // 2026-12-03 + 3 月
    }

    [Fact]
    public async Task Create_With_Term_Over_Six_Months_Is_Rejected()
    {
        using var h = new PawnTestHarness();
        await h.AddCustomerAsync();

        var cmd = new CreatePawnTicketCommand(
            "C0001",
            [new PawnItemInput(CollateralKind.GoldJewelry, "金饰", WeightGrams: 10m, Purity: 0.999m,
                PrincipalShare: 5_000m)],
            TermMonths: 7,
            IssueDate: PawnTestHarness.Issue);

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() => h.Service.CreateTicketAsync(cmd));
        Assert.Equal("TERM_MONTHS_INVALID", ex.ErrorCode);
        Assert.Empty(await h.Tickets.ListAsync());
    }

    [Fact]
    public async Task Create_With_Rate_Over_Cap_Is_Rejected()
    {
        using var h = new PawnTestHarness();
        await h.AddCustomerAsync();

        var cmd = new CreatePawnTicketCommand(
            "C0001",
            [new PawnItemInput(CollateralKind.GoldJewelry, "金饰", WeightGrams: 10m, Purity: 0.999m,
                PrincipalShare: 5_000m, MonthlyComprehensiveRate: 0.05m)],
            TermMonths: 1,
            IssueDate: PawnTestHarness.Issue);

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() => h.Service.CreateTicketAsync(cmd));
        Assert.Equal("FEE_RATE_EXCEEDS_CAP", ex.ErrorCode);
    }

    [Fact]
    public async Task Create_Allocate_Principal_By_Loanable_Value_When_Shares_Omitted()
    {
        using var h = new PawnTestHarness();
        await h.AddCustomerAsync();

        // 金饰可贷额 = 77,922 × 0.8 = 62,337.6；名表可贷额 = 100,000 × 0.55 = 55,000
        var cmd = new CreatePawnTicketCommand(
            "C0001",
            [
                new PawnItemInput(CollateralKind.GoldJewelry, "金饰", WeightGrams: 100m, Purity: 0.999m),
                new PawnItemInput(CollateralKind.LuxuryWatch, "名表", AppraisedValue: 100_000m)
            ],
            TermMonths: 1,
            Principal: 100_000m,
            IssueDate: PawnTestHarness.Issue);

        var result = await h.Service.CreateTicketAsync(cmd);
        var t = result.Ticket;
        Assert.Equal(100_000m, t.Principal);
        Assert.All(t.Items, i => Assert.True(i.PrincipalShare > 0));
        // 分摊按可贷额比例：金饰份额约 53,130，名表约 46,870
        var goldShare = t.Items[0].PrincipalShare;
        Assert.InRange(goldShare, 52_000m, 54_000m);
    }

    [Fact]
    public async Task Create_Principal_Above_Total_Ltv_Is_Rejected()
    {
        using var h = new PawnTestHarness();
        await h.AddCustomerAsync();

        var cmd = new CreatePawnTicketCommand(
            "C0001",
            [new PawnItemInput(CollateralKind.LuxuryWatch, "名表", AppraisedValue: 100_000m)],
            TermMonths: 1,
            Principal: 60_000m, // LTV 上限 55,000
            IssueDate: PawnTestHarness.Issue);

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() => h.Service.CreateTicketAsync(cmd));
        Assert.Equal("LOAN_TO_VALUE_EXCEEDED", ex.ErrorCode);
    }

    [Fact]
    public async Task Create_For_Unknown_Customer_Throws_NotFound()
    {
        using var h = new PawnTestHarness();
        var cmd = new CreatePawnTicketCommand(
            "NOPE",
            [new PawnItemInput(CollateralKind.GoldJewelry, "金饰", WeightGrams: 10m, Purity: 0.999m,
                PrincipalShare: 1_000m)],
            TermMonths: 1);
        await Assert.ThrowsAsync<Domain.Exceptions.EntityNotFoundException>(() => h.Service.CreateTicketAsync(cmd));
    }
}
