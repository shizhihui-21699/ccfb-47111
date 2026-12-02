namespace Pawnshop.Domain.Customers;

/// <summary>当户（客户）。</summary>
public sealed class Customer
{
    public string Id { get; private set; }

    public string Name { get; set; }

    /// <summary>证件类型：居民身份证 / 护照 / 统一社会信用代码 等。</summary>
    public string IdType { get; set; }

    /// <summary>证件号码（生产环境应加密存储、日志脱敏）。</summary>
    public string IdNumber { get; set; }

    public string? Phone { get; set; }

    public DateTimeOffset CreatedAt { get; }

    public Customer(string id, string name, string idType, string idNumber, string? phone = null)
    {
        Id = id;
        Name = name;
        IdType = idType;
        IdNumber = idNumber;
        Phone = phone;
        CreatedAt = DateTimeOffset.UtcNow;
    }
}
