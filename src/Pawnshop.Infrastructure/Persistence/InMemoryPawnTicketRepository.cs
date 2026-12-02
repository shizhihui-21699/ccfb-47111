using Pawnshop.Application.Abstractions;
using Pawnshop.Domain.Tickets;

namespace Pawnshop.Infrastructure.Persistence;

/// <summary>
/// 当票仓储的内存实现（单进程/演示/测试用）。
/// 聚合根为可变对象，Update 直接以同一引用替换字典槽位；
/// 生产环境可替换为 EF Core / Dapper 实现，应用层与领域层不感知。
/// </summary>
public sealed class InMemoryPawnTicketRepository : IPawnTicketRepository
{
    private readonly Dictionary<string, PawnTicket> _tickets = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public Task<PawnTicket?> FindByTicketNoAsync(string ticketNo, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _tickets.TryGetValue(ticketNo, out var ticket);
            return Task.FromResult(ticket);
        }
    }

    public Task AddAsync(PawnTicket ticket, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        lock (_gate)
        {
            if (_tickets.ContainsKey(ticket.TicketNo))
                throw new InvalidOperationException($"当票号 {ticket.TicketNo} 已存在。");
            _tickets[ticket.TicketNo] = ticket;
        }
        return Task.CompletedTask;
    }

    public Task UpdateAsync(PawnTicket ticket, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(ticket);
        lock (_gate)
        {
            if (!_tickets.ContainsKey(ticket.TicketNo))
                throw new KeyNotFoundException($"当票号 {ticket.TicketNo} 不存在，无法更新。");
            _tickets[ticket.TicketNo] = ticket;
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<PawnTicket>> ListAsync(TicketStatus? status = null, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            IEnumerable<PawnTicket> query = _tickets.Values;
            if (status.HasValue) query = query.Where(t => t.Status == status.Value);
            return Task.FromResult<IReadOnlyList<PawnTicket>>(query.ToList());
        }
    }
}
