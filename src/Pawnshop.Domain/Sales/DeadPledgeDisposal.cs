using Pawnshop.Domain.Common;
using Pawnshop.Domain.Exceptions;
using Pawnshop.Domain.Policy;
using Pawnshop.Domain.Tickets;

namespace Pawnshop.Domain.Sales;

/// <summary>绝当物处置方式。</summary>
public enum DisposalMethod
{
    /// <summary>委托拍卖行公开拍卖（《办法》第四十三条首选方式）。</summary>
    PublicAuction = 0,

    /// <summary>公开变卖（公开渠道/营业场所挂牌出售）。</summary>
    PublicSale = 1,

    /// <summary>典当行自行变卖或折价处理（仅限估价不足 3 万元，损溢自负）。</summary>
    SelfDisposal = 2
}

/// <summary>
/// 绝当处置款项清算瀑布（《典当管理办法》第四十三条第一项）：
/// 拍卖/变卖净收入 = 成交价 - 处置费用；
/// 清偿顺序：处置费用（已先扣除）→ 当金本息及已发生综合费/罚息 →
/// 剩余部分退还当户；不足部分形成向当户的追索债权。
/// 估价不足 3 万元自行处置的，损溢自负，不退款也不追索。
/// </summary>
public sealed record ProceedsWaterfall
{
    public required DisposalMethod Method { get; init; }
    public required decimal AppraisalAtDisposal { get; init; }
    public required decimal SalePrice { get; init; }
    public required decimal DisposalCosts { get; init; }
    public required decimal NetProceeds { get; init; }
    public required decimal ClaimPrincipal { get; init; }
    public required decimal ClaimComprehensiveFee { get; init; }
    public required decimal ClaimInterest { get; init; }
    public required decimal ClaimOverduePenalty { get; init; }
    public required decimal TotalClaims { get; init; }

    /// <summary>净收入超过债权的部分——必须退还当户。</summary>
    public decimal SurplusRefund { get; init; }

    /// <summary>净收入不足债权的部分——可向当户追索。</summary>
    public decimal DeficiencyClaim { get; init; }

    /// <summary>true 表示小额自行处置、损溢由典当行自负。</summary>
    public bool ShopBearsProfitOrLoss { get; init; }

    public static ProceedsWaterfall Compute(
        DisposalMethod method,
        decimal appraisalAtDisposal,
        decimal salePrice,
        decimal disposalCosts,
        FeeBreakdown claims)
    {
        if (salePrice < 0 || disposalCosts < 0)
            throw new BusinessRuleException("DISPOSAL_AMOUNT_INVALID", "成交价与处置费用不能为负。");
        if (disposalCosts > salePrice)
            throw new BusinessRuleException("DISPOSAL_COSTS_EXCEED_PRICE", "处置费用不能高于成交价。");

        var net = Money.Round(salePrice - disposalCosts);
        var totalClaims = Money.Round(claims.TotalDueWithPrincipal);

        if (method == DisposalMethod.SelfDisposal)
        {
            // 第四十三条(二)：估价不足 3 万元，自行变卖/折价，损溢自负
            return new ProceedsWaterfall
            {
                Method = method,
                AppraisalAtDisposal = Money.Round(appraisalAtDisposal),
                SalePrice = Money.Round(salePrice),
                DisposalCosts = Money.Round(disposalCosts),
                NetProceeds = net,
                ClaimPrincipal = claims.Principal,
                ClaimComprehensiveFee = claims.ComprehensiveFee,
                ClaimInterest = claims.Interest,
                ClaimOverduePenalty = claims.OverduePenalty,
                TotalClaims = totalClaims,
                SurplusRefund = 0m,
                DeficiencyClaim = 0m,
                ShopBearsProfitOrLoss = true
            };
        }

        var surplus = Money.Round(Math.Max(0m, net - totalClaims));
        var deficiency = Money.Round(Math.Max(0m, totalClaims - net));

        return new ProceedsWaterfall
        {
            Method = method,
            AppraisalAtDisposal = Money.Round(appraisalAtDisposal),
            SalePrice = Money.Round(salePrice),
            DisposalCosts = Money.Round(disposalCosts),
            NetProceeds = net,
            ClaimPrincipal = claims.Principal,
            ClaimComprehensiveFee = claims.ComprehensiveFee,
            ClaimInterest = claims.Interest,
            ClaimOverduePenalty = claims.OverduePenalty,
            TotalClaims = totalClaims,
            SurplusRefund = surplus,
            DeficiencyClaim = deficiency,
            ShopBearsProfitOrLoss = false
        };
    }

    /// <summary>
    /// 处置方式合规校验：估价达到 3 万元必须公开拍卖/公开变卖。
    /// </summary>
    public static void EnsureMethodAllowed(decimal appraisalAtDisposal, DisposalMethod method)
    {
        if (appraisalAtDisposal >= PawnRegulation.PublicDisposalAppraisalThreshold
            && method == DisposalMethod.SelfDisposal)
        {
            throw new BusinessRuleException(
                "PUBLIC_DISPOSAL_REQUIRED",
                $"绝当物估价 {appraisalAtDisposal:F2} 元已达到 {PawnRegulation.PublicDisposalAppraisalThreshold:F0} 元标准，" +
                "依《典当管理办法》第四十三条必须委托拍卖行公开拍卖或公开变卖，不得自行变卖/折价处理。",
                new { appraisal = appraisalAtDisposal, threshold = PawnRegulation.PublicDisposalAppraisalThreshold, method });
        }
    }
}

/// <summary>应退还当户的余款记录（公开处置清算产生）。</summary>
public sealed class CustomerSurplusRefund
{
    public required string Id { get; init; }
    public required string TicketNo { get; init; }
    public required decimal Amount { get; init; }
    public RefundStatus Status { get; private set; } = RefundStatus.Pending;
    public DateOnly? PaidDate { get; private set; }
    public string? PayNote { get; private set; }

    public void MarkPaid(DateOnly date, string? note = null)
    {
        if (Status == RefundStatus.Paid)
            throw new InvalidOperationException($"余款 {Id} 已退还，不能重复支付。");
        Status = RefundStatus.Paid;
        PaidDate = date;
        PayNote = note;
    }
}

public enum RefundStatus { Pending = 0, Paid = 1 }

/// <summary>一次绝当处置的完整记录（方式、成交价、费用、清算瀑布、余款退还）。</summary>
public sealed class DeadPledgeDisposal
{
    public required string Id { get; init; }
    public required string TicketNo { get; init; }
    public required DisposalMethod Method { get; init; }
    public required DateOnly DisposalDate { get; init; }
    public required ProceedsWaterfall Waterfall { get; init; }

    /// <summary>清算后应退客户余款（>0 时生成退款单）。</summary>
    public CustomerSurplusRefund? SurplusRefund { get; private set; }

    /// <summary>不足部分的追索金额。</summary>
    public decimal DeficiencyClaim => Waterfall.DeficiencyClaim;

    public static DeadPledgeDisposal Create(
        string ticketNo,
        DateOnly disposalDate,
        DisposalMethod method,
        decimal appraisalAtDisposal,
        decimal salePrice,
        decimal disposalCosts,
        FeeBreakdown claims)
    {
        ProceedsWaterfall.EnsureMethodAllowed(appraisalAtDisposal, method);
        var waterfall = ProceedsWaterfall.Compute(method, appraisalAtDisposal, salePrice, disposalCosts, claims);

        var disposal = new DeadPledgeDisposal
        {
            Id = Guid.NewGuid().ToString("N"),
            TicketNo = ticketNo,
            Method = method,
            DisposalDate = disposalDate,
            Waterfall = waterfall
        };

        if (waterfall.SurplusRefund > 0)
        {
            disposal.SurplusRefund = new CustomerSurplusRefund
            {
                Id = Guid.NewGuid().ToString("N"),
                TicketNo = ticketNo,
                Amount = waterfall.SurplusRefund
            };
        }
        return disposal;
    }

    public void MarkSurplusRefundPaid(DateOnly date, string? note = null)
        => SurplusRefund?.MarkPaid(date, note);
}
