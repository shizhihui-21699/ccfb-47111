namespace Pawnshop.Domain.Exceptions;

/// <summary>
/// 业务规则违例。ErrorCode 对应可被上层/API 稳定识别的规则码。
/// </summary>
public sealed class BusinessRuleException : Exception
{
    public string ErrorCode { get; }

    /// <summary>可选的结构化上下文（应付金额、已付金额、阈值等），便于调用方展示与测试断言。</summary>
    public object? Details { get; }

    public BusinessRuleException(string errorCode, string message, object? details = null)
        : base(message)
    {
        ErrorCode = errorCode;
        Details = details;
    }
}

/// <summary>聚合/资源不存在。</summary>
public sealed class EntityNotFoundException : Exception
{
    public string EntityType { get; }
    public string Key { get; }

    public EntityNotFoundException(string entityType, string key)
        : base($"{entityType} 不存在：{key}")
    {
        EntityType = entityType;
        Key = key;
    }
}
