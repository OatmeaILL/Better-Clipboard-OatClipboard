namespace OatClipboard.Core;

public enum HotkeyPreset
{
    AltV,
    CtrlShiftV,
    CtrlAltV,
    WinShiftV
}

public static class HotkeyPresets
{
    private const uint ModAlt = 0x0001;
    private const uint ModControl = 0x0002;
    private const uint ModShift = 0x0004;
    private const uint ModWin = 0x0008;
    private const uint KeyV = 0x56;

    public static (uint Modifiers, uint Key) ToWin32(this HotkeyPreset preset) => preset switch
    {
        HotkeyPreset.CtrlShiftV => (ModControl | ModShift, KeyV),
        HotkeyPreset.CtrlAltV => (ModAlt | ModControl, KeyV),
        HotkeyPreset.WinShiftV => (ModWin | ModShift, KeyV),
        _ => (ModAlt, KeyV)
    };

    public static string ToDisplay(this HotkeyPreset preset) => preset switch
    {
        HotkeyPreset.CtrlShiftV => "Ctrl + Shift + V",
        HotkeyPreset.CtrlAltV => "Ctrl + Alt + V",
        HotkeyPreset.WinShiftV => "Win + Shift + V",
        _ => "Alt + V"
    };

    public static string ToId(this HotkeyPreset preset) => preset switch
    {
        HotkeyPreset.CtrlShiftV => "ctrl+shift+v",
        HotkeyPreset.CtrlAltV => "ctrl+alt+v",
        HotkeyPreset.WinShiftV => "win+shift+v",
        _ => "alt+v"
    };

    public static HotkeyPreset FromId(string? id) => id?.Trim().ToLowerInvariant() switch
    {
        "ctrl+shift+v" => HotkeyPreset.CtrlShiftV,
        "ctrl+alt+v" => HotkeyPreset.CtrlAltV,
        "win+shift+v" => HotkeyPreset.WinShiftV,
        _ => HotkeyPreset.AltV
    };
}
