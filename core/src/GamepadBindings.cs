namespace Arcadary.Core;

/// <summary>The first gamepad's buttons by position. A is the bottom face button.</summary>
public enum PadButton { A, B, X, Y, Start, Select, Up, Down, Left, Right, L, R, L2, R2, L3, R3 }

/// <summary>An input of the emulated system, with the name its control guidance uses.</summary>
public readonly record struct PadInput(string Label, NesButtons Buttons, int CStickX = 0, int CStickY = 0);

/// <summary>
/// What each gamepad button sends. Every button can send every input of the system: a release assigns them with
/// &lt;button&gt;_action, and the others keep the system's layout. Amiga and Commodore 64 assignments are core options,
/// so here those systems only switch buttons off.
/// </summary>
public sealed class GamepadBindings
{
    private static readonly Dictionary<string, PadInput> Directions = new()
    {
        ["up"] = new("dpad", NesButtons.Up), ["down"] = new("dpad", NesButtons.Down),
        ["left"] = new("dpad", NesButtons.Left), ["right"] = new("dpad", NesButtons.Right),
    };
    private static readonly Dictionary<string, PadInput> Nintendo = With(Directions, new()
    {
        ["a"] = new("a", NesButtons.A), ["b"] = new("b", NesButtons.B),
        ["select"] = new("select", NesButtons.Select), ["start"] = new("start", NesButtons.Start),
    });
    private static readonly Dictionary<string, PadInput> Snes = With(Nintendo, new()
    {
        ["x"] = new("x", NesButtons.X), ["y"] = new("y", NesButtons.Y), ["l"] = new("l", NesButtons.L), ["r"] = new("r", NesButtons.R),
    });
    private static readonly Dictionary<string, PadInput> MegaDrive = With(Directions, new()
    {
        ["a"] = new("a", NesButtons.B), ["b"] = new("b", NesButtons.A), ["c"] = new("c", NesButtons.R),
        ["x"] = new("x", NesButtons.Y), ["y"] = new("y", NesButtons.X), ["z"] = new("z", NesButtons.L),
        ["mode"] = new("mode", NesButtons.Select), ["start"] = new("start", NesButtons.Start),
    });
    // MAME numbers the cabinet's buttons, and the guidance names them after the RetroPad.
    private static readonly Dictionary<string, PadInput> Arcade = With(Snes, new()
    {
        ["l2"] = new("l2", NesButtons.L2), ["r2"] = new("r2", NesButtons.R2),
        ["l3"] = new("l3", NesButtons.L3), ["r3"] = new("r3", NesButtons.R3),
    });
    // Mupen reads N64 A, B and Z through RetroPad B, Y and L2, and the C buttons through the right stick.
    private static readonly Dictionary<string, PadInput> N64 = With(Directions, new()
    {
        ["a"] = new("a", NesButtons.B), ["b"] = new("b", NesButtons.Y), ["z"] = new("z", NesButtons.L2),
        ["l"] = new("l", NesButtons.L), ["r"] = new("r", NesButtons.R), ["start"] = new("start", NesButtons.Start),
        ["c_up"] = new("c-buttons", NesButtons.None, 0, -1), ["c_down"] = new("c-buttons", NesButtons.None, 0, 1),
        ["c_left"] = new("c-buttons", NesButtons.None, -1), ["c_right"] = new("c-buttons", NesButtons.None, 1),
    });
    private static readonly Dictionary<string, PadInput> Dreamcast = With(Directions, new()
    {
        ["a"] = new("a", NesButtons.B), ["b"] = new("b", NesButtons.A),
        ["x"] = new("x", NesButtons.Y), ["y"] = new("y", NesButtons.X),
        ["l"] = new("l", NesButtons.L2), ["r"] = new("r", NesButtons.R2),
        ["start"] = new("start", NesButtons.Start),
    });
    private static readonly Dictionary<string, PadInput> PlayStation = With(Directions, new()
    {
        ["cross"] = new("b", NesButtons.B), ["circle"] = new("a", NesButtons.A),
        ["square"] = new("y", NesButtons.Y), ["triangle"] = new("x", NesButtons.X),
        ["l1"] = new("l", NesButtons.L), ["r1"] = new("r", NesButtons.R), ["l2"] = new("l2", NesButtons.L2), ["r2"] = new("r2", NesButtons.R2),
        ["l3"] = new("l3", NesButtons.L3), ["r3"] = new("r3", NesButtons.R3),
        ["select"] = new("select", NesButtons.Select), ["start"] = new("start", NesButtons.Start),
    });
    private static readonly Dictionary<string, PadInput> Atari2600 = With(Directions, new()
    {
        ["fire"] = new("b", NesButtons.B), ["select"] = new("select", NesButtons.Select), ["reset"] = new("start", NesButtons.Start),
    });
    private static readonly Dictionary<string, PadInput> Atari7800 = With(Directions, new()
    {
        ["fire_1"] = new("b", NesButtons.B), ["fire_2"] = new("a", NesButtons.A), ["select"] = new("select", NesButtons.Select),
        ["pause"] = new("start", NesButtons.Start), ["reset"] = new("x", NesButtons.AtariReset),
    });

    private readonly Dictionary<PadButton, PadInput> _assigned = [];
    private readonly Dictionary<PadButton, string> _labels;

    public GamepadBindings(GameSystem system, IReadOnlyDictionary<string, string>? overrides = null, string? mameShortname = null)
    {
        _labels = DefaultLabels(system, overrides);
        ArcadeDriving = system == GameSystem.Arcade && ArcadeDrivingControls.Supports(mameShortname);
        if (ArcadeDriving)
        {
            _labels[PadButton.L2] = "brake";
            _labels[PadButton.R2] = "accelerator";
            SeparateDriveAndReverse = mameShortname == "crzytaxi";
        }
        SelectStartsTwoPlayers = system == GameSystem.Arcade && overrides?.GetValueOrDefault("two_player_start") == "select_start";
        var inputs = Inputs(system);
        foreach (var button in Enum.GetValues<PadButton>())
        {
            if (overrides?.GetValueOrDefault(Setting(button)) is not { } action)
                continue;
            if (action == "none")
                _assigned[button] = new("", NesButtons.None);
            else if (inputs.TryGetValue(action, out var input))
                _assigned[button] = input;
        }
    }

    /// <summary>
    /// Whether Start pressed with Select held is the cabinet's 2P Start, for games where the players take turns on the
    /// first controller. MAME reads it from the second controller's Start.
    /// </summary>
    public bool SelectStartsTwoPlayers { get; }
    public bool ArcadeDriving { get; }
    public bool SeparateDriveAndReverse { get; }

    public GamepadAxes DrivingAxes(float steering, float brake, float accelerator)
    {
        if (!ArcadeDriving)
            return default;
        static short Scale(float value) => (short)Math.Round(value * short.MaxValue);
        short Pedal(PadButton button, float value) => Replaces(button) ? (short)0 : Scale(Math.Clamp(value, 0, 1));
        return new(Scale(Math.Clamp(steering, -1, 1)), 0, 0, 0, Pedal(PadButton.L2, brake), Pedal(PadButton.R2, accelerator));
    }

    public static string Setting(PadButton button) => button.ToString().ToLowerInvariant() + "_action";

    /// <summary>The inputs a button can send. Empty for a system whose core maps the buttons itself.</summary>
    public static IReadOnlyDictionary<string, PadInput> Inputs(GameSystem system) => system switch
    {
        GameSystem.Nes or GameSystem.GameBoy or GameSystem.GameBoyColor => Nintendo,
        GameSystem.Snes => Snes,
        GameSystem.MegaDrive => MegaDrive,
        GameSystem.Arcade => Arcade,
        GameSystem.N64 => N64,
        GameSystem.PlayStation => PlayStation,
        GameSystem.Dreamcast => Dreamcast,
        GameSystem.Atari2600 => Atari2600,
        GameSystem.Atari7800 => Atari7800,
        _ => new Dictionary<string, PadInput>(),
    };

    /// <summary>Whether the release replaces what this button normally sends.</summary>
    public bool Replaces(PadButton button) => _assigned.ContainsKey(button);

    public PadInput Assigned(PadButton button) => _assigned.GetValueOrDefault(button);

    /// <summary>The name of the control guidance that describes this button, or empty when it sends nothing.</summary>
    public string Label(PadButton button) =>
        _assigned.TryGetValue(button, out var input) ? input.Label : _labels.GetValueOrDefault(button, "");

    private static Dictionary<PadButton, string> DefaultLabels(GameSystem system, IReadOnlyDictionary<string, string>? overrides)
    {
        var labels = new Dictionary<PadButton, string>
        {
            [PadButton.Start] = "start", [PadButton.Select] = "select",
            [PadButton.Up] = "dpad", [PadButton.Down] = "dpad", [PadButton.Left] = "dpad", [PadButton.Right] = "dpad",
        };
        void Set(string a, string b, string x, string y, string l = "", string r = "", string l2 = "", string r2 = "", string l3 = "", string r3 = "")
        {
            (labels[PadButton.A], labels[PadButton.B], labels[PadButton.X], labels[PadButton.Y]) = (a, b, x, y);
            (labels[PadButton.L], labels[PadButton.R], labels[PadButton.L2], labels[PadButton.R2]) = (l, r, l2, r2);
            (labels[PadButton.L3], labels[PadButton.R3]) = (l3, r3);
        }
        switch (system)
        {
            case GameSystem.Snes:
                var snes = new SnesPadBindings(overrides);
                Set(snes.South.Key, snes.East.Key, snes.West.Key, snes.North.Key, snes.LeftBumper.Key, snes.RightBumper.Key,
                    snes.LeftTrigger.Key, snes.RightTrigger.Key);
                break;
            case GameSystem.N64:
                var n64 = new N64PadBindings(overrides);
                Set(n64.South.Key, n64.East.Key, n64.West.Key, n64.North.Key, n64.LeftBumper.Key, n64.RightBumper.Key,
                    n64.LeftTrigger.Key, n64.RightTrigger.Key);
                labels[PadButton.Select] = "";
                break;
            case GameSystem.MegaDrive:
                Set("b", "c", "a", "y", "x", "z");
                labels[PadButton.Select] = "mode";
                break;
            case GameSystem.Arcade:
                Set("b", "a", "y", "x", "l", "r");
                break;
            case GameSystem.Dreamcast:
                Set("a", "b", "x", "y", l2: "l", r2: "r");
                labels[PadButton.Select] = "";
                break;
            case GameSystem.PlayStation:
                Set("b", "a", "y", "x", "l", "r", "l2", "r2", "l3", "r3");
                break;
            case GameSystem.Atari2600:
                Set("b", "", "", "");
                break;
            case GameSystem.Atari7800:
                Set("a", "b", "b", "x");
                break;
            case GameSystem.Amiga or GameSystem.C64:
                // These cores read a few buttons by default and the others only when the release maps them.
                // The guidance uses the RetroPad's names.
                bool c64 = system == GameSystem.C64;
                var mapped = c64 ? new C64Bindings(overrides).Enabled : new AmigaBindings(overrides).Enabled;
                var launch = C64LaunchSettings.From(c64 ? overrides : null);
                string When(NesButtons button, string label, bool always = false) => always || (mapped & button) != 0 ? label : "";
                Set("b", When(NesButtons.A, "a"), When(NesButtons.X, "x", !c64), When(NesButtons.Y, "y"),
                    When(NesButtons.L, "l"), When(NesButtons.R, "r"), When(NesButtons.L2, "l2"), When(NesButtons.R2, "r2"),
                    When(NesButtons.L3, "l3"), c64 && launch.Bindings.RightStickKeyboard ? "c64-keyboard" : "r3");
                labels[PadButton.Start] = When(NesButtons.Start, "start", launch.StartKey != 0);
                labels[PadButton.Select] = When(NesButtons.Select, "select", launch.SelectKey != 0);
                break;
            default:
                Set("a", "b", "b", "");
                break;
        }
        return labels;
    }

    private static Dictionary<string, PadInput> With(Dictionary<string, PadInput> shared, Dictionary<string, PadInput> own)
    {
        foreach (var (name, input) in shared)
            own.Add(name, input);
        return own;
    }
}
