using VideoPlayer.Core;
using Xunit;

namespace VideoPlayer.Tests;

public sealed class ShortcutBindingRulesTests
{
    [Fact]
    public void ParseSupportsSeveralBindingsForOneActionAndNormalizesQuoteKey()
    {
        Assert.Equal(new[] { "\"", "S" }, ShortcutBindingRules.Parse("Oem3; S; Oem3"));
    }

    [Fact]
    public void FindActionResolvesEveryBindingForAnAction()
    {
        var bindings = ShortcutDefaults.Create();

        Assert.Equal(ShortcutDefaults.CaptureFrame, ShortcutBindingRules.FindAction(bindings, "\""));
        Assert.Equal(ShortcutDefaults.CaptureFrame, ShortcutBindingRules.FindAction(bindings, "S"));
        Assert.Equal(ShortcutDefaults.ToggleSettings, ShortcutBindingRules.FindAction(bindings, "Tab"));
        Assert.Equal(ShortcutDefaults.SubtitleDelayReset, ShortcutBindingRules.FindAction(bindings, "Ctrl+Shift+Backspace"));
        Assert.Equal(ShortcutDefaults.SubtitleDelayReset, ShortcutBindingRules.FindAction(bindings, "<"));
        Assert.Equal(ShortcutDefaults.SubtitleDelayReset, ShortcutBindingRules.FindAction(bindings, "Oem102"));
        Assert.Equal(ShortcutDefaults.ToggleSubtitles, ShortcutBindingRules.FindAction(bindings, "C"));
        Assert.Equal(ShortcutDefaults.ToggleMute, ShortcutBindingRules.FindAction(bindings, "M"));
        Assert.Equal(ShortcutDefaults.VolumeUp, ShortcutBindingRules.FindAction(bindings, "Up"));
        Assert.Equal(ShortcutDefaults.VolumeDown, ShortcutBindingRules.FindAction(bindings, "Down"));
        Assert.Equal(ShortcutDefaults.VolumeUp, ShortcutBindingRules.FindAction(bindings, "Ctrl+Up"));
        Assert.Equal(ShortcutDefaults.PreviousFrame, ShortcutBindingRules.FindAction(bindings, "Ctrl+Left"));
        Assert.Equal(ShortcutDefaults.NextFrame, ShortcutBindingRules.FindAction(bindings, "Ctrl+Right"));
        Assert.Equal(ShortcutDefaults.PreviousChapter, ShortcutBindingRules.FindAction(bindings, "Ctrl+PageUp"));
        Assert.Equal(ShortcutDefaults.NextChapter, ShortcutBindingRules.FindAction(bindings, "Ctrl+PageDown"));
        Assert.Equal(ShortcutDefaults.ToggleFullscreen, ShortcutBindingRules.FindAction(bindings, "Enter"));
        var commaBindings = new Dictionary<string, string>(bindings)
        {
            [ShortcutDefaults.PreviousFrame] = "OemComma",
            [ShortcutDefaults.NextFrame] = "OemPeriod"
        };
        Assert.Equal(ShortcutDefaults.PreviousFrame, ShortcutBindingRules.FindAction(commaBindings, "Ö"));
        Assert.Equal(ShortcutDefaults.NextFrame, ShortcutBindingRules.FindAction(commaBindings, "Ç"));
    }

    [Theory]
    [InlineData(0.12)]
    [InlineData(0.52)]
    [InlineData(0.92)]
    public void EachRegionHasTheSameDefaultClickActions(double x)
    {
        var preferences = new PlayerPreferences();

        Assert.Equal(ShortcutDefaults.TogglePlayback, Resolve("LeftClick"));
        Assert.Equal(ShortcutDefaults.CaptureFrame, Resolve("RightClick"));
        Assert.Equal(ShortcutDefaults.ToggleFullscreen, Resolve("MiddleClick"));

        string? Resolve(string gesture) => MouseBindingRules.FindAction(gesture, x, 0.12, true, preferences.MouseBindings);
    }

    [Theory]
    [InlineData(0.12, ShortcutDefaults.SeekLongForward, ShortcutDefaults.SeekLongBackward, MouseBindingDefaults.SpeedUp, MouseBindingDefaults.SpeedDown)]
    [InlineData(0.34, ShortcutDefaults.SeekLongForward, ShortcutDefaults.SeekLongBackward, ShortcutDefaults.SeekForward, ShortcutDefaults.SeekBackward)]
    [InlineData(0.65, ShortcutDefaults.SeekLongForward, ShortcutDefaults.SeekLongBackward, ShortcutDefaults.SeekForward, ShortcutDefaults.SeekBackward)]
    [InlineData(0.92, MouseBindingDefaults.BrightnessUp, MouseBindingDefaults.BrightnessDown, MouseBindingDefaults.VolumeUp, MouseBindingDefaults.VolumeDown)]
    public void WheelDefaultsUseTheWholeRegion(double x, string shiftUp, string shiftDown, string wheelUp, string wheelDown)
    {
        var preferences = new PlayerPreferences();

        Assert.Equal(wheelUp, Resolve("WheelUp"));
        Assert.Equal(wheelDown, Resolve("WheelDown"));
        Assert.Equal(shiftUp, Resolve("ShiftWheelUp"));
        Assert.Equal(shiftDown, Resolve("ShiftWheelDown"));
        Assert.Equal(ShortcutDefaults.VolumeUp, Resolve("AltWheelUp"));
        Assert.Equal(ShortcutDefaults.NextFrame, Resolve("CtrlWheelUp"));

        string? Resolve(string gesture) => MouseBindingRules.FindAction(gesture, x, 0.15, true, preferences.MouseBindings);
    }

    [Theory]
    [InlineData(0.15, ShortcutDefaults.SeekBackward)]
    [InlineData(0.5, ShortcutDefaults.SeekBackward)]
    [InlineData(0.85, ShortcutDefaults.PreviousFrame)]
    public void BottomCenterWheelDownStepsBackOneFrame(double y, string expected)
    {
        var bindings = MouseBindingDefaults.Create();

        Assert.Equal(expected, MouseBindingRules.FindAction("WheelDown", 0.5, y, true, bindings));
        Assert.Equal(ShortcutDefaults.SeekForward, MouseBindingRules.FindAction("WheelUp", 0.5, y, true, bindings));
    }

    [Fact]
    public void RegionAssignmentsOverrideDefaultsAndCanDisableAGesture()
    {
        var bindings = MouseBindingDefaults.Create();
        bindings[MouseBindingDefaults.RegionKey(2, "LeftClick")] = ShortcutDefaults.ToggleMute;
        bindings[MouseBindingDefaults.RegionKey(2, "WheelUp")] = ShortcutDefaults.SpeedUp;
        bindings[MouseBindingDefaults.RegionKey(2, "RightClick")] = string.Empty;
        bindings[MouseBindingDefaults.RegionKey(2, "ShiftWheelUp")] = string.Empty;

        Assert.Equal(ShortcutDefaults.ToggleMute, Resolve("LeftClick"));
        Assert.Equal(ShortcutDefaults.SpeedUp, Resolve("WheelUp"));
        Assert.Null(Resolve("RightClick"));
        Assert.Null(Resolve("ShiftWheelUp"));
        Assert.Null(MouseBindingRules.FindAction("RightClick", 0.92, 0.15, false, bindings));
        Assert.Equal(ShortcutDefaults.CaptureFrame, MouseBindingRules.FindAction("RightClick", 0.92, 0.5, true, bindings));

        string? Resolve(string gesture) => MouseBindingRules.FindAction(gesture, 0.92, 0.15, true, bindings);
    }

    [Fact]
    public void SameGestureCanRepeatForOneActionButConflictsAcrossActions()
    {
        var bindings = ShortcutDefaults.Create();
        bindings[ShortcutDefaults.CaptureFrame] += ";Space";

        Assert.False(ShortcutBindingRules.IsAssignedToAnotherAction(bindings, ShortcutDefaults.CaptureFrame, "S"));
        Assert.True(ShortcutBindingRules.IsAssignedToAnotherAction(bindings, ShortcutDefaults.TogglePlayback, "Space"));
    }
}
