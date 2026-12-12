using Godot;
using static Godot.Control;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

internal static class LauncherHeader
{
    internal static readonly Color Accent = new("#ffbc74");
    internal static readonly Color Muted = new("#bdbcc8");

    internal static Control Build(System.Action back, params Button[] buttons)
    {
        var header = Row(0);
        header.CustomMinimumSize = new Vector2(0, 59);
        var brand = Row(8);
        var logo = Icon(LoadIcon("""
            <svg xmlns="http://www.w3.org/2000/svg" width="34" height="29" viewBox="0 0 34 29">
              <path fill="#ffbc74" d="M0 28 13 1h8L8 28zM24 6l10 22h-8l-6-13zM12 28l5-10 5 10z"/>
            </svg>
            """));
        logo.CustomMinimumSize = new Vector2(30, 25);
        brand.AddChild(logo);
        brand.AddChild(Text("Arcadary", 24, bold: true));
        brand.MouseBehaviorRecursive = MouseBehaviorRecursiveEnum.Disabled;
        var home = new Button { Flat = true, FocusMode = FocusModeEnum.None, AccessibilityName = "Arcadary home" };
        home.Pressed += back;
        home.AddChild(brand);
        brand.SetAnchorsAndOffsetsPreset(LayoutPreset.CenterLeft);
        home.CustomMinimumSize = new Vector2(165, 0);
        header.AddChild(home);
        var tabs = Row(33);
        tabs.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        tabs.Alignment = BoxContainer.AlignmentMode.Center;
        tabs.AddChild(ShoulderGlyph("L1"));
        foreach (var button in buttons)
            tabs.AddChild(button);
        tabs.AddChild(ShoulderGlyph("R1"));
        header.AddChild(tabs);
        var clock = Text("", 18, new Color("#dddbe1"), bold: true);
        clock.CustomMinimumSize = new Vector2(194, 0);
        clock.HorizontalAlignment = HorizontalAlignment.Right;
        clock.VerticalAlignment = VerticalAlignment.Center;
        void SetTime() => clock.Text = DateTime.Now.ToString("HH:mm");
        SetTime();
        var timer = new Godot.Timer { WaitTime = 10, Autostart = true };
        timer.Timeout += SetTime;
        clock.AddChild(timer);
        header.AddChild(clock);
        var edge = new StyleBoxFlat { BgColor = Colors.Transparent, BorderWidthBottom = 1, BorderColor = new Color("#ffffff14") };
        var strip = new Control { CustomMinimumSize = new Vector2(0, 60), ClipContents = true };
        var panel = Panel(header, edge, PageSideInset, 0);
        strip.AddChild(panel);
        strip.Resized += () =>
        {
            home.Visible = clock.Visible = strip.Size.X >= 980;
            panel.Size = strip.Size;
        };
        return strip;
    }

    internal static Button Tab(string name, System.Action select)
    {
        var button = TabButton(name, select);
        button.SizeFlagsVertical = SizeFlags.Fill;
        button.AddThemeFontSizeOverride("font_size", 20);
        button.AddThemeColorOverride("font_color", Muted);
        var active = new StyleBoxFlat { DrawCenter = false, BorderWidthBottom = 3, BorderColor = Accent, ContentMarginBottom = 0 };
        button.AddThemeStyleboxOverride("pressed", active);
        button.AddThemeStyleboxOverride("hover_pressed", active);
        return button;
    }

    internal static Control ShoulderGlyph(string text)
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
}
