using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Reflection;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Win32;
using HanumanInstitute.LibMpv;
using VideoPlayer;
using VideoPlayer.Core;

internal static partial class Program
{
    private static readonly TimeSpan OperationTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan MediaSynchronizationTimeout = TimeSpan.FromMinutes(10);

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Contains("-i")) return RunSlowSynchronizer(args);
        if (args.Length is not (2 or 4) || !Directory.Exists(args[0]))
        {
            Console.Error.WriteLine("Usage: dotnet run --project tools/SubtitleAutomationCheck -- tests/VideoPlayer.Tests/TestData artifacts/subtitle-ui-check [video subtitle]");
            return 2;
        }
        var fixtures = Path.GetFullPath(args[0]);
        var output = Directory.CreateDirectory(Path.GetFullPath(args[1])).FullName;
        var profile = Path.Combine(output, $"profile-{Guid.NewGuid():N}");
        Environment.SetEnvironmentVariable("PANTHEON_DATA_DIRECTORY", profile);
        var preferences = new PlayerPreferences
        {
            PreferredAudioTrackIndex = 2,
            AutoHideBottom = false,
            AutoHideHeader = false,
            SubtitleSearchLanguage = "tr",
            OpenSubtitlesApiKey = "fixture-key",
            Muted = true,
            PlaybackSpeed = 1.5
        };
        new PlayerPreferencesStore(Path.Combine(profile, "settings.json")).Save(preferences);
        var resumedVideo = Path.Combine(fixtures, "speech.mkv");
        new PlaybackProgressStore(Path.Combine(profile, "playback.json"))
            .Save(resumedVideo, new PlaybackProgress(15, PlaybackSpeed: 1.5));
        return AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont()
            .With(new Win32PlatformOptions { RenderingMode = [Win32RenderingMode.AngleEgl, Win32RenderingMode.Software] })
            .AfterSetup(builder =>
            {
                var lifetime = (IClassicDesktopStyleApplicationLifetime)builder.Instance!.ApplicationLifetime!;
                var repository = new FixtureRepository(File.ReadAllText(Path.Combine(fixtures, "speech-reference.srt")));
                lifetime.Startup += async (_, _) =>
                {
                    var exitCode = 0;
                    try
                    {
                        var initialWindow = lifetime.MainWindow;
                        var window = new MainWindow(Array.Empty<string>(), new HttpClient(repository));
                        lifetime.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                        lifetime.MainWindow = window;
                        window.Show();
                        initialWindow?.Close();
                        await Task.Yield();
                        VerifyPopupPointerRouting(window);
                        await VerifyPlaybackSpeedAsync(window, resumedVideo, Path.Combine(fixtures, "chapters.mkv"),
                            Path.Combine(fixtures, "multitrack.mkv"), preferences);
                        await VerifyQueueAudioLanguageAsync(window, fixtures, output, preferences);
                        await VerifyTrackHistoryAsync(window, fixtures, output, preferences);
                        await VerifyDualSubtitlesAsync(window, fixtures, output, preferences);
                        await VerifyAsync(window, fixtures, output, profile, preferences, repository);
                        if (args.Length == 4)
                            await VerifyExternalSubtitleAsync(window, args[2], args[3], profile, preferences);
                        Console.WriteLine("PASS: online repository search/download, local and embedded subtitle precedence, real speech sync, playback, cache, manual adjustment, media/audio switching and cancellation (controlled HTTP repository).");
                    }
                    catch (Exception exception)
                    {
                        Console.Error.WriteLine(exception);
                        exitCode = 1;
                    }
                    if (lifetime.MainWindow is { } playerWindow)
                    {
                        var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                        playerWindow.Closed += (_, _) => closed.TrySetResult();
                        playerWindow.Close();
                        await closed.Task;
                    }
                    lifetime.Shutdown(exitCode);
                };
            }).StartWithClassicDesktopLifetime(args);
    }

    private static async Task VerifyPlaybackSpeedAsync(MainWindow window, string resumedVideo, string nextVideo,
        string lastVideo, PlayerPreferences preferences)
    {
        var player = window.FindControl<ToneMappedVideoView>("VideoSurface")!.MpvContext;
        var speedLabel = window.FindControl<TextBlock>("SpeedLabel")!;
        Require(player.GetProperty<double>("speed") == 1 && speedLabel.Text == "1.00×",
            "The player must ignore the previously saved global speed at startup.");
        Invoke(window, "SavePreferences", preferences with { AutoFindSubtitles = false });

        Invoke(window, "OpenVideosFromAnotherInstance", (object)new[] { resumedVideo, nextVideo, lastVideo });
        await WaitUntilAsync(() => player.GetProperty<string>("path") == resumedVideo
            && player.GetProperty<double>("time-pos") >= 15);
        Require(player.GetProperty<double>("speed") == 1 && speedLabel.Text == "1.00×",
            "Resuming a video must restore its position at 1× speed.");
        Invoke(window, "SetPlaybackSpeed", 1.5);
        Require(player.GetProperty<double>("speed") == 1.5 && speedLabel.Text == "1.50×",
            "Changing speed must take effect during playback.");

        Invoke(window, "PlayNextQueuedVideo");
        await WaitUntilAsync(() => player.GetProperty<string>("path") == nextVideo);
        Require(player.GetProperty<double>("speed") == 1.5 && speedLabel.Text == "1.50×",
            "Skipping to the next queued video must keep the selected speed.");

        await WaitUntilAsync(() => player.GetProperty<string>("path") == lastVideo);
        Require(player.GetProperty<double>("speed") == 1.5 && speedLabel.Text == "1.50×",
            "Automatically advancing the queue must keep the selected speed.");

        Open(window, nextVideo);
        await WaitUntilAsync(() => player.GetProperty<string>("path") == nextVideo);
        Require(player.GetProperty<double>("speed") == 1 && speedLabel.Text == "1.00×",
            "Opening another video must reset playback speed to 1×.");
        Console.WriteLine("PASS: opening a video starts at 1× and queue transitions retain the selected speed.");
    }

    private static async Task VerifyQueueAudioLanguageAsync(MainWindow window, string fixtures, string output, PlayerPreferences preferences)
    {
        var directory = Directory.CreateDirectory(Path.Combine(output, $"queue-audio-{Guid.NewGuid():N}")).FullName;
        var source = Path.Combine(fixtures, "multitrack.mkv");
        var first = Path.Combine(directory, "First.mkv");
        var withoutTurkish = Path.Combine(directory, "Without Turkish.mkv");
        var reordered = Path.Combine(directory, "Reordered.mkv");
        var remembered = Path.Combine(directory, "Remembered.mkv");
        var standalone = Path.Combine(directory, "Standalone.mkv");
        File.Copy(source, first);
        File.Copy(Path.Combine(fixtures, "speech.mkv"), withoutTurkish);
        File.Copy(source, remembered);
        File.Copy(source, standalone);

        var remux = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "SubtitleTools", "ffmpeg.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true
        };
        foreach (var arg in new[] { "-v", "error", "-i", source, "-map", "0:v:0", "-map", "0:a:1", "-map", "0:a:0",
            "-c", "copy", "-metadata:s:a:0", "language=tr-TR", "-disposition:a:0", "0", "-disposition:a:1", "default", reordered })
            remux.ArgumentList.Add(arg);
        using var ffmpeg = Process.Start(remux)!;
        var error = ffmpeg.StandardError.ReadToEndAsync();
        await ffmpeg.WaitForExitAsync();
        Require(ffmpeg.ExitCode == 0, await error);

        var player = window.FindControl<ToneMappedVideoView>("VideoSurface")!.MpvContext;
        var audio = window.FindControl<ListBox>("AudioTrackList")!;
        var history = (PlaybackProgressStore)typeof(MainWindow).GetField("_playbackProgressStore",
            BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        history.Save(remembered, new PlaybackProgress(0, AudioTrackId: 1));
        Invoke(window, "SavePreferences", preferences with { AutoFindSubtitles = false, AutoSynchronizeSubtitles = false });

        Invoke(window, "OpenVideosFromAnotherInstance", (object)new[] { first, withoutTurkish, reordered, remembered });
        await WaitUntilAsync(() => player.GetProperty<string>("path") == first && audio.IsEnabled && audio.SelectedIndex == 1);
        player.SetProperty("pause", true);
        audio.SelectedIndex = 2;
        await WaitUntilAsync(() => player.GetProperty<string>("current-tracks/audio/lang") == "tur");

        Invoke(window, "PlayNextQueuedVideo");
        await WaitUntilAsync(() => player.GetProperty<string>("path") == withoutTurkish && audio.IsEnabled);
        Require(player.GetProperty<int>("aid") == 2, "An episode without Turkish must use the normal audio fallback.");
        player.Seek(player.GetProperty<double>("duration") - 0.5, SeekOption.Absolute | SeekOption.Exact).Invoke();
        await WaitUntilAsync(() => player.GetProperty<string>("path") == reordered && audio.IsEnabled);
        Require(player.GetProperty<int>("aid") == 1 && player.GetProperty<string>("current-tracks/audio/lang") == "tr-TR",
            "Autoplay must restore the queue language even after a fallback episode and a track ID change.");

        Invoke(window, "PlayQueuedVideo", 0);
        await WaitUntilAsync(() => player.GetProperty<string>("path") == remembered && audio.IsEnabled);
        Require(player.GetProperty<int>("aid") == 1, "The video's saved English track must take precedence over the queue language.");

        Open(window, standalone);
        await WaitUntilAsync(() => player.GetProperty<string>("path") == standalone && audio.IsEnabled);
        Require(player.GetProperty<int>("aid") == 1, "Opening a fresh video must use its usual audio selection.");
        Console.WriteLine("PASS: queued videos carry the selected audio language across missing languages and mismatched track IDs, with per-file choices taking precedence.");
    }

    private static async Task VerifyTrackHistoryAsync(MainWindow window, string fixtures, string output, PlayerPreferences preferences)
    {
        var directory = Directory.CreateDirectory(Path.Combine(output, $"track-history-{Guid.NewGuid():N}")).FullName;
        var first = Path.Combine(Directory.CreateDirectory(Path.Combine(directory, "first")).FullName, "First.mkv");
        var second = Path.Combine(Directory.CreateDirectory(Path.Combine(directory, "second")).FullName, "Second.mkv");
        var fixture = Path.Combine(fixtures, "multitrack.mkv");
        File.Copy(fixture, first);
        File.Copy(fixture, second);
        var player = window.FindControl<ToneMappedVideoView>("VideoSurface")!.MpvContext;
        var audio = window.FindControl<ListBox>("AudioTrackList")!;
        var subtitles = window.FindControl<ListBox>("SubtitleTrackList")!;
        Invoke(window, "SavePreferences", preferences with
        {
            AutoFindSubtitles = false, AutoSynchronizeSubtitles = false, SubtitleSearchLanguage = "en"
        });

        Open(window, first);
        await WaitUntilAsync(() => player.GetProperty<string>("path") == first && audio.IsEnabled && audio.SelectedIndex == 1
            && subtitles.Items.Count == 3);
        player.SetProperty("pause", true);
        audio.SelectedIndex = 2;
        subtitles.SelectedIndex = 2;
        Invoke(window, "ToggleSubtitles");
        await WaitUntilAsync(() => player.GetProperty<int>("aid") == 2 && player.GetProperty<int>("sid") == 2
            && !player.GetProperty<bool>("sub-visibility"));

        Open(window, second);
        await WaitUntilAsync(() => player.GetProperty<string>("path") == second && audio.IsEnabled && audio.SelectedIndex == 1
            && player.GetProperty<bool>("sub-visibility"));
        player.SetProperty("pause", true);
        audio.SelectedIndex = 0;
        subtitles.SelectedIndex = 0;

        Open(window, first);
        await WaitUntilAsync(() => player.GetProperty<string>("path") == first
            && audio.SelectedIndex == 2 && subtitles.SelectedIndex == 2 && !player.GetProperty<bool>("sub-visibility"));
        var duration = player.GetProperty<double>("duration");
        player.Seek(duration - 0.5, SeekOption.Absolute | SeekOption.Exact).Invoke();
        await WaitUntilAsync(() => !window.FindControl<Slider>("SeekSlider")!.IsEnabled);

        Open(window, second);
        await WaitUntilAsync(() => player.GetProperty<string>("path") == second
            && audio.SelectedIndex == 0 && subtitles.SelectedIndex == 0 && !player.GetProperty<bool>("sub-visibility"));
        Open(window, first);
        await WaitUntilAsync(() => player.GetProperty<string>("path") == first
            && audio.SelectedIndex == 2 && subtitles.SelectedIndex == 2 && !player.GetProperty<bool>("sub-visibility"));
        Console.WriteLine("PASS: per-file audio, embedded subtitles, off selections and visibility survive switching files and finishing playback.");
    }

    private static async Task VerifyDualSubtitlesAsync(MainWindow window, string fixtures, string output, PlayerPreferences preferences)
    {
        var directory = Directory.CreateDirectory(Path.Combine(output, $"dual-{Guid.NewGuid():N}")).FullName;
        var video = Path.Combine(directory, "Dual.mkv");
        var other = Path.Combine(directory, "Other.mkv");
        var english = Path.Combine(directory, "English.srt");
        var turkish = Path.Combine(directory, "Study.tr.srt");
        File.Copy(Path.Combine(fixtures, "speech.mkv"), video);
        File.Copy(Path.Combine(fixtures, "multitrack.mkv"), other);
        await File.WriteAllTextAsync(english, "1\n00:00:00,000 --> 00:00:55,000\nHello\n");
        await File.WriteAllTextAsync(turkish, "1\n00:00:00,000 --> 00:00:55,000\nMerhaba\n");

        var surface = window.FindControl<ToneMappedVideoView>("VideoSurface")!;
        var player = surface.MpvContext;
        var primary = window.FindControl<Border>("InteractiveSubtitleHost")!;
        var secondary = window.FindControl<Border>("SecondarySubtitleHost")!;
        var primaryList = window.FindControl<ListBox>("SubtitleTrackList")!;
        var secondaryList = window.FindControl<ListBox>("SecondarySubtitleTrackList")!;
        var vocabulary = (VocabularyStore)typeof(MainWindow).GetField("_vocabulary", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        var settings = vocabulary.Settings;
        Invoke(window, "SavePreferences", preferences with { AutoFindSubtitles = false, AutoSynchronizeSubtitles = false });
        Open(window, video);
        await WaitUntilAsync(() => player.GetProperty<string>("path") == video
            && (bool)typeof(MainWindow).GetField("_hasAppliedTrackPreferences", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!);
        Invoke(window, "AddSubtitle", english, true, false);
        Invoke(window, "AddSecondarySubtitle", turkish, false);
        await WaitUntilAsync(() => player.GetProperty<string>("sub-text") == "Hello"
            && player.GetProperty<string>("secondary-sub-text") == "Merhaba");
        player.SetProperty("pause", true);
        await WaitUntilAsync(() => secondaryList.SelectedIndex == 1);
        Require(player.GetProperty<bool>("sub-visibility") && player.GetProperty<bool>("secondary-sub-visibility"),
            "Both native subtitle tracks must be visible by default.");
        var withSubtitles = Path.Combine(directory, "dual-visible.png");
        var withoutSubtitles = Path.Combine(directory, "dual-hidden.png");
        await surface.CaptureFrameAsync(withSubtitles, includeSubtitles: true);
        await surface.CaptureFrameAsync(withoutSubtitles);
        Require(!File.ReadAllBytes(withSubtitles).SequenceEqual(File.ReadAllBytes(withoutSubtitles)),
            "The normal screenshot must exclude native subtitles.");
        Require(player.GetProperty<bool>("sub-visibility") && player.GetProperty<bool>("secondary-sub-visibility"),
            "Capturing a screenshot must restore both native subtitle tracks.");

        Invoke(window, "ToggleSubtitles");
        Require(!player.GetProperty<bool>("sub-visibility") && !player.GetProperty<bool>("secondary-sub-visibility"),
            "The CC visibility toggle must hide both tracks.");
        Invoke(window, "ToggleSubtitles");

        vocabulary.UpdateSettings(settings with { HideTurkishSubtitles = true });
        await WaitUntilAsync(() => secondary.IsVisible);
        Require(player.GetProperty<bool>("sub-visibility") && !player.GetProperty<bool>("secondary-sub-visibility"),
            "The Turkish track must be masked while the English subtitle remains visible.");
        VerifyReveal(secondary);

        vocabulary.UpdateSettings(settings with { Enabled = true, HideTurkishSubtitles = true });
        await WaitUntilAsync(() => primary.IsVisible && secondary.IsVisible);
        Require(!player.GetProperty<bool>("sub-visibility") && !player.GetProperty<bool>("secondary-sub-visibility"),
            "Interactive overlays must replace the two native text tracks.");

        Open(window, other);
        await WaitUntilAsync(() => player.GetProperty<string>("path") == other && primaryList.IsEnabled && secondaryList.SelectedIndex == 0
            && primaryList.Items.Count == 3);
        player.SetProperty("pause", true);
        primaryList.SelectedIndex = 1;
        await WaitUntilAsync(() => secondaryList.Items.Count == 2
            && secondaryList.Items[1] is ListBoxItem { Content: string label } && label.Contains("tur", StringComparison.Ordinal));
        secondaryList.SelectedIndex = 1;
        await WaitUntilAsync(() => player.GetProperty<int>("current-tracks/sub/id")
            != player.GetProperty<int>("current-tracks/sub2/id"));
        Open(window, video);
        await WaitUntilAsync(() => player.GetProperty<string>("sub-text") == "Hello"
            && player.GetProperty<string>("secondary-sub-text") == "Merhaba" && secondaryList.SelectedIndex == 1);

        secondaryList.SelectedIndex = 0;
        Invoke(window, "AddSubtitle", turkish, true, false);
        vocabulary.UpdateSettings(settings with { HideTurkishSubtitles = true });
        await WaitUntilAsync(() => primary.IsVisible && !secondary.IsVisible);
        Require(!player.GetProperty<bool>("sub-visibility"), "A single Turkish subtitle must also be masked.");
        VerifyReveal(primary);

        vocabulary.UpdateSettings(settings);
        Invoke(window, "SavePreferences", preferences);
        Console.WriteLine("PASS: native dual subtitles, CC visibility, Turkish masking and mouse reveal in dual and single modes, interactive overlays and selection restore.");
    }

    private static void VerifyReveal(Border host)
    {
        var contents = (Grid)host.Child!;
        Require(contents.Children[0].Opacity == 0 && contents.Children[1].Opacity == 1, "The subtitle must start masked.");
        var pointer = new Avalonia.Input.Pointer(2, PointerType.Mouse, true);
        var properties = new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.Other);
        var root = TopLevel.GetTopLevel(host)!;
        host.RaiseEvent(new PointerEventArgs(InputElement.PointerEnteredEvent, host, pointer, root, default, 0, properties, KeyModifiers.None));
        Require(contents.Children[0].Opacity == 1 && contents.Children[1].Opacity == 0, "Hover must reveal the subtitle.");
        host.RaiseEvent(new PointerEventArgs(InputElement.PointerExitedEvent, host, pointer, root, default, 1, properties, KeyModifiers.None));
        Require(contents.Children[0].Opacity == 0 && contents.Children[1].Opacity == 1, "The subtitle must be masked again when the pointer leaves.");
    }

    private static void VerifyPopupPointerRouting(MainWindow window)
    {
        var popup = window.FindControl<Avalonia.Controls.Primitives.Popup>("SubtitlePickerPopup")!;
        var button = window.FindControl<Button>("SynchronizeSubtitleButton")!;
        popup.IsOpen = true;
        window.UpdateLayout();
        var popupRoot = TopLevel.GetTopLevel(button)
            ?? throw new InvalidOperationException("The subtitle menu must be attached to a visual root.");
        Require(!ReferenceEquals(popupRoot, window), "The subtitle menu must use a separate visual root.");
        var buttonPosition = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), popupRoot)
            ?? throw new InvalidOperationException("The subtitle button must have coordinates in the popup.");
        var pointer = new Avalonia.Input.Pointer(1, PointerType.Mouse, true);
        var properties = new PointerPointProperties(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed);
        var pressed = new PointerPressedEventArgs(button, pointer, popupRoot, buttonPosition, 0, properties, KeyModifiers.None);
        var reachedMenu = false;
        EventHandler<PointerPressedEventArgs> verifyPress = (_, e) =>
        {
            Require(!e.Handled, "The window's resize and queue handlers must not consume subtitle menu presses.");
            reachedMenu = true;
        };
        button.AddHandler(InputElement.PointerPressedEvent, verifyPress, RoutingStrategies.Tunnel);
        button.RaiseEvent(pressed);
        button.RemoveHandler(InputElement.PointerPressedEvent, verifyPress);
        Require(reachedMenu, "The press must reach the subtitle menu control.");
        Require(popup.IsOpen, "Pressing a subtitle menu control must not close or detach the popup.");
        button.RaiseEvent(new PointerEventArgs(InputElement.PointerMovedEvent, button, pointer, popupRoot,
            buttonPosition, 1, properties, KeyModifiers.None));
        button.RaiseEvent(new PointerWheelEventArgs(button, pointer, popupRoot, buttonPosition, 2,
            properties, KeyModifiers.None, new Vector(0, -1)));
        Require(popup.IsOpen, "Moving or scrolling inside the subtitle menu must keep it attached.");
        button.RaiseEvent(new PointerReleasedEventArgs(button, pointer, popupRoot, buttonPosition, 3,
            new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
        var root = window.FindControl<Grid>("RootPanel")!;
        root.RaiseEvent(new PointerPressedEventArgs(root, pointer, window,
            new Point(window.Bounds.Width / 2, window.Bounds.Height / 2), 4, properties, KeyModifiers.None));
        Require(!popup.IsOpen, "Pressing the main window must still dismiss the subtitle menu.");
        Console.WriteLine("PASS: subtitle popup presses, movement and scrolling preserve the popup visual tree.");
    }

    private static async Task VerifyExternalSubtitleAsync(MainWindow window, string video, string subtitle,
        string profile, PlayerPreferences preferences)
    {
        Invoke(window, "SavePreferences", preferences with { AutoFindSubtitles = false, AutoSynchronizeSubtitles = false });
        var player = window.FindControl<ToneMappedVideoView>("VideoSurface")!.MpvContext;
        var originalHash = System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(subtitle));
        Open(window, Path.GetFullPath(video));
        await WaitUntilAsync(() => string.Equals(player.GetProperty<string>("path"), Path.GetFullPath(video), StringComparison.OrdinalIgnoreCase)
            && player.GetProperty<double>("duration") > 0
            && window.FindControl<Button>("SynchronizeSubtitleButton")!.IsEnabled
            && (bool)typeof(MainWindow).GetField("_hasAppliedTrackPreferences", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!);
        Invoke(window, "AddSubtitle", Path.GetFullPath(subtitle), true, false);
        player.SetProperty("pause", false);
        VerifyPopupPointerRouting(window);
        window.FindControl<Button>("SynchronizeSubtitleButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntilAsync(() => typeof(MainWindow).GetField("_subtitleAutomationCancellation",
            BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window) is null, MediaSynchronizationTimeout);
        var result = SelectedExternalSubtitle(player);
        Require(result.EndsWith(".synced.srt", StringComparison.Ordinal) && SubtitleFileCache.IsValidSrt(result),
            $"The supplied subtitle must synchronize successfully: {window.FindControl<TextBlock>("SubtitleAutomationStatus")!.Text}");
        Require(new SubtitleFileCache(Path.Combine(profile, "Subtitles")).FindSynchronizationSource(result) == Path.GetFullPath(subtitle),
            "The synchronized output must refer to the supplied original subtitle.");
        var currentHash = System.Security.Cryptography.SHA256.HashData(await File.ReadAllBytesAsync(subtitle));
        Require(originalHash.SequenceEqual(currentHash),
            "Synchronization must preserve the supplied subtitle file.");
        Require(!player.GetProperty<bool>("pause"), "The supplied video must keep playing during synchronization.");
        Console.WriteLine($"PASS: supplied video/subtitle synchronized with uninterrupted playback; output: {result}");
    }

    private static async Task VerifyAsync(MainWindow window, string fixtures, string output, string profile, PlayerPreferences preferences, FixtureRepository repository)
    {
        var mediaDirectory = Directory.CreateDirectory(Path.Combine(output, $"media-{Guid.NewGuid():N}")).FullName;
        var first = Path.Combine(mediaDirectory, "Example.Show.S01E01.mkv");
        var second = Path.Combine(mediaDirectory, "Example.Show.S01E02.mkv");
        File.Copy(Path.Combine(fixtures, "speech.mkv"), first);
        File.Copy(Path.Combine(fixtures, "speech.mkv"), second);
        var localSubtitle = Path.ChangeExtension(first, ".srt");
        var localContent = "1\n00:00:00,000 --> 00:00:55,000\nLOCAL_ONLY\n";
        await File.WriteAllTextAsync(localSubtitle, localContent);
        await File.WriteAllTextAsync(Path.ChangeExtension(second, ".srt"), localContent);
        var player = window.FindControl<ToneMappedVideoView>("VideoSurface")!.MpvContext;
        var status = window.FindControl<TextBlock>("SubtitleAutomationStatus")!;
        Open(window, first);
        await WaitUntilAsync(() => SelectedExternalSubtitle(player).EndsWith(".synced.srt", StringComparison.Ordinal));
        var synchronizedPath = SelectedExternalSubtitle(player);
        var cache = new SubtitleFileCache(Path.Combine(profile, "Subtitles"));
        var source = cache.DownloadPath(first, "tr");
        Require(synchronizedPath.EndsWith(".synced.srt", StringComparison.Ordinal), "Automatic sync should select its cached output.");
        Require(repository.DownloadCount == 1, "An existing local subtitle must not suppress the repository download.");
        Require(await File.ReadAllTextAsync(localSubtitle) == localContent, "The local subtitle must be preserved.");
        Require(await File.ReadAllTextAsync(source) == repository.FirstEpisodeSubtitle, "The downloaded original must be preserved.");
        Require(!player.GetProperty<bool>("pause"), "Automatic synchronization must not pause playback.");
        player.SetProperty("pause", true);
        player.Seek(3.0, SeekOption.Absolute | SeekOption.Exact).Invoke();
        await WaitUntilAsync(() => player.GetProperty<string>("sub-text")?.Contains("train", StringComparison.Ordinal) == true);
        Console.WriteLine("PASS: repository subtitle is downloaded and aligned even when a local subtitle is already loaded.");

        Invoke(window, "AdjustSubtitleDelay", 1.0);
        var manualDelay = player.GetProperty<double>("sub-delay");
        Require(manualDelay > 0, "Manual subtitle adjustment should work.");
        Open(window, first);
        await WaitUntilAsync(() => status.Text == "Preserving saved manual subtitle timing.");
        Require(Math.Abs(player.GetProperty<double>("sub-delay") - manualDelay) < 0.001, "Reopening must preserve manual timing.");
        Require(repository.DownloadCount == 1, "Reopening must reuse the downloaded subtitle without spending another download.");
        Console.WriteLine("PASS: reopening preserves manually adjusted synchronization.");

        Invoke(window, "ResetSubtitleDelay");
        await (Task)Invoke(window, "RunSubtitleAutomationAsync", false, true, true)!;
        Require(SelectedExternalSubtitle(player) == synchronizedPath, "Cached synchronization must be reused.");

        var slowPreferences = preferences with { SubtitleSynchronizerPath = Environment.ProcessPath! };
        Invoke(window, "SavePreferences", slowPreferences);
        // Invalidate the content-addressed cache, so a deliberately slow worker starts.
        await File.AppendAllTextAsync(source, "\n13\n00:00:56,000 --> 00:00:57,000\nAdditional cue\n");
        Invoke(window, "AddSubtitle", source, true, false);
        await WaitUntilAsync(() => WorkerStarted(profile));
        Invoke(window, "AdjustSubtitleDelay", 1.0);
        var selectedBeforeCancel = SelectedExternalSubtitle(player);
        await WaitUntilAsync(() => !WorkerDirectoryExists(profile));
        Require(SelectedExternalSubtitle(player) == selectedBeforeCancel, "A canceled result must not replace the manual subtitle.");
        Require(player.GetProperty<double>("sub-delay") > 0, "The canceled worker must not reset a manual delay.");
        Console.WriteLine("PASS: manual adjustment kills and discards pending synchronization.");

        Invoke(window, "ResetSubtitleDelay");
        window.FindControl<Button>("SynchronizeSubtitleButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntilAsync(() => WorkerStarted(profile));
        Open(window, second);
        await WaitUntilAsync(() => string.Equals(player.GetProperty<string>("path"), second, StringComparison.OrdinalIgnoreCase)
            && window.FindControl<Button>("SynchronizeSubtitleButton")!.IsEnabled
            && SelectedExternalSubtitle(player) == cache.DownloadPath(second, "tr"));
        Invoke(window, "AdjustSubtitleDelay", 1.0); // Cancel the second video's worker too.
        await WaitUntilAsync(() => !WorkerDirectoryExists(profile));
        Require(SelectedExternalSubtitle(player) == cache.DownloadPath(second, "tr"), "An old worker must never attach to the next episode.");
        Require(File.ReadAllText(SelectedExternalSubtitle(player)).Contains("SECOND_EPISODE", StringComparison.Ordinal), "The repository download must match the new episode.");
        Console.WriteLine("PASS: switching episodes discards the previous video's result.");

        var audioSelector = window.FindControl<ListBox>("AudioTrackList")!;
        window.FindControl<Button>("SynchronizeSubtitleButton")!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await WaitUntilAsync(() => WorkerStarted(profile));
        audioSelector.SelectedIndex = 1; // index 0 is off, index 1 is the silent audio stream.
        await WaitUntilAsync(() => !WorkerDirectoryExists(profile));
        Require(player.GetProperty<int>("aid") == 1, "Audio selection must remain under user control.");

        Invoke(window, "SavePreferences", slowPreferences);
        var embedded = Path.Combine(mediaDirectory, "Embedded.Show.S02E03.mkv");
        File.Copy(Path.Combine(fixtures, "multitrack.mkv"), embedded);
        var embeddedSidecar = Path.ChangeExtension(embedded, ".srt");
        await File.WriteAllTextAsync(embeddedSidecar, localContent);
        var searchesBeforeEmbedded = repository.SearchCount;
        var history = (PlaybackProgressStore)typeof(MainWindow).GetField("_playbackProgressStore",
            BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        history.Save(embedded, new PlaybackProgress(0, SubtitleDelaySeconds: 1, SubtitlePath: embeddedSidecar));
        Open(window, embedded);
        var subtitleList = window.FindControl<ListBox>("SubtitleTrackList")!;
        await WaitUntilAsync(() => player.GetProperty<string>("path") == embedded && subtitleList.IsEnabled
            && player.GetProperty<string>("current-tracks/sub/lang") == "tur");
        Require(subtitleList.Items.Count == 3 && SelectedExternalSubtitle(player).Length == 0
            && player.GetProperty<double>("sub-delay") == 0,
            "A matching embedded subtitle must take precedence over the previously loaded sidecar and its delay.");
        Invoke(window, "TryStartSubtitleAutomation");
        Require(repository.SearchCount == searchesBeforeEmbedded && repository.DownloadCount == 2
            && !WorkerDirectoryExists(profile), "A matching embedded subtitle must skip repository searches and synchronization.");

        Invoke(window, "AddSubtitle", embeddedSidecar, true, false);
        var otherEmbedded = Path.Combine(mediaDirectory, "Other.Embedded.mkv");
        File.Copy(embedded, otherEmbedded);
        Open(window, otherEmbedded);
        await WaitUntilAsync(() => player.GetProperty<string>("path") == otherEmbedded && subtitleList.IsEnabled);
        Open(window, embedded);
        await WaitUntilAsync(() => player.GetProperty<string>("path") == embedded && subtitleList.IsEnabled
            && SelectedExternalSubtitle(player) == embeddedSidecar);
        Require(repository.SearchCount == searchesBeforeEmbedded && !WorkerDirectoryExists(profile),
            "A manually saved choice must be restored without starting external subtitle automation.");
        Console.WriteLine("PASS: embedded Turkish subtitles skip sidecar loading, online discovery, and sync while respecting manual selections.");

        Invoke(window, "SavePreferences", preferences with { AutoSynchronizeSubtitles = false });
        var movie = Path.Combine(mediaDirectory, "Example.Film.2020.mkv");
        File.Copy(Path.Combine(fixtures, "speech.mkv"), movie);
        Open(window, movie);
        await WaitUntilAsync(() => SelectedExternalSubtitle(player) == cache.DownloadPath(movie, "tr"));
        Require(repository.DownloadCount == 3, "Movie playback must request the movie subtitle.");
        Require(File.ReadAllText(SelectedExternalSubtitle(player)).Contains("REMOTE_MOVIE", StringComparison.Ordinal), "The repository result must belong to the film.");
        Console.WriteLine("PASS: automatic repository download also works for films.");
        repository.RefreshMovieSubtitle();
        await (Task)Invoke(window, "RunSubtitleAutomationAsync", true, false, true)!;
        Require(repository.DownloadCount == 4 && status.Text == UiText.SubtitleDownloadedFromOpenSubtitlesAndLoaded,
            "An explicit repository lookup must refresh the downloaded subtitle.");
        player.SetProperty("pause", true);
        player.Seek(6.0, SeekOption.Absolute | SeekOption.Exact).Invoke();
        await WaitUntilAsync(() => player.GetProperty<string>("sub-text")?.Contains("REMOTE_MOVIE_REFRESH", StringComparison.Ordinal) == true);
        Console.WriteLine("PASS: explicit online search refreshes and reloads the repository subtitle.");
    }

    private static bool WorkerDirectoryExists(string profile) => Directory.Exists(Path.Combine(profile, "Subtitles"))
        && Directory.EnumerateDirectories(Path.Combine(profile, "Subtitles"), "work-*").Any();
    private static bool WorkerStarted(string profile) => Directory.Exists(Path.Combine(profile, "Subtitles"))
        && Directory.EnumerateFiles(Path.Combine(profile, "Subtitles"), "started.txt", SearchOption.AllDirectories).Any();

    private static string SelectedExternalSubtitle(MpvContext player)
    {
        var count = player.GetProperty<int>("track-list/count");
        for (var index = 0; index < count; index++)
        {
            if (player.GetProperty<string>($"track-list/{index}/type") != "sub"
                || !player.GetProperty<bool>($"track-list/{index}/external")
                || !player.GetProperty<bool>($"track-list/{index}/selected")) continue;
            return player.GetProperty<string>($"track-list/{index}/external-filename") ?? "";
        }
        return "";
    }

    private static int RunSlowSynchronizer(string[] args)
    {
        File.WriteAllText(Path.Combine(Environment.CurrentDirectory, "started.txt"), "ready");
        Thread.Sleep(TimeSpan.FromSeconds(5));
        var input = args[Array.IndexOf(args, "-i") + 1];
        var output = args[Array.IndexOf(args, "-o") + 1];
        File.Copy(input, output, overwrite: true);
        File.WriteAllText(Path.Combine(Environment.CurrentDirectory, "ffsubsync.log"),
            "score: 1000\noffset seconds: -3\nframerate scale factor: 1.0\ntotal of speech segments: 1000");
        return 0;
    }

    // Exercise the application's real handlers without sending global keyboard/mouse input to the user's desktop.
    private static void Open(MainWindow window, string path) => Invoke(window, "OpenVideosFromAnotherInstance", (object)new[] { path });
    private static object? Invoke(MainWindow window, string method, params object[] args) =>
        typeof(MainWindow).GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, args);

    private static async Task WaitUntilAsync(Func<bool> predicate, TimeSpan? operationTimeout = null)
    {
        using var timeout = new CancellationTokenSource(operationTimeout ?? OperationTimeout);
        while (true)
        {
            try { if (predicate()) return; }
            catch (MpvException) { }
            await Task.Delay(25, timeout.Token);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private sealed class FixtureRepository : HttpMessageHandler
    {
        private readonly Dictionary<int, string> _subtitles;
        public string FirstEpisodeSubtitle { get; }
        public int SearchCount { get; private set; }
        public int DownloadCount { get; private set; }
        public void RefreshMovieSubtitle() => _subtitles[5000] = _subtitles[5000].Replace("REMOTE_MOVIE", "REMOTE_MOVIE_REFRESH");

        public FixtureRepository(string reference)
        {
            FirstEpisodeSubtitle = TimestampPattern().Replace(reference, match => TimeSpan.FromSeconds(
                TimeSpan.ParseExact(match.Value.Replace(',', '.'), @"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture).TotalSeconds + 3)
                .ToString(@"hh\:mm\:ss\,fff", CultureInfo.InvariantCulture));
            _subtitles = new()
            {
                [1001] = FirstEpisodeSubtitle,
                [1002] = FirstEpisodeSubtitle.Replace("train", "SECOND_EPISODE"),
                [1203] = "1\n00:00:00,000 --> 00:00:03,000\nREMOTE_EMBEDDED\n",
                [5000] = FirstEpisodeSubtitle.Replace("train", "REMOTE_MOVIE")
            };
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var uri = request.RequestUri!;
            if (uri.AbsolutePath == "/api/v1/subtitles")
            {
                SearchCount++;
                Require(request.Headers.GetValues("Api-Key").Single() == "fixture-key", "The fixture API key should reach only the repository.");
                var query = uri.Query.TrimStart('?').Split('&').Select(pair => pair.Split('=', 2))
                    .ToDictionary(pair => pair[0], pair => WebUtility.UrlDecode(pair[1]));
                var episode = query["type"] == "episode";
                var season = episode ? int.Parse(query["season_number"], CultureInfo.InvariantCulture) : 0;
                var number = episode ? int.Parse(query["episode_number"], CultureInfo.InvariantCulture) : 0;
                var fileId = episode ? 1000 + (season == 2 ? 200 : 0) + number : 5000;
                object feature = episode
                    ? new { feature_type = "Episode", parent_title = season == 2 ? "Embedded Show" : "Example Show", season_number = season, episode_number = number }
                    : new { feature_type = "Movie", title = "Example Film", year = 2020 };
                return Json(new
                {
                    data = new[] { new { attributes = new { language = "tr", moviehash_match = query.ContainsKey("moviehash"),
                    feature_details = feature, files = new[] { new { file_id = fileId } }, release = "fixture", download_count = 10 } } }
                });
            }
            if (uri.AbsolutePath == "/api/v1/download")
            {
                var body = await request.Content!.ReadFromJsonAsync<JsonElement>(cancellationToken: cancellationToken);
                var fileId = body.GetProperty("file_id").GetInt32();
                DownloadCount++;
                return Json(new { link = $"https://repository-fixture.example/{fileId}.srt" });
            }
            Require(uri.Host == "repository-fixture.example", "Unexpected download host.");
            Require(!request.Headers.Contains("Api-Key"), "Download hosts must not receive API keys.");
            var requestedId = int.Parse(Path.GetFileNameWithoutExtension(uri.AbsolutePath), CultureInfo.InvariantCulture);
            return new(HttpStatusCode.OK) { Content = new StringContent(_subtitles[requestedId], Encoding.UTF8) };
        }

        private static HttpResponseMessage Json(object content) => new(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(content), Encoding.UTF8, "application/json")
        };
    }

    [GeneratedRegex(@"\d{2}:\d{2}:\d{2},\d{3}")]
    private static partial Regex TimestampPattern();
}
