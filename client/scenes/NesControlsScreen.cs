using System.Xml.Linq;
using Arcadary.Core;
using Godot;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

internal sealed partial class NesControlsScreen : Control
{
    private enum Pad { Keyboard, Generic, SteamDeck, SteamController, DualSense }

    private static readonly (PadButton Button, string Name)[] Directions =
        [(PadButton.Up, "up"), (PadButton.Down, "down"), (PadButton.Left, "left"), (PadButton.Right, "right")];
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
    private GamepadBindings _gamepad = new(GameSystem.Nes);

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
        GamepadBindings gamepad, N64PadBindings n64Bindings, bool diskSwaps = false, bool rightStickKeyboard = true)
    {
        _system = system;
        _gamepad = gamepad;
        _n64Bindings = n64Bindings;
        _usesZapper = usesZapper;
        _mapping.Clear();
        foreach (var (button, mapping) in NesCatalogControl.ActiveMappings(entries))
        {
            _mapping.Add(button, mapping);
        }
        if (system == GameSystem.Arcade)
        {
            _mapping.TryAdd("select", new("select", "Insert coin", null));
            _mapping.TryAdd("start", new("start", "Start", "Tap to start. Hold for the launcher menu."));
            if (gamepad.ArcadeDriving)
            {
                _mapping.TryAdd("steer", new("steer", "Steer", null));
                _mapping.TryAdd("accelerator", new("accelerator", "Accelerate", null));
                _mapping.TryAdd("brake", new("brake", "Brake", null));
                if (gamepad.SeparateDriveAndReverse)
                {
                    _mapping.TryAdd("b", new("b", "Drive", null));
                    _mapping.TryAdd("a", new("a", "Reverse", null));
                }
            }
            if (gamepad.SelectStartsTwoPlayers)
                _mapping["start_2"] = new("start_2", "2P start", "Needs two coins. Hold the coin button and tap Start.");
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
        if (keyboard)
            AddKeyboardRows();
        else
            AddGamepadRows(dualSense, generic);
        _startHint.Visible = !keyboard;
        SetHints(_footer, (keyboard ? "Arrows" : "D-pad", "Highlight buttons"),
            (keyboard ? "Esc" : dualSense ? "○" : generic ? "East" : "B", "Back"));
        var first = _right.GetChildren().OfType<Button>().FirstOrDefault() ?? _left.GetChildren().OfType<Button>().FirstOrDefault();
        first?.GrabFocus();
    }

    private void AddKeyboardRows()
    {
        bool c64 = _system == GameSystem.C64;
        AddRow(_left, "swap", "Pause menu");
        if (!c64 && _system is not (GameSystem.N64 or GameSystem.Amiga or GameSystem.Dreamcast))
            AddRow(_left, _system == GameSystem.MegaDrive ? "mode" : "select", "Shift");
        if (!c64)
            AddRow(_left, "dpad", "Arrows");
        (VBoxContainer Column, string Button, string Key)[] rows = _system switch
        {
            GameSystem.Atari2600 => [(_right, "b", "Z")],
            GameSystem.N64 => [(_left, "stick", "WASD"), (_left, "l", "Q"), (_left, "z", "C"), (_right, "c-buttons", "IJKL"),
                (_right, "a", "X"), (_right, "b", "Z"), (_right, "r", "E")],
            GameSystem.MegaDrive => [(_right, "a", "Z"), (_right, "b", "X"), (_right, "c", "C"),
                (_left, "x", "A"), (_right, "y", "S"), (_left, "z", "D")],
            GameSystem.Snes or GameSystem.Arcade => [(_right, "b", "Z"), (_right, "a", "X"), (_right, "y", "A"), (_right, "x", "S"), (_left, "l", "Q"), (_left, "r", "W")],
            GameSystem.Dreamcast => [(_left, "stick", "WASD"), (_left, "l", "R"), (_left, "r", "T"),
                (_right, "a", "X"), (_right, "b", "C"), (_right, "x", "Z"), (_right, "y", "V")],
            GameSystem.PlayStation => [(_left, "left-stick", "WASD"), (_left, "l3", "F"), (_left, "l", "Q"), (_left, "l2", "R"), (_left, "r", "E"),
                (_left, "r2", "T"), (_right, "b", "X"), (_right, "a", "C"), (_right, "y", "Z"), (_right, "x", "V"),
                (_right, "right-stick", "IJKL"), (_right, "r3", "G")],
            GameSystem.Amiga => [(_right, "b", "Z"), (_right, "x", "Space"), (_right, "r3", "Shift")],
            GameSystem.C64 => [(_right, "c64-keyboard", "Physical keys")],
            _ => [(_right, "a", "X"), (_right, "b", "Z")],
        };
        foreach (var (column, button, key) in rows)
            AddRow(column, button, key);
        if (_gamepad.ArcadeDriving)
        {
            AddRow(_left, "steer", "Left / Right");
            if (!_gamepad.Replaces(PadButton.L2)) AddRow(_left, "brake", "R");
            if (!_gamepad.Replaces(PadButton.R2)) AddRow(_right, "accelerator", "T");
        }
        if (!c64 && _system != GameSystem.Amiga)
            AddRow(_right, "start", "Enter");
    }

    /// <summary>One row for each action, with every button that sends it. A button that sends nothing has no row.</summary>
    private void AddGamepadRows(bool dualSense, bool generic)
    {
        string Name(string xbox, string sony, string position) => dualSense ? sony : generic ? position : xbox;
        (VBoxContainer Column, PadButton Button, string Caption, string Mark)[] buttons =
        [
            (_left, PadButton.Select, Name("View", "Create", "Back"), dualSense ? "create" : "view"),
            (_right, PadButton.A, Name("A", "×", "South"), dualSense ? "cross" : "a"),
            (_right, PadButton.B, Name("B", "○", "East"), dualSense ? "circle" : "b"),
            (_right, PadButton.X, Name("X", "□", "West"), dualSense ? "square" : "x"),
            (_right, PadButton.Y, Name("Y", "△", "North"), dualSense ? "triangle" : "y"),
            (_left, PadButton.L, dualSense ? "L1" : "LB", "l1"), (_left, PadButton.L2, dualSense ? "L2" : "LT", "l2"),
            (_left, PadButton.L3, "L3", "l3"),
            (_right, PadButton.R, dualSense ? "R1" : "RB", "r1"), (_right, PadButton.R2, dualSense ? "R2" : "RT", "r2"),
            (_right, PadButton.R3, _system is GameSystem.Amiga or GameSystem.C64 ? "Right stick press" : "R3", "r3"),
            (_right, PadButton.Start, Name("Menu", "Options", "Start"), dualSense ? "options" : "menu"),
            .. Directions.Where(entry => _gamepad.Replaces(entry.Button))
                .Select(entry => (_left, entry.Button, $"D-pad {entry.Name}", "dpad-" + entry.Name)),
        ];
        AddRow(_left, "swap", dualSense ? "L1 / R1" : "LB / RB", "l1", "r1");
        var rows = buttons.Where(entry => !_mapping.ContainsKey("swap") || entry.Button is not (PadButton.L or PadButton.R))
            .Select(entry => (entry.Column, entry.Button, entry.Caption, entry.Mark, Label: LabelFor(entry.Button)))
            .Where(entry => entry.Label.Length > 0).GroupBy(entry => entry.Label).ToArray();
        foreach (var group in rows.Where(group => group.First().Button == PadButton.Select))
            AddGroup(group);
        AddDirections();
        AddSticks();
        foreach (var group in rows.Where(group => group.First().Button != PadButton.Select))
            AddGroup(group);
        AddRow(_right, "start_2", $"{Name("View", "Create", "Back")} + {Name("Menu", "Options", "Start")}",
            dualSense ? "create" : "view", dualSense ? "options" : "menu");
        if (_usesZapper)
        {
            AddRow(_right, "zapper-aim", "Right stick", "right-stick");
            AddRow(_right, "zapper-fire", dualSense ? "R2" : "RT", "r2");
        }

        void AddGroup(IGrouping<string, (VBoxContainer Column, PadButton Button, string Caption, string Mark, string Label)> group) =>
            AddRow(group.First().Column, group.Key, string.Join(" / ", group.Select(entry => entry.Caption)),
                [.. group.Select(entry => entry.Mark)]);
    }

    private string LabelFor(PadButton button) => button switch
    {
        PadButton.Start when _usesZapper => "zapper-start",
        _ => _gamepad.Label(button),
    };

    private void AddDirections()
    {
        var usual = Directions.Where(entry => !_gamepad.Replaces(entry.Button)).ToArray();
        string[] marks = [.. usual.Select(entry => "dpad-" + entry.Name)];
        if (_system == GameSystem.C64)
            AddRow(_left, "dpad", "D-pad / Left stick", [.. marks, "left-stick"]);
        else if (usual.Length > 0)
        {
            AddRow(_left, "dpad", "D-pad", marks);
            if (!_gamepad.ArcadeDriving && _system is not (GameSystem.N64 or GameSystem.PlayStation or GameSystem.Dreamcast))
                AddRow(_left, "dpad", "Left stick", "left-stick");
        }
    }

    private void AddSticks()
    {
        if (_gamepad.ArcadeDriving)
            AddRow(_left, "steer", "Left stick", "left-stick");
        string left = _system == GameSystem.PlayStation ? "left-stick" : "stick";
        string right = _system == GameSystem.PlayStation ? "right-stick" : "c-buttons";
        if (_system == GameSystem.N64 && _stickProfileActive && _n64Bindings.Sticks is { } sticks)
        {
            if (sticks.LeftAction is { Length: > 0 } move)
                _mapping[left = "pad_left_stick_action"] = new("pad_left_stick_action", move, null);
            if (sticks.RightAction is { Length: > 0 } look)
                _mapping[right = "pad_right_stick_action"] = new("pad_right_stick_action", look, null);
        }
        if (_system is GameSystem.N64 or GameSystem.PlayStation or GameSystem.Dreamcast)
            AddRow(_left, left, "Left stick", "left-stick");
        if (_system is GameSystem.N64 or GameSystem.PlayStation)
            AddRow(_right, right, "Right stick", "right-stick");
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
