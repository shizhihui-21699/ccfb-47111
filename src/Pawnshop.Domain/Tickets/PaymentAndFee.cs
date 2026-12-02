namespace Pawnshop.Domain.Tickets;

/// <summary>客户向典当行付款的记录（当金归还、费用结清、部分赎当等）。</summary>
public sealed record PaymentRecord(
    string Id,
    DateOnly PaidDate,
    decimal Amount,
    PaymentKind Kind,
    string? Note = null)
{
    public static PaymentRecord Create(DateOnly date, decimal amount, PaymentKind kind, string? note = null)
        => new(Guid.NewGuid().ToString("N"), date, Math.Round(amount, 2), kind, note);
}

public enum PaymentKind
{
    /// <summary>续当前结清的本期综合费 + 利息（+ 逾期罚息）。</summary>
    RenewalFeeSettlement = 0,

    /// <summary>全额赎当：当金本息 + 综合费 + 罚息。</summary>
    FullRedemption = 1,

    /// <summary>部分赎当：已赎回当物的当金分摊 + 截至当日全部应计费用。</summary>
    PartialRedemption = 2
}

/// <summary>
/// 一个计费账期的费用明细（纯计算结果）。
/// 注意：<see cref="Principal"/> 是当金本金，仅在赎当/部分赎当时需要偿还；
/// 续当只结清费用（<see cref="FeeTotal"/>），不偿还本金。
/// </summary>
public sealed record FeeBreakdown(
    decimal Principal,
    decimal ComprehensiveFee,
    decimal Interest,
    decimal OverduePenalty,
    int ChargeDays,
    int OverdueDays)
{
    /// <summary>本期应结清的费用合计（综合费 + 利息 + 逾期罚息）。</summary>
    public decimal FeeTotal => Common.Money.Round(ComprehensiveFee + Interest + OverduePenalty);

    /// <summary>赎当/部分赎当场景下含本金的应付总额。</summary>
    public decimal TotalDueWithPrincipal => Common.Money.Round(Principal + FeeTotal);
}
