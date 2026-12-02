using Pawnshop.Application.Abstractions;
using Pawnshop.Domain.Customers;

namespace Pawnshop.Infrastructure.Persistence;

/// <summary>客户仓储的内存实现。</summary>
public sealed class InMemoryCustomerRepository : ICustomerRepository
{
    private readonly Dictionary<string, Customer> _customers = new(StringComparer.Ordinal);
    private readonly object _gate = new();

    public Task<Customer?> FindByIdAsync(string customerId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            _customers.TryGetValue(customerId, out var customer);
            return Task.FromResult(customer);
        }
    }

    public Task AddAsync(Customer customer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(customer);
        lock (_gate)
        {
            if (_customers.ContainsKey(customer.Id))
                throw new InvalidOperationException($"客户号 {customer.Id} 已存在。");
            _customers[customer.Id] = customer;
        }
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<Customer>> ListAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate) return Task.FromResult<IReadOnlyList<Customer>>(_customers.Values.ToList());
    }
}
