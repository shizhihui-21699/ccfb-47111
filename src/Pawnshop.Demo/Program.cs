using System.Text;
using Pawnshop.Application;
using Pawnshop.Application.Abstractions;
using Pawnshop.Application.Commands;
using Pawnshop.Domain.Customers;
using Pawnshop.Domain.Exceptions;
using Pawnshop.Domain.Sales;
using Pawnshop.Domain.Tickets;
using Pawnshop.Infrastructure.Ids;
using Pawnshop.Infrastructure.Persistence;
using Pawnshop.Infrastructure.Pricing;

// 当铺当票业务服务 · 端到端演示（日期固定，便于复核金额）
Console.OutputEncoding = Encoding.UTF8;

var clock = new ScriptClock(new DateOnly(2026, 12, 3));
var gold = new InMemoryGoldPriceProvider();
gold.SetPrice(new DateOnly(2026, 12, 3), 780m);
gold.SetPrice(new DateOnly(2027, 1, 5), 820m);
gold.SetPrice(new DateOnly(2027, 1, 20), 860m);

var tickets = new InMemoryPawnTicketRepository();
var customers = new InMemoryCustomerRepository();
await customers.AddAsync(new Customer("C0001", "张老板", "居民身份证", "310101199001011234", "138****0000"));

var svc = new PawnTicketService(tickets, customers, clock, gold, new TicketNoGenerator(clock));

PrintHeader("典当行当票业务服务 · 规则演示（依据《典当管理办法》2005年第8号令）");

// ============ 场景一：金饰+名表收当 → 续当先结清综合费（闸门）→ 续当成功 → 到期全额赎当 ============
PrintHeader("场景一：金饰 + 名表收当；续当必须先结清本期综合费");

var issue = new DateOnly(2026, 12, 3);
var due1 = new DateOnly(2027, 1, 3);

var t1 = await svc.CreateTicketAsync(new CreatePawnTicketCommand(
    "C0001",
    [
        new PawnItemInput(CollateralKind.GoldJewelry, "足金999项链",
            WeightGrams: 100m, Purity: 0.999m, PrincipalShare: 60_000m, MonthlyComprehensiveRate: 0.042m,
            Specification: "100g / 成色999"),
        new PawnItemInput(CollateralKind.LuxuryWatch, "劳力士潜航者型腕表",
            AppraisedValue: 180_000m, PrincipalShare: 90_000m, MonthlyComprehensiveRate: 0.038m,
            Specification: "型号 126610LN")
    ],
    TermMonths: 1, IssueDate: issue, TicketNo: "DP20261203-0001"));

PrintTicket(t1.Ticket);

var renewQuote = await svc.QuotePeriodSettlementAsync("DP20261203-0001", due1);
Console.WriteLine($"[续当试算 {due1:yyyy-MM-dd}] 综合费 {renewQuote.ComprehensiveFee:N2} + 利息 {renewQuote.Interest:N2}" +
                  $" = 本期应结费用 {renewQuote.FeeTotal:N2}（续当不还本金 150,000.00）");

Console.WriteLine("\n-- 尝试不付费直接续当 --");
try
{
    await svc.RenewAsync(new RenewTicketCommand("DP20261203-0001", 1, 0m, due1));
}
catch (BusinessRuleException ex)
{
    Console.WriteLine($"  ✗ 被规则拦截 [{ex.ErrorCode}]：{ex.Message}");
}

Console.WriteLine("\n-- 结清本期综合费及利息后办理续当 1 个月 --");
var renew = await svc.RenewAsync(new RenewTicketCommand(
    "DP20261203-0001", 1, renewQuote.FeeTotal, due1));
Console.WriteLine($"  ✓ 续当成功，收款 {renew.Payment.Amount:N2}；新届满日 {renew.Ticket.DueDate:yyyy-MM-dd}" +
                  $"（续当期自原届满日 {due1:yyyy-MM-dd} 起算）");

var redeemDate = renew.Ticket.DueDate; // 2027-02-03
var redeemQuote = await svc.QuotePeriodSettlementAsync("DP20261203-0001", redeemDate);
Console.WriteLine($"\n[赎当试算 {redeemDate:yyyy-MM-dd}] 当金 {redeemQuote.Principal:N2} + 费用 {redeemQuote.FeeTotal:N2}" +
                  $" = 应付 {redeemQuote.TotalDueWithPrincipal:N2}");
var redeemed = await svc.RedeemAsync(new RedeemTicketCommand(
    "DP20261203-0001", redeemQuote.TotalDueWithPrincipal, redeemDate));
Console.WriteLine($"  ✓ 全额赎当完成，当票状态：{redeemed.Ticket.Status.GetDisplayName()}，两件当物已归还");

// ============ 场景二：房产证抵押 → 逾期过 5 日宽限成绝当 → 3万以上公开拍卖 → 余款退客户 ============
PrintHeader("场景二：房产证抵押；逾期超过 5 日宽限期认定绝当；估价 ≥ 3 万公开拍卖并退还余款");

var t2 = await svc.CreateTicketAsync(new CreatePawnTicketCommand(
    "C0001",
    [new PawnItemInput(CollateralKind.RealEstateCertificate, "上海市浦东新区XX路XX号房产",
        AppraisedValue: 1_800_000m, PrincipalShare: 1_200_000m, MonthlyComprehensiveRate: 0.027m,
        Specification: "房地产权证号 沪房地浦字第20260001号（抵押登记另办）")],
    TermMonths: 1, IssueDate: issue, TicketNo: "DP20261203-0002"));
PrintTicket(t2.Ticket);
Console.WriteLine($"  届满日 {t2.Ticket.DueDate:yyyy-MM-dd}，宽限期至 {t2.Ticket.GraceEndDate:yyyy-MM-dd}（届满后 5 日）");

var sweep = await svc.SweepDeadPledgesAsync(new SweepDeadPledgesCommand(new DateOnly(2027, 1, 9)));
Console.WriteLine($"\n-- 日终批处理扫描 2027-01-09（宽限次日）--");
foreach (var d in sweep.DeadPledgedTickets)
    Console.WriteLine($"  ⚠ 当票 {d.TicketNo} 逾期未赎未续，认定为「绝当」（绝当日 {d.DeadPledgedDate:yyyy-MM-dd}）");

var disposeDate = new DateOnly(2027, 1, 20);
var disposal = await svc.DisposeDeadPledgeAsync(new DisposeDeadPledgeCommand(
    "DP20261203-0002", DisposalMethod.PublicAuction,
    SalePrice: 1_900_000m, DisposalCosts: 45_000m, DisposalDate: disposeDate));
var w = disposal.Waterfall;
Console.WriteLine($"\n-- 委托拍卖行公开拍卖（处置日 {disposeDate:yyyy-MM-dd}）--");
Console.WriteLine($"  成交价 {w.SalePrice:N2} - 拍卖费用 {w.DisposalCosts:N2} = 净收入 {w.NetProceeds:N2}");
Console.WriteLine($"  清偿债权：当金 {w.ClaimPrincipal:N2} + 综合费 {w.ClaimComprehensiveFee:N2}" +
                  $" + 利息 {w.ClaimInterest:N2} + 逾期罚息 {w.ClaimOverduePenalty:N2} = {w.TotalClaims:N2}");
Console.WriteLine($"  ★ 清算结果：应退还当户余款 {w.SurplusRefund:N2}；不足追索 {w.DeficiencyClaim:N2}");

var refund = await svc.PaySurplusRefundAsync(
    new PaySurplusRefundCommand("DP20261203-0002", new DateOnly(2027, 1, 21), "拍卖余款银行转账退还"));
Console.WriteLine($"  ✓ 余款 {refund.Refund.Amount:N2} 已于 {refund.Refund.PaidDate:yyyy-MM-dd} 退还客户（退款单状态：{refund.Refund.Status}）");

// ============ 场景三：部分赎当 → 剩余金饰按当天金价+成色重估 → 重开当票 ============
PrintHeader("场景三：部分赎当；赎回 18K 戒指，剩余足金项链按当天金价与成色重估并重开当票");

var partialDate = new DateOnly(2027, 1, 5);
clock.Today = partialDate; // 让新票号使用重开日期
var t3 = await svc.CreateTicketAsync(new CreatePawnTicketCommand(
    "C0001",
    [
        new PawnItemInput(CollateralKind.GoldJewelry, "足金999项链",
            WeightGrams: 80m, Purity: 0.999m, PrincipalShare: 45_000m, MonthlyComprehensiveRate: 0.042m),
        new PawnItemInput(CollateralKind.GoldJewelry, "18K金戒指",
            WeightGrams: 10m, Purity: 0.75m, PrincipalShare: 4_000m, MonthlyComprehensiveRate: 0.042m)
    ],
    TermMonths: 1, IssueDate: issue, TicketNo: "DP20261203-0003"));
PrintTicket(t3.Ticket);

var ringId = t3.Ticket.Items[1].Id;
var pQuote = await svc.QuotePeriodSettlementAsync("DP20261203-0003", partialDate);
var pDue = pQuote.FeeTotal + 4_000m;
Console.WriteLine($"\n[部分赎当结算 {partialDate:yyyy-MM-dd}，当日金价 820 元/克]");
Console.WriteLine($"  本期费用 {pQuote.FeeTotal:N2}（综合费 {pQuote.ComprehensiveFee:N2}/利息 {pQuote.Interest:N2}/罚息 {pQuote.OverduePenalty:N2}）" +
                  $" + 赎回戒指对应本金 4,000.00 = 应付 {pDue:N2}");

var partial = await svc.PartialRedeemAsync(new PartialRedeemCommand(
    "DP20261203-0003", [ringId], NewTermMonths: 3, PaidAmount: pDue, Today: partialDate));

Console.WriteLine($"  ✓ 旧票 {partial.OldTicket.TicketNo} 状态 → {partial.OldTicket.Status.GetDisplayName()}（戒指归还，项链转新票留痕）");
Console.WriteLine($"  ✓ 重开新票 {partial.NewTicket.TicketNo}（来源 {partial.NewTicket.ReopenedFromTicketNo}），新当期至 {partial.NewTicket.DueDate:yyyy-MM-dd}");
foreach (var snap in partial.Revaluations)
    Console.WriteLine($"    · 重估留痕：{snap.Note} → 估价 {snap.AppraisedValue:N2}");
foreach (var item in partial.NewTicket.Items)
    Console.WriteLine($"    · 新票当物：{item.Name} {item.WeightGrams}g × 成色{item.Purity:0.###}，" +
                      $"重估价 {item.AppraisedValue:N2}，分摊当金 {item.PrincipalShare:N2}，月费率 {item.MonthlyComprehensiveRate:P1}");

// ============ 场景四：小额绝当物自行变卖，损溢自负 ============
PrintHeader("场景四：估价不足 3 万的绝当名表，典当行自行变卖、损溢自负");

var t4 = await svc.CreateTicketAsync(new CreatePawnTicketCommand(
    "C0001",
    [new PawnItemInput(CollateralKind.LuxuryWatch, "二手名表（无品牌溢价）",
        AppraisedValue: 8_000m, PrincipalShare: 4_000m, MonthlyComprehensiveRate: 0.04m)],
    TermMonths: 1, IssueDate: issue, TicketNo: "DP20261203-0004"));
await svc.SweepDeadPledgesAsync(new SweepDeadPledgesCommand(new DateOnly(2027, 1, 9)));
var d4 = await svc.DisposeDeadPledgeAsync(new DisposeDeadPledgeCommand(
    "DP20261203-0004", DisposalMethod.SelfDisposal,
    SalePrice: 7_000m, DisposalCosts: 300m, DisposalDate: new DateOnly(2027, 1, 20)));
Console.WriteLine($"  自行变卖成交价 {d4.Waterfall.SalePrice:N2}、费用 {d4.Waterfall.DisposalCosts:N2}；" +
                  $"依《办法》第四十三条(二) 损溢由典当行自负：退款 {d4.Waterfall.SurplusRefund:N2}、追索 {d4.Waterfall.DeficiencyClaim:N2}");

PrintHeader("演示完成：全部业务规则均由领域服务强制校验，50 项自动化测试覆盖上述链路");

static void PrintHeader(string title)
{
    Console.WriteLine();
    Console.WriteLine("================================================================");
    Console.WriteLine("  " + title);
    Console.WriteLine("================================================================");
}

static void PrintTicket(PawnTicket t)
{
    Console.WriteLine($"\n当票 {t.TicketNo}｜当户 {t.CustomerName}（{t.CustomerId}）｜出票 {t.IssueDate:yyyy-MM-dd}" +
                      $"｜当期 {t.CurrentPeriod.TermMonths} 个月｜届满 {t.DueDate:yyyy-MM-dd}");
    Console.WriteLine($"  当金总额 {t.Principal:N2}｜估价合计 {t.TotalAppraised:N2}｜约定年利率 {t.AnnualInterestRate:P2}");
    foreach (var i in t.Items)
    {
        var goldInfo = i.Kind == CollateralKind.GoldJewelry
            ? $"｜{i.WeightGrams}g/成色{i.Purity:0.###}"
            : i.Specification is not null ? $"｜{i.Specification}" : "";
        Console.WriteLine($"    - [{i.Kind.DisplayName()}] {i.Name}{goldInfo}：估价 {i.AppraisedValue:N2}" +
                          $"，分摊当金 {i.PrincipalShare:N2}，月综合费率 {i.MonthlyComprehensiveRate:P1}");
    }
}

/// <summary>演示用可拨动时钟。</summary>
file sealed class ScriptClock : IClock
{
    public DateOnly Today { get; set; }
    public ScriptClock(DateOnly today) => Today = today;
}
