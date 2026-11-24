namespace VideoPlayer.Core;

public static class TimelinePreviewCacheRules
{
    public static IReadOnlyList<long> GetIndexesOutsideRadius(IEnumerable<long> indexes, long centerIndex, int radius)
    {
        ArgumentNullException.ThrowIfNull(indexes);
        ArgumentOutOfRangeException.ThrowIfNegative(radius);
        return indexes.Where(index => Math.Abs(index - centerIndex) > radius).ToArray();
    }

    public static IReadOnlyList<long> GetIndexesToEvict(
        IEnumerable<long> indexes,
        long centerIndex,
        int maxCount,
        IReadOnlySet<long>? protectedIndexes = null)
    {
        ArgumentNullException.ThrowIfNull(indexes);
        ArgumentOutOfRangeException.ThrowIfNegative(maxCount);

        var allIndexes = indexes as IReadOnlyCollection<long> ?? indexes.ToArray();
        var excessCount = allIndexes.Count - maxCount;
        if (excessCount <= 0) return [];

        return allIndexes
            .Where(index => protectedIndexes is null || !protectedIndexes.Contains(index))
            .OrderByDescending(index => Math.Abs(index - centerIndex))
            .ThenBy(index => index)
            .Take(excessCount)
            .ToArray();
    }

    public static IReadOnlyList<TimelinePreviewSample> BuildCapturePlan(
        IReadOnlyList<TimelinePreviewSample> visibleSamples,
        long centerIndex,
        double durationSeconds,
        int dragDirection,
        int prefetchCount)
    {
        ArgumentNullException.ThrowIfNull(visibleSamples);
        ArgumentOutOfRangeException.ThrowIfNegative(prefetchCount);
        if (visibleSamples.Count == 0) return [];

        var direction = Math.Sign(dragDirection);
        var plan = new List<TimelinePreviewSample>(visibleSamples.Count + prefetchCount);
        var seen = new HashSet<long>();

        var orderedVisible = visibleSamples
            .OrderBy(sample => Math.Abs(sample.Index - centerIndex))
            .ThenBy(sample => direction switch
            {
                > 0 => sample.Index > centerIndex ? 0 : 1,
                < 0 => sample.Index < centerIndex ? 0 : 1,
                _ => 0
            })
            .ThenBy(sample => sample.Index);

        long minVisibleIndex = long.MaxValue;
        long maxVisibleIndex = long.MinValue;
        foreach (var sample in orderedVisible)
        {
            if (seen.Add(sample.Index))
                plan.Add(sample);
            if (sample.Index < minVisibleIndex) minVisibleIndex = sample.Index;
            if (sample.Index > maxVisibleIndex) maxVisibleIndex = sample.Index;
        }

        if (prefetchCount == 0) return plan;

        var interval = TimelinePreviewSampling.GetInterval(durationSeconds);
        var hasFiniteDuration = double.IsFinite(durationSeconds) && durationSeconds > 0;
        var lastIndex = hasFiniteDuration
            ? Math.Max(maxVisibleIndex, (long)Math.Floor(durationSeconds / interval))
            : maxVisibleIndex;

        var addedPrefetch = 0;
        if (direction > 0)
        {
            addedPrefetch += AddRange(plan, seen, maxVisibleIndex + 1, 1, lastIndex, interval, hasFiniteDuration, durationSeconds, prefetchCount - addedPrefetch);
            if (addedPrefetch < prefetchCount)
                AddRange(plan, seen, minVisibleIndex - 1, -1, lastIndex, interval, hasFiniteDuration, durationSeconds, prefetchCount - addedPrefetch);
        }
        else if (direction < 0)
        {
            addedPrefetch += AddRange(plan, seen, minVisibleIndex - 1, -1, lastIndex, interval, hasFiniteDuration, durationSeconds, prefetchCount - addedPrefetch);
            if (addedPrefetch < prefetchCount)
                AddRange(plan, seen, maxVisibleIndex + 1, 1, lastIndex, interval, hasFiniteDuration, durationSeconds, prefetchCount - addedPrefetch);
        }
        else
        {
            for (long step = 1; addedPrefetch < prefetchCount; step++)
            {
                var ahead = maxVisibleIndex + step;
                var behind = minVisibleIndex - step;
                var anyValid = false;

                if (ahead <= lastIndex)
                {
                    anyValid = true;
                    if (TryAddSample(plan, seen, ahead, interval, hasFiniteDuration, durationSeconds))
                        addedPrefetch++;
                }

                if (addedPrefetch < prefetchCount && behind >= 0)
                {
                    anyValid = true;
                    if (TryAddSample(plan, seen, behind, interval, hasFiniteDuration, durationSeconds))
                        addedPrefetch++;
                }

                if (!anyValid) break;
            }
        }

        return plan;
    }

    private static int AddRange(
        List<TimelinePreviewSample> plan,
        HashSet<long> seen,
        long startIndex,
        long step,
        long lastIndex,
        double interval,
        bool hasFiniteDuration,
        double durationSeconds,
        int maxToAdd)
    {
        var added = 0;
        for (var index = startIndex; added < maxToAdd && index >= 0 && index <= lastIndex; index += step)
        {
            if (TryAddSample(plan, seen, index, interval, hasFiniteDuration, durationSeconds))
                added++;
        }
        return added;
    }

    private static bool TryAddSample(
        List<TimelinePreviewSample> plan,
        HashSet<long> seen,
        long index,
        double interval,
        bool hasFiniteDuration,
        double durationSeconds)
    {
        if (!seen.Add(index)) return false;
        var position = index * interval;
        if (hasFiniteDuration) position = Math.Min(position, durationSeconds);
        plan.Add(new TimelinePreviewSample(index, position));
        return true;
    }
}
