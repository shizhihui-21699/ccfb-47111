using Pawnshop.Application.Abstractions;

namespace Pawnshop.Infrastructure.Time;

/// <summary>系统时钟（生产使用本机/服务器日期）。</summary>
public sealed class SystemClock : IClock
{
    public DateOnly Today => DateOnly.FromDateTime(DateTime.Now);
}
