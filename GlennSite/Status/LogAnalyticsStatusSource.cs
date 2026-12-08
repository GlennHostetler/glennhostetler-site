using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Azure.Monitor.Query.Logs;

namespace GlennSite.Status
{
    // Reads the availability test results from the Log Analytics workspace.
    //
    // Sign-in: LogsQueryClient is given a DefaultAzureCredential (see Startup). In Azure that resolves
    // to the app's user-assigned managed identity, which has the read-only "Log Analytics Reader"
    // role on the workspace. On a developer PC it falls back to your "az login". No key, connection
    // string or secret is involved anywhere.
    //
    // The queries are fixed text: nothing from the incoming request is ever put into them, so a
    // visitor cannot run their own query (no "KQL injection").
    public class LogAnalyticsStatusSource : IStatusSource
    {
        public const int WindowHours = 24;
        public const int BinMinutes = 30;

        // Average response time per test region, in 30-minute buckets, over the last 24 hours.
        private static readonly string LatencyQuery = $@"
AppAvailabilityResults
| where TimeGenerated > ago({WindowHours}h)
| summarize AvgMs = round(avg(DurationMs), 0) by Location, Time = bin(TimeGenerated, {BinMinutes}m)
| order by Location asc, Time asc";

        // Share of successful checks over the last 30 days, as a percentage.
        private const string UptimeQuery = @"
AppAvailabilityResults
| where TimeGenerated > ago(30d)
| summarize Total = count(), Passed = countif(Success == true)
| project UptimePercent = iff(Total == 0, real(null), round(100.0 * Passed / Total, 2))";

        private readonly LogsQueryClient _client;
        private readonly string _workspaceId;

        public LogAnalyticsStatusSource(LogsQueryClient client, string workspaceId)
        {
            _client = client;
            _workspaceId = workspaceId;
        }

        public async Task<StatusReport> GetReportAsync(CancellationToken cancellationToken)
        {
            // Start both queries before awaiting either, so they run at the same time and the
            // first (uncached) request waits for the slower query rather than for both in turn.
            var latencyTask = _client.QueryWorkspaceAsync(
                _workspaceId, LatencyQuery, new LogsQueryTimeRange(TimeSpan.FromHours(WindowHours)),
                cancellationToken: cancellationToken);

            var uptimeTask = _client.QueryWorkspaceAsync(
                _workspaceId, UptimeQuery, new LogsQueryTimeRange(TimeSpan.FromDays(30)),
                cancellationToken: cancellationToken);

            await Task.WhenAll(latencyTask, uptimeTask);
            var latency = await latencyTask;
            var uptime = await uptimeTask;

            var regions = latency.Value.Table.Rows
                .GroupBy(row => row.GetString("Location") ?? "Unknown")
                .Select(g => new RegionSeries(
                    g.Key,
                    g.Select(row => new LatencyPoint(
                        row.GetDateTimeOffset("Time") ?? default,
                        row.GetDouble("AvgMs") ?? 0)).ToList()))
                .ToList();

            var uptimePercent = uptime.Value.Table.Rows.FirstOrDefault()?.GetDouble("UptimePercent");

            return new StatusReport(DateTimeOffset.UtcNow, WindowHours, BinMinutes, regions, uptimePercent);
        }
    }
}
