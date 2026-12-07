using System;
using System.Collections.Generic;

namespace GlennSite.Status
{
    // The only data the browser ever receives: response times per region and an uptime figure.
    // Nothing here identifies visitors, and nothing here could be used to query the logs.
    public record StatusReport(
        DateTimeOffset GeneratedAt,
        int WindowHours,
        int BinMinutes,
        IReadOnlyList<RegionSeries> Regions,
        double? Uptime30DaysPercent);

    public record RegionSeries(string Name, IReadOnlyList<LatencyPoint> Points);

    public record LatencyPoint(DateTimeOffset Time, double AvgMs);
}
