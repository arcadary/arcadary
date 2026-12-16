using System.Xml.Linq;
using Arcadary.Core;
using Godot;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

internal sealed partial class NesControlsScreen : Control
{
    private enum Pad { Keyboard, Generic, SteamDeck, SteamController, DualSense }

    private static readonly string[] Dpad = ["dpad-up", "dpad-right", "dpad-down", "dpad-left"];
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
    private bool _rightStickKeyboard = true;
    private SnesPadBindings _snesBindings = new();

    private N64PadBindings _n64Bindings = N64PadBindings.Standard;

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

    internal void SetMapping(GameSystem system, IReadOnlyList<NesCatalogControl?>? entries, bool usesZapper,
        SnesPadBindings snesBindings, N64PadBindings n64Bindings, bool diskSwaps = false, bool rightStickKeyboard = true)
    {
        _system = system;
        _snesBindings = snesBindings;
        _n64Bindings = n64Bindings;
        _usesZapper = usesZapper;
        _rightStickKeyboard = rightStickKeyboard;
        _mapping.Clear();
        foreach (var (button, mapping) in NesCatalogControl.ActiveMappings(entries))
        {
            if (SupportsButton(system, button))
                _mapping.Add(button, mapping);
        }
        if (system == GameSystem.Amiga && diskSwaps)
        {
            _mapping["swap"] = new("swap", "Swap disks", "Left shoulder for previous, right shoulder for next.");
            if (rightStickKeyboard)
                _mapping.TryAdd("r3", new("r3", "Keyboard", "Press the right stick to open the Amiga keyboard."));
        }
        // This accessory is explicitly enabled on the matched cartridge release.
        if (usesZapper && _mapping.Count > 0)
        {
            _mapping.Add("zapper-aim", new("zapper-aim", "Aim", "Move the right stick to position the sight."));
            _mapping.Add("zapper-fire", new("zapper-fire", "Shoot", "Pull the right trigger to fire at the sight."));
            _mapping.Add("zapper-start", new("zapper-start", "Start / fire", "Tap to pull the Zapper trigger. Hold for the launcher menu."));
        }
    }

    private static bool SupportsButton(GameSystem system, string button) => system switch
    {
        GameSystem.Atari2600 => button is "b" or "dpad" or "select" or "start",
        GameSystem.Amiga => button is "a" or "b" or "dpad" or "select" or "start" or "x" or "y" or "l" or "r" or "r3",
        GameSystem.C64 => button is "a" or "b" or "dpad" or "select" or "start" or "x" or "y" or "l" or "r" or "c64-keyboard",
        GameSystem.N64 => button is "a" or "b" or "dpad" or "start" or "stick" or "c-buttons" or "l" or "r" or "z",
        GameSystem.PlayStation => button is "a" or "b" or "dpad" or "select" or "start" or "x" or "y" or
            "l" or "r" or "l2" or "r2" or "l3" or "r3" or "left-stick" or "right-stick",
        GameSystem.Snes => button is "a" or "b" or "dpad" or "select" or "start" or "x" or "y" or "l" or "r",
        _ => button is "a" or "b" or "dpad" or "select" or "start",
    };

    private bool _stickProfileActive;

    internal void Open(string title, bool stickProfileActive = true)
    {
        _stickProfileActive = stickProfileActive;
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
        if (_system == GameSystem.Amiga)
            AddRow(_left, "swap", keyboard ? "Pause menu" : dualSense ? "L1 / R1" : "LB / RB", "l1", "r1");
        if (_system != GameSystem.N64 && (!keyboard || _system is not (GameSystem.C64 or GameSystem.Amiga)))
            AddRow(_left, "select", keyboard ? "Shift" : dualSense ? "Create" : generic ? "Back" : "View",
                dualSense ? "create" : "view");
        if (_system == GameSystem.C64)
        {
            if (!keyboard)
                AddRow(_left, "dpad", "D-pad / Left stick", [.. Dpad, "left-stick"]);
        }
        else
            AddRow(_left, "dpad", keyboard ? "Arrows" : "D-pad", Dpad);
        if (!keyboard && _system is not (GameSystem.N64 or GameSystem.PlayStation or GameSystem.C64))
            AddRow(_left, "dpad", "Left stick", "left-stick");
        if (_usesZapper && !keyboard)
        {
            AddRow(_right, "zapper-aim", "Right stick", "right-stick");
            AddRow(_right, "zapper-fire", dualSense ? "R2" : "RT", "r2");
        }
        if (_system == GameSystem.Atari2600)
        {
            AddRow(_right, "b", keyboard ? "Z" : dualSense ? "×" : generic ? "South" : "A", dualSense ? "cross" : "a");
        }
        else if (_system == GameSystem.N64)
        {
            var map = keyboard ? N64PadBindings.Standard : _n64Bindings;
            string left = "stick", right = "c-buttons";
            if (_stickProfileActive && map.Sticks is { } sticks)
            {
                if (sticks.LeftAction is { Length: > 0 } move)
                {
                    left = "pad_left_stick_action";
                    _mapping[left] = new(left, move, null);
                }
                if (sticks.RightAction is { Length: > 0 } look)
                {
                    right = "pad_right_stick_action";
                    _mapping[right] = new(right, look, null);
                }
            }
            AddRow(_left, left, keyboard ? "WASD" : "Left stick", "left-stick");
            AddRow(_left, map.LeftBumper.Key, keyboard ? "Q" : dualSense ? "L1" : "LB", "l1");
            AddRow(_left, map.LeftTrigger.Key, keyboard ? "C" : dualSense ? "L2" : "LT", "l2");
            AddRow(_right, right, keyboard ? "IJKL" : "Right stick", "right-stick");
            var faceRows = new (string Key, string Caption, string Mark)[]
            {
                (map.South.Key, keyboard ? "X" : dualSense ? "×" : generic ? "South" : "A", dualSense ? "cross" : "a"),
                (map.East.Key, dualSense ? "○" : generic ? "East" : "B", dualSense ? "circle" : "b"),
                (map.West.Key, keyboard ? "Z" : dualSense ? "□" : generic ? "West" : "X", dualSense ? "square" : "x"),
                (map.North.Key, dualSense ? "△" : generic ? "North" : "Y", dualSense ? "triangle" : "y"),
                (map.RightTrigger.Key, dualSense ? "R2" : "RT", "r2"),
            };
            foreach (var group in faceRows.Where(row => row.Key.Length > 0).GroupBy(row => row.Key))
                AddRow(_right, group.Key, string.Join(" / ", group.Select(row => row.Caption)),
                    group.Select(row => row.Mark).ToArray());
            AddRow(_right, map.RightBumper.Key, keyboard ? "E" : dualSense ? "R1" : "RB", "r1");
        }
        else if (_system == GameSystem.Snes)
        {
            var map = keyboard ? new SnesPadBindings() : _snesBindings;
            AddRow(_right, map.South.Key, keyboard ? "Z" : dualSense ? "×" : generic ? "South" : "A", dualSense ? "cross" : "a");
            AddRow(_right, map.East.Key, keyboard ? "X" : dualSense ? "○" : generic ? "East" : "B", dualSense ? "circle" : "b");
            AddRow(_right, map.West.Key, keyboard ? "A" : dualSense ? "□" : generic ? "West" : "X", dualSense ? "square" : "x");
            AddRow(_right, map.North.Key, keyboard ? "S" : dualSense ? "△" : generic ? "North" : "Y", dualSense ? "triangle" : "y");
            AddShoulderRows(map.LeftBumper.Key, map.LeftTrigger.Key, keyboard ? "Q" : dualSense ? "L1" : "LB", dualSense ? "L2" : "LT", "l");
            AddShoulderRows(map.RightBumper.Key, map.RightTrigger.Key, keyboard ? "W" : dualSense ? "R1" : "RB", dualSense ? "R2" : "RT", "r");
        }
        else if (_system == GameSystem.PlayStation)
        {
            AddRow(_left, "left-stick", keyboard ? "WASD" : "Left stick", "left-stick");
            AddRow(_left, "l3", keyboard ? "F" : "L3", "l3");
            AddRow(_left, "l", keyboard ? "Q" : dualSense ? "L1" : "LB", "l1");
            AddRow(_left, "l2", keyboard ? "R" : dualSense ? "L2" : "LT", "l2");
            AddRow(_left, "r", keyboard ? "E" : dualSense ? "R1" : "RB", "r1");
            AddRow(_left, "r2", keyboard ? "T" : dualSense ? "R2" : "RT", "r2");
            AddRow(_right, "b", keyboard ? "X" : dualSense ? "×" : generic ? "South" : "A", dualSense ? "cross" : "a");
            AddRow(_right, "a", keyboard ? "C" : dualSense ? "○" : generic ? "East" : "B", dualSense ? "circle" : "b");
            AddRow(_right, "y", keyboard ? "Z" : dualSense ? "□" : generic ? "West" : "X", dualSense ? "square" : "x");
            AddRow(_right, "x", keyboard ? "V" : dualSense ? "△" : generic ? "North" : "Y", dualSense ? "triangle" : "y");
            AddRow(_right, "right-stick", keyboard ? "IJKL" : "Right stick", "right-stick");
            AddRow(_right, "r3", keyboard ? "G" : "R3", "r3");
        }
        else if (_system == GameSystem.Amiga)
        {
            AddRow(_right, "b", keyboard ? "Z" : dualSense ? "×" : generic ? "South" : "A",
                dualSense ? "cross" : "a");
            AddRow(_right, "x", keyboard ? "Space" : dualSense ? "□" : generic ? "West" : "X",
                dualSense ? "square" : "x");
            if (!keyboard)
                AddMappedRows(dualSense, generic);
            AddRow(_right, "r3", keyboard ? "Shift" : "Right stick press", "r3");
        }
        else if (_system == GameSystem.C64)
        {
            if (!keyboard)
            {
                AddRow(_right, "b", dualSense ? "×" : "A", dualSense ? "cross" : "a");
                AddRow(_right, "x", dualSense ? "□" : generic ? "West" : "X", dualSense ? "square" : "x");
                AddMappedRows(dualSense, generic);
            }
            if (keyboard || _rightStickKeyboard)
                AddRow(_right, "c64-keyboard", keyboard ? "Physical keys" : "Right stick press", "r3");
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
        if (!keyboard || _system != GameSystem.C64)
            AddRow(_right, _usesZapper && !keyboard ? "zapper-start" : "start", keyboard ? "Enter" : dualSense ? "Options" : generic ? "Start" : "Menu",
                dualSense ? "options" : "menu");
        _startHint.Visible = !keyboard;
        SetHints(_footer, (keyboard ? "Arrows" : "D-pad", "Highlight buttons"),
            (keyboard ? "Esc" : dualSense ? "○" : generic ? "East" : "B", "Back"));
        var first = _right.GetChildren().OfType<Button>().FirstOrDefault() ?? _left.GetChildren().OfType<Button>().FirstOrDefault();
        first?.GrabFocus();
    }

    /// <summary>The buttons an Amiga or Commodore 64 release can map besides fire and X.</summary>
    private void AddMappedRows(bool dualSense, bool generic)
    {
        AddRow(_right, "a", dualSense ? "○" : generic ? "East" : "B", dualSense ? "circle" : "b");
        AddRow(_right, "y", dualSense ? "△" : generic ? "North" : "Y", dualSense ? "triangle" : "y");
        // The shoulders swap disks on a multi-disk Amiga release.
        if (_mapping.ContainsKey("swap"))
            return;
        AddRow(_left, "l", dualSense ? "L1" : "LB", "l1");
        AddRow(_left, "r", dualSense ? "R1" : "RB", "r1");
    }

    private void AddShoulderRows(string bumper, string trigger, string bumperName, string triggerName, string side)
    {
        if (trigger == bumper)
            AddRow(_left, bumper, $"{bumperName} / {triggerName}", side + "1", side + "2");
        else
        {
            AddRow(_left, bumper, bumperName, side + "1");
            if (trigger.Length > 0)
                AddRow(_left, trigger, triggerName, side + "2");
        }
    }

    private void AddRow(VBoxContainer column, string logicalButton, string caption, params string[] marks)
    {
        bool used = _mapping.TryGetValue(logicalButton, out var entry);
        if (!used)
            return;
        string text = entry!.Action!;
        var action = Text(text, 18);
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
        _used.UnionWith(marks);
        button.FocusEntered += () =>
        {
            _action.Text = text;
            _explanation.Text = entry.Detail ?? "";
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
