namespace Pawnshop.Domain.Tickets;

/// <summary>
/// 当物类型。三类业务标的对应《典当管理办法》中不同的费率监管类别：
/// 金饰、名表属于动产质押；房产证属于房地产抵押。
/// </summary>
public enum CollateralKind
{
    /// <summary>金饰（按当天金价 × 成色重估）——动产质押，月综合费率上限 42‰。</summary>
    GoldJewelry = 0,

    /// <summary>名表（鉴定评估）——动产质押，月综合费率上限 42‰。</summary>
    LuxuryWatch = 1,

    /// <summary>房产证（房地产抵押）——房地产抵押，月综合费率上限 27‰。</summary>
    RealEstateCertificate = 2
}

/// <summary>《典当管理办法》第三十八条的综合费率监管类别。</summary>
public enum FeeCategory
{
    /// <summary>动产质押典当（含金饰、名表）：月综合费率 ≤ 当金的 42‰。</summary>
    MovablePledge = 0,

    /// <summary>房地产抵押典当（房产证）：月综合费率 ≤ 当金的 27‰。</summary>
    RealEstateMortgage = 1,

    /// <summary>财产权利质押（预留：存单、股权等）：月综合费率 ≤ 当金的 24‰。</summary>
    PropertyRightPledge = 2
}

public static class CollateralKindExtensions
{
    public static FeeCategory ToFeeCategory(this CollateralKind kind) => kind switch
    {
        CollateralKind.GoldJewelry or CollateralKind.LuxuryWatch => FeeCategory.MovablePledge,
        CollateralKind.RealEstateCertificate => FeeCategory.RealEstateMortgage,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "未知当物类型")
    };

    /// <summary>中文名称，用于当票与单据展示。</summary>
    public static string DisplayName(this CollateralKind kind) => kind switch
    {
        CollateralKind.GoldJewelry => "金饰",
        CollateralKind.LuxuryWatch => "名表",
        CollateralKind.RealEstateCertificate => "房地产权证",
        _ => kind.ToString()
    };
}

/// <summary>当物在其生命周期中的状态。</summary>
public enum ItemStatus
{
    /// <summary>质押中（在当前当票项下）。</summary>
    Pledged = 0,

    /// <summary>已随赎当/部分赎当归还当户。</summary>
    Redeemed = 1,

    /// <summary>部分赎当时剩余当物已重开新当票（旧票留痕）。</summary>
    Reissued = 2,

    /// <summary>绝当后已公开拍卖/变卖或自行处置。</summary>
    Sold = 3
}

/// <summary>当票状态机。</summary>
public enum TicketStatus
{
    /// <summary>存续：当期内或届满后 5 日宽限期内，可续当/赎当。</summary>
    Active = 0,

    /// <summary>全额赎当结清，当票终结。</summary>
    Redeemed = 1,

    /// <summary>部分赎当：旧票终结，剩余当物已重开新票。</summary>
    PartiallyRedeemed = 2,

    /// <summary>绝当：宽限期届满仍未赎当或续当。</summary>
    DeadPledged = 3,

    /// <summary>绝当物已处置（公开拍卖/公开变卖/自行变卖完成）。</summary>
    Disposed = 4
}
