using Pawnshop.Application;
using Pawnshop.Application.Abstractions;
using Pawnshop.Application.Commands;
using Pawnshop.Domain.Customers;
using Pawnshop.Domain.Pricing;
using Pawnshop.Domain.Tickets;
using Pawnshop.Infrastructure.Ids;
using Pawnshop.Infrastructure.Persistence;
using Pawnshop.Infrastructure.Pricing;

namespace Pawnshop.Tests;

/// <summary>固定日期时钟。</summary>
public sealed class FixedClock : IClock
{
    public DateOnly Today { get; set; }

    public FixedClock(DateOnly today) => Today = today;
}

/// <summary>测试用装配：内存仓储 + 可设置金价 + 固定时钟 + 真实业务服务。</summary>
public sealed class PawnTestHarness : IDisposable
{
    public FixedClock Clock { get; }
    public InMemoryGoldPriceProvider Gold { get; }
    public InMemoryPawnTicketRepository Tickets { get; }
    public InMemoryCustomerRepository Customers { get; }
    public PawnTicketService Service { get; }

    public static readonly DateOnly Issue = new(2026, 12, 3);
    public static readonly DateOnly DueOneMonth = new(2027, 1, 3);
    public static readonly DateOnly GraceEnd = new(2027, 1, 8);

    public PawnTestHarness(DateOnly? clockDate = null, decimal defaultGoldPrice = 780m)
    {
        Clock = new FixedClock(clockDate ?? Issue);
        Gold = new InMemoryGoldPriceProvider { DefaultPricePerGram = defaultGoldPrice };
        Gold.SetPrice(Issue, 780m);
        Gold.SetPrice(new DateOnly(2027, 1, 5), 820m);
        Gold.SetPrice(new DateOnly(2027, 1, 6), 820m);
        Gold.SetPrice(new DateOnly(2027, 1, 9), 820m);
        Gold.SetPrice(new DateOnly(2027, 1, 20), 820m);

        Tickets = new InMemoryPawnTicketRepository();
        Customers = new InMemoryCustomerRepository();
        var numbers = new TicketNoGenerator(Clock);
        Service = new PawnTicketService(Tickets, Customers, Clock, Gold, numbers);
    }

    public async Task<Customer> AddCustomerAsync(string id = "C0001", string name = "当户张先生")
    {
        var customer = new Customer(id, name, "居民身份证", "110101199001011234", "13800000000");
        await Customers.AddAsync(customer);
        return customer;
    }

    /// <summary>标准金饰票：200g 足金999，估价 155,844，分摊当金 100,000，月费率 42‰，1 期。</summary>
    public async Task<string> CreateStandardGoldTicketAsync(
        string customerId = "C0001",
        DateOnly? issueDate = null,
        int termMonths = 1,
        decimal principalShare = 100_000m,
        decimal monthlyRate = 0.042m,
        string? ticketNo = null)
    {
        var cmd = new CreatePawnTicketCommand(
            customerId,
            [new PawnItemInput(
                CollateralKind.GoldJewelry, "足金999项链",
                WeightGrams: 200m, Purity: 0.999m,
                PrincipalShare: principalShare, MonthlyComprehensiveRate: monthlyRate,
                Specification: "重量200g/成色999")],
            termMonths,
            IssueDate: issueDate ?? Issue,
            TicketNo: ticketNo);
        var result = await Service.CreateTicketAsync(cmd);
        return result.Ticket.TicketNo;
    }

    public Task<PawnTicket> ReloadAsync(string ticketNo) => Service.GetTicketAsync(ticketNo);

    public void Dispose()
    {
        GC.SuppressFinalize(this);
    }
}
