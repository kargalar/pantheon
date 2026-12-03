using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using VideoPlayer.Core;

namespace VideoPlayer;

public readonly record struct QueueListItem(string Path, int Index)
{
    public string Name => System.IO.Path.GetFileName(Path);

    public int Position => Index + 1;
}

public sealed partial class MainWindow
{
    private const double MinimumWidthToPinQueue = 740;
    private const double MinimumPinnedVideoWidth = 380;
    private const double QueueDragThreshold = 5;
    private const double QueueScrollEdge = 24;
    private static readonly IBrush QueueListBorderBrush = Brush.Parse("#303030");
    private readonly DispatcherTimer _queueDragScrollTimer = new() { Interval = TimeSpan.FromMilliseconds(30) };
    private QueueListItem[] _visibleQueueItems = [];
    private string _queueSearch = string.Empty;
    private long _queueOrderRevision;
    private IPointer? _queueDragPointer;
    private Point _queueDragStart;
    private Point _queueDragPosition;
    private int _queueDragIndex = -1;
    private int _queueInsertionIndex = -1;
    private ScrollContentPresenter? _queueDragViewport;
    private bool _queueDragActive;

    private bool IsQueuePanelPinned => _queuePanelOpen && _queuePanelPinned && Bounds.Width >= MinimumWidthToPinQueue;

    private void InitializeQueuePanel()
    {
        QueueButton.Click += (_, _) => SetQueuePanelOpen(!_queuePanelOpen);
        QueueCloseButton.Click += (_, _) => SetQueuePanelOpen(false);
        QueuePanelPinButton.Click += (_, _) =>
        {
            _queuePanelPinned = !_queuePanelPinned;
            UpdateQueuePanel();
            UpdateResponsiveLayout();
        };
        QueueAddButton.Click += async (_, _) => await PickQueueVideosAsync();
        OpenPlaylistButton.Click += async (_, _) => await OpenPlaylistAsync();
        SavePlaylistButton.Click += async (_, _) => await SavePlaylistAsync();
        QueueSearchBox.TextChanged += (_, _) =>
        {
            var query = QueueSearchBox.Text?.Trim() ?? string.Empty;
            if (string.Equals(_queueSearch, query, StringComparison.OrdinalIgnoreCase)) return;
            _queueSearch = query;
            _queueItemsDirty = true;
            UpdateQueuePanel();
        };
        QueueItems.SelectionChanged += (_, _) => UpdateQueueActions();
        QueuePlayButton.Click += (_, _) => PlaySelectedQueueVideo();
        QueueMoveUpButton.Click += (_, _) => MoveSelectedQueueVideo(-1);
        QueueMoveDownButton.Click += (_, _) => MoveSelectedQueueVideo(1);
        QueueItems.AddHandler(PointerPressedEvent, OnQueuePointerPressed, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, OnQueuePointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, OnQueuePointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
        QueueItems.PointerCaptureLost += (_, e) =>
        {
            if (e.Source == QueueItems) ClearQueueDrag();
        };
        QueueItems.DoubleTapped += (_, e) =>
        {
            if (GetQueueRow(e.Source) is not { } row) return;
            PlayQueuedVideo(row.Index);
            e.Handled = true;
        };
        _queueDragScrollTimer.Tick += (_, _) => ScrollQueueDuringDrag();
    }

    private async Task PickQueueVideosAsync()
    {
        var files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = UiText.QueueAddVideos,
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType(UiText.VideoFiles) { Patterns = MediaPathRules.VideoFilePickerPatterns }]
        });
        AddVideosToQueue(MediaPathRules.ResolveExistingVideoPaths(files.Select(file => file.Path.LocalPath)));
    }

    private void AddVideosToQueue(IReadOnlyList<string> paths)
    {
        if (_timelineClosing || paths.Count == 0) return;
        if (_currentVideo is null)
        {
            LoadVideo(paths[0], afterLoad: () => AppendQueueVideos(paths.Skip(1)), scanSiblingVideos: false);
            return;
        }

        AppendQueueVideos(paths);
    }

    private void AppendQueueVideos(IEnumerable<string> paths)
    {
        var addedCount = QueueOrderRules.AppendUniquePaths(_queuedVideos,
            paths.Where(path => !PathsEqual(_currentVideo, path)));
        if (addedCount == 0) return;
        _queueItemsDirty = true;
        UpdateQueuePanel();
        ScheduleQueuePersistence();
    }

    private void SetQueuePanelOpen(bool open)
    {
        _queuePanelOpen = open;
        if (!open)
        {
            ClearQueueDrag();
            SetQueueDropHighlight(false);
            if (QueuePanel.IsKeyboardFocusWithin && HeaderBar.IsVisible) QueueButton.Focus();
        }
        UpdateQueuePanel();
        UpdateResponsiveLayout();
    }

    private void UpdateQueuePlacement()
    {
        var pinned = IsQueuePanelPinned;
        var panelSpan = pinned ? 1 : 2;
        const double gapBelowHeader = 18;
        var topMargin = gapBelowHeader + (_preferences.AutoHideHeader ? HeaderBarHeight : 0);
        QueuePanel.Margin = new Thickness(8, topMargin, 6, pinned ? 0 : 54);
        var reservedWidth = pinned ? MinimumPinnedVideoWidth + QueuePanel.Margin.Left + QueuePanel.Margin.Right : 24;
        QueuePanel.Width = Math.Clamp(Bounds.Width - reservedWidth, 0, QueuePanel.MaxWidth);
        RootPanel.ColumnDefinitions[1].Width = pinned ? GridLength.Auto : new GridLength(0);
        VideoFrame.SetValue(Grid.ColumnSpanProperty, panelSpan);
        BottomBar.SetValue(Grid.ColumnSpanProperty, panelSpan);
        QueuePanel.SetValue(Grid.ColumnProperty, pinned ? 1 : 0);
        QueuePanel.SetValue(Grid.ColumnSpanProperty, panelSpan);
        QueuePanelPinButton.IsEnabled = Bounds.Width >= MinimumWidthToPinQueue;
        TransitionPanelVisibility(QueuePanel, _queuePanelOpen, !pinned);
    }

    private void UpdateQueuePanel()
    {
        QueuePanelPinButton.Content = _queuePanelPinned ? "●" : "◇";
        var pinAction = _queuePanelPinned ? UiText.UnpinPanel : UiText.PinPanel;
        AutomationProperties.SetName(QueuePanelPinButton, pinAction);
        ToolTip.SetTip(QueuePanelPinButton, pinAction);
        QueueCurrentCard.IsVisible = _currentVideo is not null;
        QueueCurrentLabel.Text = Path.GetFileName(_currentVideo);
        ToolTip.SetTip(QueueCurrentCard, _currentVideo);
        SavePlaylistButton.IsEnabled = _currentVideo is not null || _queuedVideos.Count > 0;

        if (_queueItemsDirty)
        {
            ClearQueueDrag();
            var selectedRow = QueueItems.SelectedItem as QueueListItem?;
            var rows = _queuedVideos.Select((path, index) => new QueueListItem(path, index));
            if (_queueSearch.Length > 0)
                rows = rows.Where(row => row.Path.Contains(_queueSearch, StringComparison.OrdinalIgnoreCase));
            _visibleQueueItems = rows.ToArray();
            QueueItems.ItemsSource = _visibleQueueItems;
            if (selectedRow is { } row && row.Index < _queuedVideos.Count && _queuedVideos[row.Index] == row.Path)
                SelectQueueRow(row.Index, scrollIntoView: false);
            _queueItemsDirty = false;
        }

        QueueItemsCountLabel.Text = _queueSearch.Length > 0
            ? UiText.Format(UiText.QueueMatchCountFormat, _visibleQueueItems.Length, _queuedVideos.Count)
            : _queuedVideos.Count == 1 ? UiText.QueueItemCountSingular
            : UiText.Format(UiText.QueueItemCountFormat, _queuedVideos.Count);
        QueueEmptyNotice.Text = _queuedVideos.Count == 0 ? UiText.QueueIsEmpty : UiText.QueueNoMatches;
        QueueEmptyNotice.IsVisible = _visibleQueueItems.Length == 0;
        QueueItems.IsVisible = _visibleQueueItems.Length > 0;
        UpdateQueueActions();
        UpdateMediaControls();
    }

    private void UpdateQueueActions()
    {
        var selectedIndex = (QueueItems.SelectedItem as QueueListItem?)?.Index ?? -1;
        QueuePlayButton.IsEnabled = selectedIndex >= 0;
        QueueMoveUpButton.IsEnabled = selectedIndex > 0;
        QueueMoveDownButton.IsEnabled = selectedIndex >= 0 && selectedIndex < _queuedVideos.Count - 1;
    }

    private void SelectQueueRow(int queueIndex, bool scrollIntoView)
    {
        var visibleIndex = _queueSearch.Length == 0 ? queueIndex
            : Array.FindIndex(_visibleQueueItems, row => row.Index == queueIndex);
        if (visibleIndex < 0 || visibleIndex >= _visibleQueueItems.Length) return;
        QueueItems.SelectedIndex = visibleIndex;
        if (scrollIntoView) QueueItems.ScrollIntoView(visibleIndex);
    }

    private void PlaySelectedQueueVideo()
    {
        if (QueueItems.SelectedItem is QueueListItem row) PlayQueuedVideo(row.Index);
    }

    private void PlayQueuedVideo(int index)
    {
        if (index < 0 || index >= _queuedVideos.Count) return;
        var path = _queuedVideos[index];
        if (!IsAvailableVideo(path))
        {
            _ = ShowMessageAsync(UiText.CouldNotOpenVideo, UiText.QueueUnavailableVideo);
            return;
        }

        var revision = _queueOrderRevision;
        LoadVideo(path, preserveQueue: true, prepareQueue: () =>
        {
            // A playlist may contain the same path more than once.
            if (revision != _queueOrderRevision || index >= _queuedVideos.Count || _queuedVideos[index] != path)
                return false;
            QueueItems.SelectedIndex = -1;
            _queuedVideos.RemoveAt(index);
            RememberCurrentMedia(path);
            _queueItemsDirty = true;
            return true;
        });
    }

    private void RemoveQueuedVideo(int index)
    {
        if (index < 0 || index >= _queuedVideos.Count) return;
        var selectedRow = QueueItems.SelectedItem as QueueListItem?;
        var visibleIndex = QueueItems.SelectedIndex;
        QueueItems.SelectedIndex = -1;
        _queuedVideos.RemoveAt(index);
        OnQueueOrderEdited();
        if (selectedRow is { } row && row.Index != index)
            SelectQueueRow(row.Index > index ? row.Index - 1 : row.Index, scrollIntoView: false);
        else if (_visibleQueueItems.Length > 0 && visibleIndex >= 0)
            QueueItems.SelectedIndex = Math.Min(visibleIndex, _visibleQueueItems.Length - 1);
    }

    private void MoveSelectedQueueVideo(int offset)
    {
        if (QueueItems.SelectedItem is QueueListItem row)
            ReorderQueuedVideo(row.Index, row.Index + offset);
    }

    private void ReorderQueuedVideo(int index, int destination)
    {
        if (!QueueOrderRules.Move(_queuedVideos, index, destination)) return;
        QueueItems.SelectedIndex = -1;
        OnQueueOrderEdited();
        SelectQueueRow(destination, scrollIntoView: true);
    }

    private void OnQueueOrderEdited()
    {
        _queueOrderRevision++;
        _queueItemsDirty = true;
        UpdateQueuePanel();
        ScheduleQueuePersistence();
    }

    private void OnQueueRemoveClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: int index }) RemoveQueuedVideo(index);
        e.Handled = true;
    }

    private bool HandleQueueKey(KeyEventArgs e)
    {
        if (!_queuePanelOpen || e.Source is not Visual source || !QueuePanel.IsVisualAncestorOf(source))
            return false;

        if (e.Key == Key.Escape && e.KeyModifiers == KeyModifiers.None)
        {
            if (_queueDragActive) ClearQueueDrag();
            else if (QueueSearchBox.IsFocused && !string.IsNullOrEmpty(QueueSearchBox.Text)) QueueSearchBox.Clear();
            else SetQueuePanelOpen(false);
            return true;
        }

        if (QueueSearchBox.IsFocused && e.Key == Key.Down && e.KeyModifiers == KeyModifiers.None && _visibleQueueItems.Length > 0)
        {
            if (QueueItems.SelectedIndex < 0) QueueItems.SelectedIndex = 0;
            QueueItems.Focus();
            return true;
        }

        if (source != QueueItems && !QueueItems.IsVisualAncestorOf(source)) return false;
        switch (e.Key, e.KeyModifiers)
        {
            case (Key.Enter, KeyModifiers.None):
                PlaySelectedQueueVideo();
                return true;
            case (Key.Delete, KeyModifiers.None):
                if (QueueItems.SelectedItem is QueueListItem row) RemoveQueuedVideo(row.Index);
                return true;
            case (Key.Up, KeyModifiers.Alt):
                MoveSelectedQueueVideo(-1);
                return true;
            case (Key.Down, KeyModifiers.Alt):
                MoveSelectedQueueVideo(1);
                return true;
            default:
                return false;
        }
    }

    private bool IsQueuePanelDrop(DragEventArgs e) =>
        _queuePanelOpen && new Rect(QueuePanel.Bounds.Size).Contains(e.GetPosition(QueuePanel));

    private void SetQueueDropHighlight(bool active) =>
        QueueListFrame.BorderBrush = active ? QueueInsertionMarker.Background : QueueListBorderBrush;

    private QueueListItem? GetQueueRow(object? source)
    {
        for (var visual = source as Visual; visual is not null && visual != QueueItems; visual = visual.GetVisualParent())
        {
            if (visual is Button) return null;
            if (visual is ListBoxItem { DataContext: QueueListItem row }) return row;
        }
        return null;
    }

    private void OnQueuePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (_queueDragPointer is not null) ClearQueueDrag();
        if (_queueSearch.Length > 0 || _queuedVideos.Count < 2 || e.KeyModifiers != KeyModifiers.None
            || !e.GetCurrentPoint(QueueItems).Properties.IsLeftButtonPressed
            || GetQueueRow(e.Source) is not { } row) return;
        _queueDragPointer = e.Pointer;
        _queueDragIndex = row.Index;
        _queueDragStart = e.GetPosition(QueueItems);
    }

    private void OnQueuePointerMoved(object? sender, PointerEventArgs e)
    {
        if (e.Pointer != _queueDragPointer) return;
        if (!e.GetCurrentPoint(QueueItems).Properties.IsLeftButtonPressed)
        {
            ClearQueueDrag();
            return;
        }

        _queueDragPosition = e.GetPosition(QueueItems);
        if (!_queueDragActive)
        {
            if (Math.Abs(_queueDragPosition.Y - _queueDragStart.Y) < QueueDragThreshold) return;
            _queueDragViewport = QueueItems.GetVisualDescendants().OfType<ScrollContentPresenter>().FirstOrDefault();
            if (_queueDragViewport is null) return;
            _queueDragActive = true;
            e.Pointer.Capture(QueueItems);
            _queueDragScrollTimer.Start();
        }

        UpdateQueueInsertionMarker();
        e.Handled = true;
    }

    private void OnQueuePointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.Pointer != _queueDragPointer || e.InitialPressMouseButton != MouseButton.Left) return;
        if (_queueDragActive)
        {
            _queueDragPosition = e.GetPosition(QueueItems);
            UpdateQueueInsertionMarker();
        }
        var source = _queueDragIndex;
        var insertion = _queueInsertionIndex;
        var wasDragging = _queueDragActive;
        ClearQueueDrag();
        if (!wasDragging) return;
        e.Handled = true;
        if (insertion >= 0)
            ReorderQueuedVideo(source, insertion > source ? insertion - 1 : insertion);
    }

    private void ScrollQueueDuringDrag()
    {
        if (_queueDragViewport?.TranslatePoint(default, QueueItems) is not { } viewport
            || QueueItems.Scroll is not ScrollViewer scroll) return;
        if (_queueDragPosition.X >= 0 && _queueDragPosition.X <= QueueItems.Bounds.Width)
        {
            var y = _queueDragPosition.Y - viewport.Y;
            var height = _queueDragViewport.Bounds.Height;
            var step = Math.Clamp(y + QueueScrollEdge - height, 0, QueueScrollEdge)
                - Math.Clamp(QueueScrollEdge - y, 0, QueueScrollEdge);
            if (step != 0)
                scroll.Offset = new Vector(scroll.Offset.X, scroll.Offset.Y + step * 0.7);
        }
        UpdateQueueInsertionMarker();
    }

    private void UpdateQueueInsertionMarker()
    {
        _queueInsertionIndex = -1;
        if (_queueDragViewport?.TranslatePoint(default, QueueItems) is not { } viewport
            || _queueDragPosition.X < 0 || _queueDragPosition.X > QueueItems.Bounds.Width
            || _queueDragViewport.Bounds.Height < QueueInsertionMarker.Height)
        {
            QueueInsertionMarker.IsVisible = false;
            return;
        }

        var bottom = viewport.Y + _queueDragViewport.Bounds.Height;
        var y = Math.Clamp(_queueDragPosition.Y, viewport.Y, bottom);
        var markerY = viewport.Y;
        foreach (var container in QueueItems.GetRealizedContainers())
        {
            if (container.DataContext is not QueueListItem row || container.TranslatePoint(default, QueueItems) is not { } top)
                continue;
            var rowBottom = top.Y + container.Bounds.Height;
            if (rowBottom <= viewport.Y || top.Y >= bottom) continue;
            if (y < top.Y + container.Bounds.Height / 2)
            {
                _queueInsertionIndex = row.Index;
                markerY = top.Y;
                break;
            }
            _queueInsertionIndex = row.Index + 1;
            markerY = rowBottom;
        }

        if (_queueInsertionIndex < 0 || QueueInsertionMarker.Parent is not Canvas markerLayer
            || QueueItems.TranslatePoint(new Point(viewport.X, Math.Clamp(markerY, viewport.Y, bottom - QueueInsertionMarker.Height)), markerLayer) is not { } marker)
        {
            QueueInsertionMarker.IsVisible = false;
            return;
        }
        QueueInsertionMarker.Width = _queueDragViewport.Bounds.Width;
        Canvas.SetLeft(QueueInsertionMarker, marker.X);
        Canvas.SetTop(QueueInsertionMarker, marker.Y);
        QueueInsertionMarker.IsVisible = true;
    }

    private void ClearQueueDrag()
    {
        var pointer = _queueDragPointer;
        _queueDragPointer = null;
        _queueDragIndex = -1;
        _queueInsertionIndex = -1;
        _queueDragActive = false;
        _queueDragViewport = null;
        _queueDragScrollTimer.Stop();
        QueueInsertionMarker.IsVisible = false;
        if (pointer?.Captured == QueueItems) pointer.Capture(null);
    }
}
