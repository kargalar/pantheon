using System.Diagnostics;
using VideoPlayer.Core;
using Xunit;

namespace VideoPlayer.Tests;

public sealed class TimelinePreviewExtractorTests
{
    [Fact]
    public void Extractor_RendersOpaqueBgraThumbnailsAcrossTimestampsInMemory()
    {
        var mediaPath = Path.Combine(AppContext.BaseDirectory, "TestData", "multitrack.mkv");
        using var extractor = new TimelinePreviewExtractor();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        var timer = Stopwatch.StartNew();
        extractor.EnsureVideoLoaded(mediaPath, cts.Token);

        Assert.Equal(TimelinePreviewExtractor.DefaultThumbnailWidth, extractor.ThumbnailWidth);
        Assert.InRange(extractor.ThumbnailHeight, TimelinePreviewExtractor.MinimumThumbnailHeight, TimelinePreviewExtractor.MaximumThumbnailHeight);
        Assert.Equal(0, extractor.ThumbnailHeight % 2);

        foreach (var position in new[] { 0.2, 2.0, 3.5 })
        {
            var image = extractor.CaptureFrame(position, exactSeek: true, cts.Token);
            Assert.NotNull(image);

            var captured = image!.Value;
            Assert.Equal(extractor.ThumbnailWidth, captured.Width);
            Assert.Equal(extractor.ThumbnailHeight, captured.Height);
            Assert.Equal(captured.Width * captured.Height * 4, captured.BgraPixels.Length);

            var anyNonBlack = false;
            for (var offset = 0; offset < captured.BgraPixels.Length; offset += 4)
            {
                Assert.Equal(0xFF, captured.BgraPixels[offset + 3]);
                if (captured.BgraPixels[offset] != 0 || captured.BgraPixels[offset + 1] != 0 || captured.BgraPixels[offset + 2] != 0)
                    anyNonBlack = true;
            }
            Assert.True(anyNonBlack, $"Expected non-black thumbnail pixels at {position:F2}s.");
        }
        timer.Stop();

        Assert.True(timer.Elapsed < TimeSpan.FromSeconds(5),
            $"Extracting 3 thumbnails took {timer.Elapsed.TotalMilliseconds:F0}ms.");
    }

    [Fact]
    public async Task Service_DeliversFramesPreemptsOnTargetChangeAndResetsAcrossVideos()
    {
        var firstVideo = Path.Combine(AppContext.BaseDirectory, "TestData", "multitrack.mkv");
        var secondVideo = Path.Combine(AppContext.BaseDirectory, "TestData", "chapters.mkv");

        using var service = new TimelinePreviewService();
        var delivered = new List<(long Generation, long Index, int Width, int Height)>();
        var firstBatchReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondBatchReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Exception? failure = null;

        service.FrameReady += (generation, index, image) =>
        {
            lock (delivered)
            {
                delivered.Add((generation, index, image.Width, image.Height));
                if (generation == 1 && delivered.Count(item => item.Generation == 1) >= 3)
                    firstBatchReady.TrySetResult();
                if (generation == 2 && delivered.Count(item => item.Generation == 2) >= 2)
                    secondBatchReady.TrySetResult();
            }
        };
        service.ExtractionFailed += (_, ex) => failure = ex;

        service.WarmUp(firstVideo, generation: 1);
        var initialSamples = TimelinePreviewSampling.GetSamples(1.0, 4.0);
        var initialPlan = TimelinePreviewCacheRules.BuildCapturePlan(initialSamples, 1, 4.0, 1, prefetchCount: 2);
        service.UpdateTarget(firstVideo, generation: 1, initialPlan, 4.0, []);

        var shiftedSamples = TimelinePreviewSampling.GetSamples(3.0, 4.0);
        var shiftedPlan = TimelinePreviewCacheRules.BuildCapturePlan(shiftedSamples, 3, 4.0, 1, prefetchCount: 2);
        service.UpdateTarget(firstVideo, generation: 1, shiftedPlan, 4.0, []);

        await firstBatchReady.Task.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Null(failure);

        service.Reset(newGeneration: 2);
        var secondSamples = TimelinePreviewSampling.GetSamples(2.0, 4.0);
        var secondPlan = TimelinePreviewCacheRules.BuildCapturePlan(secondSamples, 2, 4.0, 0, prefetchCount: 1);
        service.UpdateTarget(secondVideo, generation: 2, secondPlan, 4.0, []);

        await secondBatchReady.Task.WaitAsync(TimeSpan.FromSeconds(8));
        Assert.Null(failure);

        lock (delivered)
        {
            Assert.Contains(delivered, item => item.Generation == 1 && item.Width == TimelinePreviewExtractor.DefaultThumbnailWidth);
            Assert.Contains(delivered, item => item.Generation == 2 && item.Width == TimelinePreviewExtractor.DefaultThumbnailWidth);
        }
    }
}
