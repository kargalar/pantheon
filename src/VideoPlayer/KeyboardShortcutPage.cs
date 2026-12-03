using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using VideoPlayer.Core;

namespace VideoPlayer;

internal sealed class KeyboardShortcutPage : Grid
{
    private static readonly IBrush Surface = Brush.Parse("#191919");
    private static readonly IBrush Outline = Brush.Parse("#313131");
    private static readonly IBrush PrimaryText = Brush.Parse("#F2F2F2");
    private static readonly IBrush SecondaryText = Brush.Parse("#A9A9A9");
    private static readonly IBrush Accent = Brush.Parse("#FF9288");
    private static readonly IBrush AccentSurface = Brush.Parse("#382020");

    private static readonly (string Title, (string Action, string Label)[] Items)[] Groups =
    [
        (UiText.Playback, [
            (ShortcutDefaults.TogglePlayback, UiText.PlayPause),
            (ShortcutDefaults.SeekBackward, UiText.SeekBackward5Seconds),
            (ShortcutDefaults.SeekForward, UiText.SeekForward5Seconds),
            (ShortcutDefaults.PreviousFrame, UiText.PreviousFrame),
            (ShortcutDefaults.NextFrame, UiText.NextFrame),
            (ShortcutDefaults.PreviousChapter, UiText.PreviousChapter),
            (ShortcutDefaults.NextChapter, UiText.NextChapter),
            (ShortcutDefaults.SpeedDown, UiText.DecreasePlaybackSpeed),
            (ShortcutDefaults.SpeedUp, UiText.IncreasePlaybackSpeed),
            (ShortcutDefaults.SpeedReset, UiText.ResetPlaybackSpeed)]),
        (UiText.Subtitles, [
            (ShortcutDefaults.ToggleSubtitles, UiText.ShowHideSubtitles),
            (ShortcutDefaults.AddSubtitle, UiText.AddExternalSubtitle),
            (ShortcutDefaults.SubtitleDelayEarlier, UiText.MoveSubtitlesEarlier),
            (ShortcutDefaults.SubtitleDelayLater, UiText.MoveSubtitlesLater),
            (ShortcutDefaults.SubtitleDelayReset, UiText.ResetSubtitleTiming)]),
        (UiText.Audio, [
            (ShortcutDefaults.VolumeDown, UiText.DecreaseVolume),
            (ShortcutDefaults.VolumeUp, UiText.IncreaseVolume),
            (ShortcutDefaults.ToggleMute, UiText.MuteUnmute)]),
        (UiText.Interface, [
            (ShortcutDefaults.OpenVideo, UiText.OpenVideo),
            (ShortcutDefaults.ToggleFullscreen, UiText.ToggleFullscreen),
            (ShortcutDefaults.CaptureFrame, UiText.CaptureAFrameWithoutSubtitles),
            (ShortcutDefaults.ToggleSettings, UiText.OpenCloseSettings),
            (ShortcutDefaults.CloseWindow, UiText.CloseWindow)])
    ];

    private readonly Action<Dictionary<string, string>> _save;
    private readonly TextBox _search;
    private readonly ScrollViewer _scroll;
    private readonly Control _empty;
    private readonly TextBlock _resultCount;
    private readonly TextBlock _status;
    private readonly List<(string Title, Control Card, ShortcutRow[] Rows)> _groups = [];
    private IReadOnlyDictionary<string, string> _shortcuts;
    private (ShortcutRow Row, Button Source, int? Index)? _capture;
    private string? _selectedGroup;

    public KeyboardShortcutPage(IReadOnlyDictionary<string, string> shortcuts, Action<Dictionary<string, string>> save)
    {
        _shortcuts = shortcuts;
        _save = save;
        RowDefinitions = new RowDefinitions("Auto,*,Auto");

        var header = new StackPanel { Spacing = 12, Margin = new Thickness(0, 0, 0, 12) };
        header.Children.Add(CreateIntro());

        var clearSearch = CreateButton("×", UiText.ClearShortcutSearch, new Thickness(8, 0));
        clearSearch.MinWidth = 30;
        clearSearch.Height = 28;
        clearSearch.Background = Brushes.Transparent;
        clearSearch.BorderThickness = default;
        clearSearch.IsVisible = false;
        _search = new TextBox
        {
            PlaceholderText = UiText.SearchShortcuts,
            PlaceholderForeground = PrimaryText,
            Background = Surface,
            BorderBrush = Outline,
            CornerRadius = new CornerRadius(9),
            MinHeight = 38,
            InnerLeftContent = new PathIcon
            {
                Data = Geometry.Parse("F0 M 15,8 A 7,7 0 1 1 1,8 A 7,7 0 1 1 15,8 M 13.4,8 A 5.4,5.4 0 1 0 2.6,8 A 5.4,5.4 0 1 0 13.4,8 M 13,14 L 14,13 L 19,18 L 18,19 Z"),
                Width = 15, Height = 15, Foreground = SecondaryText, Margin = new Thickness(11, 0, 6, 0)
            },
            InnerRightContent = clearSearch
        };
        AutomationProperties.SetName(_search, UiText.SearchShortcuts);
        header.Children.Add(_search);

        var filters = new WrapPanel { ItemSpacing = 6, LineSpacing = 5 };
        header.Children.Add(filters);
        AddFilter(filters, UiText.AllShortcutActions, null);
        foreach (var (title, _) in Groups) AddFilter(filters, title, title);
        Children.Add(header);

        var results = new StackPanel { Spacing = 13, Margin = new Thickness(0, 0, 9, 2) };
        foreach (var (title, items) in Groups)
        {
            var rows = items.Select(item => CreateRow(item.Action, item.Label)).ToArray();
            var card = CreateGroup(title, rows);
            _groups.Add((title, card, rows));
            results.Children.Add(card);
        }
        _empty = new Border
        {
            Background = Surface, BorderBrush = Outline, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(20, 28),
            Child = new TextBlock
            {
                Text = UiText.NoMatchingShortcuts, Foreground = SecondaryText,
                TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center
            }
        };
        results.Children.Add(_empty);
        _scroll = new ScrollViewer { Content = results, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        SetRow(_scroll, 1);
        Children.Add(_scroll);

        _status = new TextBlock { Text = UiText.ShortcutAutosave, Foreground = SecondaryText, FontSize = 12, TextWrapping = TextWrapping.Wrap };
        _resultCount = new TextBlock { Foreground = SecondaryText, FontSize = 12 };
        var footer = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 12 };
        footer.Children.Add(_status);
        footer.Children.Add(_resultCount);
        SetColumn(_resultCount, 1);
        var footerBorder = new Border
        {
            BorderBrush = Outline, BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(0, 10, 0, 0), Margin = new Thickness(0, 8, 0, 0), Child = footer
        };
        SetRow(footerBorder, 2);
        Children.Add(footerBorder);

        clearSearch.Click += (_, _) => { _search.Clear(); _search.Focus(); };
        _search.GotFocus += (_, _) => CancelCapture();
        _search.TextChanged += (_, _) =>
        {
            clearSearch.IsVisible = !string.IsNullOrEmpty(_search.Text);
            RefreshResults(resetScroll: true);
        };
        RefreshResults();
    }

    public bool IsSearchFocused => _search.IsKeyboardFocusWithin;

    private static Border CreateIntro()
    {
        var keyboard = new PathIcon
        {
            Data = Geometry.Parse("F0 M 1,4 H 23 V 20 H 1 Z M 2.5,5.5 H 21.5 V 18.5 H 2.5 Z M 5,8 H 8 V 9.5 H 5 Z M 10.5,8 H 13.5 V 9.5 H 10.5 Z M 16,8 H 19 V 9.5 H 16 Z M 5,11.5 H 8 V 13 H 5 Z M 10.5,11.5 H 13.5 V 13 H 10.5 Z M 16,11.5 H 19 V 13 H 16 Z M 7,15 H 17 V 16.5 H 7 Z"),
            Width = 24, Height = 24, Foreground = Accent,
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
        };
        var iconTile = new Border
        {
            Background = AccentSurface, Width = 44, Height = 44, CornerRadius = new CornerRadius(10),
            VerticalAlignment = VerticalAlignment.Center, Child = keyboard
        };
        var title = SettingsWindow.CreateCategoryTitle("keyboard");
        title.FontSize = 25;
        AutomationProperties.SetHeadingLevel(title, 1);
        var copy = new StackPanel { Spacing = 3 };
        copy.Children.Add(title);
        copy.Children.Add(new TextBlock { Text = UiText.ShortcutEditingHelp, Foreground = SecondaryText, FontSize = 13, TextWrapping = TextWrapping.Wrap });

        var intro = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 13 };
        intro.Children.Add(iconTile);
        intro.Children.Add(copy);
        SetColumn(copy, 1);
        return new Border
        {
            Background = Brush.Parse("#201A1A"), BorderBrush = Brush.Parse("#412D2D"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Padding = new Thickness(14, 12), Child = intro
        };
    }

    private void AddFilter(WrapPanel filters, string label, string? group)
    {
        var filter = new RadioButton
        {
            Content = label, GroupName = "ShortcutCategories", IsChecked = group is null,
            Padding = new Thickness(12, 5), MinHeight = 29,
            FontSize = 12, Cursor = new Cursor(StandardCursorType.Hand)
        };
        filter.Theme = new ControlTheme(typeof(RadioButton))
        {
            Setters =
            {
                new Setter(TemplatedControl.TemplateProperty, new FuncControlTemplate<RadioButton>(
                    (_, _) => new ContentPresenter
                    {
                        [!BackgroundProperty] = new TemplateBinding(BackgroundProperty),
                        [!Border.BorderBrushProperty] = new TemplateBinding(TemplatedControl.BorderBrushProperty),
                        [!Border.BorderThicknessProperty] = new TemplateBinding(TemplatedControl.BorderThicknessProperty),
                        [!Border.PaddingProperty] = new TemplateBinding(TemplatedControl.PaddingProperty),
                        [!ContentControl.ContentProperty] = new TemplateBinding(ContentControl.ContentProperty),
                        CornerRadius = new CornerRadius(7), VerticalContentAlignment = VerticalAlignment.Center
                    }))
            }
        };
        filter.BorderThickness = new Thickness(1);
        void ApplySelection()
        {
            var isSelected = filter.IsChecked == true;
            filter.Background = isSelected ? AccentSurface : Surface;
            filter.BorderBrush = isSelected ? Brush.Parse("#683C39") : Outline;
            filter.Foreground = isSelected ? Accent : SecondaryText;
        }
        ApplySelection();
        filter.IsCheckedChanged += (_, _) =>
        {
            ApplySelection();
            if (filter.IsChecked != true) return;

            _selectedGroup = group;
            CancelCapture();
            RefreshResults(resetScroll: true);
        };
        filters.Children.Add(filter);
    }

    private static Border CreateGroup(string title, ShortcutRow[] rows)
    {
        var heading = new TextBlock
        {
            Text = title, Foreground = PrimaryText, FontSize = 13, FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(13, 8)
        };
        AutomationProperties.SetHeadingLevel(heading, 2);
        var body = new StackPanel();
        body.Children.Add(new Border
        {
            Background = Brush.Parse("#202020"), CornerRadius = new CornerRadius(9, 9, 0, 0), Child = heading
        });
        foreach (var row in rows) body.Children.Add(row.Container);
        return new Border
        {
            Background = Surface, BorderBrush = Outline, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Child = body
        };
    }

    private ShortcutRow CreateRow(string action, string label)
    {
        var row = new ShortcutRow(action, label);
        row.Cancel.Click += (_, _) => CancelCapture(restoreFocus: true);
        PopulateBindings(row);
        return row;
    }

    private Button PopulateBindings(ShortcutRow row, int? focusIndex = null)
    {
        var bindings = GetBindings(row.Action);
        row.Keys.Children.Clear();
        Button? focusedKey = null;
        for (var index = 0; index < bindings.Count; index++)
        {
            var bindingIndex = index;
            var display = FormatShortcut(bindings[index]);
            var key = CreateButton(display, UiText.Format(UiText.EditShortcutFormat, row.Label, display), new Thickness(8, 4));
            key.MinWidth = 34;
            key.FontFamily = new FontFamily("Cascadia Mono, Consolas");
            key.Click += (_, _) => BeginCapture(row, key, bindingIndex);
            if (focusIndex == index) focusedKey = key;
            var keycap = new StackPanel { Orientation = Orientation.Horizontal };
            keycap.Children.Add(key);
            if (bindings.Count > 1)
            {
                var remove = CreateButton("×", UiText.Format(UiText.RemoveShortcutFormat, row.Label, display), new Thickness(5, 3));
                remove.Background = Brushes.Transparent;
                remove.BorderThickness = default;
                remove.Foreground = SecondaryText;
                remove.Click += (_, _) => RemoveBinding(row, bindingIndex);
                keycap.Children.Add(remove);
            }
            row.Keys.Children.Add(keycap);
        }

        var add = CreateButton("+", UiText.Format(UiText.AddShortcutFormat, row.Label), new Thickness(8, 2));
        add.MinWidth = 28;
        add.FontSize = 16;
        add.Background = Brushes.Transparent;
        add.Foreground = SecondaryText;
        add.Click += (_, _) => BeginCapture(row, add, null);
        row.Keys.Children.Add(add);
        return focusedKey ?? add;
    }

    private void RefreshResults(bool resetScroll = false)
    {
        var query = _search.Text?.Trim() ?? string.Empty;
        var compactQuery = query.Replace(" ", "", StringComparison.Ordinal);
        var count = 0;
        foreach (var (title, card, rows) in _groups)
        {
            var showGroup = _selectedGroup is null || _selectedGroup == title;
            var matchesGroup = title.Contains(query, StringComparison.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                row.Container.IsVisible = showGroup && (matchesGroup || row.Label.Contains(query, StringComparison.OrdinalIgnoreCase)
                    || GetBindings(row.Action).Any(binding => FormatShortcut(binding).Replace(" ", "", StringComparison.Ordinal)
                        .Contains(compactQuery, StringComparison.OrdinalIgnoreCase)));
                if (row.Container.IsVisible) count++;
            }
            card.IsVisible = rows.Any(row => row.Container.IsVisible);
        }
        _empty.IsVisible = count == 0;
        _resultCount.Text = count == 1 ? UiText.OneShortcutAction : UiText.Format(UiText.ShortcutActionCountFormat, count);
        if (resetScroll) _scroll.Offset = default;
    }

    private void BeginCapture(ShortcutRow row, Button source, int? index)
    {
        CancelCapture();
        _capture = (row, source, index);
        row.FeedbackText.Text = UiText.ShortcutCaptureHelp;
        row.FeedbackText.Foreground = PrimaryText;
        row.Feedback.IsVisible = true;
        source.BorderBrush = Accent;
        source.Focus();
        ScrollToFeedback(row);
    }

    public void CancelCapture(bool restoreFocus = false)
    {
        if (_capture is not { } capture) return;

        _capture = null;
        capture.Row.Feedback.IsVisible = false;
        capture.Source.BorderBrush = Outline;
        if (restoreFocus) capture.Source.Focus();
    }

    public bool TryCapture(ShortcutGesture gesture)
    {
        if (_capture is not { } capture) return false;

        var (row, _, index) = capture;
        var binding = gesture.ToString();
        var bindings = GetBindings(row.Action).ToList();
        if (ShortcutBindingRules.IsAssignedToAnotherAction(_shortcuts, row.Action, binding))
        {
            var otherAction = ShortcutBindingRules.FindAction(_shortcuts, binding);
            var otherLabel = Groups.SelectMany(group => group.Items).FirstOrDefault(item => item.Action == otherAction).Label;
            ShowConflict(row, otherLabel is null
                ? UiText.Format(UiText.ShortcutAssignedElsewhereFormat, FormatShortcut(binding))
                : UiText.Format(UiText.ShortcutConflictFormat, FormatShortcut(binding), otherLabel));
            return true;
        }
        if (bindings.Where((_, position) => position != index).Any(value =>
            ShortcutGesture.TryParse(value, out var existing) && existing == gesture))
        {
            ShowConflict(row, UiText.Format(UiText.ShortcutAlreadyAssignedFormat, FormatShortcut(binding)));
            return true;
        }

        CancelCapture();
        if (index is { } position) bindings[position] = binding;
        else bindings.Add(binding);
        SaveBindings(row, bindings, index ?? bindings.Count - 1, UiText.Format(UiText.ShortcutUpdatedFormat, row.Label));
        return true;
    }

    private void ShowConflict(ShortcutRow row, string message)
    {
        row.FeedbackText.Text = message;
        row.FeedbackText.Foreground = Accent;
        ScrollToFeedback(row);
    }

    private void ScrollToFeedback(ShortcutRow row) => Dispatcher.UIThread.Post(() =>
    {
        if (_capture?.Row == row && row.Feedback.Bounds.Height > 0) row.Feedback.BringIntoView();
    }, DispatcherPriority.Loaded);

    private void RemoveBinding(ShortcutRow row, int index)
    {
        var bindings = GetBindings(row.Action).ToList();
        if (bindings.Count <= 1) return;

        CancelCapture();
        bindings.RemoveAt(index);
        SaveBindings(row, bindings, Math.Min(index, bindings.Count - 1), UiText.Format(UiText.ShortcutRemovedFormat, row.Label));
    }

    private void SaveBindings(ShortcutRow row, List<string> bindings, int focusIndex, string message)
    {
        var updated = new Dictionary<string, string>(_shortcuts, StringComparer.Ordinal)
        {
            [row.Action] = ShortcutBindingRules.Format(bindings)
        };
        _save(updated);
        _shortcuts = updated;
        var focus = PopulateBindings(row, focusIndex);
        RefreshResults();
        _status.Text = message;
        if (row.Container.IsVisible) focus.Focus();
        else _search.Focus();
    }

    private IReadOnlyList<string> GetBindings(string action) => ShortcutBindingRules.Parse(_shortcuts.GetValueOrDefault(action));

    private static string FormatShortcut(string value) => ShortcutGesture.TryParse(value, out var gesture)
        ? gesture.ToString().Replace("+", " + ", StringComparison.Ordinal)
        : value;

    private static Button CreateButton(string content, string name, Thickness padding)
    {
        var button = new Button
        {
            Content = content, Padding = padding, MinHeight = 27, Background = Brush.Parse("#242424"),
            Foreground = PrimaryText, BorderBrush = Outline, BorderThickness = new Thickness(1, 1, 1, 2),
            CornerRadius = new CornerRadius(6), FontSize = 12, Cursor = new Cursor(StandardCursorType.Hand),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(button, name);
        ToolTip.SetTip(button, name);
        return button;
    }

    private sealed class ShortcutRow
    {
        public string Action { get; }
        public string Label { get; }
        public Border Container { get; }
        public WrapPanel Keys { get; } = new() { ItemSpacing = 5, LineSpacing = 5, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        public Border Feedback { get; }
        public TextBlock FeedbackText { get; } = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        public Button Cancel { get; } = CreateButton(UiText.CancelShortcutCapture, UiText.CancelShortcutCapture, new Thickness(8, 3));

        public ShortcutRow(string action, string label)
        {
            Action = action;
            Label = label;
            var columns = new Grid { ColumnDefinitions = new ColumnDefinitions("2*,3*"), ColumnSpacing = 12, MinHeight = 39 };
            columns.Children.Add(new TextBlock
            {
                Text = label, Foreground = PrimaryText, FontSize = 13,
                TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center
            });
            columns.Children.Add(Keys);
            SetColumn(Keys, 1);

            var feedbackContent = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
            feedbackContent.Children.Add(FeedbackText);
            feedbackContent.Children.Add(Cancel);
            SetColumn(Cancel, 1);
            Feedback = new Border
            {
                IsVisible = false, Background = AccentSurface, CornerRadius = new CornerRadius(7),
                Padding = new Thickness(9, 4), Margin = new Thickness(0, 2, 0, 5), Child = feedbackContent
            };
            var body = new StackPanel();
            body.Children.Add(columns);
            body.Children.Add(Feedback);
            Container = new Border
            {
                Padding = new Thickness(13, 3), BorderBrush = Outline, BorderThickness = new Thickness(0, 1, 0, 0), Child = body
            };
        }
    }
}
