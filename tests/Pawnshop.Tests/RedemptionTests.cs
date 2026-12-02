using Pawnshop.Application.Commands;
using Pawnshop.Domain.Exceptions;
using Pawnshop.Domain.Tickets;

namespace Pawnshop.Tests;

public class RedemptionTests
{
    [Fact]
    public async Task Full_Redeem_At_Maturity_Pays_Principal_Plus_Fees_And_Returns_Items()
    {
        using var h = new PawnTestHarness();
        await h.AddCustomerAsync();
        var no = await h.CreateStandardGoldTicketAsync();
        var date = PawnTestHarness.DueOneMonth;

        var quote = await h.Service.QuotePeriodSettlementAsync(no, date);
        Assert.Equal(104_562.50m, quote.TotalDueWithPrincipal);

        var result = await h.Service.RedeemAsync(new RedeemTicketCommand(no, quote.TotalDueWithPrincipal, date));

        Assert.Equal(0m, result.Change);
        Assert.Equal(TicketStatus.Redeemed, result.Ticket.Status);
        Assert.All(result.Ticket.Items, i => Assert.Equal(ItemStatus.Redeemed, i.Status));
        Assert.Equal(PaymentKind.FullRedemption, result.Payment.Kind);
        Assert.True(result.Ticket.CurrentPeriod.Settled);

        var reloaded = await h.ReloadAsync(no);
        Assert.Equal(TicketStatus.Redeemed, reloaded.Status);
        Assert.Single(reloaded.Payments);
    }

    [Fact]
    public async Task Same_Day_Redeem_Charges_Minimum_Five_Days_Per_Regulation()
    {
        using var h = new PawnTestHarness();
        await h.AddCustomerAsync();
        var no = await h.CreateStandardGoldTicketAsync(issueDate: PawnTestHarness.Issue);

        var quote = await h.Service.QuotePeriodSettlementAsync(no, PawnTestHarness.Issue);
        Assert.Equal(5, quote.ChargeDays);
        // 综合费 = 100000 × 42‰ × 5/30 = 700
        Assert.Equal(700m, quote.ComprehensiveFee);
        // 利息 = 100000 × 4.35% × 5/365 = 59.59
        Assert.Equal(59.59m, quote.Interest);
        Assert.Equal(100_759.59m, quote.TotalDueWithPrincipal);

        var result = await h.Service.RedeemAsync(
            new RedeemTicketCommand(no, quote.TotalDueWithPrincipal, PawnTestHarness.Issue));
        Assert.Equal(TicketStatus.Redeemed, result.Ticket.Status);
    }

    [Fact]
    public async Task Redeem_In_Grace_Adds_Overdue_Penalty()
    {
        using var h = new PawnTestHarness();
        await h.AddCustomerAsync();
        var no = await h.CreateStandardGoldTicketAsync();
        var date = new DateOnly(2027, 1, 5); // 逾期 2 天

        var quote = await h.Service.QuotePeriodSettlementAsync(no, date);
        Assert.Equal(2, quote.OverdueDays);
        Assert.Equal(35.75m, quote.OverduePenalty); // 100000×6.525%/365×2
        Assert.Equal(104_598.25m, quote.TotalDueWithPrincipal);

        var result = await h.Service.RedeemAsync(new RedeemTicketCommand(no, quote.TotalDueWithPrincipal, date));
        Assert.Equal(TicketStatus.Redeemed, result.Ticket.Status);
    }

    [Fact]
    public async Task Redeem_After_Grace_Deadline_Is_Rejected_Until_Dead_Pledge_Flow()
    {
        using var h = new PawnTestHarness();
        await h.AddCustomerAsync();
        var no = await h.CreateStandardGoldTicketAsync();

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            h.Service.RedeemAsync(new RedeemTicketCommand(no, 999_999m, new DateOnly(2027, 1, 9))));
        Assert.Equal("GRACE_PERIOD_EXPIRED", ex.ErrorCode);

        var t = await h.ReloadAsync(no);
        Assert.Equal(TicketStatus.Active, t.Status);
    }

    [Fact]
    public async Task Redeem_With_Insufficient_Payment_Is_Rejected()
    {
        using var h = new PawnTestHarness();
        await h.AddCustomerAsync();
        var no = await h.CreateStandardGoldTicketAsync();

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            h.Service.RedeemAsync(new RedeemTicketCommand(no, 10_000m, PawnTestHarness.DueOneMonth)));
        Assert.Equal("REDEMPTION_PAYMENT_INSUFFICIENT", ex.ErrorCode);

        var t = await h.ReloadAsync(no);
        Assert.Equal(TicketStatus.Active, t.Status);
        Assert.Empty(t.Payments);
    }

    [Fact]
    public async Task Redeem_Unknown_Ticket_Throws_NotFound()
    {
        using var h = new PawnTestHarness();
        await Assert.ThrowsAsync<Domain.Exceptions.EntityNotFoundException>(() =>
            h.Service.RedeemAsync(new RedeemTicketCommand("NO-TICKET", 1m, PawnTestHarness.Issue)));
    }
}
