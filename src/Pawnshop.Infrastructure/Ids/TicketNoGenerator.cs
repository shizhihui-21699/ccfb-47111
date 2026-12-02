using Pawnshop.Application.Abstractions;

namespace Pawnshop.Infrastructure.Ids;

/// <summary>
/// 票号/客户号生成器：当票号 = DP + 日期(yyyyMMdd) + 4 位进程内序列，
/// 如 DP20261203-0001。生产环境应替换为数据库序列/号段服务以保证多实例唯一。
/// </summary>
public sealed class TicketNoGenerator : ITicketNoGenerator
{
    private readonly IClock _clock;
    private int _ticketSequence;
    private int _customerSequence;

    public TicketNoGenerator(IClock clock) => _clock = clock ?? throw new ArgumentNullException(nameof(clock));

    public string NextTicketNo()
        => $"DP{_clock.Today:yyyyMMdd}-{Interlocked.Increment(ref _ticketSequence):D4}";

    public string NextCustomerId()
        => $"C{Interlocked.Increment(ref _customerSequence):D4}";
}
