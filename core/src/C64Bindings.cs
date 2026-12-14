namespace Arcadary.Core;

internal sealed class C64Bindings
{
    private static readonly string[] Buttons =
        ["a", "y", "select", "start", "up", "down", "left", "right", "b", "x", "l", "r", "l2", "r2", "l3", "r3"];
    private static readonly string[] RetroButtons =
        ["b", "y", "select", "start", "up", "down", "left", "right", "a", "x", "l", "r", "l2", "r2", "l3", "r3"];
    private static readonly Dictionary<string, string> Actions = BuildActions();

    internal NesButtons Enabled { get; }
    internal Dictionary<string, string> Options { get; } = new()
    {
        ["vice_mapper_select"] = "---",
        ["vice_mapper_start"] = "---",
        ["vice_mapper_r3"] = "TOGGLE_VKBD",
    };
    internal bool RightStickKeyboard => Options["vice_mapper_r3"] == "TOGGLE_VKBD";

    internal C64Bindings(IReadOnlyDictionary<string, string>? settings)
    {
        if (settings is null) return;
        for (int i = 0; i < Buttons.Length; i++)
        {
            if (settings.TryGetValue(Buttons[i] + "_action", out var action) &&
                action is not null && Actions.TryGetValue(action, out var value))
            {
                Enabled |= (NesButtons)(1 << i);
                Options["vice_mapper_" + RetroButtons[i]] = value;
            }
        }
    }

    internal static bool IsAction(string button, string action) => Buttons.Contains(button) && Actions.ContainsKey(action);

    private static Dictionary<string, string> BuildActions()
    {
        var result = new Dictionary<string, string>
        {
            ["run_stop"] = "RETROK_ESCAPE",
            ["restore"] = "RETROK_PAGEUP",
            ["commodore"] = "RETROK_LCTRL",
            ["ctrl"] = "RETROK_TAB",
            ["clr_home"] = "RETROK_HOME",
            ["inst_del"] = "RETROK_BACKSPACE",
            ["return"] = "RETROK_RETURN",
            ["space"] = "RETROK_SPACE",
            ["left_shift"] = "RETROK_LSHIFT",
            ["right_shift"] = "RETROK_RSHIFT",
            ["shift_lock"] = "RETROK_CAPSLOCK",
            ["cursor_up"] = "RETROK_UP",
            ["cursor_down"] = "RETROK_DOWN",
            ["cursor_left"] = "RETROK_LEFT",
            ["cursor_right"] = "RETROK_RIGHT",
            ["pound"] = "RETROK_INSERT",
            ["up_arrow"] = "RETROK_DELETE",
            ["left_arrow"] = "RETROK_BACKQUOTE",
            ["at"] = "RETROK_LEFTBRACKET",
            ["asterisk"] = "RETROK_RIGHTBRACKET",
            ["plus"] = "RETROK_MINUS",
            ["minus"] = "RETROK_EQUALS",
            ["colon"] = "RETROK_SEMICOLON",
            ["semicolon"] = "RETROK_QUOTE",
            ["equals"] = "RETROK_BACKSLASH",
            ["comma"] = "RETROK_COMMA",
            ["period"] = "RETROK_PERIOD",
            ["slash"] = "RETROK_SLASH",
            ["joy_up"] = "JOYSTICK_UP",
            ["joy_down"] = "JOYSTICK_DOWN",
            ["joy_left"] = "JOYSTICK_LEFT",
            ["joy_right"] = "JOYSTICK_RIGHT",
            ["fire"] = "JOYSTICK_FIRE",
            ["swap_joystick_port"] = "SWITCH_JOYPORT",
            ["keyboard"] = "TOGGLE_VKBD",
        };
        foreach (char key in "abcdefghijklmnopqrstuvwxyz0123456789")
            result.Add(key.ToString(), "RETROK_" + key);
        for (int i = 1; i <= 8; i++)
            result.Add($"f{i}", $"RETROK_F{i}");
        return result;
    }
}
