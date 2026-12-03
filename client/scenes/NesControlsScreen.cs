using System.Xml.Linq;
using Arcadary.Core;
using Godot;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

internal sealed partial class NesControlsScreen : Control
{
    private enum Pad { Keyboard, Generic, SteamDeck, SteamController, DualSense }

    private static readonly string[] Dpad = ["dpad-up", "dpad-right", "dpad-down", "dpad-left"];
    private static readonly NesCatalogControl[] Atari7800Controls =
    [
        new("a", "Fire 2", null),
        new("b", "Fire 1", null),
        new("start", "Pause", "Tap to pause the console. Hold to open the launcher menu."),
        new("select", "Select", null),
        new("dpad", "Joystick", null),
        new("reset", "Reset", "Use the console Reset switch to start games that require it."),
        new("difficulty-left", "Difficulty B", "Hold to set the left difficulty switch to B."),
        new("difficulty-right", "Difficulty B", "Hold to set the right difficulty switch to B."),
    ];
    private static readonly NesCatalogControl[] Atari2600Controls =
    [
        new("b", "Fire", null),
        new("start", "Reset", "Use the console Reset switch to start games that require it."),
        new("select", "Game Select", "Tap to advance to the next game variation."),
        new("dpad", "Joystick", null),
        new("left-a", "Left difficulty A", null),
        new("left-b", "Left difficulty B", null),
        new("right-a", "Right difficulty A", null),
        new("right-b", "Right difficulty B", null),
        new("colour", "Colour", null),
        new("black-white", "Black and white", null),
    ];
    private readonly Dictionary<string, NesCatalogControl> _mapping = [];
    private readonly HashSet<string> _used = [];
    private readonly Label _title = Text("", 21, QuietColor);
    private readonly Label _device = Text("", 17, bold: true);
    private readonly PanelContainer _player = PlayerBadge();
    private readonly VBoxContainer _left = Stack(8), _right = Stack(8);
    private readonly TextureRect _diagram = new()
    {
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
        CustomMinimumSize = new Vector2(480, 270),
        SizeFlagsHorizontal = SizeFlags.ShrinkCenter,
        SizeFlagsVertical = SizeFlags.ShrinkCenter,
        MouseFilter = MouseFilterEnum.Ignore,
    };
    private readonly Label _action = Text("", 18, bold: true);
    private readonly Label _explanation = Paragraph("", 16, QuietColor);
    private readonly Label _startHint = Text("Hold Start for 1 second for the in-game menu", 15, QuietColor);
    private readonly HBoxContainer _footer = Hints();
    private XDocument? _art;
    private GameSystem _system;
    private bool _usesZapper;

    internal bool HasMapping => _mapping.Count > 0;

    public override void _Ready()
    {
        var backdrop = Backdrop();
        AddChild(backdrop);
        backdrop.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var layout = Stack(0);
        AddChild(layout);
        layout.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        var header = Row(14);
        header.AddChild(Text("Controls", 27, bold: true));
        _title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _title.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _title.VerticalAlignment = _device.VerticalAlignment = VerticalAlignment.Center;
        header.AddChild(_title);
        header.AddChild(_device);
        header.AddChild(_player);
        layout.AddChild(Bar(header, footer: false, verticalPadding: 13));

        var main = Inset(55, 18);
        main.SizeFlagsVertical = SizeFlags.ExpandFill;
        var columns = Row(20);
        columns.Alignment = BoxContainer.AlignmentMode.Center;
        _left.Alignment = _right.Alignment = BoxContainer.AlignmentMode.Center;
        _left.CustomMinimumSize = _right.CustomMinimumSize = new Vector2(220, 0);
        columns.AddChild(_left);
        columns.AddChild(_diagram);
        columns.AddChild(_right);
        main.AddChild(columns);
        layout.AddChild(main);

        var summary = Stack(2);
        _action.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _explanation.MaxLinesVisible = 2;
        summary.AddChild(_action);
        summary.AddChild(_explanation);
        var card = Panel(summary, Surface(SurfaceColor), 18, 8);
        card.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
        card.CustomMinimumSize = new Vector2(610, 82);
        layout.AddChild(card);
        // Reserve both detail lines so changing focus cannot move the artwork above.
        _explanation.CustomMinimumSize = new Vector2(0,
            2 * _explanation.GetLineHeight() + _explanation.GetThemeConstant("line_spacing"));
        _startHint.HorizontalAlignment = HorizontalAlignment.Center;
        _startHint.CustomMinimumSize = new Vector2(0, 40);
        layout.AddChild(_startHint);
        layout.AddChild(HintBar(_footer));
    }

    internal void SetMapping(GameSystem system, IReadOnlyList<NesCatalogControl>? entries, bool usesZapper)
    {
        _system = system;
        _usesZapper = usesZapper;
        _mapping.Clear();
        if (usesZapper)
        {
            _mapping.Add("zapper-aim", new("zapper-aim", "Aim", "Move the right stick to position the sight."));
            _mapping.Add("zapper-fire", new("zapper-fire", "Shoot", "Pull the right trigger to fire at the sight."));
            _mapping.Add("zapper-start", new("zapper-start", "Start / fire", "Tap to pull the Zapper trigger. In Duck Hunt, this starts the selected game at the title screen."));
        }
        if (system != GameSystem.Nes)
        {
            foreach (var binding in system == GameSystem.Atari2600 ? Atari2600Controls : Atari7800Controls)
                _mapping.Add(binding.Button!, binding);
            return;
        }
        foreach (var entry in entries ?? [])
        {
            if (entry?.Button is "a" or "b" or "start" or "select" or "dpad" &&
                !string.IsNullOrWhiteSpace(entry.Action))
                _mapping.TryAdd(entry.Button, entry);
        }
    }

    internal void Open(string title)
    {
        _title.Text = title;
        Show();
        RefreshController();
    }

    internal void RefreshController() => BuildLayout(PlayerOnePad());

    private void BuildLayout(Pad pad)
    {
        var (name, art) = pad switch
        {
            Pad.SteamDeck => ("Steam Deck", "steam-deck.svg"),
            Pad.SteamController => ("Steam Controller", "steam-controller.svg"),
            Pad.DualSense => ("DualSense", "dualsense.svg"),
            Pad.Keyboard => ("Keyboard", null),
            _ => ("Gamepad", null),
        };
        _device.Text = name;
        _player.Visible = pad != Pad.Keyboard;
        Clear(_left);
        Clear(_right);
        _used.Clear();
        _diagram.Texture = null;
        using var source = art is null ? null : typeof(NesControlsScreen).Assembly.GetManifestResourceStream(art);
        _art = source is null ? null : XDocument.Load(source);
        _diagram.Visible = _art is not null;

        bool keyboard = pad == Pad.Keyboard;
        bool dualSense = pad == Pad.DualSense;
        bool generic = pad == Pad.Generic;
        AddRow(_left, "select", keyboard ? "Shift" : dualSense ? "Create" : generic ? "Back" : "View",
            dualSense ? "create" : "view");
        AddRow(_left, "dpad", keyboard ? "Arrows" : "D-pad", Dpad);
        if (!keyboard)
            AddRow(_left, "dpad", "Left stick", "left-stick");
        if (_system == GameSystem.Atari7800)
        {
            AddRow(_left, "difficulty-left", keyboard ? "Q" : dualSense ? "L1" : "LB", "l1");
            AddRow(_left, "difficulty-right", keyboard ? "E" : dualSense ? "R1" : "RB", "r1");
        }
        if (_usesZapper && !keyboard)
        {
            AddRow(_right, "zapper-aim", "Right stick", "right-stick");
            AddRow(_right, "zapper-fire", dualSense ? "R2" : "RT", "r2");
        }
        if (_system == GameSystem.Atari2600)
        {
            AddRow(_left, "left-a", keyboard ? "Q" : dualSense ? "L1" : "LB", "l1");
            AddRow(_left, "left-b", keyboard ? "W" : dualSense ? "R1" : "RB", "r1");
            if (!keyboard)
            {
                AddRow(_left, "right-a", dualSense ? "L2" : "LT", "l2");
                AddRow(_left, "right-b", dualSense ? "R2" : "RT", "r2");
            }
            AddRow(_right, "b", keyboard ? "Z" : dualSense ? "×" : generic ? "South" : "A", dualSense ? "cross" : "a");
        }
        else
        {
            AddRow(_right, "a", keyboard ? "X" : dualSense ? "×" : generic ? "South" : "A",
                dualSense ? "cross" : "a");
            AddRow(_right, "b", keyboard ? "Z" : dualSense ? "○" : generic ? "East" : "B",
                dualSense ? "circle" : "b");
            if (!keyboard)
                AddRow(_right, "b", dualSense ? "□" : generic ? "West" : "X", dualSense ? "square" : "x");
        }
        AddRow(_right, _usesZapper && !keyboard ? "zapper-start" : "start", keyboard ? "Enter" : dualSense ? "Options" : generic ? "Start" : "Menu",
            dualSense ? "options" : "menu");
        if (_system == GameSystem.Atari7800)
            AddRow(_right, "reset", keyboard ? "R" : dualSense ? "△" : generic ? "North" : "Y", dualSense ? "triangle" : "y");
        if (_system == GameSystem.Atari2600 && !keyboard)
        {
            AddRow(_right, "colour", dualSense ? "L3" : "Left stick click", "l3");
            AddRow(_right, "black-white", dualSense ? "R3" : "Right stick click", "r3");
        }

        _startHint.Visible = !keyboard;
        SetHints(_footer, (keyboard ? "Arrows" : "D-pad", "Highlight buttons"),
            (keyboard ? "Esc" : dualSense ? "○" : generic ? "East" : "B", "Back"));
        _right.GetChild<Button>(0).GrabFocus();
    }

    private void AddRow(VBoxContainer column, string logicalButton, string caption, params string[] marks)
    {
        bool used = _mapping.TryGetValue(logicalButton, out var entry);
        string text = used ? entry!.Action! : "Not used";
        var action = Text(text, 18, used ? null : QuietColor);
        action.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var row = Hint(caption, action);
        if (column == _left)
        {
            action.HorizontalAlignment = HorizontalAlignment.Right;
            row.MoveChild(action, 0);
        }
        const int inset = 8;
        var button = new Button { AccessibilityName = $"{caption} · {text}" };
        button.AddThemeStyleboxOverride("normal", new StyleBoxEmpty());
        button.AddThemeStyleboxOverride("hover", Surface(TileColor, 0, 6));
        button.AddThemeStyleboxOverride("focus", FocusRing(glow: false));
        button.AddChild(row);
        row.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect, margin: inset);
        if (used)
            _used.UnionWith(marks);
        else
            row.GetChild<Control>(column == _left ? 1 : 0).Modulate = new Color(1, 1, 1, 0.5f);
        button.FocusEntered += () =>
        {
            _action.Text = text;
            _explanation.Text = used ? entry!.Detail ?? "" : $"This button does nothing in {_title.Text.TrimEnd('.')}.";
            DrawController(marks);
        };
        column.AddChild(button);
        // A wide action or controller glyph can need more space than the column's default.
        button.CustomMinimumSize = new Vector2(row.GetCombinedMinimumSize().X + 2 * inset, 52);
    }

    private void DrawController(string[] marks)
    {
        if (_art?.Root is not { } root)
            return;
        foreach (var group in root.Descendants().Where(node => (string?)node.Attribute("class") == "control"))
        {
            var id = ((string)group.Attribute("id")!)[3..];
            group.SetAttributeValue("opacity", _used.Contains(id) ? null : "0.35");
            foreach (var hit in group.Descendants().Where(node => (string?)node.Attribute("class") == "hit"))
                hit.SetAttributeValue("fill", marks.Contains(id) ? "#187fbb" : null);
        }

        using var image = new Image();
        if (image.LoadSvgFromString(root.ToString(SaveOptions.DisableFormatting)) == Error.Ok)
            _diagram.Texture = ImageTexture.CreateFromImage(image);
    }

    private static PanelContainer PlayerBadge()
    {
        var style = Surface(new Color(0, 0, 0, 0), radius: 13);
        style.BorderColor = QuietColor;
        var badge = Panel(Text("PLAYER 1", 12, bold: true), style, 12, 3);
        badge.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        return badge;
    }

    private static Pad PlayerOnePad()
    {
        int device = Input.GetConnectedJoypads().FirstOrDefault(-1);
        if (device < 0)
            return Pad.Keyboard;
        var info = Input.GetJoyInfo(device);
        int vendor = info.TryGetValue("vendor_id", out var vendorId) ? vendorId.AsInt32() : 0;
        int product = info.TryGetValue("product_id", out var productId) ? productId.AsInt32() : 0;
        // SDL can report a physical USB identity for a Steam Input device.
        // See https://github.com/libsdl-org/SDL/blob/main/src/joystick/controller_list.h for IDs.
        var physicalPad = (vendor, product) switch
        {
            (0x28de, 0x1205) => Pad.SteamDeck,
            (0x28de, 0x1302 or 0x1303 or 0x1304 or 0x1305) => Pad.SteamController,
            (0x054c, 0x0ce6 or 0x0df2) => Pad.DualSense,
            _ => Pad.Generic,
        };
        if (physicalPad != Pad.Generic)
            return physicalPad;

        string rawName = info.TryGetValue("raw_name", out var raw) ? raw.AsString() : "";
        string names = $"{Input.GetJoyName(device)} {rawName}";
        bool Named(string hint) => names.Contains(hint, StringComparison.OrdinalIgnoreCase);
        if (Named("virtual") || info.ContainsKey("steam_input_index"))
            return Pad.Generic;
        if (Named("steam deck"))
            return Pad.SteamDeck;
        if (Named("steam controller (2026)") || Named("steam controller puck"))
            return Pad.SteamController;
        if (Named("dualsense") || Named("ps5 controller"))
            return Pad.DualSense;
        return Pad.Generic;
    }
}
