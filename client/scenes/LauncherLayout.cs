using Godot;

namespace Arcadary.Client;

internal static class LauncherLayout
{
    internal static readonly Color SurfaceColor = new("#e7e7e7");
    internal static readonly FontVariation BoldFont = new() { BaseFont = ThemeDB.FallbackFont, VariationEmbolden = 1.1f };

    internal static Label Text(string value, int size, Color? color = null, bool bold = false)
    {
        var label = new Label { Text = value };
        label.AddThemeFontSizeOverride("font_size", size);
        if (color is { } ink)
            label.AddThemeColorOverride("font_color", ink);
        if (bold)
            label.AddThemeFontOverride("font", BoldFont);
        return label;
    }

    internal static Label Paragraph(string value, int size, Color? color = null, bool bold = false)
    {
        var label = Text(value, size, color, bold);
        label.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        return label;
    }

    internal static PanelContainer Panel(Control child, StyleBox style, int horizontal, int vertical)
    {
        var panel = new PanelContainer();
        panel.AddThemeStyleboxOverride("panel", style);
        var padding = Inset(horizontal, vertical);
        padding.AddChild(child);
        panel.AddChild(padding);
        return panel;
    }

    internal static PanelContainer Bar(Control child, bool footer, int? verticalPadding = null)
    {
        var style = new StyleBoxFlat
        {
            BgColor = footer ? new Color("#dadada") : SurfaceColor,
            BorderColor = new Color("#adadad"),
            BorderWidthTop = footer ? 1 : 0,
            BorderWidthBottom = footer ? 0 : 1,
        };
        return Panel(child, style, 48, verticalPadding ?? (footer ? 12 : 20));
    }

    internal static bool IsShortcut(InputEvent input, JoyButton button, Key key) =>
        input is InputEventJoypadButton { Pressed: true } joy && joy.ButtonIndex == button ||
        input is InputEventKey { Pressed: true, Echo: false } keyboard && keyboard.Keycode == key;

    internal static VBoxContainer Stack(int separation)
    {
        var stack = new VBoxContainer();
        stack.AddThemeConstantOverride("separation", separation);
        return stack;
    }

    internal static MarginContainer Inset(int horizontal, int vertical)
    {
        var margin = new MarginContainer();
        margin.AddThemeConstantOverride("margin_left", horizontal);
        margin.AddThemeConstantOverride("margin_right", horizontal);
        margin.AddThemeConstantOverride("margin_top", vertical);
        margin.AddThemeConstantOverride("margin_bottom", vertical);
        return margin;
    }

    internal static void Clear(Container parent)
    {
        foreach (var child in parent.GetChildren())
        {
            parent.RemoveChild(child);
            child.QueueFree();
        }
    }

    internal static HBoxContainer Row(int gap)
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", gap);
        return row;
    }

    internal static ScrollContainer Scroll() => new()
    {
        SizeFlagsVertical = Control.SizeFlags.ExpandFill,
        HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
    };
}
