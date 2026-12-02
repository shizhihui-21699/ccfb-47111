using System.Text.Json.Serialization;
using Pawnshop.Api;
using Pawnshop.Application;
using Pawnshop.Application.Commands;
using Pawnshop.Domain.Exceptions;
using Pawnshop.Domain.Pricing;
using Pawnshop.Domain.Sales;
using Pawnshop.Domain.Tickets;
using Pawnshop.Infrastructure;
using Pawnshop.Infrastructure.Persistence;
using Pawnshop.Infrastructure.Pricing;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddPawnshop();
builder.Services.Configure<Microsoft.AspNetCore.Http.Json.JsonOptions>(options =>
    options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));

var app = builder.Build();

// ---------- 演示种子数据：金价报价与当户（生产由行情适配器/客户库提供） ----------
var gold = app.Services.GetRequiredService<InMemoryGoldPriceProvider>();
gold.SetPrice(new DateOnly(2026, 12, 3), 780m);
gold.SetPrice(new DateOnly(2027, 1, 5), 820m);
gold.SetPrice(new DateOnly(2027, 1, 20), 860m);

var customers = app.Services.GetRequiredService<InMemoryCustomerRepository>();
await customers.AddAsync(new Pawnshop.Domain.Customers.Customer(
    "C0001", "演示当户·张老板", "居民身份证", "310101199001011234", "13800000000"));

app.UseMiddleware<BusinessExceptionMiddleware>();

// ---------- 行情 ----------
app.MapGet("/api/gold-price", (DateOnly? date, IGoldPriceProvider prices) =>
    Results.Ok(prices.GetQuote(date ?? DateOnly.FromDateTime(DateTime.Now))));

// ---------- 当户 ----------
app.MapPost("/api/customers", async (CreateCustomerCommand command, PawnTicketService svc) =>
    Results.Ok(await svc.CreateCustomerAsync(command)));

app.MapGet("/api/customers", async (PawnTicketService svc) =>
    Results.Ok(await svc.ListCustomersAsync()));

// ---------- 当票 ----------
app.MapPost("/api/tickets", async (CreatePawnTicketCommand command, PawnTicketService svc) =>
{
    var result = await svc.CreateTicketAsync(command);
    return Results.Created($"/api/tickets/{result.Ticket.TicketNo}", result);
});

app.MapGet("/api/tickets", async (TicketStatus? status, PawnTicketService svc) =>
    Results.Ok(await svc.ListTicketsAsync(status)));

app.MapGet("/api/tickets/{ticketNo}", async (string ticketNo, PawnTicketService svc) =>
    Results.Ok(await svc.GetTicketAsync(ticketNo)));

app.MapGet("/api/tickets/{ticketNo}/quote", async (string ticketNo, DateOnly? date, PawnTicketService svc) =>
    Results.Ok(await svc.QuotePeriodSettlementAsync(ticketNo, date)));

app.MapPost("/api/tickets/{ticketNo}/renew", async (string ticketNo, RenewRequest req, PawnTicketService svc) =>
    Results.Ok(await svc.RenewAsync(new RenewTicketCommand(
        ticketNo, req.RenewMonths, req.PaidAmount, req.Today))));

app.MapPost("/api/tickets/{ticketNo}/redeem", async (string ticketNo, PaymentRequest req, PawnTicketService svc) =>
    Results.Ok(await svc.RedeemAsync(new RedeemTicketCommand(ticketNo, req.PaidAmount, req.Today))));

app.MapPost("/api/tickets/{ticketNo}/partial-redeem", async (
    string ticketNo, PartialRedeemRequest req, PawnTicketService svc) =>
    Results.Ok(await svc.PartialRedeemAsync(new PartialRedeemCommand(
        ticketNo, req.RedeemItemIds, req.NewTermMonths, req.PaidAmount, req.Today, req.AppraiserValues))));

app.MapPost("/api/tickets/sweep-dead", async (DateRequest req, PawnTicketService svc) =>
    Results.Ok(await svc.SweepDeadPledgesAsync(new SweepDeadPledgesCommand(req.Today))));

app.MapPost("/api/tickets/{ticketNo}/declare-dead", async (string ticketNo, DateRequest req, PawnTicketService svc) =>
    Results.Ok(await svc.DeclareDeadPledgedAsync(new DeclareDeadPledgeCommand(ticketNo, req.Today))));

app.MapPost("/api/tickets/{ticketNo}/dispose", async (string ticketNo, DisposeRequest req, PawnTicketService svc) =>
    Results.Ok(await svc.DisposeDeadPledgeAsync(new DisposeDeadPledgeCommand(
        ticketNo, req.Method, req.SalePrice, req.DisposalCosts, req.DisposalDate, req.RevalueGoldBeforeDisposal))));

app.MapPost("/api/tickets/{ticketNo}/surplus-refund", async (string ticketNo, RefundRequest req, PawnTicketService svc) =>
    Results.Ok(await svc.PaySurplusRefundAsync(new PaySurplusRefundCommand(ticketNo, req.Today, req.Note))));

app.MapGet("/api/health", () => Results.Ok(new { status = "ok", service = "pawnshop-ticket" }));

app.Run();

// ---------- 请求体 DTO（路由票号为准） ----------
public sealed record RenewRequest(int RenewMonths, decimal PaidAmount, DateOnly? Today = null);
public sealed record PaymentRequest(decimal PaidAmount, DateOnly? Today = null);
public sealed record DateRequest(DateOnly? Today = null);
public sealed record RefundRequest(DateOnly? Today = null, string? Note = null);

public sealed record PartialRedeemRequest(
    IReadOnlyList<string> RedeemItemIds,
    int NewTermMonths,
    decimal PaidAmount,
    DateOnly? Today = null,
    IReadOnlyDictionary<string, decimal>? AppraiserValues = null);

public sealed record DisposeRequest(
    DisposalMethod Method,
    decimal SalePrice,
    decimal DisposalCosts,
    DateOnly? DisposalDate = null,
    bool RevalueGoldBeforeDisposal = false);

// 供 WebApplicationFactory 集成测试使用
public partial class Program { }
