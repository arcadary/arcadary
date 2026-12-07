namespace Arcadary.Core;

/// <summary>Effective physical gamepad assignments, keyed by the native button used in catalog help.</summary>
public sealed class N64PadBindings(IReadOnlyDictionary<string, string>? overrides = null)
{
    public readonly record struct Button(string Key, NesButtons Input);

    // Mupen reads N64 A, B and Z through RetroPad B, Y and L2.
    private static readonly Button A = new("a", NesButtons.B), B = new("b", NesButtons.Y), Z = new("z", NesButtons.L2);
    private static readonly Button Unassigned = new("", NesButtons.None);
    public static N64PadBindings Standard { get; } = new();

    public N64StickBindings? Sticks { get; } = overrides is not null &&
        (overrides.ContainsKey("pad_swap_x") || overrides.ContainsKey("pad_swap_y") || overrides.ContainsKey("pad_reverse_right_y"))
        ? new(overrides) : null;

    public Button South => A;
    public Button West => B;
    public Button LeftBumper => new("l", NesButtons.L);
    public Button RightBumper => new("r", NesButtons.R);
    public Button East { get; } = Resolve(overrides, "pad_east", Unassigned);
    public Button North { get; } = Resolve(overrides, "pad_north", Unassigned);
    public Button LeftTrigger { get; } = Resolve(overrides, "pad_lt", Z);
    public Button RightTrigger { get; } = Resolve(overrides, "pad_rt", Unassigned);

    private static Button Resolve(IReadOnlyDictionary<string, string>? overrides, string key, Button fallback) =>
        overrides?.GetValueOrDefault(key) switch
        {
            "a" => A,
            "b" => B,
            "z" => Z,
            _ => fallback,
        };
}
