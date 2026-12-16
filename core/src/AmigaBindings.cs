namespace Arcadary.Core;

internal sealed class AmigaBindings
{
    // Physical face labels follow the Launcher. South is libretro B and west is X.
    private static readonly string[] Buttons =
        ["a", "y", "select", "start", "up", "down", "left", "right", "b", "x", "l", "r", "l2", "r2", "l3", "r3"];
    private static readonly string[] RetroButtons =
        ["b", "y", "select", "start", "up", "down", "left", "right", "a", "x", "l", "r", "l2", "r2", "l3", "r3"];
    private static readonly Dictionary<string, string> Actions = BuildActions();

    internal NesButtons Enabled { get; private set; }
    internal Dictionary<string, string> Options { get; } = new()
    {
        // PUAE declares Space for X, but only applies a default that the frontend sends back.
        ["puae_mapper_x"] = "RETROK_SPACE",
        ["puae_mapper_r3"] = "TOGGLE_VKBD",
        ["puae_mapper_start"] = "---",
        ["puae_mapper_select"] = "---"
    };

    internal AmigaBindings(IReadOnlyDictionary<string, string>? settings)
    {
        if (settings is null) return;
        for (int i = 0; i < Buttons.Length; i++)
        {
            if (settings.TryGetValue(Buttons[i] + "_action", out var action) &&
                action is not null && Actions.TryGetValue(action, out var value))
            {
                Enabled |= (NesButtons)(1 << i);
                Options["puae_mapper_" + RetroButtons[i]] = value;
            }
        }
    }

    internal static bool IsAction(string button, string action) => Buttons.Contains(button) && Actions.ContainsKey(action);

    private static Dictionary<string, string> BuildActions()
    {
        var result = new Dictionary<string, string>
        {
            ["ctrl"] = "RETROK_LCTRL",
            ["amiga_left"] = "RETROK_LSUPER",
            ["amiga_right"] = "RETROK_RSUPER",
            ["kp_leftparen"] = "RETROK_HOME",
            ["kp_rightparen"] = "RETROK_END",
            ["mouse_left"] = "MOUSE_LEFT_BUTTON",
            ["mouse_right"] = "MOUSE_RIGHT_BUTTON",
            ["mouse_middle"] = "MOUSE_MIDDLE_BUTTON",
            ["joy_up"] = "JOYSTICK_UP",
            ["joy_down"] = "JOYSTICK_DOWN",
            ["joy_left"] = "JOYSTICK_LEFT",
            ["joy_right"] = "JOYSTICK_RIGHT",
            ["fire"] = "JOYSTICK_FIRE",
            ["fire_2"] = "JOYSTICK_2ND_FIRE",
            ["keyboard"] = "TOGGLE_VKBD",
        };
        const string keys = "backspace tab return escape space quote comma minus period slash semicolon less equals leftbracket backslash rightbracket backquote " +
            "kp_period kp_divide kp_multiply kp_minus kp_plus kp_enter up down left right delete " +
            "capslock lshift rshift lalt ralt help";
        foreach (string key in keys.Split(' '))
            result.Add(key, "RETROK_" + key.ToUpperInvariant());
        foreach (char key in "abcdefghijklmnopqrstuvwxyz0123456789")
            result.Add(key.ToString(), "RETROK_" + key);
        for (int i = 0; i < 10; i++)
        {
            result.Add($"kp{i}", $"RETROK_KP{i}");
            result.Add($"f{i + 1}", $"RETROK_F{i + 1}");
        }
        return result;
    }
}
