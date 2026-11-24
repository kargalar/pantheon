using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using HanumanInstitute.LibMpv;
using VideoPlayer.Core;

namespace VideoPlayer;

/// <summary>
/// Interactive subtitles: the current subtitle line is redrawn as hoverable words. Hovering shows a translation card,
/// clicking adds the word to the unknown-word list, and listed words are drawn in yellow from then on.
/// </summary>
public sealed partial class MainWindow
{
    private static readonly IBrush UnknownWordBrush = new SolidColorBrush(Color.Parse("#FFD54A"));
    private static readonly IBrush UnknownWordHoverBrush = new SolidColorBrush(Color.Parse("#44FFD54A"));
    private static readonly IBrush KnownWordHoverBrush = new SolidColorBrush(Color.Parse("#3CFFFFFF"));

    private readonly VocabularyStore _vocabulary = new(Path.Combine(AppStoragePaths.DataDirectory, "vocabulary.json"));
    private readonly DispatcherTimer _subtitleWordTimer = new() { Interval = TimeSpan.FromMilliseconds(90) };
    private readonly DispatcherTimer _wordHoverLeaveTimer = new() { Interval = TimeSpan.FromMilliseconds(260) };
    private readonly List<WordChip> _wordChips = [];
    private HttpClient? _translationHttpClient;
    private WordTranslator? _wordTranslator;
    private VocabularyWindow? _vocabularyWindow;
    private WordChip? _hoverChip;
    private CancellationTokenSource? _hoverCancellation;
    private WordTranslation? _hoverTranslation;
    private CancellationTokenSource? _sentenceCancellation;
    private SubtitleOverlay[] _subtitleOverlays = [];
    private SubtitleOverlay? _sentenceSubtitle;
    private bool _hoverPaused;
    private bool _appliedInteractive;
    private bool _appliedHideTurkish;
    private TurkishSubtitleTrack _appliedTurkishTrack;
    private int _vocabularyFlushTicks;

    private sealed record SubtitlePresentation(int Id, bool Concealed, bool Bitmap, bool Interactive)
    {
        public bool UsesTextOverlay => !Bitmap && (Concealed || Interactive);
    }

    private sealed class SubtitleOverlay(Border host, bool secondary)
    {
        public Border Host { get; } = host;
        public bool Secondary { get; } = secondary;
        public string Text { get; set; } = "";
        public SubtitlePresentation? Presentation { get; set; }
        public StackPanel? Content { get; set; }
        public Border? Mask { get; set; }
        public bool Revealed { get; set; }
    }

    private sealed class WordChip(SubtitleOverlay subtitle, Border border, OutlinedText text, string key, string display)
    {
        public SubtitleOverlay Subtitle { get; } = subtitle;
        public Border Border { get; } = border;
        public OutlinedText Text { get; } = text;
        public string Key { get; } = key;
        public string Display { get; } = display;
    }

    private void InitializeVocabulary()
    {
        _translationHttpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        _translationHttpClient.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
        _wordTranslator = new WordTranslator(_translationHttpClient);
        _subtitleOverlays = [new(InteractiveSubtitleHost, secondary: false), new(SecondarySubtitleHost, secondary: true)];
        foreach (var subtitle in _subtitleOverlays)
        {
            subtitle.Host.PointerEntered += (_, e) =>
            {
                if (e.Pointer.Type == PointerType.Mouse) SetSubtitleRevealed(subtitle, true);
            };
            subtitle.Host.PointerExited += (_, _) => SetSubtitleRevealed(subtitle, false);
        }

        _subtitleWordTimer.Tick += (_, _) => PollSubtitleText();
        _wordHoverLeaveTimer.Tick += (_, _) => EndWordHover();
        VocabularyButton.Click += (_, _) => ToggleVocabularyWindow();
        OpenVocabularyButton.Click += (_, _) =>
        {
            SubtitlePickerPopup.IsOpen = false;
            ToggleVocabularyWindow();
        };
        InteractiveSubtitlesCheckBox.IsCheckedChanged += (_, _) =>
        {
            var enabled = InteractiveSubtitlesCheckBox.IsChecked == true;
            if (_vocabulary.Settings.Enabled == enabled) return;
            _vocabulary.UpdateSettings(_vocabulary.Settings with { Enabled = enabled });
            if (enabled) ShowStatusNotification("Etkileşimli altyazı açık: bir kelimenin üzerine gel, tıklayıp listeye ekle");
        };
        VideoFrame.SizeChanged += (_, _) => RenderSubtitleOverlays();
        _vocabulary.Changed += (_, _) => OnVocabularyChanged();

        Closed += (_, _) =>
        {
            _subtitleWordTimer.Stop();
            _wordHoverLeaveTimer.Stop();
            _hoverCancellation?.Cancel();
            CloseSentenceCard();
            _vocabularyWindow?.Close();
            _vocabulary.FlushIfDirty();
            _translationHttpClient?.Dispose();
        };
        OnVocabularyChanged();
    }

    private void OnVocabularyChanged()
    {
        var settings = _vocabulary.Settings;
        if (_appliedInteractive != settings.Enabled || _appliedHideTurkish != settings.HideTurkishSubtitles
            || _appliedTurkishTrack != settings.TurkishSubtitleTrack)
        {
            _appliedInteractive = settings.Enabled;
            _appliedHideTurkish = settings.HideTurkishSubtitles;
            _appliedTurkishTrack = settings.TurkishSubtitleTrack;
            UpdateSubtitlePresentation();
            if (_appliedInteractive || _appliedHideTurkish) _subtitleWordTimer.Start();
            else _subtitleWordTimer.Stop();
        }
        if (InteractiveSubtitlesCheckBox.IsChecked != _vocabulary.Settings.Enabled)
            InteractiveSubtitlesCheckBox.IsChecked = _vocabulary.Settings.Enabled;
        OpenVocabularyButton.Content = $"Bilinmeyen Kelimeler Listesi ({_vocabulary.Count})";
        ToolTip.SetTip(VocabularyButton, $"Bilinmeyen kelimeler listesi ({_vocabulary.Count})");
        RefreshWordChips();
    }

    private void UpdateSubtitlePresentation()
    {
        foreach (var subtitle in _subtitleOverlays)
        {
            var presentation = GetSubtitlePresentation(subtitle.Secondary);
            if (subtitle.Presentation == presentation) continue;
            subtitle.Presentation = presentation;
            subtitle.Revealed = false;
            SetOverlayText(subtitle, "", force: true);
        }
        ApplySubtitleVisibility();
    }

    private SubtitlePresentation? GetSubtitlePresentation(bool secondary)
    {
        if (!_subtitleMediaReady || !_preferences.SubtitlesVisible || !(_appliedInteractive || _appliedHideTurkish)
            || ReadCurrentSubtitleTrackId(secondary) is not { } id) return null;

        var codec = ReadCurrentSubtitleProperty(secondary, "codec", "");
        var bitmap = codec is "hdmv_pgs_subtitle" or "dvd_subtitle" or "dvb_subtitle" or "xsub";
        var concealed = _appliedHideTurkish && (_appliedTurkishTrack switch
        {
            TurkishSubtitleTrack.Primary => !secondary,
            TurkishSubtitleTrack.Secondary => secondary,
            _ => IsCurrentSubtitleTurkish(secondary)
        });
        return new SubtitlePresentation(id, concealed, bitmap, _appliedInteractive);
    }

    private bool IsCurrentSubtitleTurkish(bool secondary)
    {
        var language = ReadCurrentSubtitleProperty(secondary, "lang", "");
        var title = ReadCurrentSubtitleProperty(secondary, "title", "");
        var path = ReadCurrentSubtitleProperty(secondary, "external-filename", "");
        if (TurkishSubtitleRules.IsTurkish(language, title, path)) return true;
        if (string.IsNullOrEmpty(path) || _currentVideo is not { } video) return false;

        try
        {
            var source = _subtitleCache.FindSynchronizationSource(path) ?? path;
            return TurkishSubtitleRules.IsTurkish(language, title, source)
                || PathsEqual(source, _subtitleCache.DownloadPath(video, "tr"));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return false;
        }
    }

    private void ApplySubtitleVisibility()
    {
        var visible = _preferences.SubtitlesVisible;
        try
        {
            if (_subtitleOverlays.Length == 0)
            {
                Player.SetProperty("sub-visibility", visible);
                Player.SetProperty("secondary-sub-visibility", visible);
                return;
            }

            foreach (var subtitle in _subtitleOverlays)
            {
                var presentation = subtitle.Presentation;
                var nativeVisible = visible && (_subtitleMediaReady || !(_appliedInteractive || _appliedHideTurkish))
                    && (presentation is null || (!presentation.UsesTextOverlay && (!presentation.Concealed || subtitle.Revealed)));
                Player.SetProperty(subtitle.Secondary ? "secondary-sub-visibility" : "sub-visibility", nativeVisible);
            }
        }
        catch (MpvException exception)
        {
            AppLogger.Error("Subtitle visibility could not be changed", exception);
        }
    }

    private void PollSubtitleText()
    {
        if (++_vocabularyFlushTicks >= 60)
        {
            _vocabularyFlushTicks = 0;
            _vocabulary.FlushIfDirty();
        }

        if (_timelineClosing) return;
        foreach (var subtitle in _subtitleOverlays)
        {
            if (subtitle.Presentation?.UsesTextOverlay != true) continue;
            var text = "";
            try { text = Player.GetProperty<string>(subtitle.Secondary ? "secondary-sub-text" : "sub-text") ?? ""; }
            catch (MpvException) { }
            SetOverlayText(subtitle, text.Trim());
        }
    }

    private void SetOverlayText(SubtitleOverlay subtitle, string text, bool force = false)
    {
        if (subtitle.Text == text && !force) return;
        if (_sentenceSubtitle == subtitle) CloseSentenceCard();
        subtitle.Text = text;
        RenderSubtitleOverlay(subtitle);
        foreach (var key in _wordChips.Where(chip => chip.Subtitle == subtitle).Select(chip => chip.Key).Distinct())
            _vocabulary.RecordSeen(key);
    }

    private void ResetSubtitleOverlays()
    {
        EndWordHover(resume: false);
        CloseSentenceCard();
        foreach (var subtitle in _subtitleOverlays)
        {
            subtitle.Presentation = null;
            subtitle.Revealed = false;
            SetOverlayText(subtitle, "", force: true);
        }
    }

    private void RenderSubtitleOverlays()
    {
        foreach (var subtitle in _subtitleOverlays) RenderSubtitleOverlay(subtitle);
    }

    private void RenderSubtitleOverlay(SubtitleOverlay subtitle)
    {
        if (_hoverChip?.Subtitle == subtitle) EndWordHover();
        _wordChips.RemoveAll(chip => chip.Subtitle == subtitle);
        var host = subtitle.Host;
        var presentation = subtitle.Presentation;
        var lines = SubtitleWordTokenizer.Tokenize(subtitle.Text);
        subtitle.Content = null;
        subtitle.Mask = null;
        if (presentation is null || (lines.Count == 0 && !(presentation is { Bitmap: true, Concealed: true })))
        {
            host.Child = null;
            host.IsVisible = false;
            subtitle.Revealed = false;
            return;
        }

        var frameWidth = Math.Max(VideoFrame.Bounds.Width, 320);
        var frameHeight = Math.Max(VideoFrame.Bounds.Height, 180);
        var scale = Math.Max(0.35, frameHeight / 720.0);
        var family = new FontFamily(SubtitleAppearanceRules.NormalizeFontFamily(_preferences.SubtitleFontFamily));
        var weight = _preferences.SubtitleBold ? FontWeight.Bold : FontWeight.Normal;
        var style = _preferences.SubtitleItalic ? FontStyle.Italic : FontStyle.Normal;
        var typeface = new Typeface(family, style, weight);
        // libass sizes text so that ascent + descent equals the configured size, not the em square.
        var emRatio = 0.9;
        if (FontManager.Current.TryGetGlyphTypeface(typeface, out var glyphs) && glyphs.Metrics is var metrics
            && metrics.DesignEmHeight > 0)
        {
            var cell = Math.Abs(metrics.Ascent) + Math.Abs(metrics.Descent);
            var ratio = (double)metrics.DesignEmHeight / cell;
            if (cell > 0 && ratio is >= 0.6 and <= 1.2) emRatio = ratio;
        }
        var fontSize = Math.Max(8, _preferences.SubtitleFontSize * scale * emRatio);
        var outline = _preferences.SubtitleBackgroundEnabled ? 0 : _preferences.SubtitleOutlineSize * scale;
        var shadow = _preferences.SubtitleBackgroundEnabled ? 0 : _preferences.SubtitleShadowOffset * scale;
        var normalBrush = new SolidColorBrush(Color.Parse(SubtitleAppearanceRules.NormalizeTextColor(_preferences.SubtitleTextColor)));
        var alignment = SubtitleAppearanceRules.NormalizeHorizontalAlignment(_preferences.SubtitleHorizontalAlignment) switch
        {
            SubtitleAppearanceRules.LeftAlignment => HorizontalAlignment.Left,
            SubtitleAppearanceRules.RightAlignment => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Center
        };

        OutlinedText CreateText(string value, IBrush brush) => new()
        {
            Text = value,
            Typeface = typeface,
            FontSize = fontSize,
            OutlineWidth = outline,
            ShadowOffset = shadow,
            Foreground = brush,
            IsHitTestVisible = false,
            Margin = new Thickness(-Math.Ceiling(outline + shadow), 0)
        };

        var stack = new StackPanel { HorizontalAlignment = alignment };
        foreach (var line in lines)
        {
            var wrap = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = alignment };
            foreach (var token in line)
            {
                var group = new StackPanel { Orientation = Orientation.Horizontal };
                if (token.Prefix.Length > 0) group.Children.Add(CreateText(token.Prefix, normalBrush));
                if (token.Word is { } word)
                {
                    var text = CreateText(word, normalBrush);
                    var border = new Border
                    {
                        Background = Brushes.Transparent,
                        CornerRadius = new CornerRadius(6),
                        Child = text
                    };
                    if (presentation.Interactive)
                    {
                        var chip = new WordChip(subtitle, border, text, token.Key!, word);
                        _wordChips.Add(chip);
                        ApplyChipVisual(chip, hovered: false, normalBrush);
                    }
                    group.Children.Add(border);
                }
                group.Children.Add(CreateText(token.Suffix + " ", normalBrush));
                wrap.Children.Add(group);
            }
            stack.Children.Add(wrap);
        }

        host.Tag = normalBrush;
        subtitle.Content = stack;
        if (presentation.Concealed)
        {
            subtitle.Mask = new Border
            {
                Background = Brush.Parse("#D9202020"),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 3),
                Child = new TextBlock
                {
                    Text = "Türkçe altyazı",
                    FontSize = Math.Clamp(fontSize * 0.6, 12, 20),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            host.Child = new Grid { Children = { stack, subtitle.Mask } };
        }
        else host.Child = stack;
        host.HorizontalAlignment = alignment;
        host.MaxWidth = frameWidth * 0.92;
        var bottom = (100 - _preferences.SubtitlePosition) / 100.0 * frameHeight + _preferences.SubtitleMargin * scale;
        host.Margin = subtitle.Secondary
            ? new Thickness(12, Math.Max(14, _preferences.SubtitleMargin * scale), 12, 0)
            : new Thickness(12, 0, 12, Math.Min(bottom, frameHeight * 0.85));
        host.Background = _preferences.SubtitleBackgroundEnabled && !presentation.Bitmap
            ? new SolidColorBrush(Color.FromArgb((byte)Math.Round(_preferences.SubtitleBackgroundOpacity * 255.0 / 100), 0, 0, 0))
            : Brushes.Transparent;
        host.IsVisible = true;
        UpdateSubtitleMask(subtitle);
    }

    private void SetSubtitleRevealed(SubtitleOverlay subtitle, bool revealed)
    {
        if (subtitle.Presentation?.Concealed != true || subtitle.Revealed == revealed || !subtitle.Host.IsVisible) return;
        subtitle.Revealed = revealed;
        UpdateSubtitleMask(subtitle);
        if (subtitle.Presentation.Bitmap) ApplySubtitleVisibility();
        if (revealed) return;
        if (_hoverChip?.Subtitle == subtitle) EndWordHover();
        if (_sentenceSubtitle == subtitle) CloseSentenceCard();
    }

    private static void UpdateSubtitleMask(SubtitleOverlay subtitle)
    {
        if (subtitle.Mask is not { } mask || subtitle.Content is not { } content) return;
        mask.Opacity = subtitle.Revealed ? 0 : 1;
        mask.IsHitTestVisible = false;
        content.Opacity = subtitle.Revealed ? 1 : 0;
        content.IsHitTestVisible = subtitle.Revealed;
    }

    private SubtitleOverlay? HitTestSubtitle(Point rootPoint) => _subtitleOverlays.FirstOrDefault(subtitle =>
        subtitle.Host.IsVisible && (subtitle.Presentation?.Concealed != true || subtitle.Revealed)
        && subtitle.Host.TranslatePoint(new Point(0, 0), RootPanel) is { } origin
        && new Rect(origin, subtitle.Host.Bounds.Size).Contains(rootPoint));

    private WordChip? HitTestWordChip(Point rootPoint)
    {
        foreach (var chip in _wordChips)
        {
            if (chip.Subtitle.Presentation?.Concealed == true && !chip.Subtitle.Revealed) continue;
            if (chip.Border.TranslatePoint(new Point(0, 0), RootPanel) is not { } origin) continue;
            var rect = new Rect(origin, chip.Border.Bounds.Size).Inflate(new Thickness(2, 3));
            if (rect.Contains(rootPoint)) return chip;
        }
        return null;
    }

    private void UpdateWordHoverFromPointer(PointerEventArgs e)
    {
        if (!_vocabulary.Settings.Enabled || SentenceCard.IsVisible) return;
        var chip = HitTestWordChip(e.GetPosition(RootPanel));
        if (chip is not null)
        {
            if (!ReferenceEquals(chip, _hoverChip)) BeginWordHover(chip);
            else _wordHoverLeaveTimer.Stop();
        }
        else if (_hoverChip is not null && !_wordHoverLeaveTimer.IsEnabled)
        {
            _wordHoverLeaveTimer.Start();
        }
    }

    private bool TryClickWord(PointerPressedEventArgs e)
    {
        if (!_vocabulary.Settings.Enabled) return false;
        if (!e.GetCurrentPoint(RootPanel).Properties.IsLeftButtonPressed) return false;
        var chip = HitTestWordChip(e.GetPosition(RootPanel));
        if (chip is null) return false;
        if (!ReferenceEquals(chip, _hoverChip)) BeginWordHover(chip);
        ToggleWordKnown(chip);
        return true;
    }

    private void ApplyChipVisual(WordChip chip, bool hovered, IBrush? normalBrush = null)
    {
        normalBrush ??= chip.Subtitle.Host.Tag as IBrush ?? Brushes.White;
        var listed = _vocabulary.Contains(chip.Key);
        chip.Text.Foreground = listed ? UnknownWordBrush : normalBrush;
        chip.Border.Background = hovered ? (listed ? UnknownWordHoverBrush : KnownWordHoverBrush) : Brushes.Transparent;
    }

    private void RefreshWordChips()
    {
        foreach (var chip in _wordChips) ApplyChipVisual(chip, ReferenceEquals(chip, _hoverChip));
    }

    private void BeginWordHover(WordChip chip)
    {
        _wordHoverLeaveTimer.Stop();
        if (_hoverChip is not null && !ReferenceEquals(_hoverChip, chip)) ApplyChipVisual(_hoverChip, hovered: false);
        _hoverChip = chip;
        ApplyChipVisual(chip, hovered: true);

        if (_vocabulary.Settings.PauseOnHover && _isPlaying && !_hoverPaused && _currentVideo is not null)
        {
            _hoverPaused = true;
            SetPlayback(play: false);
        }

        _hoverCancellation?.Cancel();
        _hoverCancellation = new CancellationTokenSource();
        _ = LoadWordCardAsync(chip, _hoverCancellation.Token);
    }

    private void EndWordHover(bool resume = true)
    {
        _wordHoverLeaveTimer.Stop();
        _hoverCancellation?.Cancel();
        if (_hoverChip is not null) ApplyChipVisual(_hoverChip, hovered: false);
        _hoverChip = null;
        _hoverTranslation = null;
        WordCard.Opacity = 0;
        WordCard.IsVisible = false;
        if (!_hoverPaused) return;
        _hoverPaused = false;
        if (resume && _currentVideo is not null && !_isPlaying && !_timelineClosing) SetPlayback(play: true);
    }

    private void SetPlayback(bool play)
    {
        _isPlaying = play;
        Player.SetProperty("pause", !play);
        UpdatePlaybackButton();
        UpdatePlaybackPollingInterval();
    }

    private async Task LoadWordCardAsync(WordChip chip, CancellationToken token)
    {
        var settings = _vocabulary.Settings;
        _hoverTranslation = null;
        if (_vocabulary.Get(chip.Key) is { Translation.Length: > 0 } saved)
        {
            _hoverTranslation = new WordTranslation(saved.Translation, saved.Alternatives, "");
            UpdateWordCard(chip, loading: false, failed: false);
        }
        else
        {
            UpdateWordCard(chip, loading: true, failed: false);
        }

        try
        {
            if (_hoverTranslation is null)
            {
                await Task.Delay(110, token);
                var translation = await _wordTranslator!.TranslateWordAsync(chip.Key, settings.TargetLanguage, token);
                if (token.IsCancellationRequested) return;
                _hoverTranslation = translation;
                if (_vocabulary.Get(chip.Key) is { Translation.Length: 0 } pending)
                    _vocabulary.Add(pending with { Translation = translation.Text, Alternatives = [.. translation.Alternatives] });
                UpdateWordCard(chip, loading: false, failed: false);
            }

        }
        catch (Exception exception) when (!token.IsCancellationRequested
            && exception is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            if (_hoverTranslation is null) UpdateWordCard(chip, loading: false, failed: true);
        }
        catch (OperationCanceledException) { }
    }

    private void CloseSentenceCard()
    {
        _sentenceCancellation?.Cancel();
        _sentenceCancellation?.Dispose();
        _sentenceCancellation = null;
        _sentenceSubtitle = null;
        SentenceCard.IsVisible = false;
    }

    private static string GetSubtitleSentence(SubtitleOverlay subtitle) =>
        string.Join(' ', subtitle.Text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    private bool TryShowSentenceCard(Point rootPoint)
    {
        if (!_vocabulary.Settings.Enabled || HitTestSubtitle(rootPoint) is not { Text.Length: > 0 } subtitle) return false;
        CloseSentenceCard();
        var sentence = GetSubtitleSentence(subtitle);
        EndWordHover();
        _sentenceSubtitle = subtitle;
        SentenceCardText.Text = sentence;
        SentenceCardTranslation.IsVisible = true;
        SentenceCardTranslation.Text = "Çevriliyor…";
        var point = RootPanel.TranslatePoint(rootPoint, WordCardLayer) ?? rootPoint;
        SentenceCard.IsVisible = true;
        PositionSentenceCard(point);
        _sentenceCancellation = new CancellationTokenSource();
        _ = TranslateSentenceCardAsync(sentence, point, _sentenceCancellation.Token);
        return true;
    }

    private void PositionSentenceCard(Point point)
    {
        var width = Math.Max(0, Math.Min(380, WordCardLayer.Bounds.Width - 16));
        SentenceCard.Width = width;
        SentenceCard.Measure(new Size(width, double.PositiveInfinity));
        Canvas.SetLeft(SentenceCard, Math.Clamp(point.X - width / 2, 8, Math.Max(8, WordCardLayer.Bounds.Width - width - 8)));
        Canvas.SetTop(SentenceCard, Math.Max(8, point.Y - SentenceCard.DesiredSize.Height - 12));
    }

    private async Task TranslateSentenceCardAsync(string sentence, Point point, CancellationToken token)
    {
        try
        {
            var translated = await _wordTranslator!.TranslateSentenceAsync(sentence, _vocabulary.Settings.TargetLanguage, token);
            if (!token.IsCancellationRequested)
            {
                SentenceCardTranslation.Text = translated;
                PositionSentenceCard(point);
            }
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {
            if (!token.IsCancellationRequested)
            {
                SentenceCardTranslation.Text = "Çeviri alınamadı";
                PositionSentenceCard(point);
            }
        }
    }

    private void UpdateWordCard(WordChip chip, bool loading, bool failed)
    {
        if (!ReferenceEquals(chip, _hoverChip)) return;
        var listed = _vocabulary.Contains(chip.Key);
        var pair = _hoverTranslation is { SourceLanguage.Length: > 0 } t
            ? $"   ·   {t.SourceLanguage.ToUpperInvariant()} → {_vocabulary.Settings.TargetLanguage.ToUpperInvariant()}" : "";
        WordCardWord.Text = chip.Display + pair;
        WordCardTranslation.Text = failed ? "Çeviri alınamadı"
            : loading ? "Çevriliyor…" : _hoverTranslation?.Text ?? "";
        WordCardTranslation.Foreground = new SolidColorBrush(Color.Parse(failed ? "#FF8A80" : loading ? "#8C8C8C" : "#F5F5F5"));
        var alternatives = _hoverTranslation?.Alternatives ?? [];
        WordCardAlternatives.IsVisible = alternatives.Count > 0;
        WordCardAlternatives.Text = string.Join("\n", alternatives);
        WordCardBadge.IsVisible = listed;
        WordCardBadgeText.Text = "★ LİSTEDE";
        WordCardHint.Text = failed ? "İnternet bağlantını kontrol et. Yine de tıklayarak listeye ekleyebilirsin."
            : listed ? "Tıkla: listeden çıkar" : "Tıkla: bilinmeyen kelimelere ekle";
        PositionWordCard(chip);
        WordCard.IsVisible = true;
        WordCard.Opacity = 1;
    }

    private void PositionWordCard(WordChip chip)
    {
        var layerWidth = WordCardLayer.Bounds.Width;
        var layerHeight = WordCardLayer.Bounds.Height;
        if (chip.Border.TranslatePoint(new Point(0, 0), WordCardLayer) is not { } origin || layerWidth <= 0) return;
        WordCard.Measure(new Size(Math.Max(190, layerWidth - 16), double.PositiveInfinity));
        var size = WordCard.DesiredSize;
        var x = Math.Clamp(origin.X + chip.Border.Bounds.Width / 2 - size.Width / 2, 8, Math.Max(8, layerWidth - size.Width - 8));
        var y = origin.Y - size.Height - 10;
        if (y < 8) y = Math.Min(origin.Y + chip.Border.Bounds.Height + 10, Math.Max(8, layerHeight - size.Height - 8));
        Canvas.SetLeft(WordCard, x);
        Canvas.SetTop(WordCard, y);
    }

    private void ToggleWordKnown(WordChip chip)
    {
        if (_vocabulary.Contains(chip.Key))
        {
            _vocabulary.Remove(chip.Key);
            ShowStatusNotification($"“{chip.Display}” listeden çıkarıldı");
        }
        else
        {
            _vocabulary.Add(new VocabularyEntry
            {
                Word = chip.Key,
                Display = chip.Display,
                Translation = _hoverTranslation?.Text ?? "",
                Alternatives = [.. _hoverTranslation?.Alternatives ?? []],
                Context = GetSubtitleSentence(chip.Subtitle),
                Source = _currentVideo is { } video ? Path.GetFileNameWithoutExtension(video) : "",
                AddedAt = DateTime.Now
            });
            ShowStatusNotification($"“{chip.Display}” bilinmeyen kelimelere eklendi");
        }
        if (ReferenceEquals(chip, _hoverChip)) UpdateWordCard(chip, loading: false, failed: false);
    }

    private void ToggleVocabularyWindow()
    {
        if (_vocabularyWindow is { } open)
        {
            open.Close();
            return;
        }
        _vocabularyWindow = new VocabularyWindow(_vocabulary);
        _vocabularyWindow.Closed += (_, _) => _vocabularyWindow = null;
        _vocabularyWindow.Show(this);
    }
}
