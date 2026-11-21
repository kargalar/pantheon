using Avalonia.Threading;
using Windows.Media;

namespace VideoPlayer;

internal sealed class WindowsMediaControls : IDisposable
{
    private readonly SystemMediaTransportControls _controls;
    private readonly Action<SystemMediaTransportControlsButton> _onButton;
    private string? _displayPath;
    private bool _disposed;

    public WindowsMediaControls(IntPtr window, Action<SystemMediaTransportControlsButton> onButton)
    {
        _onButton = onButton;
        _controls = SystemMediaTransportControlsInterop.GetForWindow(window);
        _controls.IsPlayEnabled = true;
        _controls.IsPauseEnabled = true;
        _controls.ButtonPressed += OnButtonPressed;
    }

    public void Update(string? path, bool playing, bool canPlayNext, bool canPlayPrevious)
    {
        _controls.IsEnabled = path is not null;
        _controls.PlaybackStatus = path is null ? MediaPlaybackStatus.Closed :
            playing ? MediaPlaybackStatus.Playing : MediaPlaybackStatus.Paused;
        _controls.IsNextEnabled = canPlayNext;
        _controls.IsPreviousEnabled = canPlayPrevious;
        if (path is null || string.Equals(path, _displayPath, StringComparison.OrdinalIgnoreCase)) return;
        var display = _controls.DisplayUpdater;
        display.Type = MediaPlaybackType.Video;
        display.VideoProperties.Title = Path.GetFileNameWithoutExtension(path);
        display.Update();
        _displayPath = path;
    }

    private void OnButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        var button = args.Button;
        Dispatcher.UIThread.Post(() => { if (!_disposed) _onButton(button); });
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _controls.ButtonPressed -= OnButtonPressed;
        _controls.IsEnabled = false;
    }
}
