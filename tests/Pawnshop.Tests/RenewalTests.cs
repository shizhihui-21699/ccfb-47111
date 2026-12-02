using Pawnshop.Application.Commands;
using Pawnshop.Domain.Exceptions;
using Pawnshop.Domain.Tickets;

namespace Pawnshop.Tests;

/// <summary>
/// 标准金饰票：当金 100,000，月综合费率 42‰，年利率 4.35%，
/// 2026-12-03 出票、1 期 → 届满 2027-01-03、宽限至 2027-01-08。
/// 到期完整一期费用：综合费 4,200 + 利息 362.50 = 4,562.50。
/// </summary>
public class RenewalTests
{
    private const decimal ExpectedPeriodFee = 4_562.50m;

    [Fact]
    public async Task Renew_Unpaid_Is_Blocked_By_Fee_Settlement_Gate_And_Ticket_Unchanged()
    {
        using var h = new PawnTestHarness();
        await h.AddCustomerAsync();
        var no = await h.CreateStandardGoldTicketAsync();

        var date = PawnTestHarness.DueOneMonth;
        var quote = await h.Service.QuotePeriodSettlementAsync(no, date);
        Assert.Equal(ExpectedPeriodFee, quote.FeeTotal);
        Assert.Equal(4_200m, quote.ComprehensiveFee);
        Assert.Equal(362.50m, quote.Interest);

        // 分文未付 → 拒绝
        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            h.Service.RenewAsync(new RenewTicketCommand(no, 1, 0m, date)));
        Assert.Equal("RENEWAL_FEE_NOT_SETTLED", ex.ErrorCode);
        Assert.Contains("综合费", ex.Message);

        // 差 1 分 → 仍拒绝
        var ex2 = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            h.Service.RenewAsync(new RenewTicketCommand(no, 1, ExpectedPeriodFee - 0.01m, date)));
        Assert.Equal("RENEWAL_FEE_NOT_SETTLED", ex2.ErrorCode);

        // 票状态未发生任何变化
        var t = await h.ReloadAsync(no);
        Assert.Equal(TicketStatus.Active, t.Status);
        Assert.Equal(0, t.RenewalCount);
        Assert.Single(t.Periods);
        Assert.Empty(t.Payments);
    }

    [Fact]
    public async Task Renew_After_Settling_Fees_Succeeds_And_New_Period_Starts_From_Old_DueDate()
    {
        using var h = new PawnTestHarness();
        await h.AddCustomerAsync();
        var no = await h.CreateStandardGoldTicketAsync();
        var date = PawnTestHarness.DueOneMonth;

        var result = await h.Service.RenewAsync(new RenewTicketCommand(no, 1, ExpectedPeriodFee, date));

        Assert.Equal(0m, result.Change);
        Assert.Equal(PaymentKind.RenewalFeeSettlement, result.Payment.Kind);
        Assert.Equal(ExpectedPeriodFee, result.Payment.Amount);

        var t = result.Ticket;
        Assert.Equal(1, t.RenewalCount);
        Assert.Equal(TicketStatus.Active, t.Status);
        Assert.Equal(2, t.Periods.Count);

        var oldPeriod = t.Periods[0];
        var newPeriod = t.Periods[1];
        Assert.True(oldPeriod.Settled);
        Assert.Equal(ExpectedPeriodFee, oldPeriod.SettlementBreakdown!.FeeTotal);

        // 第三十九条：续当期自原期限届满日起算，1 个月 → 2027-02-03
        Assert.Equal(PawnTestHarness.DueOneMonth, newPeriod.StartDate);
        Assert.Equal(new DateOnly(2027, 2, 3), newPeriod.DueDate);
        Assert.Equal(1, newPeriod.TermMonths);
        Assert.False(newPeriod.Settled);
        Assert.Equal(new DateOnly(2027, 2, 8), t.GraceEndDate); // 新账期宽限
    }

    [Fact]
    public async Task Renew_In_Grace_Window_Includes_Overdue_Penalty_And_Still_Stacks_From_DueDate()
    {
        using var h = new PawnTestHarness();
        await h.AddCustomerAsync();
        var no = await h.CreateStandardGoldTicketAsync();

        // 2027-01-06：届满后第 3 天，仍在 5 日宽限期内
        var date = new DateOnly(2027, 1, 6);
        var quote = await h.Service.QuotePeriodSettlementAsync(no, date);

        Assert.Equal(3, quote.OverdueDays);
        // 罚息 = 100000 × 4.35%×1.5 / 365 × 3 = 53.63
        Assert.Equal(53.63m, quote.OverduePenalty);
        Assert.Equal(ExpectedPeriodFee + 53.63m, quote.FeeTotal); // 4616.13

        var result = await h.Service.RenewAsync(
            new RenewTicketCommand(no, 1, quote.FeeTotal, date));
        Assert.Equal(4_616.13m, result.Settlement.FeeTotal);

        // 新账期仍从原届满日 2027-01-03 起算
        Assert.Equal(PawnTestHarness.DueOneMonth, result.Ticket.CurrentPeriod.StartDate);
        Assert.Equal(new DateOnly(2027, 2, 3), result.Ticket.DueDate);
    }

    [Fact]
    public async Task Renew_On_Last_Grace_Day_Is_Allowed_But_Next_Day_Is_Rejected()
    {
        using var h = new PawnTestHarness();
        await h.AddCustomerAsync();
        var no = await h.CreateStandardGoldTicketAsync();

        // 宽限最后一天 2027-01-08（逾期 5 天）
        var lastDay = PawnTestHarness.GraceEnd;
        var quote = await h.Service.QuotePeriodSettlementAsync(no, lastDay);
        Assert.Equal(5, quote.OverdueDays);
        var ok = await h.Service.RenewAsync(new RenewTicketCommand(no, 1, quote.FeeTotal, lastDay));
        Assert.Equal(1, ok.Ticket.RenewalCount);

        // 新票已续；对新账期而言 2027-01-09 仍在新当期内，不适用旧宽限——
        // 这里改用另一张未续票验证超宽限拒绝
        var no2 = await h.CreateStandardGoldTicketAsync(ticketNo: "DP-TEST-2");
        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            h.Service.RenewAsync(new RenewTicketCommand(no2, 1, 999_999m, new DateOnly(2027, 1, 9))));
        Assert.Equal("GRACE_PERIOD_EXPIRED", ex.ErrorCode);
    }

    [Fact]
    public async Task Renew_During_Term_Prorates_Fees_By_Elapsed_Days()
    {
        using var h = new PawnTestHarness();
        await h.AddCustomerAsync();
        var no = await h.CreateStandardGoldTicketAsync();

        // 出票后第 10 天续当（期内续当）
        var date = new DateOnly(2026, 12, 13);
        var quote = await h.Service.QuotePeriodSettlementAsync(no, date);

        Assert.Equal(10, quote.ChargeDays);
        // 综合费 = 100000 × 42‰ × 10/30 = 1400
        Assert.Equal(1_400m, quote.ComprehensiveFee);
        // 利息 = 100000 × 4.35% × 10/365 = 119.18
        Assert.Equal(119.18m, quote.Interest);
        Assert.Equal(1_519.18m, quote.FeeTotal);

        var result = await h.Service.RenewAsync(new RenewTicketCommand(no, 2, quote.FeeTotal, date));
        Assert.Equal(1_519.18m, result.Payment.Amount);
        // 续 2 个月：新账期自旧届满日 2027-01-03 起 → 2027-03-03
        Assert.Equal(new DateOnly(2027, 1, 3), result.Ticket.CurrentPeriod.StartDate);
        Assert.Equal(new DateOnly(2027, 3, 3), result.Ticket.DueDate);
    }

    [Fact]
    public async Task Renew_With_Term_Over_Six_Months_Is_Rejected()
    {
        using var h = new PawnTestHarness();
        await h.AddCustomerAsync();
        var no = await h.CreateStandardGoldTicketAsync();

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            h.Service.RenewAsync(new RenewTicketCommand(no, 7, 999_999m, PawnTestHarness.DueOneMonth)));
        Assert.Equal("RENEWAL_TERM_INVALID", ex.ErrorCode);

        var t = await h.ReloadAsync(no);
        Assert.Equal(0, t.RenewalCount);
    }

    [Fact]
    public async Task Renew_Already_Redeemed_Ticket_Is_Rejected()
    {
        using var h = new PawnTestHarness();
        await h.AddCustomerAsync();
        var no = await h.CreateStandardGoldTicketAsync();

        var quote = await h.Service.QuotePeriodSettlementAsync(no, PawnTestHarness.DueOneMonth);
        await h.Service.RedeemAsync(new RedeemTicketCommand(no, quote.TotalDueWithPrincipal, PawnTestHarness.DueOneMonth));

        var ex = await Assert.ThrowsAsync<BusinessRuleException>(() =>
            h.Service.RenewAsync(new RenewTicketCommand(no, 1, 999_999m, PawnTestHarness.DueOneMonth)));
        Assert.Equal("TICKET_STATUS_NOT_ACTIVE", ex.ErrorCode);
    }
}
