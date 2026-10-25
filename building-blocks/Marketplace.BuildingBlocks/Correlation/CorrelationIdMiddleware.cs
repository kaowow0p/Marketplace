using Microsoft.AspNetCore.Http;
using Serilog.Context;

namespace Marketplace.BuildingBlocks.Correlation;

/// <summary>Reads X-Correlation-Id (or creates one), echoes it back and adds it to the log scope.</summary>
public sealed class CorrelationIdMiddleware(RequestDelegate next)
{
    private const int MaxLength = 64;

    public async Task InvokeAsync(HttpContext context)
    {
        var incoming = context.Request.Headers[CorrelationId.HeaderName].ToString();
        var id = IsValid(incoming) ? incoming : CorrelationId.New();

        CorrelationId.Current = id;
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[CorrelationId.HeaderName] = id;
            return Task.CompletedTask;
        });

        using (LogContext.PushProperty(CorrelationId.LogPropertyName, id))
        {
            await next(context);
        }
    }

    // Do not trust arbitrary client input in logs: limit length and charset.
    private static bool IsValid(string value) =>
        !string.IsNullOrEmpty(value)
        && value.Length <= MaxLength
        && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}
