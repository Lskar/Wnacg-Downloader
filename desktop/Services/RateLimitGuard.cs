using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace WnacgMangaApp.Services;

public sealed class RateLimitGuard
{
    private readonly object _lock = new();
    private readonly Queue<DateTimeOffset> _requestTimestamps = new();
    private readonly Queue<DateTimeOffset> _hourlyDownloadTimestamps = new();
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly Func<int, CancellationToken, Task> _delayAsync;
    private readonly Random _rng = new();

    private DateTimeOffset _lastRequestAt = DateTimeOffset.MinValue;
    private DateTimeOffset _circuitResetAt = DateTimeOffset.MinValue;
    private string _circuitReason = "";

    public int MinBrowseDelayMs { get; set; } = 2500;
    public int MaxBrowseDelayMs { get; set; } = 5000;
    public int MinDownloadDelayMs { get; set; } = 3500;
    public int MaxDownloadDelayMs { get; set; } = 6500;
    public int MaxRequestsPerMinute { get; set; } = 15;
    public int MaxDownloadsPerHour { get; set; } = 80;

    public RateLimitGuard(
        Func<DateTimeOffset>? utcNow = null,
        Func<int, CancellationToken, Task>? delayAsync = null)
    {
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _delayAsync = delayAsync ?? ((ms, ct) => Task.Delay(ms, ct));
    }

    public bool IsCircuitBroken
    {
        get
        {
            lock (_lock)
            {
                return _utcNow() < _circuitResetAt;
            }
        }
    }

    public string CircuitBreakerReason
    {
        get
        {
            lock (_lock)
            {
                return _utcNow() < _circuitResetAt ? _circuitReason : "";
            }
        }
    }

    public int GetRemainingCooldownSeconds()
    {
        lock (_lock)
        {
            var remaining = _circuitResetAt - _utcNow();
            return remaining > TimeSpan.Zero ? (int)Math.Ceiling(remaining.TotalSeconds) : 0;
        }
    }

    public int GetRecentRequestCount()
    {
        lock (_lock)
        {
            PruneOld(_utcNow());
            return _requestTimestamps.Count;
        }
    }

    public void TripCircuitBreaker(string reason, int cooldownSeconds = 60)
    {
        lock (_lock)
        {
            _circuitReason = string.IsNullOrWhiteSpace(reason) ? "触发网站风控保护，已暂停自动请求" : reason;
            _circuitResetAt = _utcNow().AddSeconds(Math.Clamp(cooldownSeconds, 5, 600));
        }
    }

    public void ResetCircuitBreaker()
    {
        lock (_lock)
        {
            _circuitResetAt = DateTimeOffset.MinValue;
            _circuitReason = "";
        }
    }

    public async Task<int> WaitForNextSlotAsync(bool isDownload, CancellationToken ct)
    {
        var totalWaitMs = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();

            int waitMs;
            lock (_lock)
            {
                var now = _utcNow();
                if (now < _circuitResetAt)
                {
                    var rem = (int)Math.Ceiling((_circuitResetAt - now).TotalSeconds);
                    throw new InvalidOperationException($"{_circuitReason}（冷却剩余 {rem} 秒，请先在内置浏览器处理或手动重置）");
                }

                PruneOld(now);
                if (_requestTimestamps.Count >= Math.Max(1, MaxRequestsPerMinute))
                {
                    var oldest = _requestTimestamps.Peek();
                    var untilFree = oldest.AddMinutes(1) - now;
                    waitMs = Math.Max(500, (int)Math.Ceiling(untilFree.TotalMilliseconds) + 250);
                }
                else
                {
                    var minMs = isDownload ? Math.Max(500, MinDownloadDelayMs) : Math.Max(300, MinBrowseDelayMs);
                    var maxMs = isDownload ? Math.Max(minMs, MaxDownloadDelayMs) : Math.Max(minMs, MaxBrowseDelayMs);
                    var targetIntervalMs = minMs == maxMs ? minMs : _rng.Next(minMs, maxMs + 1);
                    if (_lastRequestAt == DateTimeOffset.MinValue)
                    {
                        waitMs = 0;
                    }
                    else
                    {
                        var elapsedMs = (now - _lastRequestAt).TotalMilliseconds;
                        waitMs = elapsedMs >= targetIntervalMs ? 0 : (int)Math.Ceiling(targetIntervalMs - elapsedMs);
                    }
                }
            }

            if (waitMs <= 0)
            {
                RecordRequest();
                return totalWaitMs;
            }

            totalWaitMs += waitMs;
            await _delayAsync(waitMs, ct);
        }
    }

    public void RecordRequest()
    {
        lock (_lock)
        {
            var now = _utcNow();
            PruneOld(now);
            _lastRequestAt = now;
            _requestTimestamps.Enqueue(now);
        }
    }

    public void LoadDownloadHistory(IEnumerable<DateTime>? timestampsUtc)
    {
        lock (_lock)
        {
            _hourlyDownloadTimestamps.Clear();
            if (timestampsUtc == null) return;
            var now = _utcNow();
            var cutoff = now.AddHours(-1);
            foreach (var dt in timestampsUtc.OrderBy(x => x))
            {
                var utc = dt.Kind == DateTimeKind.Utc ? dt : dt.ToUniversalTime();
                var dto = new DateTimeOffset(utc, TimeSpan.Zero);
                if (dto > cutoff && dto <= now.AddMinutes(5))
                {
                    _hourlyDownloadTimestamps.Enqueue(dto);
                }
            }
        }
    }

    public int GetRecentHourlyDownloadCount()
    {
        lock (_lock)
        {
            PruneOldHourlyDownloads(_utcNow());
            return _hourlyDownloadTimestamps.Count;
        }
    }

    public List<DateTime> GetRecentDownloadTimestampsUtc()
    {
        lock (_lock)
        {
            PruneOldHourlyDownloads(_utcNow());
            return _hourlyDownloadTimestamps.Select(dto => dto.UtcDateTime).ToList();
        }
    }

    public bool CanStartDownload(out int recentCount, out int waitMinutes)
    {
        lock (_lock)
        {
            var now = _utcNow();
            PruneOldHourlyDownloads(now);
            recentCount = _hourlyDownloadTimestamps.Count;
            var limit = Math.Max(1, MaxDownloadsPerHour);
            if (recentCount < limit)
            {
                waitMinutes = 0;
                return true;
            }

            var oldest = _hourlyDownloadTimestamps.Peek();
            var remaining = oldest.AddHours(1) - now;
            waitMinutes = Math.Max(1, (int)Math.Ceiling(remaining.TotalMinutes));
            return false;
        }
    }

    public void RecordDownloadCompleted()
    {
        lock (_lock)
        {
            var now = _utcNow();
            PruneOldHourlyDownloads(now);
            _hourlyDownloadTimestamps.Enqueue(now);
        }
    }

    private void PruneOld(DateTimeOffset now)
    {
        var cutoff = now.AddMinutes(-1);
        while (_requestTimestamps.Count > 0 && _requestTimestamps.Peek() <= cutoff)
        {
            _requestTimestamps.Dequeue();
        }
    }

    private void PruneOldHourlyDownloads(DateTimeOffset now)
    {
        var cutoff = now.AddHours(-1);
        while (_hourlyDownloadTimestamps.Count > 0 && _hourlyDownloadTimestamps.Peek() <= cutoff)
        {
            _hourlyDownloadTimestamps.Dequeue();
        }
    }
}
