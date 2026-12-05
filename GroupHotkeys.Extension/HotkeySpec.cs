#nullable enable
using System;
using System.Text;

namespace GroupHotkeys;

/// <summary>A key combination: Win32 modifier flags plus a virtual-key code. Stored as text such as "Ctrl+Alt+1".</summary>
internal readonly record struct HotkeySpec(uint Mods, uint Vk)
{
    public const uint Alt = 0x1, Ctrl = 0x2, Shift = 0x4, Win = 0x8;

    private static readonly (string Name, uint Vk)[] Named =
    {
        ("Space", 0x20), ("Tab", 0x09), ("PageUp", 0x21), ("PageDown", 0x22), ("End", 0x23), ("Home", 0x24),
        ("Left", 0x25), ("Up", 0x26), ("Right", 0x27), ("Down", 0x28), ("Insert", 0x2D), ("Delete", 0x2E),
        (";", 0xBA), ("=", 0xBB), (",", 0xBC), ("-", 0xBD), (".", 0xBE), ("/", 0xBF), ("`", 0xC0),
        ("[", 0xDB), ("\\", 0xDC), ("]", 0xDD), ("'", 0xDE),
    };

    public static string KeyName(uint vk)
    {
        if ((vk >= 0x41 && vk <= 0x5A) || (vk >= 0x30 && vk <= 0x39)) return ((char)vk).ToString();
        if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x6F);
        if (vk >= 0x60 && vk <= 0x69) return "Num" + (vk - 0x60);
        foreach (var (name, code) in Named) if (code == vk) return name;
        return "VK" + vk.ToString("X2");
    }

    private static bool TryKey(string s, out uint vk)
    {
        vk = 0;
        if (s.Length == 1 && char.IsAsciiLetterOrDigit(s[0])) { vk = char.ToUpperInvariant(s[0]); return true; }
        if (s.Length >= 2 && (s[0] == 'F' || s[0] == 'f') && int.TryParse(s.AsSpan(1), out int f) && f is >= 1 and <= 24) { vk = (uint)(0x6F + f); return true; }
        if (s.StartsWith("Num", StringComparison.OrdinalIgnoreCase) && int.TryParse(s.AsSpan(3), out int n) && n is >= 0 and <= 9) { vk = (uint)(0x60 + n); return true; }
        foreach (var (name, code) in Named)
            if (string.Equals(name, s, StringComparison.OrdinalIgnoreCase)) { vk = code; return true; }
        if (s.StartsWith("VK", StringComparison.OrdinalIgnoreCase) && uint.TryParse(s.AsSpan(2), System.Globalization.NumberStyles.HexNumber, null, out vk) && vk is > 0 and < 0xFF) return true;
        return false;
    }

    public static bool TryParse(string? text, out HotkeySpec spec)
    {
        spec = default;
        if (string.IsNullOrWhiteSpace(text)) return false;
        uint mods = 0, vk = 0;
        bool haveKey = false;
        foreach (var raw in text.Split('+'))
        {
            string p = raw.Trim();
            if (p.Length == 0) return false;
            switch (p.ToLowerInvariant())
            {
                case "ctrl": case "control": mods |= Ctrl; continue;
                case "alt": mods |= Alt; continue;
                case "shift": mods |= Shift; continue;
                case "win": case "windows": mods |= Win; continue;
            }
            if (haveKey || !TryKey(p, out vk)) return false;
            haveKey = true;
        }
        if (!haveKey || mods == 0) return false;
        spec = new HotkeySpec(mods, vk);
        return true;
    }

    /// <summary>Canonical text: Ctrl, Alt, Shift, Win, then the key.</summary>
    public override string ToString()
    {
        var sb = new StringBuilder();
        if ((Mods & Ctrl) != 0) sb.Append("Ctrl+");
        if ((Mods & Alt) != 0) sb.Append("Alt+");
        if ((Mods & Shift) != 0) sb.Append("Shift+");
        if ((Mods & Win) != 0) sb.Append("Win+");
        return sb.Append(KeyName(Vk)).ToString();
    }
}
