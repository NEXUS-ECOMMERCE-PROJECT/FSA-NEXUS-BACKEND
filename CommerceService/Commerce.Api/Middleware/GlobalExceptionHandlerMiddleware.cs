namespace Commerce.Api.Middleware;

using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;
using Commerce.Domain.Exceptions;

public sealed class GlobalExceptionHandlerMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<GlobalExceptionHandlerMiddleware> _logger;

    public GlobalExceptionHandlerMiddleware(RequestDelegate next, ILogger<GlobalExceptionHandlerMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (Exception ex)
        {
            await HandleExceptionAsync(context, ex);
        }
    }

    private async Task HandleExceptionAsync(HttpContext context, Exception exception)
    {
        var traceId = Activity.Current?.Id ?? context.TraceIdentifier;

        var (statusCode, errorCode, title, detail) = exception switch
        {
            BusinessRuleValidationException bve => (
                bve.StatusCode,
                bve.ErrorCode,
                GetStatusTitle(bve.StatusCode, "Business rule violation"),
                bve.Message),
            EntityNotFoundException nfe => (
                nfe.StatusCode,
                nfe.ErrorCode,
                GetStatusTitle(nfe.StatusCode, "Resource not found"),
                nfe.Message),
            DomainException dex => (
                dex.StatusCode,
                dex.ErrorCode,
                GetStatusTitle(dex.StatusCode, "Domain error"),
                dex.Message),
            ArgumentException aex => (
                StatusCodes.Status400BadRequest,
                "VAL_INVALID_ARGUMENT",
                GetStatusTitle(StatusCodes.Status400BadRequest, "Invalid argument"),
                aex.Message),
            DbUpdateException { InnerException: PostgresException
                { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: "IX_DiscountCodes_Code" } } => (
                StatusCodes.Status400BadRequest,
                "DISCOUNT_CODE_ALREADY_EXISTS",
                GetStatusTitle(StatusCodes.Status400BadRequest, "Invalid argument"),
                "Voucher code already exists."),
            DbUpdateConcurrencyException => (
                StatusCodes.Status409Conflict,
                "CONCURRENCY_CONFLICT",
                GetStatusTitle(StatusCodes.Status409Conflict, "Data concurrency conflict"),
                "The resource was modified or deleted by another operation. Please refresh and try again."),
            _ => (
                StatusCodes.Status500InternalServerError,
                "INTERNAL_SERVER_ERROR",
                GetStatusTitle(StatusCodes.Status500InternalServerError, "An unexpected error occurred"),
                "An internal server error occurred. Please try again later.")
        };

        if (statusCode >= 500)
        {
            _logger.LogError(exception, "[ERROR {ErrorCode}] {Title}: {Detail}. Trace: {TraceId}", errorCode, title, detail, traceId);
        }
        else
        {
            _logger.LogWarning("[WARN {ErrorCode}] {Title}: {Detail}. Trace: {TraceId}", errorCode, title, detail, traceId);
        }

        context.Response.ContentType = "application/problem+json";
        context.Response.StatusCode = statusCode;

        var problemDetails = new
        {
            type = GetRfcType(statusCode),
            title,
            status = statusCode,
            errorCode,
            detail,
            reasonCode = (exception as DomainException)?.ReasonCode,
            traceId,
            timestamp = DateTimeOffset.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ")
        };

        await context.Response.WriteAsync(JsonSerializer.Serialize(problemDetails));
    }

    private static string GetRfcType(int statusCode) => statusCode switch
    {
        StatusCodes.Status400BadRequest => "https://tools.ietf.org/html/rfc9110#section-15.5.1",
        StatusCodes.Status401Unauthorized => "https://tools.ietf.org/html/rfc9110#section-15.5.3",
        StatusCodes.Status403Forbidden => "https://tools.ietf.org/html/rfc9110#section-15.5.4",
        StatusCodes.Status404NotFound => "https://tools.ietf.org/html/rfc9110#section-15.5.5",
        StatusCodes.Status409Conflict => "https://tools.ietf.org/html/rfc9110#section-15.5.10",
        StatusCodes.Status429TooManyRequests => "https://tools.ietf.org/html/rfc9110#section-15.5.21",
        _ => "https://tools.ietf.org/html/rfc9110#section-15.6.1"
    };

    private static string GetStatusTitle(int statusCode, string fallback) => statusCode switch
    {
        StatusCodes.Status401Unauthorized => "Unauthorized",
        StatusCodes.Status403Forbidden => "Forbidden",
        StatusCodes.Status404NotFound => "Not found",
        StatusCodes.Status409Conflict => "Conflict",
        StatusCodes.Status423Locked => "Account locked",
        StatusCodes.Status429TooManyRequests => "Too many requests",
        _ => fallback
    };
}

public static class GlobalExceptionHandlerMiddlewareExtensions
{
    public static IApplicationBuilder UseGlobalExceptionHandler(this IApplicationBuilder app) =>
        app.UseMiddleware<GlobalExceptionHandlerMiddleware>();
}
