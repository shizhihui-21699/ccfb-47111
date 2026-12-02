using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Pawnshop.Tests;

/// <summary>
/// 宿主级集成测试：通过 WebApplicationFactory 启动真实 ASP.NET Core 管道，
/// 验证 JSON 绑定（字符串枚举、DateOnly）、异常→HTTP 状态码映射与关键端点链路。
/// </summary>
public class ApiEndpointTests : IClassFixture<WebApplicationFactory<Program>>
{
    private readonly HttpClient _http;

    public ApiEndpointTests(WebApplicationFactory<Program> factory)
    {
        _http = factory.CreateClient();
    }

    [Fact]
    public async Task Health_Endpoint_Returns_Ok()
    {
        var response = await _http.GetAsync("/api/health");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("ok", body.GetProperty("status").GetString());
    }

    [Fact]
    public async Task Renew_Fee_Gate_And_Renewal_Work_Over_Http()
    {
        var create = await _http.PostAsJsonAsync("/api/tickets", new
        {
            customerId = "C0001",
            items = new[]
            {
                new
                {
                    kind = "GoldJewelry", name = "集成测试金手链", weightGrams = 50m, purity = 0.999m,
                    principalShare = 30_000m, monthlyComprehensiveRate = 0.042m
                }
            },
            termMonths = 1,
            issueDate = "2026-12-03",
            ticketNo = "IT-001"
        });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);

        // 未结清费用 → 400 + 稳定错误码
        var blocked = await _http.PostAsJsonAsync("/api/tickets/IT-001/renew",
            new { renewMonths = 1, paidAmount = 0m, today = "2027-01-03" });
        Assert.Equal(HttpStatusCode.BadRequest, blocked.StatusCode);
        var error = await blocked.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("RENEWAL_FEE_NOT_SETTLED", error.GetProperty("errorCode").GetString());

        // 足额结清 1,368.75（综合费 1,260 + 利息 108.75）→ 200，新届满日 2027-02-03
        var renewed = await _http.PostAsJsonAsync("/api/tickets/IT-001/renew",
            new { renewMonths = 1, paidAmount = 1_368.75m, today = "2027-01-03" });
        Assert.Equal(HttpStatusCode.OK, renewed.StatusCode);
        var body = await renewed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, body.GetProperty("ticket").GetProperty("renewalCount").GetInt32());
        Assert.Equal("2027-02-03", body.GetProperty("ticket").GetProperty("dueDate").GetString());
    }

    [Fact]
    public async Task Dead_Pledge_Public_Disposal_Threshold_And_Surplus_Over_Http()
    {
        var create = await _http.PostAsJsonAsync("/api/tickets", new
        {
            customerId = "C0001",
            items = new[]
            {
                new
                {
                    kind = "RealEstateCertificate", name = "集成测试房产",
                    appraisedValue = 1_800_000m, principalShare = 1_200_000m,
                    monthlyComprehensiveRate = 0.027m
                }
            },
            termMonths = 1,
            issueDate = "2026-12-03",
            ticketNo = "IT-PROP"
        });
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);

        var sweep = await _http.PostAsJsonAsync("/api/tickets/sweep-dead", new { today = "2027-01-09" });
        Assert.Equal(HttpStatusCode.OK, sweep.StatusCode);

        // 估价 ≥ 3 万却自行处置 → 400
        var forbidden = await _http.PostAsJsonAsync("/api/tickets/IT-PROP/dispose", new
        {
            method = "SelfDisposal", salePrice = 1_900_000m, disposalCosts = 0m, disposalDate = "2027-01-20"
        });
        Assert.Equal(HttpStatusCode.BadRequest, forbidden.StatusCode);

        // 公开拍卖 → 余款 614,603.15 退还
        var disposed = await _http.PostAsJsonAsync("/api/tickets/IT-PROP/dispose", new
        {
            method = "PublicAuction", salePrice = 1_900_000m, disposalCosts = 45_000m, disposalDate = "2027-01-20"
        });
        Assert.Equal(HttpStatusCode.OK, disposed.StatusCode);
        var body = await disposed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Disposed", body.GetProperty("ticket").GetProperty("status").GetString());
        Assert.Equal(614_603.15m, body.GetProperty("waterfall").GetProperty("surplusRefund").GetDecimal());
        Assert.Equal("Pending",
            body.GetProperty("ticket").GetProperty("disposal").GetProperty("surplusRefund").GetProperty("status").GetString());
    }

    [Fact]
    public async Task Unknown_Ticket_Returns_404()
    {
        var response = await _http.GetAsync("/api/tickets/NO-SUCH-TICKET");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
