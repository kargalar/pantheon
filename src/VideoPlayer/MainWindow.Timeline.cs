using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using HanumanInstitute.LibMpv;
using VideoPlayer.Core;

namespace VideoPlayer;

public sealed class TimelinePreviewFrame : INotifyPropertyChanged
{
    private Bitmap? _bitmap;
    private string _label = string.Empty;
    private bool _isCenter;

    public long SampleIndex { get; set; }

    public Bitmap? Bitmap
    {
        get => _bitmap;
        set
        {
            if (ReferenceEquals(_bitmap, value)) return;
            _bitmap = value;
            OnPropertyChanged();
        }
    }

    public string Label
    {
        get => _label;
        set
        {
            if (string.Equals(_label, value, StringComparison.Ordinal)) return;
            _label = value;
            OnPropertyChanged();
        }
    }

    public bool IsCenter
    {
        get => _isCenter;
        set
        {
            if (_isCenter == value) return;
            _isCenter = value;
            OnPropertyChanged();
        }
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(propertyName));
}

public sealed partial class MainWindow
{
    private sealed record ChapterTimelineMarker(double StartTime, string Title);

    private static readonly SolidColorBrush ChapterMarkerBrush = new(Color.Parse("#FFF0B3"));
    private const string SeekSliderHelpText = UiText.DragToSeekHoldAndPullUpwardFor;
    private const double ChapterMarkerTooltipDistance = 10;
    private static readonly TimeSpan SeekInterval = TimeSpan.FromMilliseconds(50);
    private const double PreviewRevealDistance = 32;
    private const double PreviewHideDistance = 12;
    private const double PreviewPanelMaxWidth = 1380;
    private const double PreviewCardMaxWidth = 156;
    private const int MaxPreviewCacheFrames = 160;
    private const int PreviewPrefetchCount = 4;

    private readonly DispatcherTimer _seekTimer = new() { Interval = SeekInterval };
    private readonly Dictionary<long, Bitmap> _previewCache = [];
    private readonly ObservableCollection<TimelinePreviewFrame> _previewFrames = [];
    private readonly TimelinePreviewService _previewService = new();
    private IReadOnlyList<ChapterTimelineMarker> _chapterTimelineMarkers = Array.Empty<ChapterTimelineMarker>();
    private IPointer? _seekPointer;
    private bool _updatingTimeline;
    private bool _timelineClosing;
    private bool _resumeAfterSeek;
    private bool _seekPending;
    private bool _previewFailed;
    private double _seekDuration;
    private double _seekTarget;
    private double _lastSeekTarget = double.NaN;
    private int _lastDragDirection;
    private long _previewCacheGeneration;
    private long? _lastRequestedPreviewCenter;
    private int _lastRequestedDragDirection;
    private DateTime _lastSeek = DateTime.MinValue;

    private void InitializeTimeline()
    {
        SeekPreviewItems.ItemsSource = _previewFrames;
        _previewService.FrameReady += OnPreviewFrameReady;
        _previewService.ExtractionFailed += OnPreviewExtractionFailed;
        ChapterMarkers.SizeChanged += (_, _) => RenderChapterMarkers();
        // Slider's Thumb handles pointer events. Own the gesture in the tunnel,
        // including capture, so dragging outside the bar still seeks and releases.
        SeekSlider.AddHandler(PointerPressedEvent, OnTimelinePressed, RoutingStrategies.Tunnel, true);
        SeekSlider.AddHandler(PointerMovedEvent, OnTimelineMoved, RoutingStrategies.Tunnel, true);
        SeekSlider.AddHandler(PointerReleasedEvent, OnTimelineReleased, RoutingStrategies.Tunnel, true);
        SeekSlider.PointerCaptureLost += (_, _) => EndTimelineDrag();
        SeekSlider.ValueChanged += (_, e) =>
        {
            if (_updatingTimeline || _isDraggingSeek || _currentVideo is null ||
                _videoLoadPending || _endOfFileHandled || _videoDuration <= 0) return;
            ResetDiscreteSeekBurst();
            _pendingResume = null;
            _pendingResumeStartPositionSeconds = null;
            _pendingResumeTargetPositionSeconds = null;
            var duration = Player.GetProperty<double>("duration");
            if (duration > 0)
            {
                var targetPosition = TimelinePosition.SecondsFromPercent(e.NewValue, duration);
                Player.Seek(targetPosition, SeekOption.Absolute | SeekOption.Keyframes).Invoke();
                ShowBottomTemporarily();
            }
        };
        _seekTimer.Tick += (_, _) => RefreshTimelineDrag();
    }

    private void SetTimelineChapters(IReadOnlyList<ChapterTimelineMarker> chapters)
    {
        _chapterTimelineMarkers = chapters;
        RenderChapterMarkers();
    }

    private void RenderChapterMarkers()
    {
        ChapterMarkers.Children.Clear();
        var duration = _videoDuration;
        var width = ChapterMarkers.Bounds.Width;
        var height = ChapterMarkers.Bounds.Height;
        if (!double.IsFinite(duration) || duration <= 0 || width <= 0 || height <= 0) return;

        foreach (var chapter in _chapterTimelineMarkers)
        {
            if (!double.IsFinite(chapter.StartTime) || chapter.StartTime < 0 || chapter.StartTime > duration) continue;
            var markerLine = new Border
            {
                Width = 2,
                Height = Math.Min(12, height),
                CornerRadius = new CornerRadius(1),
                Background = ChapterMarkerBrush,
                Opacity = 0.9
            };
            var marker = new Border
            {
                Width = 12,
                Height = height,
                Background = Brushes.Transparent,
                Child = markerLine
            };
            Canvas.SetLeft(marker, Math.Clamp(chapter.StartTime / duration * width - marker.Width / 2, 0, width - marker.Width));
            Canvas.SetTop(marker, 0);
            ChapterMarkers.Children.Add(marker);
        }
    }

    private void OnTimelinePressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.None || _currentVideo is null || _videoLoadPending ||
            _endOfFileHandled || _videoDuration <= 0 || !e.GetCurrentPoint(SeekSlider).Properties.IsLeftButtonPressed) return;
        ResetDiscreteSeekBurst();
        _seekDuration = Player.GetProperty<double>("duration");
        if (!double.IsFinite(_seekDuration) || _seekDuration <= 0) return;
        _pendingResume = null;
        _pendingResumeStartPositionSeconds = null;
        _pendingResumeTargetPositionSeconds = null;
        _resumeAfterSeek = !Player.GetProperty<bool>("pause");
        _isDraggingSeek = true;
        UpdatePlaybackPollingInterval();
        _lastSeek = DateTime.MinValue;
        _lastSeekTarget = double.NaN;
        _lastDragDirection = 0;
        _lastRequestedPreviewCenter = null;
        _lastRequestedDragDirection = 0;
        _previewFailed = false;
        _seekPointer = e.Pointer;
        Player.SetProperty("pause", true);
        e.Pointer.Capture(SeekSlider);
        UpdateControlVisibility();
        _previewService.WarmUp(_currentVideo, _previewCacheGeneration);
        UpdateTimelineTarget(e.GetPosition(SeekSlider));
        RefreshTimelineDrag();
        _seekTimer.Start();
        e.Handled = true;
    }

    private void OnTimelineMoved(object? sender, PointerEventArgs e)
    {
        UpdateChapterTooltip(e.GetPosition(SeekSlider));
        if (!_isDraggingSeek || e.Pointer != _seekPointer) return;
        UpdateTimelineTarget(e.GetPosition(SeekSlider));
        e.Handled = true;
    }

    private void UpdateChapterTooltip(Point position)
    {
        var duration = _videoDuration;
        var width = SeekSlider.Bounds.Width;
        var nearestChapter = duration > 0 && width > 0
            ? _chapterTimelineMarkers
                .Select(chapter => new
                {
                    chapter.Title,
                    Distance = Math.Abs(chapter.StartTime / duration * width - position.X)
                })
                .MinBy(chapter => chapter.Distance)
            : null;

        var tooltip = nearestChapter is not null && nearestChapter.Distance <= ChapterMarkerTooltipDistance
            ? nearestChapter.Title
            : SeekSliderHelpText;
        ToolTip.SetTip(SeekSlider, tooltip);
    }

    private void OnTimelineReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isDraggingSeek || e.Pointer != _seekPointer) return;
        UpdateTimelineTarget(e.GetPosition(SeekSlider));
        EndTimelineDrag();
        e.Handled = true;
    }

    private void UpdateTimelineTarget(Point position)
    {
        var percent = TimelinePosition.PercentFromPointer(position.X, SeekSlider.Bounds.Width);
        var nextTarget = TimelinePosition.SecondsFromPercent(percent, _seekDuration);
        if (double.IsFinite(_lastSeekTarget))
        {
            var delta = nextTarget - _lastSeekTarget;
            if (Math.Abs(delta) >= 0.05)
                _lastDragDirection = Math.Sign(delta);
        }
        _lastSeekTarget = nextTarget;
        _seekTarget = nextTarget;

        _updatingTimeline = true;
        SeekSlider.Value = percent;
        _updatingTimeline = false;
        _seekPending = true;

        var wasVisible = SeekPreviewPanel.IsVisible;
        var showPreview = position.Y < -(wasVisible ? PreviewHideDistance : PreviewRevealDistance);
        SeekPreviewPanel.IsVisible = showPreview;

        if (!showPreview)
        {
            if (wasVisible)
            {
                _previewService.PauseWork();
                _lastRequestedPreviewCenter = null;
                ClearSeekPreview();
            }
            return;
        }

        Span<TimelinePreviewSample> sampleBuffer = stackalloc TimelinePreviewSample[TimelinePreviewSampling.VisibleSampleCount];
        var sampleCount = TimelinePreviewSampling.FillSamples(_seekTarget, _seekDuration, sampleBuffer);
        if (sampleCount == 0) return;

        var samples = sampleBuffer[..sampleCount];
        var centerIndex = TimelinePreviewSampling.GetClosestSample(samples, _seekTarget).Index;

        PositionSeekPreviewPanel(position, sampleCount);
        SyncPreviewSlots(samples, centerIndex);
        UpdatePreviewStatusText();

        if (!_previewFailed && _currentVideo is not null &&
            (!wasVisible || _lastRequestedPreviewCenter != centerIndex || _lastRequestedDragDirection != _lastDragDirection))
        {
            _lastRequestedPreviewCenter = centerIndex;
            _lastRequestedDragDirection = _lastDragDirection;
            var plan = TimelinePreviewCacheRules.BuildCapturePlan(
                samples.ToArray(), centerIndex, _seekDuration, _lastDragDirection, PreviewPrefetchCount);
            _previewService.UpdateTarget(_currentVideo, _previewCacheGeneration, plan, _seekDuration, _previewCache.Keys);
        }
    }

    private void PositionSeekPreviewPanel(Point sliderPointerPosition, int sampleCount)
    {
        var rootWidth = Math.Max(320, RootPanel.Bounds.Width);
        var maxPanelWidth = Math.Min(PreviewPanelMaxWidth, Math.Max(320, rootWidth - 24));
        var desiredPanelWidth = Math.Min(maxPanelWidth, sampleCount * PreviewCardMaxWidth + 24);
        var pointerRootX = SeekSlider.TranslatePoint(sliderPointerPosition, RootPanel)?.X ?? sliderPointerPosition.X;
        var maxLeft = Math.Max(12, rootWidth - desiredPanelWidth - 12);
        var left = Math.Clamp(pointerRootX - desiredPanelWidth / 2.0, 12, maxLeft);
        var bottomMargin = _preferences.AutoHideBottom
            ? Math.Max(BottomBar.Bounds.Height, 44) + 12
            : 10;

        SeekPreviewPanel.Width = desiredPanelWidth;
        SeekPreviewPanel.Margin = new Thickness(left, 0, 0, bottomMargin);
    }

    private void SyncPreviewSlots(ReadOnlySpan<TimelinePreviewSample> samples, long centerIndex)
    {
        while (_previewFrames.Count < samples.Length)
            _previewFrames.Add(new TimelinePreviewFrame());
        while (_previewFrames.Count > samples.Length)
            _previewFrames.RemoveAt(_previewFrames.Count - 1);

        for (var i = 0; i < samples.Length; i++)
        {
            var sample = samples[i];
            var isCenter = sample.Index == centerIndex;
            var slot = _previewFrames[i];
            slot.SampleIndex = sample.Index;
            slot.IsCenter = isCenter;
            slot.Label = FormatPreviewTimestamp(isCenter ? _seekTarget : sample.PositionSeconds);
            slot.Bitmap = _previewCache.TryGetValue(sample.Index, out var bitmap) ? bitmap : null;
        }
    }

    private void UpdatePreviewStatusText()
    {
        if (_previewFailed)
        {
            SeekPreviewTime.Text = UiText.FramePreviewIsUnavailable;
            return;
        }

        var loadedCount = 0;
        for (var i = 0; i < _previewFrames.Count; i++)
        {
            if (_previewFrames[i].Bitmap is not null) loadedCount++;
        }

        SeekPreviewTime.Text = _previewFrames.Count > 0 && loadedCount == _previewFrames.Count
            ? UiText.PreviousAndNextFramesSpacingAdaptsToThe
            : UiText.LoadingNearbyFrames;
    }

    private void RefreshTimelineDrag()
    {
        if (!_isDraggingSeek || _timelineClosing) return;
        if (_seekPending && DateTime.UtcNow - _lastSeek >= SeekInterval)
        {
            Player.Seek(_seekTarget, SeekOption.Absolute | SeekOption.Keyframes).Invoke();
            _lastSeek = DateTime.UtcNow;
            _seekPending = false;
        }
    }

    private void OnPreviewFrameReady(long generation, long sampleIndex, TimelinePreviewImage image)
    {
        Dispatcher.UIThread.Post(() => ApplyPreviewFrame(generation, sampleIndex, image), DispatcherPriority.Render);
    }

    private void OnPreviewExtractionFailed(long generation, Exception exception)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_timelineClosing || generation != _previewCacheGeneration) return;
            _previewFailed = true;
            SeekPreviewTime.Text = UiText.FramePreviewIsUnavailable;
            AppLogger.Error("Timeline frame strip preview failed", exception);
        }, DispatcherPriority.Normal);
    }

    private void ApplyPreviewFrame(long generation, long sampleIndex, TimelinePreviewImage image)
    {
        if (_timelineClosing || generation != _previewCacheGeneration) return;

        var bitmap = CreateBitmapFromBgra(image);
        _previewCache.TryGetValue(sampleIndex, out var previousBitmap);
        _previewCache[sampleIndex] = bitmap;

        if (SeekPreviewPanel.IsVisible)
        {
            for (var i = 0; i < _previewFrames.Count; i++)
            {
                var slot = _previewFrames[i];
                if (slot.SampleIndex == sampleIndex)
                    slot.Bitmap = bitmap;
            }
            UpdatePreviewStatusText();
        }

        if (previousBitmap is not null && !ReferenceEquals(previousBitmap, bitmap))
            previousBitmap.Dispose();

        if (_previewCache.Count > MaxPreviewCacheFrames)
        {
            var centerIndex = _lastRequestedPreviewCenter ?? sampleIndex;
            TrimPreviewCache(centerIndex);
        }
    }

    private static WriteableBitmap CreateBitmapFromBgra(TimelinePreviewImage image)
    {
        var bitmap = new WriteableBitmap(
            new PixelSize(image.Width, image.Height),
            new Vector(96, 96),
            PixelFormats.Bgra8888,
            AlphaFormat.Opaque);
        using var framebuffer = bitmap.Lock();
        var stride = checked(image.Width * 4);
        for (var row = 0; row < image.Height; row++)
            Marshal.Copy(image.BgraPixels, row * stride, framebuffer.Address + row * framebuffer.RowBytes, stride);
        return bitmap;
    }

    private static string FormatPreviewTimestamp(double seconds)
        => MediaTimeFormatter.FormatPreviewTime(seconds);

    private void TrimPreviewCache(long centerIndex)
    {
        if (_previewCache.Count <= MaxPreviewCacheFrames) return;

        HashSet<long>? protectedIndexes = null;
        if (_previewFrames.Count > 0)
        {
            protectedIndexes = new HashSet<long>(_previewFrames.Count);
            for (var i = 0; i < _previewFrames.Count; i++)
                protectedIndexes.Add(_previewFrames[i].SampleIndex);
        }

        var toEvict = TimelinePreviewCacheRules.GetIndexesToEvict(
            _previewCache.Keys, centerIndex, MaxPreviewCacheFrames, protectedIndexes);
        if (toEvict.Count == 0) return;

        for (var i = 0; i < toEvict.Count; i++)
        {
            var key = toEvict[i];
            if (_previewCache.Remove(key, out var bitmap))
                bitmap.Dispose();
        }
        _previewService.MarkEvicted(_previewCacheGeneration, toEvict);
    }

    private void ResetPreviewCache()
    {
        _previewCacheGeneration++;
        _previewFailed = false;
        _lastRequestedPreviewCenter = null;
        _previewService.Reset(_previewCacheGeneration);
        _previewFrames.Clear();
        foreach (var bitmap in _previewCache.Values) bitmap.Dispose();
        _previewCache.Clear();
        SeekPreviewTime.Text = UiText.LoadingNearbyFrames;
    }

    private void EndTimelineDrag()
    {
        if (!_isDraggingSeek) return;
        ResetDiscreteSeekBurst();
        _isDraggingSeek = false;
        _seekTimer.Stop();
        _previewService.PauseWork();
        _lastRequestedPreviewCenter = null;
        _seekPointer?.Capture(null);
        _seekPointer = null;
        SeekPreviewPanel.IsVisible = false;
        ClearSeekPreview();
        TrimPreviewCacheAroundPosition(_seekTarget);
        if (!_timelineClosing && !_endOfFileHandled)
        {
            Player.Seek(_seekTarget, SeekOption.Absolute | SeekOption.Exact).Invoke();
            ShowBottomTemporarily();
            Player.SetProperty("pause", !_resumeAfterSeek);
            _isPlaying = _resumeAfterSeek;
            PlayButton.Content = _isPlaying ? "Ⅱ" : "▶";
            UpdatePlaybackPollingInterval();
            UpdateControlVisibility();
        }
    }

    private void TrimPreviewCacheAroundPosition(double positionSeconds)
    {
        if (_previewCache.Count <= MaxPreviewCacheFrames) return;
        var samples = TimelinePreviewSampling.GetSamples(positionSeconds, _seekDuration);
        if (samples.Count == 0) return;
        var centerIndex = TimelinePreviewSampling.GetClosestSample(samples, positionSeconds).Index;
        TrimPreviewCache(centerIndex);
    }

    private void ClearSeekPreview()
    {
        for (var i = 0; i < _previewFrames.Count; i++)
            _previewFrames[i].Bitmap = null;
        _previewFrames.Clear();
        SeekPreviewTime.Text = UiText.LoadingNearbyFrames;
    }

    private void DisposePreviewService()
    {
        _previewService.FrameReady -= OnPreviewFrameReady;
        _previewService.ExtractionFailed -= OnPreviewExtractionFailed;
        _previewService.Dispose();
    }
}
