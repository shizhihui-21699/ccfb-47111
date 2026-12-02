namespace Pawnshop.Domain.Pricing;

/// <summary>
/// 某日黄金行情报价。
/// </summary>
/// <param name="Date">报价日期。</param>
/// <param name="PricePerGram">当天足金（Au9999）每克价格（元/克）。</param>
public sealed record GoldPriceQuote(DateOnly Date, decimal PricePerGram);

/// <summary>
/// 金价来源抽象。生产环境可由行情适配器（上海黄金交易所/品牌金店报价）实现；
/// 测试与内存实现可直接设置报价。
/// </summary>
public interface IGoldPriceProvider
{
    /// <summary>获取指定日期的足金每克价格；若当日无报价，实现应回退到最近一个有报价的日期。</summary>
    GoldPriceQuote GetQuote(DateOnly date);
}

/// <summary>一次估价/重估的留痕快照（当票要求载明成色、估价，重估需可审计）。</summary>
public sealed record ValuationSnapshot(
    DateOnly Date,
    string Method,
    decimal AppraisedValue,
    decimal? GoldPricePerGram = null,
    decimal? WeightGrams = null,
    decimal? Purity = null,
    string? Note = null);
