namespace Arcadary.Core;

/// <summary>Physical gamepad controls mapped to the cartridge's SNES inputs.</summary>
public sealed class SnesPadBindings(IReadOnlyDictionary<string, string>? overrides = null)
{
    public readonly record struct Button(string Key, NesButtons Input);

    private static Button Resolve(IReadOnlyDictionary<string, string>? overrides, string key, Button fallback) =>
        overrides?.GetValueOrDefault(key) switch
        {
            "a" => new("a", NesButtons.A),
            "b" => new("b", NesButtons.B),
            "x" => new("x", NesButtons.X),
            "y" => new("y", NesButtons.Y),
            "l" => new("l", NesButtons.L),
            "r" => new("r", NesButtons.R),
            _ => fallback,
        };

    public Button South { get; } = Resolve(overrides, "pad_south", new("b", NesButtons.B));
    public Button East { get; } = Resolve(overrides, "pad_east", new("a", NesButtons.A));
    public Button West { get; } = Resolve(overrides, "pad_west", new("y", NesButtons.Y));
    public Button North { get; } = Resolve(overrides, "pad_north", new("x", NesButtons.X));
    public Button LeftBumper { get; } = Resolve(overrides, "pad_lb", new("l", NesButtons.L));
    public Button RightBumper { get; } = Resolve(overrides, "pad_rb", new("r", NesButtons.R));
    public Button LeftTrigger { get; } = Resolve(overrides, "pad_lt", new("", NesButtons.None));
    public Button RightTrigger { get; } = Resolve(overrides, "pad_rt", new("", NesButtons.None));
}
