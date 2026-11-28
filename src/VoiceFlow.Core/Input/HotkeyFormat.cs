namespace VoiceFlow.Core.Input;

[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Alt = 1,
    Control = 2,
    Shift = 4,
    Windows = 8,
}

/// <summary>A global shortcut gesture expressed with virtual-key codes (no WinForms dependency).</summary>
public readonly record struct HotkeyGesture(HotkeyModifiers Modifiers, int VirtualKey)
{
    public bool IsValid => VirtualKey != 0 && Modifiers != HotkeyModifiers.None;

    public override string ToString() => HotkeyFormat.Format(this);
}

public sealed record HotkeyRegistrationResult(bool Success, string Message, int Win32Error)
{
    public static HotkeyRegistrationResult Ok(HotkeyGesture gesture) =>
        new(true, $"Registered {HotkeyFormat.Format(gesture)}", 0);

    public static HotkeyRegistrationResult Fail(string message, int win32Error) =>
        new(false, message, win32Error);
}

public interface IHotkeyService : IDisposable
{
    bool IsRegistered { get; }

    HotkeyGesture? RegisteredGesture { get; }

    event EventHandler? Pressed;

    HotkeyRegistrationResult Register(HotkeyGesture gesture);

    /// <summary>
    /// Checks whether a gesture can be registered without changing the active shortcut. Used by the
    /// settings recorder so a conflict is shown while the user is choosing the keys.
    /// </summary>
    HotkeyRegistrationResult CheckAvailability(HotkeyGesture gesture);

    void Unregister();
}

/// <summary>Parses and formats shortcuts such as "Ctrl+Alt+Space" and "Ctrl+Alt+F9".</summary>
public static class HotkeyFormat
{
    private static readonly Dictionary<string, int> NamesToKeys = BuildNameMap();
    private static readonly Dictionary<int, string> KeysToNames = NamesToKeys
        .GroupBy(pair => pair.Value)
        .ToDictionary(group => group.Key, group => group.First().Key);

    public static HotkeyGesture Parse(string? value) => TryParse(value, out var gesture) ? gesture : Default;

    public static HotkeyGesture Default => new(HotkeyModifiers.Control | HotkeyModifiers.Alt, 0x20);

    public static bool TryParse(string? value, out HotkeyGesture gesture)
    {
        gesture = default;
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var tokens = value.Split(['+', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (tokens.Length == 0)
        {
            return false;
        }

        var modifiers = HotkeyModifiers.None;
        var virtualKey = 0;

        foreach (var token in tokens)
        {
            switch (token.ToLowerInvariant())
            {
                case "ctrl":
                case "control":
                    modifiers |= HotkeyModifiers.Control;
                    continue;
                case "alt":
                    modifiers |= HotkeyModifiers.Alt;
                    continue;
                case "shift":
                    modifiers |= HotkeyModifiers.Shift;
                    continue;
                case "win":
                case "windows":
                case "meta":
                    modifiers |= HotkeyModifiers.Windows;
                    continue;
            }

            if (!NamesToKeys.TryGetValue(token, out var key))
            {
                return false;
            }

            virtualKey = key;
        }

        var result = new HotkeyGesture(modifiers, virtualKey);
        if (!result.IsValid)
        {
            return false;
        }

        gesture = result;
        return true;
    }

    public static string Format(HotkeyGesture gesture) =>
        gesture.IsValid ? FormatKeys(gesture) : "None";

    /// <summary>
    /// Formats modifiers and a key even when the gesture is invalid (for example a recorded key with
    /// no modifier). The settings recorder uses this so the user can see the key they pressed.
    /// </summary>
    public static string FormatKeys(HotkeyGesture gesture)
    {
        var parts = new List<string>(5);
        if (gesture.Modifiers.HasFlag(HotkeyModifiers.Control)) parts.Add("Ctrl");
        if (gesture.Modifiers.HasFlag(HotkeyModifiers.Alt)) parts.Add("Alt");
        if (gesture.Modifiers.HasFlag(HotkeyModifiers.Shift)) parts.Add("Shift");
        if (gesture.Modifiers.HasFlag(HotkeyModifiers.Windows)) parts.Add("Win");
        parts.Add(GetKeyName(gesture.VirtualKey));
        return string.Join("+", parts);
    }

    public static string GetKeyName(int virtualKey) => virtualKey switch
    {
        0xE2 => "<",  // VK_OEM_102, the extra key next to left Shift on ISO keyboards
        0xBC => ",",
        0xBE => ".",
        0xBF => "/",
        0xBA => ";",
        0xBD => "-",
        0xBB => "=",  // VK_OEM_PLUS; use "=" so a formatted shortcut never contains "++"
        0xC0 => "`",
        0xDB => "[",
        0xDC => "\\",
        0xDD => "]",
        0xDE => "'",
        _ => KeysToNames.TryGetValue(virtualKey, out var name) ? name : $"VK{virtualKey:X2}",
    };

    public static int? GetVirtualKey(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        return NamesToKeys.TryGetValue(name.Trim(), out var key) ? key : null;
    }

    private static Dictionary<string, int> BuildNameMap()
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var c = 'A'; c <= 'Z'; c++)
        {
            map[c.ToString()] = c;
        }

        for (var digit = '0'; digit <= '9'; digit++)
        {
            map[digit.ToString()] = digit;
        }

        for (var f = 1; f <= 24; f++)
        {
            map[$"F{f}"] = 0x6F + f;
        }

        map["Space"] = 0x20;
        map["Enter"] = 0x0D;
        map["Return"] = 0x0D;
        map["Tab"] = 0x09;
        map["Escape"] = 0x1B;
        map["Esc"] = 0x1B;
        map["Backspace"] = 0x08;
        map["Insert"] = 0x2D;
        map["Delete"] = 0x2E;
        map["Home"] = 0x24;
        map["End"] = 0x23;
        map["PageUp"] = 0x21;
        map["PageDown"] = 0x22;
        map["Left"] = 0x25;
        map["Right"] = 0x27;
        map["Up"] = 0x26;
        map["Down"] = 0x28;
        map["PrintScreen"] = 0x2C;
        map["Pause"] = 0x13;
        map["CapsLock"] = 0x14;
        map["NumLock"] = 0x90;
        map["ScrollLock"] = 0x91;

        map["NumPad0"] = 0x60;
        map["NumPad1"] = 0x61;
        map["NumPad2"] = 0x62;
        map["NumPad3"] = 0x63;
        map["NumPad4"] = 0x64;
        map["NumPad5"] = 0x65;
        map["NumPad6"] = 0x66;
        map["NumPad7"] = 0x67;
        map["NumPad8"] = 0x68;
        map["NumPad9"] = 0x69;
        map["Multiply"] = 0x6A;
        map["Add"] = 0x6B;
        map["Separator"] = 0x6C;
        map["Subtract"] = 0x6D;
        map["Decimal"] = 0x6E;
        map["Divide"] = 0x6F;

        map["OemSemicolon"] = 0xBA;
        map["OemPlus"] = 0xBB;
        map["OemComma"] = 0xBC;
        map["OemMinus"] = 0xBD;
        map["OemPeriod"] = 0xBE;
        map["OemQuestion"] = 0xBF;
        map["OemTilde"] = 0xC0;
        map["OemOpenBrackets"] = 0xDB;
        map["OemPipe"] = 0xDC;
        map["OemCloseBrackets"] = 0xDD;
        map["OemQuotes"] = 0xDE;
        map["Oem102"] = 0xE2;
        map["OemBackslash"] = 0xE2;

        // Friendly symbols written by HotkeyFormat.Format. They make a recorded shortcut readable
        // (for example "Ctrl+<") and still round-trip through TryParse.
        map[";"] = 0xBA;
        map["="] = 0xBB;
        map[","] = 0xBC;
        map["-"] = 0xBD;
        map["."] = 0xBE;
        map["/"] = 0xBF;
        map["`"] = 0xC0;
        map["["] = 0xDB;
        map["\\"] = 0xDC;
        map["]"] = 0xDD;
        map["'"] = 0xDE;
        map["<"] = 0xE2;
        map[">"] = 0xE2;
        return map;
    }
}
