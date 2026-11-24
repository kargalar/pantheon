using System.Runtime.InteropServices;
using HanumanInstitute.LibMpv;
using HanumanInstitute.LibMpv.Core;
using VideoPlayer.Core;

namespace VideoPlayer;

internal readonly record struct TimelinePreviewImage(byte[] BgraPixels, int Width, int Height);

/// <summary>
/// Headless in-memory libmpv software renderer for fast timeline thumbnail extraction
/// without disturbing the main playback surface or writing temporary files.
/// </summary>
internal sealed unsafe class TimelinePreviewExtractor : IDisposable
{
    public const int DefaultThumbnailWidth = 160;
    public const int MinimumThumbnailHeight = 48;
    public const int MaximumThumbnailHeight = 160;
    private static readonly TimeSpan FileLoadTimeout = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SeekTimeout = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan InitialFrameWaitTimeout = TimeSpan.FromMilliseconds(1500);
    private static readonly TimeSpan RenderUpdateWaitTimeout = TimeSpan.FromMilliseconds(40);

    private readonly ManualResetEventSlim _fileLoadedEvent = new(false);
    private readonly ManualResetEventSlim _endFileErrorEvent = new(false);
    private readonly ManualResetEventSlim _playbackRestartEvent = new(false);
    private readonly ManualResetEventSlim _renderUpdateEvent = new(false);
    private readonly UpdateCallback _updateCallback;

    private MpvContext? _mpv;
    private string? _loadedVideoPath;
    private double _loadedDuration;
    private int _thumbWidth;
    private int _thumbHeight;
    private byte* _alignedBuffer;
    private int _alignedBufferBytes;
    private bool _hasRenderedCurrentPosition;
    private bool _disposed;

    public TimelinePreviewExtractor()
    {
        // Keep the callback delegate rooted for the lifetime of the native render context.
        _updateCallback = OnRenderUpdate;
    }

    public int ThumbnailWidth => _thumbWidth;
    public int ThumbnailHeight => _thumbHeight;

    public void EnsureVideoLoaded(string videoPath, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(videoPath);

        if (_mpv is not null && string.Equals(_loadedVideoPath, videoPath, StringComparison.OrdinalIgnoreCase))
            return;

        EnsureMpvInitialized();

        _loadedVideoPath = null;
        _loadedDuration = 0;
        _hasRenderedCurrentPosition = false;
        _fileLoadedEvent.Reset();
        _endFileErrorEvent.Reset();
        _playbackRestartEvent.Reset();
        _renderUpdateEvent.Reset();

        _mpv!.LoadFile(videoPath).Invoke();

        WaitHandle[] loadWaitHandles =
        [
            _fileLoadedEvent.WaitHandle,
            _endFileErrorEvent.WaitHandle,
            cancellationToken.WaitHandle
        ];
        var signaled = WaitHandle.WaitAny(loadWaitHandles, FileLoadTimeout);
        cancellationToken.ThrowIfCancellationRequested();

        if (signaled == 1)
            throw new InvalidOperationException($"Preview decoder could not open '{videoPath}'.");
        if (signaled == WaitHandle.WaitTimeout)
            throw new TimeoutException($"Preview decoder timed out loading '{videoPath}'.");

        if (!_renderUpdateEvent.IsSet)
        {
            WaitHandle[] frameWaitHandles = [_renderUpdateEvent.WaitHandle, cancellationToken.WaitHandle];
            WaitHandle.WaitAny(frameWaitHandles, InitialFrameWaitTimeout);
            cancellationToken.ThrowIfCancellationRequested();
        }

        _loadedDuration = ReadDoubleProperty("duration", 0);
        var (displayWidth, displayHeight) = ReadDisplayDimensions();
        _thumbWidth = DefaultThumbnailWidth;
        var scaledHeight = (int)Math.Round(_thumbWidth * (double)displayHeight / displayWidth);
        _thumbHeight = Math.Clamp(scaledHeight & ~1, MinimumThumbnailHeight, MaximumThumbnailHeight);
        if (_thumbHeight < MinimumThumbnailHeight) _thumbHeight = MinimumThumbnailHeight;

        EnsureAlignedBuffer(_thumbWidth * _thumbHeight * 4);
        _loadedVideoPath = videoPath;
    }

    public TimelinePreviewImage? CaptureFrame(double positionSeconds, bool exactSeek, CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_mpv is null || _loadedVideoPath is null || _thumbWidth <= 0 || _thumbHeight <= 0)
            throw new InvalidOperationException("No video is loaded in the preview extractor.");

        var target = _loadedDuration > 0.1
            ? Math.Clamp(positionSeconds, 0, _loadedDuration - 0.05)
            : Math.Max(0, positionSeconds);

        if (_hasRenderedCurrentPosition || target > 0.01)
        {
            _playbackRestartEvent.Reset();
            _renderUpdateEvent.Reset();
            var flags = SeekOption.Absolute | (exactSeek ? SeekOption.Exact : SeekOption.Keyframes);
            _mpv.Seek(target, flags).Invoke();

            WaitHandle[] seekWaitHandles = [_playbackRestartEvent.WaitHandle, cancellationToken.WaitHandle];
            var seekSignaled = WaitHandle.WaitAny(seekWaitHandles, SeekTimeout);
            cancellationToken.ThrowIfCancellationRequested();

            if (seekSignaled == WaitHandle.WaitTimeout)
            {
                var stillSeeking = true;
                try { stillSeeking = _mpv.GetProperty<bool>("seeking"); }
                catch (MpvException) { }
                if (stillSeeking) return null;
            }

            if (!_renderUpdateEvent.IsSet)
            {
                WaitHandle[] renderWaitHandles = [_renderUpdateEvent.WaitHandle, cancellationToken.WaitHandle];
                WaitHandle.WaitAny(renderWaitHandles, RenderUpdateWaitTimeout);
                cancellationToken.ThrowIfCancellationRequested();
            }
        }

        _mpv.RenderContextUpdate();
        _mpv.SoftwareRender(_thumbWidth, _thumbHeight, (IntPtr)_alignedBuffer, "bgr0");

        var byteCount = checked(_thumbWidth * _thumbHeight * 4);
        var pixels = new byte[byteCount];
        fixed (byte* dstBytes = pixels)
        {
            var src = (uint*)_alignedBuffer;
            var dst = (uint*)dstBytes;
            var pixelCount = _thumbWidth * _thumbHeight;
            for (var i = 0; i < pixelCount; i++)
                dst[i] = src[i] | 0xFF000000u;
        }

        _hasRenderedCurrentPosition = true;
        return new TimelinePreviewImage(pixels, _thumbWidth, _thumbHeight);
    }

    public void UnloadVideo()
    {
        _loadedVideoPath = null;
        _loadedDuration = 0;
        _hasRenderedCurrentPosition = false;
        if (_mpv is null) return;
        try { _mpv.RunCommand(_mpv.DefaultOptions, "stop"); }
        catch (MpvException) { }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _loadedVideoPath = null;

        if (_mpv is { } mpv)
        {
            _mpv = null;
            mpv.FileLoaded -= OnFileLoaded;
            mpv.PlaybackRestart -= OnPlaybackRestart;
            mpv.EndFile -= OnEndFile;
            try
            {
                if (mpv.IsCustomRendering())
                    mpv.StopRendering();
            }
            catch (MpvException) { }
            try { mpv.Dispose(); }
            catch (MpvException) { }
        }

        if (_alignedBuffer != null)
        {
            NativeMemory.AlignedFree(_alignedBuffer);
            _alignedBuffer = null;
            _alignedBufferBytes = 0;
        }

        _fileLoadedEvent.Dispose();
        _endFileErrorEvent.Dispose();
        _playbackRestartEvent.Dispose();
        _renderUpdateEvent.Dispose();
    }

    private void EnsureMpvInitialized()
    {
        if (_mpv is not null) return;

        var mpv = new MpvContext();
        mpv.SetOptionString("vo", "libmpv");
        mpv.SetOptionString("ao", "null");
        mpv.SetOptionString("idle", "yes");
        mpv.SetOptionString("pause", "yes");
        mpv.SetOptionString("keep-open", "always");
        mpv.SetOptionString("aid", "no");
        mpv.SetOptionString("sid", "no");
        mpv.SetOptionString("sub-auto", "no");
        mpv.SetOptionString("hwdec", "no");

        TrySetOption(mpv, "config", "no");
        TrySetOption(mpv, "load-scripts", "no");
        TrySetOption(mpv, "ytdl", "no");
        TrySetOption(mpv, "terminal", "no");
        TrySetOption(mpv, "audio-display", "no");
        TrySetOption(mpv, "osd-level", "0");
        TrySetOption(mpv, "osd-bar", "no");
        TrySetOption(mpv, "hr-seek", "no");
        TrySetOption(mpv, "vd-lavc-fast", "yes");
        TrySetOption(mpv, "vd-lavc-skiploopfilter", "all");
        TrySetOption(mpv, "vd-lavc-threads", "2");
        TrySetOption(mpv, "sws-scaler", "fast-bilinear");
        TrySetOption(mpv, "sws-fast", "yes");
        TrySetOption(mpv, "video-timing-offset", "0");
        TrySetOption(mpv, "demuxer-readahead-secs", "0");
        TrySetOption(mpv, "demuxer-max-bytes", "4MiB");
        TrySetOption(mpv, "cache", "no");
        TrySetOption(mpv, "video-sync", "desync");
        TrySetOption(mpv, "untimed", "yes");
        TrySetOption(mpv, "keepaspect", "yes");

        mpv.FileLoaded += OnFileLoaded;
        mpv.PlaybackRestart += OnPlaybackRestart;
        mpv.EndFile += OnEndFile;

        mpv.Initialize();
        mpv.StartSoftwareRendering(_updateCallback);
        _mpv = mpv;
    }

    private static void TrySetOption(MpvContext mpv, string name, string value)
    {
        try { mpv.SetOptionString(name, value); }
        catch (MpvException) { }
    }

    private (int Width, int Height) ReadDisplayDimensions()
    {
        var dw = ReadIntProperty("video-out-params/dw");
        var dh = ReadIntProperty("video-out-params/dh");
        if (dw > 0 && dh > 0) return (dw, dh);

        dw = ReadIntProperty("dwidth");
        dh = ReadIntProperty("dheight");
        if (dw > 0 && dh > 0) return (dw, dh);

        dw = ReadIntProperty("width");
        dh = ReadIntProperty("height");
        if (dw > 0 && dh > 0) return (dw, dh);

        return (16, 9);
    }

    private int ReadIntProperty(string name)
    {
        try { return _mpv?.GetProperty<int>(name) ?? 0; }
        catch (MpvException) { return 0; }
    }

    private double ReadDoubleProperty(string name, double fallback)
    {
        try
        {
            var value = _mpv?.GetProperty<double>(name) ?? fallback;
            return double.IsFinite(value) && value > 0 ? value : fallback;
        }
        catch (MpvException)
        {
            return fallback;
        }
    }

    private void EnsureAlignedBuffer(int requiredBytes)
    {
        if (_alignedBuffer != null && _alignedBufferBytes >= requiredBytes) return;
        if (_alignedBuffer != null)
            NativeMemory.AlignedFree(_alignedBuffer);
        _alignedBuffer = (byte*)NativeMemory.AlignedAlloc((nuint)requiredBytes, 64);
        _alignedBufferBytes = requiredBytes;
    }

    private void OnRenderUpdate() => _renderUpdateEvent.Set();

    private void OnFileLoaded(object? sender, EventArgs e) => _fileLoadedEvent.Set();

    private void OnPlaybackRestart(object? sender, EventArgs e) => _playbackRestartEvent.Set();

    private void OnEndFile(object? sender, MpvEndFileEventArgs e)
    {
        if (e.Reason == MpvEndFileReason.Error)
            _endFileErrorEvent.Set();
    }
}

/// <summary>
/// Manages a dedicated background worker thread for demand-driven timeline thumbnail extraction
/// with preemption on pointer movement and automatic idle resource release.
/// </summary>
internal sealed class TimelinePreviewService : IDisposable
{
    private static readonly TimeSpan IdleReleaseDelay = TimeSpan.FromSeconds(45);
    private const double ExactSeekIntervalThresholdSeconds = 3.0;

    private readonly object _sync = new();
    private readonly AutoResetEvent _wakeupEvent = new(false);

    private Thread? _workerThread;
    private string? _videoPath;
    private long _generation;
    private double _durationSeconds;
    private IReadOnlyList<TimelinePreviewSample> _desiredSamples = Array.Empty<TimelinePreviewSample>();
    private HashSet<long> _completedOrCachedIndexes = [];
    private CancellationTokenSource _workCts = new();
    private bool _warmUpRequested;
    private bool _unloadRequested;
    private bool _disposed;

    public event Action<long, long, TimelinePreviewImage>? FrameReady;
    public event Action<long, Exception>? ExtractionFailed;

    public void WarmUp(string videoPath, long generation)
    {
        if (string.IsNullOrWhiteSpace(videoPath)) return;
        lock (_sync)
        {
            if (_disposed) return;
            EnsureWorkerStartedLocked();
            _videoPath = videoPath;
            _generation = generation;
            _unloadRequested = false;
            _warmUpRequested = true;
            _wakeupEvent.Set();
        }
    }

    public void UpdateTarget(
        string videoPath,
        long generation,
        IReadOnlyList<TimelinePreviewSample> capturePlan,
        double durationSeconds,
        IEnumerable<long> alreadyCachedIndexes)
    {
        ArgumentNullException.ThrowIfNull(capturePlan);
        ArgumentNullException.ThrowIfNull(alreadyCachedIndexes);
        if (string.IsNullOrWhiteSpace(videoPath)) return;

        lock (_sync)
        {
            if (_disposed) return;
            EnsureWorkerStartedLocked();
            if (!string.Equals(_videoPath, videoPath, StringComparison.OrdinalIgnoreCase) || _generation != generation)
            {
                _completedOrCachedIndexes.Clear();
            }
            foreach (var index in alreadyCachedIndexes)
                _completedOrCachedIndexes.Add(index);

            _videoPath = videoPath;
            _generation = generation;
            _durationSeconds = durationSeconds;
            _desiredSamples = capturePlan;
            _unloadRequested = false;
            _warmUpRequested = true;
            _wakeupEvent.Set();
        }
    }

    public void MarkEvicted(long generation, IEnumerable<long> evictedIndexes)
    {
        ArgumentNullException.ThrowIfNull(evictedIndexes);
        lock (_sync)
        {
            if (_disposed || _generation != generation) return;
            foreach (var index in evictedIndexes)
                _completedOrCachedIndexes.Remove(index);
        }
    }

    public void PauseWork()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _desiredSamples = Array.Empty<TimelinePreviewSample>();
            _warmUpRequested = false;
        }
    }

    public void Reset(long newGeneration)
    {
        CancellationTokenSource previousCts;
        lock (_sync)
        {
            if (_disposed) return;
            _generation = newGeneration;
            _videoPath = null;
            _durationSeconds = 0;
            _desiredSamples = Array.Empty<TimelinePreviewSample>();
            _completedOrCachedIndexes.Clear();
            _warmUpRequested = false;
            _unloadRequested = true;
            previousCts = _workCts;
            _workCts = new CancellationTokenSource();
            _wakeupEvent.Set();
        }
        try { previousCts.Cancel(); }
        catch (ObjectDisposedException) { }
        previousCts.Dispose();
    }

    public void Dispose()
    {
        Thread? worker;
        CancellationTokenSource cts;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _desiredSamples = Array.Empty<TimelinePreviewSample>();
            _warmUpRequested = false;
            worker = _workerThread;
            _workerThread = null;
            cts = _workCts;
            _wakeupEvent.Set();
        }

        try { cts.Cancel(); }
        catch (ObjectDisposedException) { }

        if (worker is not null && worker.IsAlive)
            worker.Join(TimeSpan.FromSeconds(2));

        cts.Dispose();
        _wakeupEvent.Dispose();
    }

    private void EnsureWorkerStartedLocked()
    {
        if (_workerThread is not null) return;
        _workerThread = new Thread(WorkerLoop)
        {
            IsBackground = true,
            Name = "Pantheon-TimelinePreview"
        };
        _workerThread.Start();
    }

    private void WorkerLoop()
    {
        TimelinePreviewExtractor? extractor = null;
        try
        {
            while (true)
            {
                string? videoPath;
                long generation;
                double durationSeconds;
                TimelinePreviewSample? nextSample = null;
                CancellationToken ct;
                bool shouldUnload;
                bool hasWork;

                lock (_sync)
                {
                    if (_disposed) break;
                    videoPath = _videoPath;
                    generation = _generation;
                    durationSeconds = _durationSeconds;
                    ct = _workCts.Token;
                    shouldUnload = _unloadRequested;
                    _unloadRequested = false;

                    if (videoPath is not null)
                    {
                        foreach (var sample in _desiredSamples)
                        {
                            if (!_completedOrCachedIndexes.Contains(sample.Index))
                            {
                                nextSample = sample;
                                break;
                            }
                        }
                    }

                    hasWork = shouldUnload || nextSample is not null || (_warmUpRequested && videoPath is not null);
                }

                if (!hasWork)
                {
                    var signaled = _wakeupEvent.WaitOne(IdleReleaseDelay);
                    if (!signaled)
                    {
                        extractor?.Dispose();
                        extractor = null;
                    }
                    continue;
                }

                if (shouldUnload)
                {
                    extractor?.UnloadVideo();
                    if (videoPath is null) continue;
                }

                if (videoPath is null) continue;

                try
                {
                    extractor ??= new TimelinePreviewExtractor();
                    extractor.EnsureVideoLoaded(videoPath, ct);

                    lock (_sync)
                    {
                        if (_generation == generation && string.Equals(_videoPath, videoPath, StringComparison.OrdinalIgnoreCase))
                            _warmUpRequested = false;
                    }

                    if (nextSample is not { } sample)
                        continue;

                    var exactSeek = TimelinePreviewSampling.GetInterval(durationSeconds) < ExactSeekIntervalThresholdSeconds;
                    var image = extractor.CaptureFrame(sample.PositionSeconds, exactSeek, ct);
                    if (ct.IsCancellationRequested) continue;

                    lock (_sync)
                    {
                        if (_disposed || _generation != generation) continue;
                        _completedOrCachedIndexes.Add(sample.Index);
                    }

                    if (image is { } captured)
                        FrameReady?.Invoke(generation, sample.Index, captured);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    // Reset or dispose requested; loop to pick up the new state.
                }
                catch (Exception exception)
                {
                    lock (_sync)
                    {
                        if (_generation == generation)
                        {
                            _desiredSamples = Array.Empty<TimelinePreviewSample>();
                            _warmUpRequested = false;
                        }
                    }
                    extractor?.Dispose();
                    extractor = null;
                    ExtractionFailed?.Invoke(generation, exception);
                }
            }
        }
        finally
        {
            extractor?.Dispose();
        }
    }
}
