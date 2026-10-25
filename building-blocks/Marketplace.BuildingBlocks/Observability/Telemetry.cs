using System.Diagnostics;
using System.Diagnostics.Metrics;

namespace Marketplace.BuildingBlocks.Observability;

/// <summary>Shared ActivitySource/Meter so custom spans and metrics are exported by OpenTelemetry.</summary>
public static class Telemetry
{
    public const string ActivitySourceName = "Marketplace";
    public const string MeterName = "Marketplace";

    public static readonly ActivitySource ActivitySource = new(ActivitySourceName);
    public static readonly Meter Meter = new(MeterName);
}
