using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using System.Diagnostics;
using VideoPlayer.Core;

namespace VideoPlayer;

internal sealed class SettingsWindow : Window
{
    private readonly Action<PlayerPreferences> _savePreferences;
    private readonly StackPanel _navigation;
    private readonly ContentControl _pageContent;
    private readonly RightCtrlTap _rightCtrlTap = new();
    private KeyboardShortcutPage? _keyboardPage;
    private PlayerPreferences _preferences;

    public SettingsWindow(PlayerPreferences preferences, Action<PlayerPreferences> savePreferences)
    {
        _preferences = preferences;
        _savePreferences = savePreferences;
        Title = UiText.PantheonSettings;
        Width = 850;
        Height = 590;
        MinWidth = 760;
        MinHeight = 520;
        CanResize = true;
        WindowDecorations = WindowDecorations.None;
        ExtendClientAreaToDecorationsHint = true;
        ShowInTaskbar = false;
        Background = Brush.Parse("#101010");
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var root = new Grid { RowDefinitions = new RowDefinitions("48,*"), Margin = new Thickness(9) };
        root.Children.Add(CreateTitleBar());

        var body = new Grid { ColumnDefinitions = new ColumnDefinitions("196,*"), Margin = new Thickness(0, 8, 0, 0) };
        Grid.SetRow(body, 1);
        root.Children.Add(body);

        _navigation = new StackPanel { Spacing = 6, Margin = new Thickness(12) };
        var navBorder = new Border
        {
            Background = Brush.Parse("#181818"),
            BorderBrush = Brush.Parse("#2D2D2D"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Child = _navigation
        };
        body.Children.Add(navBorder);

        _pageContent = new ContentControl { Margin = new Thickness(25, 19, 12, 12) };
        body.Children.Add(_pageContent);
        Grid.SetColumn(_pageContent, 1);

        _navigation.Children.Add(new TextBlock
        {
            Text = UiText.PREFERENCES,
            FontSize = 10,
            FontWeight = FontWeight.Bold,
            Foreground = Brush.Parse("#858585"),
            Margin = new Thickness(12, 5, 0, 8)
        });
        AddNavigation(UiText.Appearance, "appearance");
        AddNavigation(UiText.Playback, "playback");
        AddNavigation(UiText.Subtitles, "subtitles");
        AddNavigation(UiText.Keyboard, "keyboard");
        AddNavigation(UiText.Mouse, "mouse");
        AddNavigation(UiText.Screenshots, "screenshots");
        AddNavigation(UiText.Diagnostics, "diagnostics");

        Content = root;
        ShowCategory("appearance");
        AddHandler(KeyDownEvent, OnKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnKeyUp, RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerPressedEvent, (_, _) => _rightCtrlTap.Cancel(), RoutingStrategies.Tunnel, handledEventsToo: true);
        AddHandler(PointerWheelChangedEvent, (_, _) => _rightCtrlTap.Cancel(), RoutingStrategies.Tunnel, handledEventsToo: true);
        Deactivated += (_, _) =>
        {
            _rightCtrlTap.Reset();
            _keyboardPage?.CancelCapture();
        };
    }

    private Control CreateTitleBar()
    {
        var title = new TextBlock
        {
            Text = UiText.Settings,
            FontSize = 13,
            FontWeight = FontWeight.SemiBold,
            Foreground = Brush.Parse("#F2F2F2"),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Margin = new Thickness(16, 0),
            Cursor = new Cursor(StandardCursorType.SizeAll)
        };
        var dragRegion = new Border
        {
            Background = Brush.Parse("#181818"),
            Child = title,
            Cursor = new Cursor(StandardCursorType.SizeAll)
        };
        dragRegion.PointerPressed += (_, e) =>
        {
            if (e.KeyModifiers == KeyModifiers.None && e.GetCurrentPoint(dragRegion).Properties.IsLeftButtonPressed)
                BeginMoveDrag(e);
        };
        var close = new Button
        {
            Content = "×",
            Width = 38,
            Height = 34,
            Padding = new Thickness(0),
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Background = Brush.Parse("#181818"),
            Foreground = Brush.Parse("#F2F2F2"),
            BorderBrush = Brush.Parse("#2D2D2D"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9)
        };
        close.Click += (_, _) => Close();

        var bar = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        bar.Children.Add(dragRegion);
        bar.Children.Add(close);
        Grid.SetColumn(close, 1);
        return new Border
        {
            Background = Brush.Parse("#181818"),
            BorderBrush = Brush.Parse("#2D2D2D"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Child = bar
        };
    }

    private void AddNavigation(string label, string category)
    {
        var button = new Button
        {
            Content = label,
            HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Left,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            Background = Brush.Parse("#181818"),
            BorderThickness = new Thickness(0),
            Padding = new Thickness(12, 10),
            CornerRadius = new CornerRadius(9),
            Tag = category,
            Foreground = Brush.Parse("#C9C9C9")
        };
        button.Click += (_, _) => ShowCategory(category);
        _navigation.Children.Add(button);
    }

    private void ShowCategory(string category)
    {
        try
        {
            _keyboardPage = null;
            _pageContent.Content = null;
            foreach (var button in _navigation.Children.OfType<Button>())
            {
                var selected = Equals(button.Tag, category);
                button.Background = Brush.Parse(selected ? "#3A2020" : "#181818");
                button.Foreground = Brush.Parse(selected ? "#FF7770" : "#C9C9C9");
            }

            if (category == "keyboard")
            {
                _keyboardPage = new KeyboardShortcutPage(_preferences.Shortcuts, shortcuts =>
                    UpdatePreferences(_preferences with { Shortcuts = shortcuts }, applyAppearance: false));
                _pageContent.Content = _keyboardPage;
                return;
            }

            var layout = new StackPanel { Spacing = 15 };
            layout.Children.Add(CreateCategoryTitle(category));

            layout.Children.Add(new Border { Height = 1, Background = Brush.Parse("#2D2D2D"), Margin = new Thickness(0, 0, 0, 1) });

            if (category == "appearance") BuildAppearancePage(layout);
            else if (category == "playback") BuildPlaybackPage(layout);
            else if (category == "subtitles") BuildSubtitlesPage(layout);
            else if (category == "mouse") BuildMousePage(layout);
            else if (category == "diagnostics") BuildDiagnosticsPage(layout);
            else BuildScreenshotsPage(layout);

            _pageContent.Content = new ScrollViewer { Content = layout, VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
        }
        catch (Exception exception)
        {
            AppLogger.Error($"Settings category '{category}' failed to load", exception);
            _pageContent.Content = new TextBlock
            {
                Text = UiText.ThisSettingsCategoryCouldNotBeOpenedError,
                TextWrapping = TextWrapping.Wrap,
                Foreground = Brush.Parse("#FF7770")
            };
        }
    }

    internal static TextBlock CreateCategoryTitle(string category) => new()
    {
        Text = category switch
        {
            "appearance" => UiText.Appearance,
            "playback" => UiText.Playback,
            "subtitles" => UiText.SubtitleDiscoveryAndSynchronization,
            "keyboard" => UiText.KeyboardShortcuts,
            "mouse" => UiText.MouseGestures,
            "diagnostics" => UiText.DiagnosticLogs,
            _ => UiText.Screenshots
        },
        FontSize = 23,
        FontWeight = FontWeight.SemiBold,
        Foreground = Brush.Parse("#F2F2F2")
    };

    private void BuildAppearancePage(StackPanel layout)
    {
        layout.Children.Add(Description(UiText.CustomizeTheAppearanceOfSubtitlesAndTheInterface));
        AddSliderSetting(layout, UiText.SubtitleFontSize, _preferences.SubtitleFontSize,
            PlayerPreferences.MinimumSubtitleFontSize, PlayerPreferences.MaximumSubtitleFontSize,
            value => UpdatePreferences(_preferences with { SubtitleFontSize = (int)value }, applyAppearance: true));
        AddSliderSetting(layout, UiText.SubtitleBottomMargin, _preferences.SubtitleMargin,
            PlayerPreferences.MinimumSubtitleMargin, PlayerPreferences.MaximumSubtitleMargin,
            value => UpdatePreferences(_preferences with { SubtitleMargin = (int)value }, applyAppearance: true));

        layout.Children.Add(SectionTitle(UiText.PlayerControls));
        var autoHideHeader = new CheckBox
        {
            Content = UiText.ShowTheTopBarWhenThePointerReaches,
            IsChecked = _preferences.AutoHideHeader,
            Foreground = Brush.Parse("#EAEAEA")
        };
        autoHideHeader.Click += (_, _) => UpdatePreferences(
            _preferences with { AutoHideHeader = autoHideHeader.IsChecked == true }, applyAppearance: false);
        layout.Children.Add(autoHideHeader);

        var autoHideBottom = new CheckBox
        {
            Content = UiText.ShowTheBottomBarWhenThePointerReaches,
            IsChecked = _preferences.AutoHideBottom,
            Foreground = Brush.Parse("#EAEAEA")
        };
        autoHideBottom.Click += (_, _) => UpdatePreferences(
            _preferences with { AutoHideBottom = autoHideBottom.IsChecked == true }, applyAppearance: false);
        layout.Children.Add(autoHideBottom);
        layout.Children.Add(Description(UiText.AutoHideControlsHelp));

        layout.Children.Add(SectionTitle(UiText.AccentColor));
        var palette = new ComboBox
        {
            ItemsSource = new[]
            {
                new ComboBoxItem { Content = UiText.Red, Tag = "#E53935" },
                new ComboBoxItem { Content = UiText.Burgundy, Tag = "#C9364F" },
                new ComboBoxItem { Content = UiText.Gray, Tag = "#B0B0B0" }
            },
            SelectedIndex = AccentIndex(_preferences.AccentColor),
            Width = 250,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left
        };
        palette.SelectionChanged += (_, _) =>
        {
            if (palette.SelectedItem is ComboBoxItem { Tag: string color })
                UpdatePreferences(_preferences with { AccentColor = color }, applyAppearance: true);
        };
        layout.Children.Add(palette);

        layout.Children.Add(new TextBlock
        {
            Text = UiText.AddExternalSubtitleHelp,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brush.Parse("#A6A6A6"),
            MaxWidth = 500,
            Margin = new Thickness(0, 7, 0, 0)
        });
    }

    private void BuildPlaybackPage(StackPanel layout)
    {
        layout.Children.Add(SectionTitle(UiText.Video));
        layout.Children.Add(Description(UiText.VideoDisplayHelp));
        layout.Children.Add(SectionTitle(UiText.AspectRatio));
        var aspectRatio = CreateVideoDisplaySelector(
            VideoDisplayRules.AspectRatios,
            VideoDisplayRules.NormalizeAspectRatio(_preferences.VideoAspectRatio));
        aspectRatio.SelectionChanged += (_, _) =>
        {
            if (aspectRatio.SelectedItem is ComboBoxItem { Tag: string value })
                UpdatePreferences(_preferences with { VideoAspectRatio = value }, applyAppearance: false);
        };
        AutomationProperties.SetName(aspectRatio, UiText.VideoAspectRatio);
        layout.Children.Add(aspectRatio);

        layout.Children.Add(SectionTitle(UiText.ScaleMode));
        var scaleMode = CreateVideoDisplaySelector(
            VideoDisplayRules.ScaleModes,
            VideoDisplayRules.NormalizeScaleMode(_preferences.VideoScaleMode));
        scaleMode.SelectionChanged += (_, _) =>
        {
            if (scaleMode.SelectedItem is ComboBoxItem { Tag: string value })
                UpdatePreferences(_preferences with { VideoScaleMode = value }, applyAppearance: false);
        };
        AutomationProperties.SetName(scaleMode, UiText.VideoScaleMode);
        layout.Children.Add(scaleMode);

        layout.Children.Add(Description(UiText.PlaybackSpeedStepHelp));
        AddSliderSetting(layout, UiText.PlaybackSpeedStep, _preferences.PlaybackSpeedStep, 0.05, 1.00,
            value => UpdatePreferences(_preferences with { PlaybackSpeedStep = Math.Round(value, 2) }, applyAppearance: false),
            value => $"{value:0.00}Ã—");
        AddSliderSetting(layout, UiText.SubtitleTimingStep, _preferences.SubtitleDelayStep, 0.05, 1.00,
            value => UpdatePreferences(_preferences with { SubtitleDelayStep = Math.Round(value, 2) }, applyAppearance: false),
            value => UiText.Format(UiText.SecondsValueFormat, value));
        layout.Children.Add(new TextBlock
        {
            Text = UiText.PlaybackSpeedRangesFrom025To10,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brush.Parse("#A6A6A6"),
            MaxWidth = 500
        });
    }

    private void BuildSubtitlesPage(StackPanel layout)
    {
        layout.Children.Add(SectionTitle(UiText.SubtitleCharacterEncoding));
        layout.Children.Add(Description(UiText.IfSubtitleTextLooksIncorrectChooseTheFile));
        var subtitleCodepage = new ComboBox
        {
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
            MinWidth = 260
        };
        foreach (var option in SubtitleCodepageRules.Options)
        {
            var item = new ComboBoxItem { Content = option.Label, Tag = option.Codepage };
            subtitleCodepage.Items.Add(item);
            if (string.Equals(option.Codepage, _preferences.SubtitleCodepage, StringComparison.OrdinalIgnoreCase))
                subtitleCodepage.SelectedItem = item;
        }
        subtitleCodepage.SelectionChanged += (_, _) =>
        {
            if (subtitleCodepage.SelectedItem is ComboBoxItem { Tag: string codepage })
                UpdatePreferences(_preferences with { SubtitleCodepage = codepage }, applyAppearance: false);
        };
        AutomationProperties.SetName(subtitleCodepage, UiText.SubtitleCharacterEncoding);
        layout.Children.Add(subtitleCodepage);
        layout.Children.Add(Description(UiText.SubtitleEncodingHelp));

        layout.Children.Add(SectionTitle("Subtitle appearance"));
        layout.Children.Add(Description("Change the font, color, weight, and position. Changes are applied to the current video and saved automatically."));
        var fontFamily = new ComboBox { HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left, MinWidth = 260, Margin = new Thickness(0, 5, 0, 4) };
        foreach (var family in SubtitleAppearanceRules.FontFamilies)
        {
            var item = new ComboBoxItem { Content = family, Tag = family };
            fontFamily.Items.Add(item);
            if (string.Equals(family, _preferences.SubtitleFontFamily, StringComparison.OrdinalIgnoreCase)) fontFamily.SelectedItem = item;
        }
        var fontPreview = new TextBlock
        {
            Text = "The quick brown fox jumps over the lazy dog. \u0130\u0131 \u015e\u015f \u011e\u011f \u00dc\u00fc \u00d6\u00f6 \u00c7\u00e7",
            FontFamily = new FontFamily(_preferences.SubtitleFontFamily), FontSize = 22,
            Foreground = Brush.Parse("#FFFFFF"), TextWrapping = TextWrapping.Wrap, MaxWidth = 520,
            Margin = new Thickness(0, 8, 0, 0)
        };
        fontFamily.SelectionChanged += (_, _) =>
        {
            if (fontFamily.SelectedItem is not ComboBoxItem { Tag: string family }) return;
            fontPreview.FontFamily = new FontFamily(family);
            UpdatePreferences(_preferences with { SubtitleFontFamily = family }, applyAppearance: true);
        };
        AutomationProperties.SetName(fontFamily, "Subtitle font");
        layout.Children.Add(SectionTitle("Font"));
        layout.Children.Add(fontFamily);
        layout.Children.Add(SectionTitle("Preview"));
        layout.Children.Add(new Border { Background = Brush.Parse("#181818"), BorderBrush = Brush.Parse("#2D2D2D"),
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(14), Child = fontPreview });

        var textColor = new TextBox { Text = _preferences.SubtitleTextColor, PlaceholderText = "#FFFFFF", MaxWidth = 180 };
        textColor.TextChanged += (_, _) => { if (IsHexColor(textColor.Text)) UpdatePreferences(_preferences with { SubtitleTextColor = textColor.Text! }, true); };
        AutomationProperties.SetName(textColor, "Subtitle text color (HEX)");
        layout.Children.Add(SectionTitle("Text color (HEX)"));
        layout.Children.Add(textColor);

        var bold = new CheckBox { Content = "Bold", IsChecked = _preferences.SubtitleBold, Foreground = Brush.Parse("#EAEAEA") };
        bold.Click += (_, _) => UpdatePreferences(_preferences with { SubtitleBold = bold.IsChecked == true }, true);
        layout.Children.Add(bold);
        var italic = new CheckBox { Content = "Italic", IsChecked = _preferences.SubtitleItalic, Foreground = Brush.Parse("#EAEAEA") };
        italic.Click += (_, _) => UpdatePreferences(_preferences with { SubtitleItalic = italic.IsChecked == true }, true);
        layout.Children.Add(italic);

        var background = new CheckBox { Content = "Show a background behind subtitles", IsChecked = _preferences.SubtitleBackgroundEnabled, Foreground = Brush.Parse("#EAEAEA") };
        background.Click += (_, _) => UpdatePreferences(_preferences with { SubtitleBackgroundEnabled = background.IsChecked == true }, true);
        layout.Children.Add(background);
        AddSliderSetting(layout, "Background opacity", _preferences.SubtitleBackgroundOpacity, 0, 100,
            value => UpdatePreferences(_preferences with { SubtitleBackgroundOpacity = (int)value }, true), value => $"{value:0}%");
        AddSliderSetting(layout, "Text outline thickness", _preferences.SubtitleOutlineSize, 0, 10,
            value => UpdatePreferences(_preferences with { SubtitleOutlineSize = Math.Round(value, 1) }, true),
            value => value.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
        AddSliderSetting(layout, "Shadow offset", _preferences.SubtitleShadowOffset, 0, 20,
            value => UpdatePreferences(_preferences with { SubtitleShadowOffset = Math.Round(value, 1) }, true),
            value => value.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
        AddSliderSetting(layout, "Vertical position", _preferences.SubtitlePosition, 0, 100,
            value => UpdatePreferences(_preferences with { SubtitlePosition = (int)value }, true), value => $"{value:0}%");
        layout.Children.Add(SectionTitle("Horizontal alignment"));
        var alignment = CreateVideoDisplaySelector([("Left", SubtitleAppearanceRules.LeftAlignment),
            ("Center", SubtitleAppearanceRules.CenterAlignment), ("Right", SubtitleAppearanceRules.RightAlignment)], _preferences.SubtitleHorizontalAlignment);
        alignment.SelectionChanged += (_, _) => { if (alignment.SelectedItem is ComboBoxItem { Tag: string value }) UpdatePreferences(_preferences with { SubtitleHorizontalAlignment = value }, true); };
        layout.Children.Add(alignment);
        layout.Children.Add(Description("ASS/SSA subtitles may contain their own styling. Appearance settings override that styling."));

        layout.Children.Add(SectionTitle("Subtitle discovery and synchronization"));
        layout.Children.Add(Description("Automatically find online subtitles when a video opens and synchronize external subtitles with the audio track."));
        var find = new CheckBox { Content = "Automatically search for and download online subtitles when a video opens", IsChecked = _preferences.AutoFindSubtitles };
        find.Click += (_, _) => UpdatePreferences(_preferences with { AutoFindSubtitles = find.IsChecked == true }, false);
        layout.Children.Add(find);
        var sync = new CheckBox { Content = "Automatically synchronize external subtitles with audio (FFsubsync)", IsChecked = _preferences.AutoSynchronizeSubtitles };
        sync.Click += (_, _) => UpdatePreferences(_preferences with { AutoSynchronizeSubtitles = sync.IsChecked == true }, false);
        layout.Children.Add(sync);
        layout.Children.Add(Description("When enabled, subtitles are searched and downloaded from OpenSubtitles as videos open. When disabled, no automatic search is started."));
        layout.Children.Add(SectionTitle("Search language"));
        var language = CreateVideoDisplaySelector(SubtitleAutomationOptions.Languages, _preferences.SubtitleSearchLanguage);
        language.SelectionChanged += (_, _) => { if (language.SelectedItem is ComboBoxItem { Tag: string code }) UpdatePreferences(_preferences with { SubtitleSearchLanguage = code }, false); };
        AutomationProperties.SetName(language, UiText.SubtitleSearchLanguage);
        layout.Children.Add(language);
        layout.Children.Add(SectionTitle("OpenSubtitles API key"));
        var key = new TextBox { Text = _preferences.OpenSubtitlesApiKey, PasswordChar = '\u25cf', PlaceholderText = "API key", MaxWidth = 500 };
        key.TextChanged += (_, _) => UpdatePreferences(_preferences with { OpenSubtitlesApiKey = key.Text?.Trim() ?? "" }, false);
        AutomationProperties.SetName(key, UiText.OpenSubtitlesAPIKey);
        layout.Children.Add(key);
        layout.Children.Add(Description("Create a key in the API Consumers section of your opensubtitles.com account, or use the PANTHEON_OPENSUBTITLES_API_KEY environment variable."));
        layout.Children.Add(SectionTitle("Synchronization tool"));
        var executable = new TextBox { Text = _preferences.SubtitleSynchronizerPath, PlaceholderText = "ffsubsync or path to ffsubsync.exe", MaxWidth = 500 };
        executable.TextChanged += (_, _) => UpdatePreferences(_preferences with { SubtitleSynchronizerPath = string.IsNullOrWhiteSpace(executable.Text)
            ? SubtitleAutomationOptions.DefaultSynchronizer : executable.Text.Trim() }, false);
        AutomationProperties.SetName(executable, UiText.FFsubsyncExecutablePath);
        layout.Children.Add(executable);
        layout.Children.Add(Description("If FFsubsync is installed, enter 'ffsubsync' or provide the full path to the executable."));
    }

    private static ComboBox CreateVideoDisplaySelector(
        IReadOnlyList<(string Label, string Value)> options,
        string selectedValue)
    {
        var selector = new ComboBox
        {
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left,
            MinWidth = 260,
            Margin = new Thickness(0, 5, 0, 10)
        };
        foreach (var option in options)
        {
            var item = new ComboBoxItem { Content = option.Label, Tag = option.Value };
            selector.Items.Add(item);
            if (option.Value == selectedValue) selector.SelectedItem = item;
        }
        return selector;
    }

    private static bool IsHexColor(string? value) => value is { Length: 7 }
        && value[0] == '#'
        && value.AsSpan(1).IndexOfAnyExcept("0123456789abcdefABCDEF") < 0;

    private void BuildMousePage(StackPanel layout)
    {
        var gestureOptions = new (MouseGesture Gesture, string Label)[]
        {
            (MouseGesture.LeftClick, UiText.LeftClick),
            (MouseGesture.RightClick, UiText.RightClick),
            (MouseGesture.MiddleClick, UiText.MiddleClick),
            (MouseGesture.WheelUp, UiText.ScrollUp),
            (MouseGesture.WheelDown, UiText.ScrollDown),
            (MouseGesture.ShiftWheelUp, UiText.ShiftScrollUp),
            (MouseGesture.ShiftWheelDown, UiText.ShiftScrollDown),
            (MouseGesture.CtrlWheelUp, UiText.CtrlScrollUp),
            (MouseGesture.CtrlWheelDown, UiText.CtrlScrollDown),
            (MouseGesture.AltWheelUp, UiText.AltScrollUp),
            (MouseGesture.AltWheelDown, UiText.AltScrollDown)
        };
        var actionOptions = GetMouseActionOptions();
        var gestures = new ComboBox
        {
            ItemsSource = gestureOptions.Select(option => option.Label).ToArray(),
            SelectedIndex = Array.FindIndex(gestureOptions, option => option.Gesture == MouseGesture.WheelDown),
            MinWidth = 210
        };
        AutomationProperties.SetName(gestures, UiText.MouseGesture);
        layout.Children.Add(CreateMouseSettingRow(UiText.MouseGesture, gestures));
        layout.Children.Add(Description(UiText.MouseRegionsHelp));

        string[] cellTitles =
        [
            UiText.TopLeftRegion, UiText.TopRegion, UiText.TopRightRegion,
            UiText.LeftRegion, UiText.CenterRegion, UiText.RightRegion,
            UiText.BottomLeftRegion, UiText.BottomRegion, UiText.BottomRightRegion
        ];
        var grid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,*,*"),
            RowDefinitions = new RowDefinitions("*,*,*"),
            ColumnSpacing = 6,
            RowSpacing = 6
        };
        var cells = new (Button Button, TextBlock Action)[cellTitles.Length];
        var regionEditor = new ContentControl();
        var sharedEditor = new ContentControl();
        var selectedCell = MouseRegionRules.BottomCenter;
        for (var cell = 0; cell < cells.Length; cell++)
        {
            var action = Description(string.Empty);
            action.FontSize = 12;
            var labels = new StackPanel { Spacing = 3 };
            labels.Children.Add(SectionTitle(cellTitles[cell]));
            labels.Children.Add(action);
            var button = new Button
            {
                Content = labels,
                Padding = new Thickness(10, 6),
                MinHeight = 62,
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
                VerticalAlignment = Avalonia.Layout.VerticalAlignment.Stretch,
                HorizontalContentAlignment = Avalonia.Layout.HorizontalAlignment.Stretch
            };
            var cellIndex = cell;
            button.Click += (_, _) =>
            {
                selectedCell = cellIndex;
                UpdateCells();
                ShowRegionEditor();
            };
            Grid.SetColumn(button, cell % MouseRegionRules.GridSize);
            Grid.SetRow(button, cell / MouseRegionRules.GridSize);
            grid.Children.Add(button);
            cells[cell] = (button, action);
        }

        layout.Children.Add(grid);
        layout.Children.Add(regionEditor);
        layout.Children.Add(sharedEditor);
        layout.Children.Add(Description(UiText.MouseGestureScopeHelp));
        ShowGesture();
        gestures.SelectionChanged += (_, _) => ShowGesture();

        string CurrentGesture() => gestureOptions[gestures.SelectedIndex].Gesture.ToString();

        string ActionLabel(string? action) =>
            actionOptions.FirstOrDefault(option => option.Action == action).Label ?? UiText.Unassigned;

        void UpdateCells()
        {
            for (var cell = 0; cell < cells.Length; cell++)
            {
                var (button, action) = cells[cell];
                action.Text = ActionLabel(MouseBindingRules.GetAction(CurrentGesture(), cell, _preferences.MouseBindings));
                button.Background = Brush.Parse(cell == selectedCell ? "#3A2020" : "#181818");
                button.BorderBrush = Brush.Parse(cell == selectedCell ? "#E0645E" : "#383838");
                AutomationProperties.SetName(button, $"{cellTitles[cell]}, {action.Text}");
            }
        }

        void ShowRegionEditor()
        {
            var gesture = CurrentGesture();
            var defaultAction = MouseBindingRules.GetDefaultAction(gesture, selectedCell, _preferences.MouseBindings);
            regionEditor.Content = CreateMouseBindingSetting(cellTitles[selectedCell],
                MouseBindingDefaults.RegionKey(selectedCell, gesture), actionOptions, UpdateCells,
                UiText.Format(UiText.DefaultMouseActionFormat, ActionLabel(defaultAction)));
        }

        void ShowGesture()
        {
            if (gestures.SelectedIndex < 0) return;
            UpdateCells();
            ShowRegionEditor();
            var sharedSetting = CreateMouseBindingSetting(UiText.SharedMouseShortcut,
                MouseBindingDefaults.GlobalKey(CurrentGesture()), actionOptions, () =>
                {
                    UpdateCells();
                    ShowRegionEditor();
                });
            ToolTip.SetTip(sharedSetting, UiText.SharedMouseShortcutsHelp);
            sharedEditor.Content = sharedSetting;
        }
    }

    private void BuildScreenshotsPage(StackPanel layout)
    {
        layout.Children.Add(Description(UiText.ChooseWhereSubtitleFreeFramesAreSavedEach));
        layout.Children.Add(SectionTitle(UiText.ScreenshotSaveMode));
        var saveModes = new[]
        {
            new ComboBoxItem { Content = UiText.ScreenshotOriginalMode, Tag = ScreenshotSaveModeRules.Original },
            new ComboBoxItem { Content = UiText.ScreenshotOptimizedMode, Tag = ScreenshotSaveModeRules.Optimized }
        };
        var saveMode = ScreenshotSaveModeRules.Normalize(_preferences.ScreenshotSaveMode);
        var saveModePicker = new ComboBox
        {
            ItemsSource = saveModes,
            SelectedItem = saveModes.First(item => Equals(item.Tag, saveMode)),
            MinWidth = 280,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left
        };
        saveModePicker.SelectionChanged += (_, _) =>
        {
            if (saveModePicker.SelectedItem is ComboBoxItem { Tag: string selectedMode })
                UpdatePreferences(_preferences with { ScreenshotSaveMode = selectedMode }, applyAppearance: false);
        };
        layout.Children.Add(saveModePicker);
        layout.Children.Add(Description(UiText.ScreenshotSaveModeHelp));

        var captureDirectory = CurrentScreenshotDirectory();
        var pathLabel = new TextBlock
        {
            Text = captureDirectory,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brush.Parse("#EAEAEA"),
            MaxWidth = 540
        };
        layout.Children.Add(SectionTitle(UiText.SaveFolder));
        layout.Children.Add(new Border
        {
            Padding = new Thickness(13),
            Background = Brush.Parse("#181818"),
            BorderBrush = Brush.Parse("#2D2D2D"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Child = pathLabel
        });

        var actions = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 9 };
        var choose = CreateButton(UiText.ChooseFolder);
        choose.Click += async (_, _) =>
        {
            var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
            {
                Title = UiText.ChooseScreenshotFolder,
                AllowMultiple = false
            });
            if (folders.Count == 0) return;
            var selectedPath = folders[0].Path.LocalPath;
            UpdatePreferences(_preferences with { ScreenshotDirectory = selectedPath }, applyAppearance: false);
            pathLabel.Text = selectedPath;
        };
        var reset = CreateButton(UiText.ResetToDefault);
        reset.Click += (_, _) =>
        {
            UpdatePreferences(_preferences with { ScreenshotDirectory = null }, applyAppearance: false);
            pathLabel.Text = CurrentScreenshotDirectory();
        };
        actions.Children.Add(choose);
        actions.Children.Add(reset);
        layout.Children.Add(actions);
        layout.Children.Add(new TextBlock
        {
            Text = UiText.DefaultScreenshotFolder,
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brush.Parse("#A6A6A6"),
            MaxWidth = 540,
            Margin = new Thickness(0, 6, 0, 0)
        });
    }

    private void BuildDiagnosticsPage(StackPanel layout)
    {
        layout.Children.Add(Description(UiText.PantheonLogsErrorsAndUnexpectedApplicationEventsA));
        layout.Children.Add(SectionTitle(UiText.LogFolder));
        layout.Children.Add(new Border
        {
            Padding = new Thickness(13),
            Background = Brush.Parse("#181818"),
            BorderBrush = Brush.Parse("#2D2D2D"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Child = new TextBlock
            {
                Text = AppLogger.LogDirectory,
                TextWrapping = TextWrapping.Wrap,
                Foreground = Brush.Parse("#EAEAEA"),
                MaxWidth = 540
            }
        });

        var openFolder = CreateButton(UiText.OpenLogFolder);
        openFolder.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Left;
        openFolder.Click += (_, _) =>
        {
            try
            {
                Directory.CreateDirectory(AppLogger.LogDirectory);
                Process.Start(new ProcessStartInfo
                {
                    FileName = AppLogger.LogDirectory,
                    UseShellExecute = true
                });
            }
            catch (Exception exception)
            {
                AppLogger.Error("Could not open the diagnostics log folder", exception);
            }
        };
        layout.Children.Add(openFolder);
    }

    private string CurrentScreenshotDirectory() => string.IsNullOrWhiteSpace(_preferences.ScreenshotDirectory)
        ? AppStoragePaths.ScreenshotDirectory
        : _preferences.ScreenshotDirectory;

    private static (string Action, string Label)[] GetMouseActionOptions() =>
    [
        ("", UiText.Unassigned),
        (ShortcutDefaults.TogglePlayback, UiText.PlayPause),
        (ShortcutDefaults.SeekBackward, UiText.SeekBackward5Seconds),
        (ShortcutDefaults.SeekForward, UiText.SeekForward5Seconds),
        (ShortcutDefaults.SeekLongBackward, UiText.SeekBackward30Seconds),
        (ShortcutDefaults.SeekLongForward, UiText.SeekForward30Seconds),
        (ShortcutDefaults.SpeedDown, UiText.DecreaseSpeed),
        (ShortcutDefaults.SpeedUp, UiText.IncreaseSpeed),
        (MouseBindingDefaults.SpeedDown, UiText.MouseSpeedDown),
        (MouseBindingDefaults.SpeedUp, UiText.MouseSpeedUp),
        (ShortcutDefaults.SpeedReset, UiText.ResetSpeed),
        (ShortcutDefaults.ToggleSubtitles, UiText.ShowHideSubtitles),
        (ShortcutDefaults.SubtitleDelayEarlier, UiText.MoveSubtitlesEarlier),
        (ShortcutDefaults.SubtitleDelayLater, UiText.MoveSubtitlesLater),
        (ShortcutDefaults.SubtitleDelayReset, UiText.ResetSubtitleTiming),
        (ShortcutDefaults.ToggleFullscreen, UiText.ToggleFullscreen),
        (ShortcutDefaults.CaptureFrame, UiText.CaptureAFrameWithoutSubtitles),
        (ShortcutDefaults.OpenVideo, UiText.OpenVideo),
        (ShortcutDefaults.AddSubtitle, UiText.AddExternalSubtitle),
        (ShortcutDefaults.VolumeDown, UiText.DecreaseVolume),
        (ShortcutDefaults.VolumeUp, UiText.IncreaseVolume),
        (MouseBindingDefaults.VolumeDown, UiText.MouseVolumeDown),
        (MouseBindingDefaults.VolumeUp, UiText.MouseVolumeUp),
        (MouseBindingDefaults.BrightnessDown, UiText.MouseBrightnessDown),
        (MouseBindingDefaults.BrightnessUp, UiText.MouseBrightnessUp),
        (ShortcutDefaults.PreviousFrame, UiText.PreviousFrame),
        (ShortcutDefaults.NextFrame, UiText.NextFrame),
        (ShortcutDefaults.ToggleMute, UiText.MuteUnmute)
    ];

    private Border CreateMouseBindingSetting(string label, string bindingKey,
        (string Action, string Label)[] actionOptions, Action bindingChanged, string? defaultLabel = null)
    {
        _preferences.MouseBindings.TryGetValue(bindingKey, out var selectedAction);
        var choices = actionOptions.Select(option => new ComboBoxItem { Content = option.Label, Tag = option.Action }).ToList();
        if (defaultLabel is not null) choices.Insert(0, new ComboBoxItem { Content = defaultLabel });
        var combo = new ComboBox
        {
            ItemsSource = choices,
            SelectedItem = choices.FirstOrDefault(item => Equals(item.Tag, selectedAction)) ?? choices[0],
            MinWidth = 210
        };
        AutomationProperties.SetName(combo, label);
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is not ComboBoxItem choice) return;
            var bindings = new Dictionary<string, string>(_preferences.MouseBindings, StringComparer.Ordinal);
            if (choice.Tag is string action) bindings[bindingKey] = action;
            else bindings.Remove(bindingKey);
            UpdatePreferences(_preferences with { MouseBindings = bindings }, applyAppearance: false);
            bindingChanged();
        };
        return CreateMouseSettingRow(label, combo);
    }

    private static Border CreateMouseSettingRow(string label, ComboBox combo)
    {
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 0, 0, 2) };
        row.Children.Add(new TextBlock
        {
            Text = label,
            Foreground = Brush.Parse("#EAEAEA"),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        });
        row.Children.Add(combo);
        Grid.SetColumn(combo, 1);
        return new Border
        {
            Padding = new Thickness(12, 8),
            Background = Brush.Parse("#181818"),
            BorderBrush = Brush.Parse("#2D2D2D"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Child = row
        };
    }

    private void OnKeyDown(object? sender, KeyEventArgs e)
    {
        _rightCtrlTap.OnKeyDown(e.Key, e.KeyModifiers);
        if (e.Key != Key.RightCtrl && ShortcutGesture.TryFromAvalonia(e.Key, e.KeyModifiers, out var gesture)
            && HandleShortcut(gesture))
            e.Handled = true;
    }

    private void OnKeyUp(object? sender, KeyEventArgs e)
    {
        if (_rightCtrlTap.OnKeyUp(e.Key)
            && HandleShortcut(new ShortcutGesture(ShortcutGesture.RightCtrl, KeyModifiers.None)))
            e.Handled = true;
    }

    private bool HandleShortcut(ShortcutGesture gesture)
    {
        if (_keyboardPage?.TryCapture(gesture) == true) return true;
        if (_keyboardPage is not null && (_keyboardPage.IsSearchFocused || gesture is { Key: "Tab", Modifiers: KeyModifiers.None }))
            return false;

        if (ShortcutBindingRules.FindAction(_preferences.Shortcuts, gesture.ToString()) != ShortcutDefaults.ToggleSettings)
            return false;

        Close();
        return true;
    }

    private void AddSliderSetting(StackPanel parent, string title, double value, double minimum, double maximum,
        Action<double> onValueChanged, Func<double, string>? format = null)
    {
        var valueLabel = new TextBlock
        {
            Text = (format ?? (number => number.ToString("0", System.Globalization.CultureInfo.InvariantCulture)))(value),
            Foreground = Brush.Parse("#A6A6A6"),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
        };
        var slider = new Slider
        {
            Minimum = minimum,
            Maximum = maximum,
            Value = value,
            TickFrequency = minimum < 1 ? 0.05 : 1,
            IsSnapToTickEnabled = true,
            MinWidth = 250,
            MaxWidth = 460
        };
        slider.ValueChanged += (_, e) =>
        {
            valueLabel.Text = (format ?? (number => number.ToString("0", System.Globalization.CultureInfo.InvariantCulture)))(e.NewValue);
            onValueChanged(e.NewValue);
        };

        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        header.Children.Add(SectionTitle(title));
        header.Children.Add(valueLabel);
        Grid.SetColumn(valueLabel, 1);
        parent.Children.Add(header);
        parent.Children.Add(slider);
    }

    private void UpdatePreferences(PlayerPreferences preferences, bool applyAppearance)
    {
        _preferences = preferences;
        if (applyAppearance && Application.Current is { } app)
            app.Resources["AccentBrush"] = new SolidColorBrush(Color.Parse(_preferences.AccentColor));
        _savePreferences(_preferences);
    }

    private static TextBlock Description(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Foreground = Brush.Parse("#A6A6A6"),
        MaxWidth = 540
    };

    private static TextBlock SectionTitle(string text) => new()
    {
        Text = text,
        FontSize = 14,
        FontWeight = FontWeight.SemiBold,
        Foreground = Brush.Parse("#F0F0F0"),
        VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
    };

    private static Button CreateButton(string text) => new()
    {
        Content = text,
        Padding = new Thickness(12, 9),
        Background = Brush.Parse("#272727"),
        Foreground = Brush.Parse("#F2F2F2"),
        BorderBrush = Brush.Parse("#383838"),
        BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(9)
    };

    private static int AccentIndex(string color) => color.ToUpperInvariant() switch
    {
        "#C9364F" => 1,
        "#B0B0B0" => 2,
        _ => 0
    };
}
