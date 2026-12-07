using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace GlennSite.Status
{
    // Keeps the last report for 10 minutes, so a burst of visitors costs one query, not hundreds.
    // The availability test only runs every 5 minutes, so fresher data would hardly differ anyway.
    // A failed query is remembered for 1 minute so an outage is not hammered with retries.
    public class StatusCache
    {
        public static readonly TimeSpan SuccessLifetime = TimeSpan.FromMinutes(10);
        public static readonly TimeSpan FailureLifetime = TimeSpan.FromMinutes(1);

        private readonly IStatusSource _source;
        private readonly ILogger<StatusCache> _logger;
        private readonly Func<DateTimeOffset> _now;

        // Only one request at a time refreshes the cache; the others wait and reuse its result.
        private readonly SemaphoreSlim _refreshLock = new(1, 1);

        private StatusReport? _report;
        private DateTimeOffset _expires = DateTimeOffset.MinValue;

        public StatusCache(IStatusSource source, ILogger<StatusCache> logger, Func<DateTimeOffset>? now = null)
        {
            _source = source;
            _logger = logger;
            _now = now ?? (() => DateTimeOffset.UtcNow);
        }

        // Returns the cached report, or null if the data is currently unavailable.
        public async Task<StatusReport?> GetAsync(CancellationToken cancellationToken)
        {
            if (_now() < _expires)
            {
                return _report;
            }

            await _refreshLock.WaitAsync(cancellationToken);
            try
            {
                if (_now() < _expires)
                {
                    return _report;
                }

                try
                {
                    _report = await _source.GetReportAsync(cancellationToken);
                    _expires = _now() + SuccessLifetime;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Could not read the availability results.");
                    _report = null;
                    _expires = _now() + FailureLifetime;
                }

                return _report;
            }
            finally
            {
                _refreshLock.Release();
            }
        }
    }
}
