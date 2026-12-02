namespace Pawnshop.Application.Abstractions;

/// <summary>业务时钟抽象，便于测试固定日期与时间旅行。</summary>
public interface IClock
{
    DateOnly Today { get; }
}

/// <summary>当票号码生成器（生产实现可对接号段/数据库序列）。</summary>
public interface ITicketNoGenerator
{
    string NextTicketNo();

    /// <summary>客户号生成。</summary>
    string NextCustomerId();
}
