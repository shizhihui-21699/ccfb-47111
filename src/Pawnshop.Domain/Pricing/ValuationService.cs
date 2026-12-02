using Pawnshop.Domain.Common;
using Pawnshop.Domain.Tickets;

namespace Pawnshop.Domain.Pricing;

/// <summary>
/// 当物估价领域服务：
/// <list type="bullet">
/// <item>金饰：估价 = 重量(克) × 当天足金金价(元/克) × 成色系数（含金量，如足金999=0.999、18K=0.75、14K=0.585）。</item>
/// <item>名表/房产证：由鉴定/评估人员给出评估价（可携带评估报告编号）。</item>
/// </list>
/// 部分赎当重开当票时，金饰必须按重开当日金价与成色重新估价。
/// </summary>
public sealed class ValuationService
{
    /// <summary>金饰按当天金价与成色计算估价。</summary>
    public decimal ValueGold(decimal weightGrams, decimal purity, decimal goldPricePerGram)
    {
        if (weightGrams <= 0) throw new ArgumentOutOfRangeException(nameof(weightGrams), "金饰重量必须大于 0。");
        if (purity <= 0 || purity > 1) throw new ArgumentOutOfRangeException(nameof(purity), "成色系数必须在 (0,1] 之间（如 0.999、0.75）。");
        if (goldPricePerGram <= 0) throw new ArgumentOutOfRangeException(nameof(goldPricePerGram), "金价必须大于 0。");

        return Money.Round(weightGrams * goldPricePerGram * purity);
    }

    /// <summary>
    /// 对当物执行重估并返回快照（不直接修改实体，由聚合/应用层落账）。
    /// </summary>
    /// <param name="item">当物。</param>
    /// <param name="date">重估日期。</param>
    /// <param name="goldPrice">当日金价（金饰必填）。</param>
    /// <param name="appraiserValue">名表/房产的新评估价；不传则沿用原估价。</param>
    /// <param name="note">评估说明/报告号。</param>
    public ValuationSnapshot Revalue(
        PawnItem item,
        DateOnly date,
        GoldPriceQuote? goldPrice = null,
        decimal? appraiserValue = null,
        string? note = null)
    {
        return item.Kind switch
        {
            CollateralKind.GoldJewelry => RevalueGold(item, date, goldPrice ?? throw new ArgumentException("金饰重估必须提供当日金价报价。", nameof(goldPrice)), note),
            CollateralKind.LuxuryWatch or CollateralKind.RealEstateCertificate => RevalueByAppraiser(item, date, appraiserValue, note),
            _ => throw new ArgumentOutOfRangeException(nameof(item))
        };
    }

    private ValuationSnapshot RevalueGold(PawnItem item, DateOnly date, GoldPriceQuote quote, string? note)
    {
        if (item.WeightGrams is null || item.Purity is null)
            throw new InvalidOperationException($"金饰 {item.Name} 缺少重量或成色，无法按金价重估。");

        var value = ValueGold(item.WeightGrams.Value, item.Purity.Value, quote.PricePerGram);
        return new ValuationSnapshot(
            date,
            "GoldByDayPriceAndPurity",
            value,
            quote.PricePerGram,
            item.WeightGrams,
            item.Purity,
            note ?? $"按 {date:yyyy-MM-dd} 足金金价 {quote.PricePerGram:0.##} 元/克、成色 {item.Purity.Value:0.###} 重估");
    }

    private ValuationSnapshot RevalueByAppraiser(PawnItem item, DateOnly date, decimal? appraiserValue, string? note)
    {
        var value = appraiserValue ?? item.AppraisedValue;
        if (value <= 0) throw new ArgumentException($"当物 {item.Name} 缺少评估价。", nameof(appraiserValue));
        return new ValuationSnapshot(
            date,
            item.Kind == CollateralKind.LuxuryWatch ? "WatchAppraisal" : "RealEstateAppraisal",
            Money.Round(value),
            Note: note ?? (appraiserValue is null ? "沿用最近一次评估价" : "按最新评估报告重估"));
    }
}
