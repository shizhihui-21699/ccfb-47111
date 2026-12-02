using Pawnshop.Domain.Exceptions;
using Pawnshop.Domain.Policy;
using Pawnshop.Domain.Pricing;
using Pawnshop.Domain.Tickets;

namespace Pawnshop.Tests;

public class FeePolicyTests
{
    [Fact]
    public void Monthly_Rate_Caps_Match_Pawn_Administration_Measures()
    {
        // 《典当管理办法》第三十八条：动产 42‰、房地产 27‰、财产权利 24‰
        Assert.Equal(0.042m, PawnRegulation.MaxMonthlyComprehensiveRate(FeeCategory.MovablePledge));
        Assert.Equal(0.027m, PawnRegulation.MaxMonthlyComprehensiveRate(FeeCategory.RealEstateMortgage));
        Assert.Equal(0.024m, PawnRegulation.MaxMonthlyComprehensiveRate(FeeCategory.PropertyRightPledge));

        Assert.Equal(0.042m, PawnRegulation.MaxMonthlyComprehensiveRate(CollateralKind.GoldJewelry));
        Assert.Equal(0.042m, PawnRegulation.MaxMonthlyComprehensiveRate(CollateralKind.LuxuryWatch));
        Assert.Equal(0.027m, PawnRegulation.MaxMonthlyComprehensiveRate(CollateralKind.RealEstateCertificate));
    }

    [Theory]
    [InlineData(CollateralKind.GoldJewelry, 0.0421)]
    [InlineData(CollateralKind.LuxuryWatch, 0.043)]
    [InlineData(CollateralKind.RealEstateCertificate, 0.028)]
    public void Rate_Above_Statutory_Cap_Is_Rejected(CollateralKind kind, decimal rate)
    {
        var item = CreateDummyItem(kind);
        var ex = Assert.Throws<BusinessRuleException>(() => item.SetLoanTerms(10_000m, rate));
        Assert.Equal("FEE_RATE_EXCEEDS_CAP", ex.ErrorCode);
        Assert.Contains("第三十八条", ex.Message);
    }

    [Theory]
    [InlineData(CollateralKind.GoldJewelry, 0.042)]
    [InlineData(CollateralKind.LuxuryWatch, 0.038)]
    [InlineData(CollateralKind.RealEstateCertificate, 0.027)]
    public void Rate_At_Or_Below_Cap_Is_Accepted(CollateralKind kind, decimal rate)
    {
        var item = CreateDummyItem(kind);
        item.SetLoanTerms(1_000m, rate);
        Assert.Equal(rate, item.MonthlyComprehensiveRate);
        Assert.Equal(1_000m, item.PrincipalShare);
    }

    [Fact]
    public void Term_Limit_Is_Six_Months()
    {
        var ex = Assert.Throws<BusinessRuleException>(() =>
            PawnRegulation.EnsureTermWithinLimit(7, PawnRegulation.MaxTermMonths, "TERM_MONTHS_INVALID"));
        Assert.Equal("TERM_MONTHS_INVALID", ex.ErrorCode);

        PawnRegulation.EnsureTermWithinLimit(6, PawnRegulation.MaxTermMonths, "X"); // 不抛
    }

    private static PawnItem CreateDummyItem(CollateralKind kind) => kind switch
    {
        CollateralKind.GoldJewelry => PawnItem.CreateGold("i1", "金饰", 10m, 0.999m,
            new GoldPriceQuote(new DateOnly(2026, 12, 3), 780m), new DateOnly(2026, 12, 3)),
        CollateralKind.LuxuryWatch => PawnItem.CreateWatch("i2", "名表", 100_000m, new DateOnly(2026, 12, 3)),
        CollateralKind.RealEstateCertificate => PawnItem.CreateRealEstate("i3", "房产证", 1_000_000m, new DateOnly(2026, 12, 3)),
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };
}
