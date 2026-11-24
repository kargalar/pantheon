using Avalonia.Input;

namespace VideoPlayer;

internal sealed class RightCtrlTap
{
    private bool _leftCtrlDown;
    private bool _rightCtrlDown;
    private bool _pending;

    public void OnKeyDown(Key key, KeyModifiers modifiers)
    {
        if (key != Key.RightCtrl)
        {
            if (key == Key.LeftCtrl) _leftCtrlDown = true;
            Cancel();
            return;
        }

        if (_rightCtrlDown) return;
        _rightCtrlDown = true;
        _pending = !_leftCtrlDown && (modifiers & ~KeyModifiers.Control) == KeyModifiers.None;
    }

    public bool OnKeyUp(Key key)
    {
        if (key == Key.LeftCtrl) _leftCtrlDown = false;
        if (key != Key.RightCtrl) return false;

        _rightCtrlDown = false;
        var tapped = _pending;
        Cancel();
        return tapped;
    }

    public void Cancel() => _pending = false;

    public void Reset()
    {
        _leftCtrlDown = false;
        _rightCtrlDown = false;
        Cancel();
    }
}
