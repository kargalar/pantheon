namespace VideoPlayer.Core;

public static class MouseRegionRules
{
    public const int GridSize = 3;
    public const int BottomCenter = 7;

    public static int GetCellIndex(double relativeX, double relativeY) =>
        GetRegionIndex(relativeY, GridSize) * GridSize + GetRegionIndex(relativeX, GridSize);

    public static int GetRegionIndex(double relativePosition, int regionCount)
    {
        if (regionCount is not (2 or 3))
            throw new ArgumentOutOfRangeException(nameof(regionCount), "Mouse zones support two or three regions.");
        if (!double.IsFinite(relativePosition))
            throw new ArgumentOutOfRangeException(nameof(relativePosition));

        var normalizedPosition = Math.Clamp(relativePosition, 0, 1);
        return Math.Min((int)(normalizedPosition * regionCount), regionCount - 1);
    }
}

public static class MouseBindingDefaults
{
    internal const int CurrentVersion = 2;
    public const double SpeedStep = 0.20;
    public const int VolumeStep = 10;
    public const int BrightnessStep = 10;
    public const string SpeedDown = "MouseSpeedDown";
    public const string SpeedUp = "MouseSpeedUp";
    public const string VolumeDown = "MouseVolumeDown";
    public const string VolumeUp = "MouseVolumeUp";
    public const string BrightnessDown = "MouseBrightnessDown";
    public const string BrightnessUp = "MouseBrightnessUp";

    public static string GlobalKey(string gesture) => $"Global:{gesture}";
    public static string RegionKey(int region, string gesture) => $"{region}:{gesture}";

    public static Dictionary<string, string> Create() => new(StringComparer.Ordinal)
    {
        [GlobalKey("LeftClick")] = ShortcutDefaults.TogglePlayback,
        [GlobalKey("RightClick")] = ShortcutDefaults.CaptureFrame,
        [GlobalKey("MiddleClick")] = ShortcutDefaults.ToggleFullscreen,
        [GlobalKey("WheelUp")] = ShortcutDefaults.SeekForward,
        [GlobalKey("WheelDown")] = ShortcutDefaults.SeekBackward,
        [GlobalKey("CtrlWheelUp")] = ShortcutDefaults.NextFrame,
        [GlobalKey("CtrlWheelDown")] = ShortcutDefaults.PreviousFrame,
        [GlobalKey("ShiftWheelUp")] = ShortcutDefaults.SeekLongForward,
        [GlobalKey("ShiftWheelDown")] = ShortcutDefaults.SeekLongBackward,
        [GlobalKey("AltWheelUp")] = ShortcutDefaults.VolumeUp,
        [GlobalKey("AltWheelDown")] = ShortcutDefaults.VolumeDown
    };

    internal static string? GridAction(string gesture, int cell) =>
        (cell, gesture) == (MouseRegionRules.BottomCenter, "WheelDown")
            ? ShortcutDefaults.PreviousFrame : StripAction(gesture, cell % MouseRegionRules.GridSize);

    private static string? StripAction(string gesture, int strip) =>
        (strip, gesture) switch
        {
            (0, "WheelUp") => SpeedUp,
            (0, "WheelDown") => SpeedDown,
            (2, "WheelUp") => VolumeUp,
            (2, "WheelDown") => VolumeDown,
            (2, "ShiftWheelUp") => BrightnessUp,
            (2, "ShiftWheelDown") => BrightnessDown,
            _ => null
        };

    internal static Dictionary<string, string> MigrateToGrid(Dictionary<string, string>? savedBindings,
        int stripCount, bool horizontal, bool unversioned)
    {
        var oldBindings = new Dictionary<string, string>(savedBindings ?? new(), StringComparer.Ordinal);
        if (unversioned)
            UpgradeUnversionedBindings(oldBindings, horizontal, ref stripCount);

        var gridBindings = Create();
        foreach (var (key, action) in oldBindings)
            if (key.StartsWith("Global:", StringComparison.Ordinal))
                gridBindings[key] = action;

        foreach (var key in gridBindings.Keys.ToArray())
        {
            var gesture = key["Global:".Length..];
            var sharedAction = gridBindings[key];
            var gridSize = MouseRegionRules.GridSize;
            for (var cell = 0; cell < gridSize * gridSize; cell++)
            {
                var axisCell = horizontal ? cell / gridSize : cell % gridSize;
                // A former two-way split is sampled at each new cell's center.
                var strip = MouseRegionRules.GetRegionIndex((axisCell + 0.5) / gridSize, stripCount);
                var hasOverride = oldBindings.TryGetValue(RegionKey(strip, gesture), out var oldAction);
                if (!hasOverride)
                    oldAction = (stripCount == 3 ? StripAction(gesture, strip) : null) ?? sharedAction;

                if (cell == MouseRegionRules.BottomCenter && gesture == "WheelDown" && oldAction == ShortcutDefaults.SeekBackward)
                    continue;

                var gridDefault = GridAction(gesture, cell) ?? sharedAction;
                if (hasOverride || oldAction != gridDefault)
                    gridBindings[RegionKey(cell, gesture)] = oldAction ?? string.Empty;
            }
        }

        return gridBindings;
    }

    private static void UpgradeUnversionedBindings(Dictionary<string, string> bindings, bool horizontal, ref int stripCount)
    {
        if (stripCount == 2 && !horizontal)
        {
            stripCount = 3;
            // The old right region used index 1, which now identifies the center.
            foreach (var key in bindings.Keys.Where(key => key.StartsWith("1:", StringComparison.Ordinal)).ToArray())
            {
                bindings[RegionKey(2, key[2..])] = bindings[key];
                bindings.Remove(key);
            }
        }

        var sharedDefaults = Create();
        foreach (var gesture in new[] { "WheelUp", "WheelDown" })
        {
            if (!bindings.Remove($"Center:{gesture}", out var action)
                || action == sharedDefaults[GlobalKey(gesture)]) continue;

            if (stripCount == 3)
                bindings.TryAdd(RegionKey(1, gesture), action);
            else if (!bindings.TryGetValue(GlobalKey(gesture), out var sharedAction) || sharedAction == sharedDefaults[GlobalKey(gesture)])
                bindings[GlobalKey(gesture)] = action;
        }

        foreach (var gesture in new[] { "WheelUp", "WheelDown", "ShiftWheelUp", "ShiftWheelDown" })
        {
            var key = GlobalKey(gesture);
            if (!bindings.TryGetValue(key, out var action) || action == sharedDefaults[key]) continue;
            if (stripCount == 3)
                for (var strip = 0; strip < stripCount; strip++)
                    if (StripAction(gesture, strip) is not null)
                        bindings.TryAdd(RegionKey(strip, gesture), action);
        }
    }
}

public static class MouseBindingRules
{
    public static string? FindAction(string gesture, double relativeX, double relativeY, bool insideVideo,
        IReadOnlyDictionary<string, string> bindings)
    {
        if (!insideVideo) return null;

        return GetAction(gesture, MouseRegionRules.GetCellIndex(relativeX, relativeY), bindings);
    }

    public static string? GetAction(string gesture, int cell, IReadOnlyDictionary<string, string> bindings)
    {
        var action = bindings.GetValueOrDefault(MouseBindingDefaults.RegionKey(cell, gesture))
            ?? GetDefaultAction(gesture, cell, bindings);
        return string.IsNullOrWhiteSpace(action) ? null : action;
    }

    public static string? GetDefaultAction(string gesture, int cell,
        IReadOnlyDictionary<string, string> bindings) =>
        MouseBindingDefaults.GridAction(gesture, cell)
        ?? bindings.GetValueOrDefault(MouseBindingDefaults.GlobalKey(gesture));
}
