using Pawnshop.Domain.Pricing;

namespace Pawnshop.Infrastructure.Pricing;

/// <summary>
/// 内存金价报价源：按日期维护足金每克价格；
/// 查询某日无报价时回退到最近一个更早的报价日，再无则用默认价。
/// 生产环境可替换为对接行情源（上金所/金店报价）的 <see cref="IGoldPriceProvider"/> 实现。
/// </summary>
public sealed class InMemoryGoldPriceProvider : IGoldPriceProvider
{
    private readonly Dictionary<DateOnly, decimal> _prices = new();
    private readonly object _gate = new();

    /// <summary>任何报价都缺失时的兜底金价（元/克）。</summary>
    public decimal DefaultPricePerGram { get; set; } = 780m;

    public void SetPrice(DateOnly date, decimal pricePerGram)
    {
        if (pricePerGram <= 0) throw new ArgumentOutOfRangeException(nameof(pricePerGram));
        lock (_gate) _prices[date] = pricePerGram;
    }

    public GoldPriceQuote GetQuote(DateOnly date)
    {
        lock (_gate)
        {
            if (_prices.TryGetValue(date, out var exact))
                return new GoldPriceQuote(date, exact);

            var earlier = _prices.Keys
                .Where(d => d <= date)
                .OrderByDescending(d => d)
                .FirstOrDefault();

            if (earlier != default(DateOnly))
                return new GoldPriceQuote(earlier, _prices[earlier]);

            return new GoldPriceQuote(date, DefaultPricePerGram);
        }
    }
}
