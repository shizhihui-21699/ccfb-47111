using Microsoft.Extensions.DependencyInjection;
using Pawnshop.Application;
using Pawnshop.Application.Abstractions;
using Pawnshop.Domain.Billing;
using Pawnshop.Domain.Pricing;
using Pawnshop.Infrastructure.Ids;
using Pawnshop.Infrastructure.Persistence;
using Pawnshop.Infrastructure.Pricing;
using Pawnshop.Infrastructure.Time;

namespace Pawnshop.Infrastructure;

public static class ServiceCollectionExtensions
{
    /// <summary>
    /// 注册当票业务服务所需的全部端口与内存适配器（API/Demo/测试宿主通用）。
    /// 替换为真实实现时，只需在调用方覆盖对应端口的注册。
    /// </summary>
    public static IServiceCollection AddPawnshop(this IServiceCollection services)
    {
        services.AddSingleton<IClock, SystemClock>();

        services.AddSingleton<InMemoryGoldPriceProvider>();
        services.AddSingleton<IGoldPriceProvider>(sp => sp.GetRequiredService<InMemoryGoldPriceProvider>());

        services.AddSingleton<InMemoryPawnTicketRepository>();
        services.AddSingleton<IPawnTicketRepository>(sp => sp.GetRequiredService<InMemoryPawnTicketRepository>());

        services.AddSingleton<InMemoryCustomerRepository>();
        services.AddSingleton<ICustomerRepository>(sp => sp.GetRequiredService<InMemoryCustomerRepository>());

        services.AddSingleton<ITicketNoGenerator, TicketNoGenerator>();

        services.AddSingleton<ValuationService>();
        services.AddSingleton<FeeCalculator>();
        services.AddSingleton<PawnTicketService>();

        return services;
    }
}
