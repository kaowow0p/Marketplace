using System.Diagnostics;

namespace Marketplace.BuildingBlocks.Correlation;

/// <summary>
/// Correlation id of the current logical operation (HTTP request or consumed
/// message). Flows across awaits via AsyncLocal.
/// </summary>
public static class CorrelationId
{
    public const string HeaderName = "X-Correlation-Id";
    public const string LogPropertyName = "CorrelationId";

    private static readonly AsyncLocal<string?> CurrentValue = new();

    public static string? Current
    {
        get => CurrentValue.Value;
        set
        {
            CurrentValue.Value = value;
            Activity.Current?.SetTag("correlation.id", value);
        }
    }

    public static string New() => Guid.NewGuid().ToString("N");
}
