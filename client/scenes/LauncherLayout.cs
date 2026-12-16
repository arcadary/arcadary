using Arcadary.Core;
using Godot;

namespace Arcadary.Client;

internal static class LauncherLayout
{
    internal const int PageSideInset = 48;
    internal const int PageVerticalInset = 22;
    internal static readonly Color InkColor = new("#eef2f7");
    internal static readonly Color QuietColor = new("#bdbcc8");
    internal static readonly Color SurfaceColor = new("#1c1c25");
    internal static readonly Color TileColor = new("#21212b");
    internal static readonly Color ButtonColor = new("#292933");
    internal static readonly Color LineColor = new("#41414d");
    internal static readonly Color FocusColor = new("#ffbc74");
    internal static readonly Color FooterColor = new("#101017");
    internal static readonly Color ErrorColor = new("#ffaca2");
    internal static readonly FontVariation BoldFont = new() { BaseFont = ThemeDB.FallbackFont, VariationEmbolden = 1.1f };

    internal static TextureRect Backdrop() => new()
    {
        Texture = new GradientTexture2D
        {
            Width = 512,
            Height = 512,
            FillTo = Vector2.One,
            Gradient = new Gradient
            {
                Offsets = [0f, 0.55f, 1f],
                Colors = [new Color("#211d28"), new Color("#15151d"), FooterColor],
            },
        },
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        MouseFilter = Control.MouseFilterEnum.Ignore,
    };

    internal static StyleBoxFlat Surface(Color fill, int border = 1, int radius = 6)
    {
        var style = new StyleBoxFlat { BgColor = fill, BorderColor = LineColor };
        style.SetBorderWidthAll(border);
        style.SetCornerRadiusAll(radius);
        return style;
    }

    internal static StyleBoxFlat FocusRing(int outset = 0, bool glow = true)
    {
        var style = Surface(Colors.Transparent, 3, 6 + outset);
        style.DrawCenter = false;
        style.BorderColor = FocusColor;
        style.SetExpandMarginAll(outset);
        if (glow)
        {
            style.ShadowColor = new Color(FocusColor, 0.5f);
            style.ShadowSize = 12;
        }
        return style;
    }

    internal static void DashedOutline(Control control, int dash)
    {
        control.Draw += () =>
        {
            var topLeft = new Vector2(0.5f, 0.5f);
            var topRight = new Vector2(control.Size.X - 0.5f, 0.5f);
            var bottomLeft = new Vector2(0.5f, control.Size.Y - 0.5f);
            var bottomRight = control.Size - topLeft;
            control.DrawDashedLine(topLeft, topRight, LineColor, dash: dash);
            control.DrawDashedLine(topRight, bottomRight, LineColor, dash: dash);
            control.DrawDashedLine(bottomRight, bottomLeft, LineColor, dash: dash);
            control.DrawDashedLine(bottomLeft, topLeft, LineColor, dash: dash);
        };
    }

    internal static Theme CreateTheme()
    {
        var theme = new Theme();
        theme.SetColor("font_color", "Label", InkColor);
        theme.SetFont("font", "Button", BoldFont);
        theme.SetColor("font_color", "Button", InkColor);
        theme.SetColor("font_focus_color", "Button", InkColor);
        theme.SetColor("font_hover_color", "Button", InkColor);
        theme.SetColor("font_pressed_color", "Button", InkColor);
        theme.SetColor("font_hover_pressed_color", "Button", InkColor);
        theme.SetColor("font_disabled_color", "Button", QuietColor);
        theme.SetStylebox("normal", "Button", Surface(ButtonColor));
        theme.SetStylebox("hover", "Button", Surface(new Color("#303d4e")));
        theme.SetStylebox("pressed", "Button", Surface(new Color("#1a2431")));
        theme.SetStylebox("disabled", "Button", Surface(SurfaceColor));
        theme.SetStylebox("focus", "Button", FocusRing(4));
        theme.SetStylebox("panel", "PanelContainer", Surface(SurfaceColor));
        var scrollbar = Surface(TileColor, 0, 3);
        scrollbar.ContentMarginLeft = scrollbar.ContentMarginRight = 3;
        var thumb = Surface(new Color("#4b5668"), 0, 3);
        theme.SetStylebox("scroll", "VScrollBar", scrollbar);
        theme.SetStylebox("grabber", "VScrollBar", thumb);
        theme.SetStylebox("grabber_highlight", "VScrollBar", thumb);
        theme.SetStylebox("grabber_pressed", "VScrollBar", thumb);
        return theme;
    }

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
            BgColor = footer ? FooterColor : new Color(FooterColor, 0.45f),
            BorderColor = LineColor,
            BorderWidthTop = footer ? 1 : 0,
            BorderWidthBottom = footer ? 0 : 1,
        };
        return Panel(child, style, PageSideInset, verticalPadding ?? (footer ? 12 : 20));
    }

    /// <summary>Footer with a right-aligned controller hint and, optionally, an error on the left.</summary>
    internal static PanelContainer HintBar(Control hint, Label? error = null)
    {
        var row = Row(12);
        var message = error ?? new Label();
        message.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
        row.AddChild(message);
        row.AddChild(hint);
        return Bar(row, footer: true, verticalPadding: 8);
    }

    internal static PanelContainer Glyph(string mark)
    {
        bool round = mark.Length == 1;
        var label = Text(mark, 11, FooterColor, bold: true);
        label.HorizontalAlignment = HorizontalAlignment.Center;
        label.VerticalAlignment = VerticalAlignment.Center;
        // Center the visible capital letters inside the circle, compensating for the font's baseline and X bearing.
        if (mark is "A" or "B" or "X" or "Y")
            label.AddThemeStyleboxOverride("normal", new StyleBoxEmpty
            {
                ContentMarginTop = 2,
                ContentMarginLeft = mark == "X" ? 2 : 0,
            });
        var badge = Panel(label, Surface(new Color("#dfe5ec"), 0, round ? 11 : 3), round ? 0 : 5, 0);
        badge.CustomMinimumSize = new Vector2(21, 21);
        badge.SizeFlagsVertical = Control.SizeFlags.ShrinkCenter;
        badge.MouseBehaviorRecursive = Control.MouseBehaviorRecursiveEnum.Disabled;
        return badge;
    }

    internal static HBoxContainer Hint(string mark, Label action)
    {
        var row = Row(8);
        row.CustomMinimumSize = new Vector2(0, 24);
        row.MouseBehaviorRecursive = Control.MouseBehaviorRecursiveEnum.Disabled;
        // "L2|R2" draws one glyph per button, as the reference footer does.
        var glyphs = Row(4);
        foreach (var part in mark.Split('|'))
            glyphs.AddChild(Glyph(part));
        row.AddChild(glyphs);
        action.VerticalAlignment = VerticalAlignment.Center;
        row.AddChild(action);
        return row;
    }

    internal static HBoxContainer Hints(params (string Mark, string Action)[] hints)
    {
        var row = Row(24);
        SetHints(row, hints);
        return row;
    }

    internal static void SetHints(HBoxContainer row, params (string Mark, string Action)[] hints)
    {
        Clear(row);
        foreach (var (mark, action) in hints)
            row.AddChild(Hint(mark, Text(action.ToUpperInvariant(), 12)));
    }

    internal static PanelContainer Box(Control child, int horizontal, int vertical) =>
        Panel(child, Surface(SurfaceColor), horizontal, vertical);

    internal static Button Action(string label, System.Action pressed, int size, int width, int height)
    {
        var button = new Button { Text = label, CustomMinimumSize = new Vector2(width, height) };
        button.AddThemeFontSizeOverride("font_size", size);
        button.Pressed += pressed;
        return button;
    }

    internal static Button TabButton(string name, System.Action select)
    {
        var button = new Button
        {
            Text = name,
            ToggleMode = true,
            FocusMode = Control.FocusModeEnum.None,
            SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
            CustomMinimumSize = new Vector2(0, 25),
        };
        button.AddThemeFontSizeOverride("font_size", 13);
        button.AddThemeColorOverride("font_color", QuietColor);
        button.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());
        button.AddThemeStyleboxOverride("hover", new StyleBoxEmpty());
        var selected = new StyleBoxFlat { DrawCenter = false, BorderWidthBottom = 2, BorderColor = InkColor };
        button.AddThemeStyleboxOverride("pressed", selected);
        button.AddThemeStyleboxOverride("hover_pressed", selected);
        button.Pressed += select;
        return button;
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

    internal static TextureRect Icon(Texture2D texture) => new()
    {
        Texture = texture,
        CustomMinimumSize = new Vector2(17, 17),
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
        SizeFlagsVertical = Control.SizeFlags.ShrinkCenter,
        MouseFilter = Control.MouseFilterEnum.Ignore,
    };

    internal static ImageTexture LoadIcon(string svg)
    {
        using var image = new Image();
        image.LoadSvgFromString(svg, 3f);
        return ImageTexture.CreateFromImage(image);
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

    internal static void Clear(Control parent)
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

    internal static Button ListButton(Control content, int height, System.Action? onPressed, int sideInset = 16)
    {
        var button = new Button { CustomMinimumSize = new Vector2(0, height) };
        var inset = Inset(sideInset, 0);
        inset.MouseFilter = Control.MouseFilterEnum.Ignore;
        content.MouseFilter = Control.MouseFilterEnum.Ignore;
        inset.AddChild(content);
        button.AddChild(inset);
        inset.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);

        button.AddThemeStyleboxOverride("focus", FocusRing());
        if (onPressed is not null)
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

    private static ShaderMaterial? _artworkMaterial, _tileCoverMaterial, _tileGlowMaterial;
    private static Shader? _artworkShader;

    internal static TextureRect Artwork() => new()
    {
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
        MouseFilter = Control.MouseFilterEnum.Ignore,
        TextureFilter = CanvasItem.TextureFilterEnum.LinearWithMipmaps,
        Material = _artworkMaterial ??= ArtworkMaterial(0),
    };

    internal static TextureRect TileArtwork(Texture2D? cover, bool glow)
    {
        var artwork = Artwork();
        artwork.Texture = cover;
        artwork.StretchMode = TextureRect.StretchModeEnum.Scale;
        artwork.Material = glow ? _tileGlowMaterial ??= ArtworkMaterial(2)
            : _tileCoverMaterial ??= ArtworkMaterial(1);
        return artwork;
    }

    private static ShaderMaterial ArtworkMaterial(int effect)
    {
        var material = new ShaderMaterial { Shader = _artworkShader ??= GD.Load<Shader>("res://scenes/Artwork.gdshader") };
        material.SetShaderParameter("tile_effect", effect);
        return material;
    }

    internal static Image? ReadArtwork(string path)
    {
        if (ArtworkFile.Read(path) is not { } bytes)
            return null;
        var image = new Image();
        var error = Path.GetExtension(path) == ".png" ? image.LoadPngFromBuffer(bytes) : image.LoadWebpFromBuffer(bytes);
        if (error == Error.Ok && !image.IsEmpty())
            return image;
        image.Dispose();
        return null;
    }

    internal static void FitArtwork(Image image, int longest)
    {
        int width = image.GetWidth(), height = image.GetHeight();
        double scale = (double)longest / Math.Max(width, height);
        if (scale < 1)
            image.Resize(Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)),
                Image.Interpolation.Bilinear);
    }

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
