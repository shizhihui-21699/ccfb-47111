using Pawnshop.Domain.Sales;
using Pawnshop.Domain.Tickets;

namespace Pawnshop.Application.Commands;

/// <summary>新建当票时单件当物的录入信息。</summary>
public sealed record PawnItemInput(
    CollateralKind Kind,
    string Name,
    decimal? AppraisedValue = null,
    decimal? WeightGrams = null,
    decimal? Purity = null,
    decimal? PrincipalShare = null,
    decimal? MonthlyComprehensiveRate = null,
    string? Specification = null,
    string? AppraisalNote = null,
    decimal Quantity = 1m);

/// <summary>登记当户。</summary>
public sealed record CreateCustomerCommand(
    string Name,
    string IdType,
    string IdNumber,
    string? Phone = null,
    string? CustomerId = null);

/// <summary>开具当票（收当）命令。</summary>
public sealed record CreatePawnTicketCommand(
    string CustomerId,
    IReadOnlyList<PawnItemInput> Items,
    int TermMonths,
    decimal? Principal = null,
    decimal? AnnualInterestRate = null,
    DateOnly? IssueDate = null,
    string? TicketNo = null,
    string? Remarks = null);

/// <summary>续当命令。<paramref name="PaidAmount"/> 为本次实际支付（须覆盖应结清费用）。</summary>
public sealed record RenewTicketCommand(
    string TicketNo,
    int RenewMonths,
    decimal PaidAmount,
    DateOnly? Today = null);

/// <summary>全额赎当命令。</summary>
public sealed record RedeemTicketCommand(
    string TicketNo,
    decimal PaidAmount,
    DateOnly? Today = null);

/// <summary>
/// 部分赎当命令：赎回 <see cref="RedeemItemIds"/> 所列当物，
/// 剩余当物按当日金价/评估重估后重开新当票。
/// <paramref name="AppraiserValues"/> 为名表/房产的最新评估价（key=当物 Id）；金饰一律按当天金价重估。
/// </summary>
public sealed record PartialRedeemCommand(
    string TicketNo,
    IReadOnlyList<string> RedeemItemIds,
    int NewTermMonths,
    decimal PaidAmount,
    DateOnly? Today = null,
    IReadOnlyDictionary<string, decimal>? AppraiserValues = null);

/// <summary>批量扫描并认定绝当（定时任务/日终批处理调用）。</summary>
public sealed record SweepDeadPledgesCommand(DateOnly? Today = null);

/// <summary>手工认定单张当票绝当。</summary>
public sealed record DeclareDeadPledgeCommand(string TicketNo, DateOnly? Today = null);

/// <summary>绝当物处置命令。</summary>
public sealed record DisposeDeadPledgeCommand(
    string TicketNo,
    DisposalMethod Method,
    decimal SalePrice,
    decimal DisposalCosts,
    DateOnly? DisposalDate = null,
    bool RevalueGoldBeforeDisposal = false);

/// <summary>向当户支付公开处置后的应退余款。</summary>
public sealed record PaySurplusRefundCommand(
    string TicketNo,
    DateOnly? Today = null,
    string? Note = null);
