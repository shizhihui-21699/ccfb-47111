namespace Pawnshop.Domain.Tickets;

/// <summary>
/// 当票下的一个计费账期。首张当票为第 1 期；每次续当追加一期，
/// 且新账期自上一期届满日起算（《典当管理办法》第三十九条）。
/// </summary>
public sealed class BillingPeriod
{
    public required int Index { get; init; }

    /// <summary>账期起算日（首期=收当日；续当期=上一期届满日）。</summary>
    public required DateOnly StartDate { get; init; }

    /// <summary>账期届满日（StartDate 加 TermMonths 个月）。</summary>
    public required DateOnly DueDate { get; init; }

    /// <summary>约定当期月数（首期 ≤ 6；续当每次 ≤ 6）。</summary>
    public required int TermMonths { get; init; }

    /// <summary>账期实际天数（届满日 - 起算日）。</summary>
    public int TermDays => DueDate.DayNumber - StartDate.DayNumber;

    /// <summary>该期费用是否已在续当/赎当时结清。</summary>
    public bool Settled { get; private set; }

    public FeeBreakdown? SettlementBreakdown { get; private set; }

    public PaymentRecord? SettlementPayment { get; private set; }

    public void MarkSettled(FeeBreakdown breakdown, PaymentRecord payment)
    {
        if (Settled)
            throw new InvalidOperationException($"第 {Index} 期费用已结清，不能重复结算。");
        SettlementBreakdown = breakdown;
        SettlementPayment = payment;
        Settled = true;
    }
}
