namespace GLINT.Core.Settings;

[Flags]
public enum HotkeyModifiers { None = 0, Alt = 1, Ctrl = 2, Shift = 4, Win = 8 } // values match Win32 MOD_*

/// <summary>A global key combination such as "Ctrl+Alt+G": at least one modifier plus one key.</summary>
public sealed record Hotkey(HotkeyModifiers Modifiers, string Key)
{
    public const string Default = "Ctrl+Alt+G";
    public const string DefaultSelection = "Ctrl+Alt+X";

    /// <summary>Windows virtual-key code for <see cref="Key"/>.</summary>
    public uint VirtualKey => Key switch
    {
        "Space" => 0x20,
        [var c] when char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) => c,
        ['F', .. var n] => 0x6F + uint.Parse(n, System.Globalization.CultureInfo.InvariantCulture),
        _ => throw new InvalidOperationException($"Unsupported key {Key}.")
    };

    public override string ToString()
    {
        var parts = new List<string>(5);
        foreach (var m in (HotkeyModifiers[])[HotkeyModifiers.Ctrl, HotkeyModifiers.Alt, HotkeyModifiers.Shift, HotkeyModifiers.Win])
            if (Modifiers.HasFlag(m)) parts.Add(m.ToString());
        parts.Add(Key);
        return string.Join('+', parts);
    }

    /// <summary>Accepts e.g. "ctrl + alt + g", "Win+Shift+Space", "Ctrl+F9". Case- and space-insensitive.</summary>
    public static bool TryParse(string? text, out Hotkey hotkey)
    {
        hotkey = null!;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var modifiers = HotkeyModifiers.None;
        string? key = null;
        foreach (var raw in text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var token = raw.ToUpperInvariant();
            var modifier = token switch
            {
                "CTRL" or "CONTROL" => HotkeyModifiers.Ctrl,
                "ALT" => HotkeyModifiers.Alt,
                "SHIFT" => HotkeyModifiers.Shift,
                "WIN" or "WINDOWS" => HotkeyModifiers.Win,
                _ => HotkeyModifiers.None
            };
            if (modifier != HotkeyModifiers.None) { modifiers |= modifier; continue; }
            if (key is not null) return false; // two keys
            key = token switch
            {
                "SPACE" => "Space",
                [var c] when char.IsAsciiLetterUpper(c) || char.IsAsciiDigit(c) => token,
                ['F', .. var n] when int.TryParse(n, out var f) && f is >= 1 and <= 24 => "F" + f.ToString(System.Globalization.CultureInfo.InvariantCulture),
                _ => null
            };
            if (key is null) return false;
        }
        if (key is null || modifiers == HotkeyModifiers.None) return false; // a bare key would hijack normal typing
        hotkey = new Hotkey(modifiers, key);
        return true;
    }
}
