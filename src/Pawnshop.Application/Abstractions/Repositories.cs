using Pawnshop.Domain.Customers;
using Pawnshop.Domain.Tickets;

namespace Pawnshop.Application.Abstractions;

/// <summary>当票聚合仓储（端口）。基础设施层提供内存/EF 等实现。</summary>
public interface IPawnTicketRepository
{
    Task<PawnTicket?> FindByTicketNoAsync(string ticketNo, CancellationToken cancellationToken = default);

    Task AddAsync(PawnTicket ticket, CancellationToken cancellationToken = default);

    Task UpdateAsync(PawnTicket ticket, CancellationToken cancellationToken = default);

    /// <summary>按状态列出当票；status 为 null 时返回全部。</summary>
    Task<IReadOnlyList<PawnTicket>> ListAsync(TicketStatus? status = null, CancellationToken cancellationToken = default);
}

/// <summary>客户仓储（端口）。</summary>
public interface ICustomerRepository
{
    Task<Customer?> FindByIdAsync(string customerId, CancellationToken cancellationToken = default);

    Task AddAsync(Customer customer, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<Customer>> ListAsync(CancellationToken cancellationToken = default);
}
