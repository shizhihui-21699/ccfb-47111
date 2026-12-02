using Pawnshop.Domain.Exceptions;
using Pawnshop.Domain.Tickets;

namespace Pawnshop.Domain.Policy;

/// <summary>
/// 典当业务规则的单一事实源，数值依据《典当管理办法》
/// （商务部、公安部 2005 年第 8 号令，2005-04-01 施行）：
/// <list type="bullet">
/// <item>第三十二条：典当期限由双方约定，最长不得超过 6 个月。</item>
/// <item>第三十七条：当金利率按中国人民银行公布的银行机构 6 个月期法定贷款利率及典当期限折算；当金利息不得预扣。</item>
/// <item>第三十八条：综合费用含服务及管理费用；动产质押月综合费率 ≤ 42‰，房地产抵押 ≤ 27‰，财产权利质押 ≤ 24‰；当期不足 5 日按 5 日收取。</item>
/// <item>第三十九条：当期内或届满后 5 日内可续当，续当一次最长 6 个月，续当期自原期限届满日起算；续当时应结清前期利息和当期费用。</item>
/// <item>第四十条：届满后 5 日内应赎当或续当，逾期不办为绝当；宽限期内赎当须补交本息、综合费用及逾期罚息。</item>
/// <item>第四十三条：绝当物估价 3 万元以上应公开拍卖（收入扣除拍卖费用及当金本息后剩余退还当户，不足可追索）；不足 3 万元可自行变卖，损溢自负。</item>
/// </list>
/// 另有本行风控政策（质押率 LTV、罚息加收比例），与法定上限分开命名，便于审计与调整。
/// </summary>
public static class PawnRegulation
{
    // ---------- 期限与宽限 ----------

    /// <summary>第三十二条：单次典当期限最长 6 个月。</summary>
    public const int MaxTermMonths = 6;

    /// <summary>第三十九条：每次续当期限最长 6 个月。</summary>
    public const int MaxRenewalMonths = 6;

    /// <summary>第四十条：期限届满后的赎当/续当宽限期（自然日）。</summary>
    public const int GraceDaysAfterMaturity = 5;

    /// <summary>第三十八条：当期不足 5 日的，按 5 日收取有关费用。</summary>
    public const int MinimumChargeDays = 5;

    // ---------- 费率上限（月综合费率，‰ → 小数） ----------

    /// <summary>第三十八条：动产质押（金饰、名表）月综合费率上限 42‰ = 4.2%。</summary>
    public const decimal MaxMonthlyComprehensiveRateMovable = 0.042m;

    /// <summary>第三十八条：房地产抵押（房产证）月综合费率上限 27‰ = 2.7%。</summary>
    public const decimal MaxMonthlyComprehensiveRateRealEstate = 0.027m;

    /// <summary>第三十八条：财产权利质押月综合费率上限 24‰ = 2.4%（预留类别）。</summary>
    public const decimal MaxMonthlyComprehensiveRatePropertyRight = 0.024m;

    // ---------- 利率与罚息 ----------

    /// <summary>
    /// 第三十七条参照基准：中国人民银行 6 个月期贷款基准利率 4.35%/年
    /// （2015-10-24 起执行；实务中亦可按最新 LPR/合同约定折算，此处作为默认值与测试基准）。
    /// </summary>
    public const decimal DefaultAnnualInterestRate = 0.0435m;

    /// <summary>
    /// 第四十条逾期罚息：按逾期贷款罚息水平在合同利率上加收 30%–50%，
    /// 本行政策取上限 50%（即罚息年利率 = 约定年利率 × 1.5）。
    /// </summary>
    public const decimal OverduePenaltySurchargeRatio = 0.50m;

    /// <summary>日利率折算用年天数（按实际天数计息）。</summary>
    public const int DaysPerYear = 365;

    /// <summary>月费率折算日费率时的每月天数口径。</summary>
    public const int DaysPerMonth = 30;

    // ---------- 绝当处置 ----------

    /// <summary>第四十三条：绝当物估价金额 3 万元以上须公开拍卖/公开变卖并清算余款。</summary>
    public const decimal PublicDisposalAppraisalThreshold = 30_000m;

    // ---------- 本行质押率（LTV）风控政策（非《办法》强制，可按行内制度调整） ----------

    /// <summary>金饰流动性好，最高按重估价值的 80% 放当金。</summary>
    public const decimal GoldLoanToValue = 0.80m;

    /// <summary>名表真伪/行情波动大，最高按评估价的 55% 放当金。</summary>
    public const decimal WatchLoanToValue = 0.55m;

    /// <summary>房产抵押（须办理抵押登记），最高按评估价的 70% 放当金。</summary>
    public const decimal RealEstateLoanToValue = 0.70m;

    public static decimal MaxMonthlyComprehensiveRate(FeeCategory category) => category switch
    {
        FeeCategory.MovablePledge => MaxMonthlyComprehensiveRateMovable,
        FeeCategory.RealEstateMortgage => MaxMonthlyComprehensiveRateRealEstate,
        FeeCategory.PropertyRightPledge => MaxMonthlyComprehensiveRatePropertyRight,
        _ => throw new ArgumentOutOfRangeException(nameof(category))
    };

    public static decimal MaxMonthlyComprehensiveRate(CollateralKind kind)
        => MaxMonthlyComprehensiveRate(kind.ToFeeCategory());

    /// <summary>本行对该类当物的最高质押率（当金分摊 / 估价）。</summary>
    public static decimal LoanToValueRatio(CollateralKind kind) => kind switch
    {
        CollateralKind.GoldJewelry => GoldLoanToValue,
        CollateralKind.LuxuryWatch => WatchLoanToValue,
        CollateralKind.RealEstateCertificate => RealEstateLoanToValue,
        _ => throw new ArgumentOutOfRangeException(nameof(kind))
    };

    /// <summary>
    /// 校验约定月综合费率未突破第三十八条法定上限。
    /// </summary>
    public static void EnsureMonthlyRateWithinCap(CollateralKind kind, decimal monthlyRate)
    {
        if (monthlyRate < 0)
            throw new BusinessRuleException("FEE_RATE_INVALID", "月综合费率不能为负数。",
                new { kind = kind.DisplayName(), monthlyRate });

        var cap = MaxMonthlyComprehensiveRate(kind);
        if (monthlyRate > cap + 1e-9m)
        {
            throw new BusinessRuleException(
                "FEE_RATE_EXCEEDS_CAP",
                $"违反《典当管理办法》第三十八条：{kind.DisplayName()}属于{kind.ToFeeCategory().ToDisplayText()}，" +
                $"月综合费率不得超过当金的 {cap * 1000m:0}‰（{cap:P1}），本次约定 {monthlyRate * 1000m:0.##}‰（{monthlyRate:P2}）。",
                new { kind = kind.ToString(), capPermille = cap * 1000m, actualPermille = monthlyRate * 1000m });
        }
    }

    /// <summary>校验期限在法定上限内（1..maxMonths 个月）。</summary>
    public static void EnsureTermWithinLimit(int termMonths, int maxMonths, string ruleCode)
    {
        if (termMonths < 1 || termMonths > maxMonths)
        {
            throw new BusinessRuleException(ruleCode,
                $"典当/续当期限须为 1–{maxMonths} 个月，实际为 {termMonths} 个月（《典当管理办法》第三十二条/第三十九条）。",
                new { termMonths, maxMonths });
        }
    }

    /// <summary>逾期罚息年利率 = 约定当金利率 × (1 + 加收比例)。</summary>
    public static decimal OverduePenaltyAnnualRate(decimal annualInterestRate)
        => annualInterestRate * (1m + OverduePenaltySurchargeRatio);
}

internal static class FeeCategoryText
{
    public static string ToDisplayText(this FeeCategory category) => category switch
    {
        FeeCategory.MovablePledge => "动产质押典当",
        FeeCategory.RealEstateMortgage => "房地产抵押典当",
        FeeCategory.PropertyRightPledge => "财产权利质押典当",
        _ => category.ToString()
    };
}
