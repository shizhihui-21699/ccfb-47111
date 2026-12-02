using Pawnshop.Domain.Pricing;
using Pawnshop.Domain.Tickets;

namespace Pawnshop.Tests;

public class GoldValuationTests
{
    private readonly ValuationService _valuation = new();

    [Fact]
    public void Gold_Value_Is_Weight_Times_Day_Price_Times_Purity()
    {
        // 100g 18K（成色 0.75）× 当天足金 700 元/克 = 52,500
        Assert.Equal(52_500m, _valuation.ValueGold(100m, 0.75m, 700m));

        // 50g 足金999 × 780 = 38,961
        Assert.Equal(38_961m, _valuation.ValueGold(50m, 0.999m, 780m));
    }

    [Fact]
    public void CreateGoldItem_Appraises_With_Day_Price_And_Purity_And_Records_Snapshot()
    {
        var date = new DateOnly(2026, 12, 3);
        var item = PawnItem.CreateGold("g1", "足金999项链", 80m, 0.999m,
            new GoldPriceQuote(date, 780m), date, "发票/证书");

        Assert.Equal(62_337.60m, item.AppraisedValue);
        Assert.Equal("GoldByDayPriceAndPurity", item.ValuationMethod);
        var snap = Assert.Single(item.ValuationHistory);
        Assert.Equal(780m, snap.GoldPricePerGram);
        Assert.Equal(0.999m, snap.Purity);
        Assert.Equal(80m, snap.WeightGrams);
    }

    [Fact]
    public void Revalue_Gold_At_New_Day_Price_Updates_Value_And_Keeps_History()
    {
        var issue = new DateOnly(2026, 12, 3);
        var reopen = new DateOnly(2027, 1, 5);
        var item = PawnItem.CreateGold("g1", "足金999项链", 80m, 0.999m,
            new GoldPriceQuote(issue, 780m), issue);

        var snapshot = _valuation.Revalue(item, reopen, new GoldPriceQuote(reopen, 820m));
        item.ApplyValuation(snapshot);

        Assert.Equal(65_534.40m, item.AppraisedValue); // 80 × 820 × 0.999 = 65,534.40
        Assert.Equal(2, item.ValuationHistory.Count);
        Assert.Equal(820m, item.ValuationHistory[^1].GoldPricePerGram);
        Assert.Equal(reopen, item.AppraisedDate);
    }

    [Fact]
    public void Gold_With_Invalid_Purity_Is_Rejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => _valuation.ValueGold(10m, 1.2m, 700m));
        Assert.Throws<ArgumentOutOfRangeException>(() => _valuation.ValueGold(0m, 0.999m, 700m));
    }

    [Fact]
    public void Watch_And_Property_Use_Appraiser_Value_On_Revalue()
    {
        var date = new DateOnly(2027, 1, 5);
        var watch = PawnItem.CreateWatch("w1", "劳力士", 150_000m, new DateOnly(2026, 12, 3));
        var snap = _valuation.Revalue(watch, date, appraiserValue: 168_000m, note: "最新评估报告");
        Assert.Equal(168_000m, snap.AppraisedValue);
        Assert.Equal("WatchAppraisal", snap.Method);
    }
}
