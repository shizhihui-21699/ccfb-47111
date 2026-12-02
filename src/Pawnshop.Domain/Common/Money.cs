namespace Pawnshop.Domain.Common;

/// <summary>金额计算统一保留两位小数（四舍五入），避免浮点误差。</summary>
public static class Money
{
    public static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    public static decimal Sum(params decimal[] values)
    {
        decimal sum = 0m;
        foreach (var v in values) sum += v;
        return Round(sum);
    }
}
