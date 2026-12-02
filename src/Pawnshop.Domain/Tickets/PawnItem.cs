using Pawnshop.Domain.Common;
using Pawnshop.Domain.Exceptions;
using Pawnshop.Domain.Policy;
using Pawnshop.Domain.Pricing;

namespace Pawnshop.Domain.Tickets;

/// <summary>
/// 当物（金饰 / 名表 / 房产证）。一张当票可含多件当物，
/// 每件当物独立估价、独立分摊当金与约定月综合费率——
/// 这样混押（金饰+名表+房产）时可分别适用 42‰ / 27‰ 上限，
/// 部分赎当时也能按件精确归还与拆分。
/// </summary>
public sealed class PawnItem
{
    /// <summary>当物实例标识（跨重开新票保持不变，便于追溯实物）。</summary>
    public required string Id { get; init; }

    public required CollateralKind Kind { get; init; }

    /// <summary>当物名称，如“足金999项链”“劳力士潜航者型腕表”“XX市XX路XX号房屋所有权证”。</summary>
    public required string Name { get; set; }

    /// <summary>规格/型号/证书号/权证号/评估报告号等。</summary>
    public string? Specification { get; set; }

    /// <summary>数量（金饰一般为 1 件；房产 1 套）。</summary>
    public decimal Quantity { get; set; } = 1m;

    // ---- 金饰专属计量 ----

    /// <summary>金饰重量（克）。</summary>
    public decimal? WeightGrams { get; set; }

    /// <summary>成色系数（含金量）：足金999=0.999，足金990=0.990，18K=0.75，14K=0.585。</summary>
    public decimal? Purity { get; set; }

    // ---- 估价与当金条款 ----

    /// <summary>估价金额（《办法》第四十三条绝当处置阈值的判断基数，也是当票必备记载事项）。</summary>
    public decimal AppraisedValue { get; private set; }

    public DateOnly? AppraisedDate { get; private set; }

    /// <summary>估价方法：GoldByDayPriceAndPurity / WatchAppraisal / RealEstateAppraisal。</summary>
    public string? ValuationMethod { get; private set; }

    /// <summary>该当物分摊的当金（各件之和 = 当票当金总额）。</summary>
    public decimal PrincipalShare { get; private set; }

    /// <summary>该当物约定的月综合费率（小数），不得超过其类别法定上限。</summary>
    public decimal MonthlyComprehensiveRate { get; private set; }

    public ItemStatus Status { get; private set; } = ItemStatus.Pledged;

    /// <summary>估价/重估留痕（收当估价、部分赎当重估、绝当前重估均追加）。</summary>
    public List<ValuationSnapshot> ValuationHistory { get; } = [];

    // ---------- 工厂 ----------

    /// <summary>创建金饰当物并按当天金价 × 成色估价。</summary>
    public static PawnItem CreateGold(
        string id, string name, decimal weightGrams, decimal purity,
        GoldPriceQuote goldQuote, DateOnly appraisedDate, string? specification = null)
    {
        var valuation = new ValuationService();
        var value = valuation.ValueGold(weightGrams, purity, goldQuote.PricePerGram);
        var item = new PawnItem
        {
            Id = id,
            Kind = CollateralKind.GoldJewelry,
            Name = name,
            Specification = specification,
            WeightGrams = weightGrams,
            Purity = purity
        };
        item.ApplyValuation(new ValuationSnapshot(
            appraisedDate, "GoldByDayPriceAndPurity", value,
            goldQuote.PricePerGram, weightGrams, purity,
            $"收当估价：{weightGrams}g × {goldQuote.PricePerGram:0.##}元/g × 成色{purity:0.###}"));
        return item;
    }

    /// <summary>创建名表当物，估价来自鉴定评估。</summary>
    public static PawnItem CreateWatch(
        string id, string name, decimal appraisedValue, DateOnly appraisedDate,
        string? specification = null, string? appraisalNote = null)
    {
        var item = new PawnItem
        {
            Id = id,
            Kind = CollateralKind.LuxuryWatch,
            Name = name,
            Specification = specification
        };
        item.ApplyValuation(new ValuationSnapshot(
            appraisedDate, "WatchAppraisal", Money.Round(appraisedValue), Note: appraisalNote ?? "名表鉴定评估价"));
        return item;
    }

    /// <summary>创建房产证（房地产抵押）当物，估价来自房地产评估。</summary>
    public static PawnItem CreateRealEstate(
        string id, string name, decimal appraisedValue, DateOnly appraisedDate,
        string? specification = null, string? appraisalNote = null)
    {
        var item = new PawnItem
        {
            Id = id,
            Kind = CollateralKind.RealEstateCertificate,
            Name = name,
            Specification = specification
        };
        item.ApplyValuation(new ValuationSnapshot(
            appraisedDate, "RealEstateAppraisal", Money.Round(appraisedValue),
            Note: appraisalNote ?? "房地产抵押评估价（抵押登记另办）"));
        return item;
    }

    // ---------- 状态与条款 ----------

    /// <summary>
    /// 分摊阶段写入当金分摊（按可贷额比例分摊时使用）；
    /// 费率与法定上限/LTV 校验随后由 <see cref="SetLoanTerms"/> 统一执行。
    /// </summary>
    public void AllocateShare(decimal principalShare)
    {
        if (principalShare <= 0)
            throw new BusinessRuleException("PRINCIPAL_SHARE_INVALID", $"当物 {Name} 的当金分摊必须大于 0。",
                new { itemId = Id, principalShare });
        PrincipalShare = Money.Round(principalShare);
    }

    /// <summary>设定该当物的当金分摊与约定月综合费率，并执行法定上限与行内 LTV 校验。</summary>
    public void SetLoanTerms(decimal principalShare, decimal monthlyComprehensiveRate)
    {        if (principalShare <= 0)
            throw new BusinessRuleException("PRINCIPAL_SHARE_INVALID", $"当物 {Name} 的当金分摊必须大于 0。",
                new { itemId = Id, principalShare });

        PawnRegulation.EnsureMonthlyRateWithinCap(Kind, monthlyComprehensiveRate);

        var ltvCap = Money.Round(AppraisedValue * PawnRegulation.LoanToValueRatio(Kind));
        if (principalShare > ltvCap + 0.01m)
        {
            throw new BusinessRuleException(
                "LOAN_TO_VALUE_EXCEEDED",
                $"当物 {Name} 分摊当金 {principalShare:F2} 超过本行质押率上限：" +
                $"估价 {AppraisedValue:F2} × {PawnRegulation.LoanToValueRatio(Kind):P0} = {ltvCap:F2}。",
                new { itemId = Id, appraised = AppraisedValue, ltv = PawnRegulation.LoanToValueRatio(Kind), ltvCap, principalShare });
        }

        PrincipalShare = Money.Round(principalShare);
        MonthlyComprehensiveRate = monthlyComprehensiveRate;
    }

    /// <summary>追加一次重估结果并更新当前估价。</summary>
    public void ApplyValuation(ValuationSnapshot snapshot)
    {
        if (snapshot.AppraisedValue <= 0)
            throw new BusinessRuleException("VALUATION_INVALID", $"当物 {Name} 的估价必须大于 0。");
        ValuationHistory.Add(snapshot);
        AppraisedValue = snapshot.AppraisedValue;
        AppraisedDate = snapshot.Date;
        ValuationMethod = snapshot.Method;
    }

    public void MarkRedeemed()
    {
        if (Status is ItemStatus.Redeemed) return;
        Status = ItemStatus.Redeemed;
    }

    public void MarkReissued() => Status = ItemStatus.Reissued;

    public void MarkSold() => Status = ItemStatus.Sold;

    /// <summary>
    /// 部分赎当后为剩余当物重开新票时，复制出一条属于新聚合的当物记录
    /// （保留同一实物 Id 与全部计量信息、估价历史），并按重估结果更新估价。
    /// </summary>
    public PawnItem CloneForReopening(ValuationSnapshot revaluation, decimal carriedPrincipalShare)
    {
        var clone = new PawnItem
        {
            Id = Id,
            Kind = Kind,
            Name = Name,
            Specification = Specification,
            Quantity = Quantity,
            WeightGrams = WeightGrams,
            Purity = Purity,
            Status = ItemStatus.Pledged
        };
        foreach (var snap in ValuationHistory) clone.ValuationHistory.Add(snap);
        clone.ApplyValuation(revaluation);
        // 费率沿用原约定（创建时已校验不突破法定上限）；当金分摊沿用未偿还本金。
        clone.PrincipalShare = Money.Round(carriedPrincipalShare);
        clone.MonthlyComprehensiveRate = MonthlyComprehensiveRate;
        return clone;
    }
}
