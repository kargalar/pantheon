using VideoPlayer.Core;
using Xunit;

namespace VideoPlayer.Tests;

public sealed class TimelinePreviewCacheRulesTests
{
    [Fact]
    public void GetIndexesOutsideRadius_KeepsBoundaryAndNearbyIndexes()
    {
        var expired = TimelinePreviewCacheRules.GetIndexesOutsideRadius([1, 2, 3, 5, 7, 8, 9], 5, 2);

        Assert.Equal(new long[] { 1, 2, 8, 9 }, expired);
    }

    [Fact]
    public void GetIndexesToEvict_ReturnsEmptyWhenWithinLimit()
    {
        var evicted = TimelinePreviewCacheRules.GetIndexesToEvict([1, 2, 3, 4], centerIndex: 2, maxCount: 4);

        Assert.Empty(evicted);
    }

    [Fact]
    public void GetIndexesToEvict_EvictsFarthestFirstAndRespectsProtectedIndexes()
    {
        var protectedSet = new HashSet<long> { 0, 100 };
        var evicted = TimelinePreviewCacheRules.GetIndexesToEvict(
            [0, 10, 48, 50, 52, 95, 100],
            centerIndex: 50,
            maxCount: 4,
            protectedIndexes: protectedSet);

        Assert.Equal(3, evicted.Count);
        Assert.DoesNotContain(0L, evicted);
        Assert.DoesNotContain(100L, evicted);
        Assert.Contains(95L, evicted);
        Assert.Contains(10L, evicted);
        Assert.Contains(48L, evicted);
    }

    [Fact]
    public void BuildCapturePlan_PrioritizesCenterOutwardAndPrefetchesInDragDirection()
    {
        var samples = TimelinePreviewSampling.GetSamples(50, 100);

        var forwardPlan = TimelinePreviewCacheRules.BuildCapturePlan(
            samples, centerIndex: 50, durationSeconds: 100, dragDirection: 1, prefetchCount: 3);

        Assert.Equal(12, forwardPlan.Count);
        Assert.Equal(50, forwardPlan[0].Index);
        Assert.Equal(51, forwardPlan[1].Index);
        Assert.Equal(49, forwardPlan[2].Index);
        Assert.Equal(new long[] { 55, 56, 57 }, forwardPlan.Skip(9).Select(s => s.Index));

        var backwardPlan = TimelinePreviewCacheRules.BuildCapturePlan(
            samples, centerIndex: 50, durationSeconds: 100, dragDirection: -1, prefetchCount: 3);

        Assert.Equal(12, backwardPlan.Count);
        Assert.Equal(50, backwardPlan[0].Index);
        Assert.Equal(49, backwardPlan[1].Index);
        Assert.Equal(51, backwardPlan[2].Index);
        Assert.Equal(new long[] { 45, 44, 43 }, backwardPlan.Skip(9).Select(s => s.Index));
    }

    [Fact]
    public void BuildCapturePlan_ClampsPrefetchInsideVideoBounds()
    {
        var startSamples = TimelinePreviewSampling.GetSamples(1, 10);
        var plan = TimelinePreviewCacheRules.BuildCapturePlan(
            startSamples, centerIndex: 1, durationSeconds: 10, dragDirection: -1, prefetchCount: 4);

        Assert.All(plan, sample => Assert.InRange(sample.PositionSeconds, 0, 10));
        Assert.Equal(plan.Select(s => s.Index).Distinct().Count(), plan.Count);
        Assert.Equal(11, plan.Count);
    }
}
