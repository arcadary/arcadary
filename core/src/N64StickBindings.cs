using System.Globalization;

namespace Arcadary.Core;

/// <summary>First-gamepad axis routing supplied by the release's controller profile.</summary>
public readonly record struct N64StickRouting(bool Active, bool SwapX, bool SwapY, bool ReverseRightY)
{
    public GamepadAxes Apply(GamepadAxes sticks)
    {
        short rightY = ReverseRightY ? (short)Math.Min(short.MaxValue, -sticks.CStickY) : sticks.CStickY;
        return new(SwapX ? sticks.CStickX : sticks.StickX, SwapY ? rightY : sticks.StickY,
            SwapX ? sticks.StickX : sticks.CStickX, SwapY ? sticks.StickY : rightY);
    }
}

public sealed class N64StickBindings
{
    private readonly record struct ByteTest(int Offset, byte Mask, byte Expected)
    {
        internal static ByteTest? Parse(string text)
        {
            if (text.Length != 12 || text[6] != '&' || text[9] != '=' ||
                !int.TryParse(text.AsSpan(0, 6), NumberStyles.AllowHexSpecifier, null, out int offset) || offset >= 0x800000 ||
                !byte.TryParse(text.AsSpan(7, 2), NumberStyles.AllowHexSpecifier, null, out byte mask) ||
                !byte.TryParse(text.AsSpan(10, 2), NumberStyles.AllowHexSpecifier, null, out byte expected))
                return null;
            return new(offset, mask, expected);
        }

        internal bool Matches(ReadOnlySpan<byte> ram)
        {
            // Mupen exposes native-endian 32-bit words. Profiles use N64 big-endian byte offsets.
            int index = BitConverter.IsLittleEndian ? Offset ^ 3 : Offset;
            return index < ram.Length && (ram[index] & Mask) == Expected;
        }
    }

    private sealed record Rule(ByteTest? First = null, ByteTest? Second = null)
    {
        internal static Rule? Parse(string? text)
        {
            if (text == "always") return new();
            if (text is null || text.Length > 25) return null;
            var parts = text.Split(',');
            if (ByteTest.Parse(parts[0]) is not { } first) return null;
            if (parts.Length == 1) return new(first);
            return parts.Length == 2 && ByteTest.Parse(parts[1]) is { } second ? new(first, second) : null;
        }

        internal bool Matches(ReadOnlySpan<byte> ram) =>
            (First is not { } first || first.Matches(ram)) && (Second is not { } second || second.Matches(ram));
    }

    private readonly Rule? _active, _swapX, _swapY, _reverseRightY;
    public string? LeftAction { get; }
    public string? RightAction { get; }

    internal N64StickBindings(IReadOnlyDictionary<string, string> bindings)
    {
        _active = Rule.Parse(bindings.GetValueOrDefault("pad_sticks_when", "always"));
        _swapX = Rule.Parse(bindings.GetValueOrDefault("pad_swap_x"));
        _swapY = Rule.Parse(bindings.GetValueOrDefault("pad_swap_y"));
        _reverseRightY = Rule.Parse(bindings.GetValueOrDefault("pad_reverse_right_y"));
        LeftAction = bindings.GetValueOrDefault("pad_left_stick_action");
        RightAction = bindings.GetValueOrDefault("pad_right_stick_action");
    }

    public N64StickRouting Resolve(ReadOnlySpan<byte> ram)
    {
        if (_active is null || !_active.Matches(ram)) return default;
        return new(true, _swapX?.Matches(ram) is true, _swapY?.Matches(ram) is true, _reverseRightY?.Matches(ram) is true);
    }
}
