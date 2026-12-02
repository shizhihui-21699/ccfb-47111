using Pawnshop.Application.Commands;
using Pawnshop.Domain.Exceptions;
using Pawnshop.Domain.Tickets;

namespace Pawnshop.Tests;

public class DeadPledgeTests
{
    [Fact]
    public async Task Sweep_On_Last_Grace_Day_Keeps_Ticket_Active()
    {
        using var h = new PawnTestHarness();
        await h.AddCustomerAsync();
        var no = await h.CreateStandardGoldTicketAsync();

        var result = await h.Service.SweepDeadPledgesAsync(
            new SweepDeadPledgesCommand(PawnTestHarness.GraceEnd)); // 2027-01-08

        Assert.Empty(result.DeadPledgedTickets);
        var t = await h.ReloadAsync(no);
        Assert.Equal(TicketStatus.Active, t.Status);
    }

    [Fact]
    public async Task Sweep_After_Grace_Declares_Dead_Pledge()
    {
        using var h = new PawnTestHarness();
        await h.AddCustomerAsync();
        var no = await h.CreateStandardGoldTicketAsync();

        var sweepDate = new DateOnly(2027, 1, 9);
        var result = await h.Service.SweepDeadPledgesAsync(new SweepDeadPledgesCommand(sweepDate));

        var dead = Assert.Single(result.DeadPledgedTickets);
        Assert.Equal(no, dead.TicketNo);
        Assert.Equal(TicketStatus.DeadPledged, dead.Status);
        Assert.Equal(sweepDate, dead.DeadPledgedDate);

        var t = await h.ReloadAsync(no);
        Assert.Equal(TicketStatus.DeadPledged, t.Status);
        Assert.Equal(sweepDate, t.DeadPledgedDate);

        var deadList = await h.Service.ListTicketsAsync(TicketStatus.DeadPledged);
        Assert.Single(deadList);
    }

    [Fact]
    public async Task Sweep_Is_Idempotent_On_Subsequent_Days()
    {
        using var h = new PawnTestHarness();
        await h.AddCustomerAsync();
        await h.CreateStandardGoldTicketAsync();

        var first = await h.Service.SweepDeadPledgesAsync(new SweepDeadPledgesCommand(new DateOnly(2027, 1, 9)));
        Assert.Single(first.DeadPledgedTickets);

        var second = await h.Service.SweepDeadPledgesAsync(new SweepDeadPledgesCommand(new DateOnly(2027, 1, 10)));
        Assert.Empty(second.DeadPledgedTickets);
    }

    [Fact]
    public async Task Manual_Declare_Before_Grace_Expiry_Is_Rejected()
    {
        using var h = new PawnTestHarness();
        await h.AddCustomerAsync();
        var no = await h.CreateStandardGoldTicketAsync();

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            h.Service.DeclareDeadPledgedAsync(new DeclareDeadPledgeCommand(no, new DateOnly(2027, 1, 5))));
        Assert.Equal("NOT_YET_DEAD_PLEDGE", ex.ErrorCode);

        var t = await h.ReloadAsync(no);
        Assert.Equal(TicketStatus.Active, t.Status);
    }

    [Fact]
    public async Task Redeem_Or_Renew_After_Dead_Pledge_Declaration_Is_Rejected()
    {
        using var h = new PawnTestHarness();
        await h.AddCustomerAsync();
        var no = await h.CreateStandardGoldTicketAsync();
        await h.Service.SweepDeadPledgesAsync(new SweepDeadPledgesCommand(new DateOnly(2027, 1, 9)));

        var redeemEx = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            h.Service.RedeemAsync(new RedeemTicketCommand(no, 999_999m, new DateOnly(2027, 1, 10))));
        Assert.Equal("TICKET_STATUS_NOT_ACTIVE", redeemEx.ErrorCode);

        var renewEx = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            h.Service.RenewAsync(new RenewTicketCommand(no, 1, 999_999m, new DateOnly(2027, 1, 10))));
        Assert.Equal("TICKET_STATUS_NOT_ACTIVE", renewEx.ErrorCode);
    }
}
