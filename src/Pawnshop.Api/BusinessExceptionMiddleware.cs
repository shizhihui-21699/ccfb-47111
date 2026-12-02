using Pawnshop.Domain.Exceptions;

namespace Pawnshop.Api;

/// <summary>把领域业务异常统一映射为 400/404 JSON 错误响应，携带稳定错误码。</summary>
public sealed class BusinessExceptionMiddleware
{
    private readonly RequestDelegate _next;

    public BusinessExceptionMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (BusinessRuleException ex)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(new
            {
                errorCode = ex.ErrorCode,
                message = ex.Message,
                details = ex.Details
            });
        }
        catch (EntityNotFoundException ex)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            await context.Response.WriteAsJsonAsync(new
            {
                errorCode = "ENTITY_NOT_FOUND",
                message = ex.Message
            });
        }
    }
}
