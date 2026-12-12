using Godot;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

// Keep the trigger hints in place even when there are more systems than fit.
internal sealed partial class SystemPicker : HBoxContainer
{
    private readonly Button[] _slots = new Button[3];
    private readonly System.Action<int> _select;
    private string[] _labels = [];
    private int _selected, _start;

    internal bool PickerFocused => _slots.Any(button => button.HasFocus());

    internal SystemPicker(string name, System.Action<int> select)
    {
        Name = name;
        _select = select;
        SizeFlagsVertical = SizeFlags.ShrinkCenter;
        AddThemeConstantOverride("separation", 9);
        AddChild(TriggerGlyph("LT"));
        var normal = Surface(new Color(1, 1, 1, 0.045f), 0, 16);
        normal.ContentMarginLeft = normal.ContentMarginRight = 14;
        var active = (StyleBoxFlat)normal.Duplicate();
        active.BgColor = new Color(FocusColor, 0.15f);
        var focus = FocusRing(2, glow: false);
        focus.SetCornerRadiusAll(18);
        for (int i = 0; i < _slots.Length; i++)
        {
            int slot = i;
            var button = Action("", () => _select(_start + slot), 16, 0, 31);
            _slots[i] = button;
            button.ToggleMode = true;
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            button.AddThemeStyleboxOverride("focus", focus);
            button.AddThemeColorOverride("font_color", new Color("#dad9e0"));
            foreach (var state in new[] { "normal", "hover" })
                button.AddThemeStyleboxOverride(state, normal);
            foreach (var state in new[] { "pressed", "hover_pressed" })
            {
                button.AddThemeStyleboxOverride(state, active);
                button.AddThemeColorOverride($"font_{state}_color", FocusColor);
            }
            AddChild(button);
        }
        AddChild(TriggerGlyph("RT"));
    }

    internal static Control TriggerGlyph(string text)
    {
        var label = Text(text, 13, new Color("#e0dfe7"), bold: true);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.VerticalAlignment = VerticalAlignment.Center;
        var style = Surface(Colors.Transparent, 1, 5);
        style.BorderColor = new Color("#84848f");
        var glyph = Panel(label, style, 5, 0);
        glyph.CustomMinimumSize = new Vector2(28, 21);
        glyph.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        glyph.MouseBehaviorRecursive = MouseBehaviorRecursiveEnum.Disabled;
        return glyph;
    }

    internal void SetChoices(string[] labels, int selected)
    {
        bool hadFocus = PickerFocused;
        if (!_labels.SequenceEqual(labels))
        {
            _labels = labels;
            // Each slot reserves the width of its longest possible label. The window
            // advances through the choices without nudging the trigger glyphs.
            int windows = Math.Max(1, labels.Length - _slots.Length + 1);
            for (int i = 0; i < Math.Min(labels.Length, _slots.Length); i++)
            {
                var button = _slots[i];
                var font = button.GetThemeFont("font");
                float widest = labels.Skip(i).Take(windows).Max(label => font.GetStringSize(label, fontSize: 16).X);
                button.CustomMinimumSize = new Vector2(Mathf.Ceil(widest) + 28, 31);
            }
        }
        _selected = selected;
        DisplayWindow(selected);
        if (hadFocus)
            FocusSelection();
    }

    private void DisplayWindow(int index)
    {
        _start = Math.Clamp(index - 1, 0, Math.Max(0, _labels.Length - _slots.Length));
        for (int i = 0; i < _slots.Length; i++)
        {
            var button = _slots[i];
            button.Visible = _start + i < _labels.Length;
            if (button.Visible)
            {
                button.Text = _labels[_start + i];
                button.SetPressedNoSignal(_start + i == _selected);
            }
        }
    }

    internal void Cycle(int step)
    {
        if (_labels.Length > 1)
            _select((_selected + step + _labels.Length) % _labels.Length);
    }

    internal void FocusSelection()
    {
        if (_labels.Length == 0)
            return;
        DisplayWindow(_selected);
        _slots[_selected - _start].GrabFocus();
    }

    internal void MoveFocus(int step)
    {
        int index = _start + Array.FindIndex(_slots, button => button.HasFocus()) + step;
        if (index < 0 || index >= _labels.Length)
            return;
        if (index < _start || index >= _start + _slots.Length)
            DisplayWindow(index);
        _slots[index - _start].GrabFocus();
    }
}
