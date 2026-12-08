using SystemPulsePro.Core.Models;

namespace SystemPulsePro.Core.Analytics;

/// <summary>
/// Thread-safe running Current / Min / Max / Average / LastUpdated tracker for hardware sensors.
/// Supports explicit statistics reset and stale-reading detection.
/// </summary>
public sealed class SensorStatsTracker
{
    private sealed class Accumulator
    {
        public double LastValue;
        public double Min;
        public double Max;
        public double Sum;
        public int Count;
        public DateTime LastUpdatedUtc;
    }

    private readonly object _lock = new();
    private readonly Dictionary<string, Accumulator> _stats = new(StringComparer.OrdinalIgnoreCase);

    public SensorStatValue Record(string key, double value, DateTime timestampUtc)
    {
        lock (_lock)
        {
            if (!_stats.TryGetValue(key, out var acc))
            {
                acc = new Accumulator
                {
                    LastValue = value,
                    Min = value,
                    Max = value,
                    Sum = value,
                    Count = 1,
                    LastUpdatedUtc = timestampUtc
                };
                _stats[key] = acc;
            }
            else
            {
                acc.LastValue = value;
                if (value < acc.Min) acc.Min = value;
                if (value > acc.Max) acc.Max = value;
                acc.Sum += value;
                acc.Count++;
                acc.LastUpdatedUtc = timestampUtc;
            }

            return new SensorStatValue(
                Math.Round(acc.LastValue, 3),
                Math.Round(acc.Min, 3),
                Math.Round(acc.Max, 3),
                Math.Round(acc.Sum / acc.Count, 3),
                acc.Count,
                acc.LastUpdatedUtc,
                IsStale: false);
        }
    }

    public SensorStatValue? GetCurrentOrStale(string key, DateTime nowUtc, TimeSpan staleThreshold)
    {
        lock (_lock)
        {
            if (!_stats.TryGetValue(key, out var acc))
                return null;

            bool isStale = (nowUtc - acc.LastUpdatedUtc) > staleThreshold;
            return new SensorStatValue(
                isStale ? null : Math.Round(acc.LastValue, 3),
                Math.Round(acc.Min, 3),
                Math.Round(acc.Max, 3),
                Math.Round(acc.Sum / acc.Count, 3),
                acc.Count,
                acc.LastUpdatedUtc,
                IsStale: isStale);
        }
    }

    public DateTime? GetLastUpdatedUtc(string key)
    {
        lock (_lock)
        {
            return _stats.TryGetValue(key, out var acc) ? acc.LastUpdatedUtc : null;
        }
    }

    public bool WasPreviouslySeenAndStale(string key, DateTime nowUtc, TimeSpan staleThreshold)
    {
        lock (_lock)
        {
            return _stats.TryGetValue(key, out var acc) && (nowUtc - acc.LastUpdatedUtc) > staleThreshold;
        }
    }

    public void MarkAllPreSuspendStale(DateTime suspendShiftUtc)
    {
        lock (_lock)
        {
            foreach (var acc in _stats.Values)
            {
                if (acc.LastUpdatedUtc > suspendShiftUtc)
                    acc.LastUpdatedUtc = suspendShiftUtc;
            }
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _stats.Clear();
        }
    }
}
