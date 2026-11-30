using Godot;

namespace Arcadary.Client;

internal static class LauncherLayout
{
    internal const int PageSideInset = 48;
    internal const int PageVerticalInset = 22;
    internal static readonly Color SurfaceColor = new("#e7e7e7");
    internal static readonly Color QuietColor = new("#626262");
    internal static readonly Color LineColor = new("#b7b7b7");
    internal static readonly Color ErrorColor = new("#803127");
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
        return Panel(child, style, PageSideInset, verticalPadding ?? (footer ? 12 : 20));
    }

    /// <summary>Footer with a right-aligned controller hint and, optionally, an error on the left.</summary>
    internal static PanelContainer HintBar(Label hint, Label? error = null)
    {
        var row = Row(12);
        var message = error ?? new Label();
        message.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        row.AddChild(message);
        row.AddChild(hint);
        return Bar(row, footer: true);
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

    // The header and footer stay outside the clipped, expanding content area.
    internal static VBoxContainer PageViewport()
    {
        var body = Stack(0);
        body.ClipContents = true;
        body.SizeFlagsVertical = Control.SizeFlags.ExpandFill;
        return body;
    }

    internal static void RevealScrollStart(ScrollContainer scroll)
    {
        // Focus can scroll during container layout. Restore the full inset afterwards.
        scroll.SetDeferred(ScrollContainer.PropertyName.ScrollVertical, 0);
    }

    internal static MarginContainer Inset(int horizontal, int vertical)
    {
        var margin = new MarginContainer();
        SetInsets(margin, horizontal, vertical);
        return margin;
    }

    internal static void SetInsets(MarginContainer margin, int horizontal, int vertical)
    {
        margin.AddThemeConstantOverride("margin_left", horizontal);
        margin.AddThemeConstantOverride("margin_right", horizontal);
        margin.AddThemeConstantOverride("margin_top", vertical);
        margin.AddThemeConstantOverride("margin_bottom", vertical);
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

    internal static Button ListButton(Control content, int height, System.Action onPressed)
    {
        var button = new Button { CustomMinimumSize = new Vector2(0, height) };
        var inset = Inset(16, 0);
        inset.MouseFilter = Control.MouseFilterEnum.Ignore;
        content.MouseFilter = Control.MouseFilterEnum.Ignore;
        inset.AddChild(content);
        button.AddChild(inset);
        inset.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);

        var focus = new StyleBoxFlat { BgColor = Colors.Transparent, BorderColor = new Color("#454545") };
        focus.SetBorderWidthAll(2);
        button.AddThemeStyleboxOverride("focus", focus);
        button.Pressed += onPressed;
        return button;
    }

    internal static void SetVerticalFocus(IReadOnlyList<Button> buttons)
    {
        for (int i = 0; i < buttons.Count; i++)
        {
            buttons[i].FocusNeighborTop = buttons[i].GetPathTo(buttons[Math.Max(0, i - 1)]);
            buttons[i].FocusNeighborBottom = buttons[i].GetPathTo(buttons[Math.Min(buttons.Count - 1, i + 1)]);
        }
    }

    private static ShaderMaterial? _artworkMaterial;

    internal static TextureRect Artwork() => new()
    {
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
        MouseFilter = Control.MouseFilterEnum.Ignore,
        TextureFilter = CanvasItem.TextureFilterEnum.LinearWithMipmaps,
        Material = _artworkMaterial ??= new ShaderMaterial { Shader = GD.Load<Shader>("res://scenes/Artwork.gdshader") },
    };

    internal static ImageTexture? ArtworkTexture(Image? image)
    {
        if (image is null || image.IsEmpty())
            return null;

        image.GenerateMipmaps();
        return ImageTexture.CreateFromImage(image);
    }

    internal static ScrollContainer Scroll() => new()
    {
        SizeFlagsVertical = Control.SizeFlags.ExpandFill,
        HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
    };
}
