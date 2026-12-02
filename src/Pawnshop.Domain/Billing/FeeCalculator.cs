using Pawnshop.Domain.Common;
using Pawnshop.Domain.Policy;
using Pawnshop.Domain.Tickets;

namespace Pawnshop.Domain.Billing;

/// <summary>
/// 费用计算领域服务（纯计算、无副作用）。
/// 口径：
/// <list type="bullet">
/// <item>完整账期（结算日 ≥ 届满日）：综合费 = Σ 当物分摊当金 × 该物约定月费率 × 约定月数；
/// 利息 = 当金总额 × 约定年利率 × 月数 / 12。与“月综合费率”监管口径一致，不因自然月天数被放大。</item>
/// <item>提前结算（当期内）：按实际经过天数折算月费率/年利率；不足 5 日按 5 日收取（第三十八条）。</item>
/// <item>宽限期逾期：就逾期天数按约定利率上浮 50% 计收罚息（第四十条）。</item>
/// </list>
/// </summary>
public sealed class FeeCalculator
{
    public FeeBreakdown CalculatePeriodSettlement(PawnTicket ticket, DateOnly onDate)
    {
        var period = ticket.CurrentPeriod;
        var principal = ticket.Principal;

        decimal comprehensiveFee;
        decimal interest;
        int chargeDays;
        int overdueDays = 0;
        decimal overduePenalty = 0m;

        if (onDate >= period.DueDate)
        {
            // 完整账期：按月计收
            comprehensiveFee = Money.Round(ticket.Items
                .Sum(i => i.PrincipalShare * i.MonthlyComprehensiveRate * period.TermMonths));

            interest = Money.Round(principal * ticket.AnnualInterestRate * period.TermMonths / 12m);
            chargeDays = period.TermDays;

            overdueDays = onDate.DayNumber - period.DueDate.DayNumber;
            if (overdueDays > 0)
            {
                var penaltyAnnualRate = PawnRegulation.OverduePenaltyAnnualRate(ticket.AnnualInterestRate);
                overduePenalty = Money.Round(
                    principal * penaltyAnnualRate / PawnRegulation.DaysPerYear * overdueDays);
            }
        }
        else
        {
            // 当期内提前结算：按日折算，最低 5 日
            var elapsedDays = onDate.DayNumber - period.StartDate.DayNumber;
            chargeDays = Math.Max(elapsedDays, PawnRegulation.MinimumChargeDays);

            comprehensiveFee = Money.Round(ticket.Items
                .Sum(i => i.PrincipalShare * i.MonthlyComprehensiveRate)
                * chargeDays / PawnRegulation.DaysPerMonth);

            interest = Money.Round(
                principal * ticket.AnnualInterestRate * chargeDays / PawnRegulation.DaysPerYear);
        }

        return new FeeBreakdown(
            principal, comprehensiveFee, interest, overduePenalty, chargeDays, overdueDays);
    }
}
