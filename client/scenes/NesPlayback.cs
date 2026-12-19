using Arcadary.Core;
using Godot;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

public sealed partial class NesPlayback : Control
{
    private const ulong StartHoldMilliseconds = 1_000;

    private readonly AspectRatioContainer _picture = new() { Ratio = 4f / 3 };
    private readonly TextureRect _video = new()
    {
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.Scale,
        TextureFilter = TextureFilterEnum.Nearest,
    };
    private readonly Control _sight = new() { MouseFilter = MouseFilterEnum.Ignore, Visible = false };
    private Vector2 _aim = new(0.5f, 0.5f);
    private Vector2 _aimStick;
    private bool _trigger, _blockTrigger;
    private int _triggerFrames;
    private readonly DiskActivityIcon _diskActivity = new();
    private readonly AudioStreamPlayer _speaker = new();
    private readonly PanelContainer _hintPanel = new() { MouseFilter = MouseFilterEnum.Ignore };
    private readonly Label _hint = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private Tween? _hintTween;
    private bool _pickingDisk;
    private readonly ColorRect _menu = new() { Color = new Color(0, 0, 0, 0.58f) };
    private readonly CenterContainer _menuCenter = new();
    private readonly NesControlsScreen _controls = new() { Visible = false };
    private readonly Label _menuTitle = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly TextureRect _menuPicture = new()
    {
        CustomMinimumSize = new Vector2(0, 176),
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
        TextureFilter = TextureFilterEnum.Nearest,
        MouseFilter = MouseFilterEnum.Ignore,
        Visible = false,
    };
    private readonly VBoxContainer _menuButtons = new();
    private readonly Label _menuStatus = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private readonly HBoxContainer _menuHelp = Hints();
    private readonly PanelContainer _startBar = HintBar(Hints(("A", "Start playing")));
    private Control? _controlsFocus;
    private ImageTexture? _texture;
    private AudioStreamGeneratorPlayback? _audio;
    private NesSession? _game;
    private float _audioRate;
    private string _fileSha1 = string.Empty;
    private string _title = string.Empty;
    private double _pendingTime;
    private ulong _hintUntil, _statusUntil;
    private (int Device, ulong PressedAt)? _startHold;
    private bool _startsTwoPlayers;
    private int _startTapFrames;
    private int _selectTapFrames;
    private int _resetKeyTapFrames;
    private bool _keyboardResetDown, _selectDown;
    private bool _pickingStart, _frozen;
    private NesButtons _blockedPlayer1, _blockedPlayer2;
    private readonly HashSet<PadButton> _blockedCButtons = [];

    public event Action<string?>? Closed;
    public event Action<string>? Started;

    public override void _Ready()
    {
        var background = new ColorRect { Color = Colors.Black };
        AddChild(background);
        background.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(_picture);
        _picture.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _picture.AddChild(_video);
        _video.AddChild(_sight);
        _sight.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _sight.Draw += DrawSight;
        AddChild(_diskActivity);
        AddChild(_speaker);

        AddChild(_hintPanel);
        _hintPanel.AddChild(_hint);
        _hintPanel.Hide();
        AddChild(_startBar);
        _startBar.SetAnchorsAndOffsetsPreset(LayoutPreset.BottomWide);
        _startBar.Hide();
        BuildMenu();
        Input.JoyConnectionChanged += OnJoyConnectionChanged;
    }

    public void Open(NesSession game, string title, string fileSha1, IReadOnlyList<NesCatalogControl>? controls,
        NesResumePicture? savepoint = null)
    {
        _game = game;
        _aim = new Vector2(0.5f, 0.5f);
        _sight.Hide();
        _diskActivity.Reset(game.System);
        _title = title;
        _fileSha1 = fileSha1;
        _controls.SetMapping(game.System, controls, game.UsesZapper, game.Gamepad, game.N64Bindings,
            game.CanChangeDisk, game.RightStickKeyboard);
        ConfigureSpeaker((float)game.SampleRate);
        Show();
        if (savepoint is { } frame)
        {
            // The game already stands at the chosen moment, so the saved state is not offered here.
            // It waits on that frame, silent, until the player starts it.
            ShowFrame(frame.Rgba.Span, frame.Width, frame.Height, game.AspectRatio);
            _frozen = true;
            _startBar.Show();
            return;
        }

        bool hasResume;
        NesResumePicture? picture;
        try { hasResume = game.HasResume(out _, out picture); }
        catch (Exception error) when (IsSessionError(error))
        {
            GD.PushWarning(error.ToString());
            ShowStartMenu();
            ShowStatus("Could not read the saved state.");
            _menuButtons.GetChild<Button>(1).GrabFocus();
            return;
        }

        if (hasResume)
            ShowStartMenu(picture);
        else
            StartGame();
    }

    public void HandleInput(InputEvent input)
    {
        if (_game is null)
            return;

        var escape = input is InputEventKey { Keycode: Key.Escape, Pressed: true, Echo: false };
        if (_frozen)
        {
            GetViewport().SetInputAsHandled();
            if (input is InputEventJoypadButton { ButtonIndex: JoyButton.A, Pressed: true } ||
                input.IsActionPressed("ui_accept", exactMatch: true))
            {
                // StartGame keeps the held button from reaching the game until it is released.
                _frozen = false;
                _startBar.Hide();
                StartGame();
            }
            else if (escape || input is InputEventJoypadButton { ButtonIndex: JoyButton.B, Pressed: true })
                Close();
            return;
        }
        if (_menu.Visible)
        {
            if (escape || input is InputEventJoypadButton { ButtonIndex: JoyButton.B, Pressed: true })
            {
                GetViewport().SetInputAsHandled();
                if (_controls.Visible)
                {
                    _controls.Hide();
                    _menuCenter.Show();
                    _controlsFocus?.GrabFocus();
                    _controlsFocus = null;
                }
                else if (_pickingDisk)
                    Pause();
                else if (_pickingStart)
                    Close();
                else
                    ResumeGame();
            }
            else if (!_controls.Visible && input is InputEventJoypadButton { ButtonIndex: JoyButton.A } button)
            {
                GetViewport().SetInputAsHandled();
                if (button.Pressed && GetViewport().GuiGetFocusOwner() is Button focused)
                    focused.EmitSignal(Button.SignalName.Pressed);
            }
            return;
        }

        if (_game.UsesZapper && input is InputEventJoypadMotion motion &&
            motion.Device == Input.GetConnectedJoypads().FirstOrDefault(motion.Device))
        {
            switch (motion.Axis)
            {
                case JoyAxis.RightX: _aimStick.X = motion.AxisValue; break;
                case JoyAxis.RightY: _aimStick.Y = motion.AxisValue; break;
                case JoyAxis.TriggerRight:
                    bool down = motion.AxisValue > 0.5f;
                    if (down && !_trigger && !_blockTrigger)
                        _triggerFrames = ConsoleTapFrames;
                    _blockTrigger &= down;
                    _trigger = down;
                    break;
            }
        }

        if (escape)
        {
            GetViewport().SetInputAsHandled();
            Pause();
        }
        else if (_game.CanChangeDisk && input is InputEventJoypadButton
            { Pressed: true, ButtonIndex: JoyButton.LeftShoulder or JoyButton.RightShoulder } shoulder &&
            shoulder.Device == Input.GetConnectedJoypads().FirstOrDefault(-1))
        {
            GetViewport().SetInputAsHandled();
            InsertDisk(_game.NextDisk(shoulder.ButtonIndex == JoyButton.RightShoulder ? 1 : -1));
        }
        else if (_game.System == GameSystem.Atari2600 && HandleTiaSwitch(input))
            GetViewport().SetInputAsHandled();
        else if (_game.System == GameSystem.C64 && input is InputEventKey c64Key &&
            C64Key(c64Key.Keycode) is > 0 and var key)
        {
            GetViewport().SetInputAsHandled();
            if (!c64Key.Echo)
                _game.SetC64Key(key, c64Key.Pressed);
        }
        else if (_game.HasC64SelectKey && !_game.Gamepad.Replaces(PadButton.Select) && input is InputEventJoypadButton { ButtonIndex: JoyButton.Back } select &&
            Input.GetConnectedJoypads().FirstOrDefault(select.Device) == select.Device)
        {
            GetViewport().SetInputAsHandled();
            if (select.Pressed)
                _selectTapFrames = 1;
        }
        else if (input is InputEventJoypadButton { ButtonIndex: JoyButton.Start } start &&
            Input.GetConnectedJoypads().FirstOrDefault(start.Device) == start.Device)
        {
            GetViewport().SetInputAsHandled();
            ulong now = Time.GetTicksMsec();
            if (start.Pressed)
            {
                if (_startHold is null)
                    _startsTwoPlayers = _game.Gamepad.SelectStartsTwoPlayers && Held(start.Device, PadButton.Select);
                _startHold ??= (start.Device, now);
            }
            else if (_startHold is { } hold && hold.Device == start.Device)
            {
                _startHold = null;
                if (now - hold.PressedAt >= StartHoldMilliseconds)
                    Pause();
                else if (_game.UsesZapper)
                    _triggerFrames = ConsoleTapFrames;
                else
                    _startTapFrames = _game.System is GameSystem.Atari7800 or GameSystem.Atari2600 or
                        GameSystem.N64 or GameSystem.PlayStation or GameSystem.Arcade or GameSystem.MegaDrive or
                        GameSystem.Dreamcast || _game.Gamepad.Replaces(PadButton.Start) ||
                        (_game.System == GameSystem.C64 && (_game.MappedButtons & NesButtons.Start) != 0)
                        ? ConsoleTapFrames : 1;
            }
        }
    }

    // Boulder Dash on Arcade misses some taps of a tenth of a second.
    private int ConsoleTapFrames => Math.Max(1, (int)Math.Ceiling(_game!.FramesPerSecond / (_game.System == GameSystem.Arcade ? 5 : 10)));

    private bool HandleTiaSwitch(InputEvent input)
    {
        if (input is InputEventKey key && key.PhysicalKeycode is Key.Enter or Key.Shift)
        {
            if (key.PhysicalKeycode == Key.Enter)
                TrackTap(key.Pressed, ref _keyboardResetDown, ref _resetKeyTapFrames);
            else
                TrackTap(key.Pressed, ref _selectDown, ref _selectTapFrames);
            return true;
        }
        if (input is InputEventJoypadButton { ButtonIndex: JoyButton.Back } select && !_game!.Gamepad.Replaces(PadButton.Select) &&
            Input.GetConnectedJoypads().FirstOrDefault(select.Device) == select.Device)
        {
            TrackTap(select.Pressed, ref _selectDown, ref _selectTapFrames);
            return true;
        }
        return false;
    }

    private void TrackTap(bool pressed, ref bool held, ref int tapFrames)
    {
        if (!pressed && held)
            tapFrames = ConsoleTapFrames;
        held = pressed;
    }

    private void ClearConsoleTaps()
    {
        _startHold = null;
        _startTapFrames = _selectTapFrames = _resetKeyTapFrames = _triggerFrames = 0;
        _keyboardResetDown = _selectDown = false;
    }

    private void OnJoyConnectionChanged(long device, bool connected)
    {
        if (_startHold is { } hold && ((!connected && device == hold.Device) ||
            Input.GetConnectedJoypads().FirstOrDefault(-1) != hold.Device))
            ClearConsoleTaps();
        if (_game?.UsesZapper == true)
            ReadAimOnConnect();
        if (_controls.Visible)
            _controls.RefreshController();
    }

    public override void _Notification(int what)
    {
        if (what == NotificationResized && _hintPanel.Visible)
            LayoutCenteredHintWidth();
        if (what == NotificationApplicationFocusOut)
        {
            ClearConsoleTaps();
            _game?.ReleaseC64Keys();
        }
    }

    private void StartGame()
    {
        _pickingStart = false;
        ResumeGame();
        bool controller = Input.GetConnectedJoypads().Count > 0;
        string menu = controller ? "Hold Start for 1 second for the menu" : "Press Escape for the menu";
        string message = menu;
        if (_game!.UsesZapper)
            message = $"Tap Start to begin · Right stick to aim · RT to shoot\n{menu}";
        else if (_game.System == GameSystem.C64 && controller && _game.RightStickKeyboard)
            message = $"Press the right stick for the C64 keyboard · {menu}";
        else if (_game.AmigaDiskCount > 1)
        {
            string drives = string.Join(" · ", Enumerable.Range(1, _game.AmigaDriveCount)
                .Select(number => $"DF{number - 1}  Disk {number}"));
            if (_game.CanChangeDisk)
                drives += controller ? " · L1 / R1 to change disk" : " · Change disk in the menu";
            message = $"{drives}\n{menu}";
        }
        ShowToast(message, 5_000);
        Started?.Invoke(_fileSha1);
    }

    private void AnimateCenteredHintIn()
    {
        _hintPanel.SetAnchorsPreset(LayoutPreset.CenterBottom);
        LayoutCenteredHintWidth();
        _hintPanel.OffsetTop = -82;
        _hintPanel.OffsetBottom = -24;
        _hintPanel.Modulate = new Color(1, 1, 1, 0);
        _hintPanel.OffsetTop += 14;
        _hintPanel.OffsetBottom += 14;
        _hintTween = CreateTween().SetParallel();
        _hintTween.TweenProperty(_hintPanel, "modulate:a", 1f, 0.28)
            .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        _hintTween.TweenProperty(_hintPanel, "offset_top", _hintPanel.OffsetTop - 14, 0.28)
            .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
        _hintTween.TweenProperty(_hintPanel, "offset_bottom", _hintPanel.OffsetBottom - 14, 0.28)
            .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.Out);
    }

    private void LayoutCenteredHintWidth()
    {
        float width = Math.Max(0, Math.Min(720, GetViewportRect().Size.X - 32));
        _hintPanel.OffsetLeft = -width / 2;
        _hintPanel.OffsetRight = width / 2;
    }

    private void AnimateCenteredHintOut()
    {
        _hintTween?.Kill();
        _hintTween = CreateTween().SetParallel();
        _hintTween.TweenProperty(_hintPanel, "modulate:a", 0f, 0.24)
            .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.In);
        _hintTween.TweenProperty(_hintPanel, "offset_top", _hintPanel.OffsetTop + 14, 0.24)
            .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.In);
        _hintTween.TweenProperty(_hintPanel, "offset_bottom", _hintPanel.OffsetBottom + 14, 0.24)
            .SetTrans(Tween.TransitionType.Cubic).SetEase(Tween.EaseType.In);
        _hintTween.Chain().TweenCallback(Callable.From(() =>
        {
            _hintPanel.Hide();
            _hintPanel.Modulate = Colors.White;
            _hintTween = null;
        }));
    }

    private void HideHint()
    {
        _hintTween?.Kill();
        _hintTween = null;
        _hintUntil = 0;
        _hintPanel.Hide();
        _hintPanel.Modulate = Colors.White;
    }

    private void ShowStartMenu(NesResumePicture? picture = null)
    {
        _pickingStart = true;
        if (picture is { } saved)
        {
            using var image = Image.CreateFromData(saved.Width, saved.Height, false, Image.Format.Rgba8, saved.Rgba.ToArray());
            _menuPicture.Texture = ImageTexture.CreateFromImage(image);
            _menuPicture.Show();
        }
        ShowMenu("Back", ("Continue", ContinueSavedGame), ("Start over", RestartGame));
    }

    private void ContinueSavedGame()
    {
        try
        {
            if (_game!.TryResume())
            {
                StartGame();
                return;
            }
        }
        catch (Exception error) when (IsSessionError(error))
        {
            GD.PushWarning(error.ToString());
        }
        ShowStatus("Could not load the saved state.");
        _menuButtons.GetChild<Button>(1).GrabFocus();
    }

    private void ShowToast(string text, ulong durationMs = 3_000)
    {
        HideHint();
        _hint.VerticalAlignment = VerticalAlignment.Center;
        _hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _hint.Text = text;
        _hintUntil = Time.GetTicksMsec() + durationMs;
        _hintPanel.Show();
        AnimateCenteredHintIn();
    }

    private void InsertDisk(int number)
    {
        try
        {
            _game!.InsertAmigaDisk(number);
            if (_pickingDisk)
            {
                _pickingDisk = false;
                ResumeGame();
            }
            ShowToast($"Disk {number} of {_game.AmigaDiskCount} inserted into DF0");
        }
        catch (System.IO.IOException error)
        {
            if (_pickingDisk) ShowStatus(error.Message);
            else ShowToast(error.Message);
        }
    }

    private void ShowDisks(int page)
    {
        _pickingDisk = true;
        const int size = 5;
        int[] disks = _game!.ChangeableDisks();
        List<(string Text, Action Activate)> choices = [];
        if (page > 0) choices.Add(("Previous", () => ShowDisks(page - 1)));
        foreach (int number in disks.Skip(page * size).Take(size))
        {
            string label = number == _game!.DiskInDf0 ? $"Disk {number} · Inserted" : $"Disk {number}";
            choices.Add((label, () => InsertDisk(number)));
        }
        if ((page + 1) * size < disks.Length) choices.Add(("Next", () => ShowDisks(page + 1)));
        ShowMenu("Back", choices.ToArray());
        _menuTitle.Text = "Change disk in DF0";
    }

    private void Pause()
    {
        _pickingDisk = false;
        ClearConsoleTaps();
        _game?.ReleaseC64Keys();
        HideHint();
        _speaker.Stop();
        _audio = null;
        List<(string Text, Action Activate)> choices = [("Resume", ResumeGame)];
        if (_game?.CanChangeDisk == true)
            choices.Add(("Change disk", () => ShowDisks(0)));
        if (_game?.SupportsResumeState == true)
            choices.Add(("Save", SaveGame));
        if (_controls.HasMapping)
            choices.Add(("Controls", ShowControls));
        choices.Add(("Restart game", RestartGame));
        choices.Add(("Quit game", () => Close()));
        ShowMenu("Resume", choices.ToArray());
        ShowBatteryChangeWarning();
    }

    private void ShowControls()
    {
        _controlsFocus = GetViewport().GuiGetFocusOwner();
        _menuCenter.Hide();
        _controls.Open(_title, _game!.GetStickRouting().Active);
    }

    private void ShowBatteryChangeWarning()
    {
        try
        {
            _game!.HasResume(out bool batteryChanged);
            ShowStatus(batteryChanged
                ? "In-game save data changed.\nSave again here to keep Continue available."
                : string.Empty);
        }
        catch (Exception error) when (IsSessionError(error))
        {
            GD.PushWarning(error.ToString());
            ShowStatus("Could not read the saved state.");
        }
    }

    private void ResumeGame()
    {
        _menu.Hide();
        ClearMenuPicture();
        _pendingTime = 0;
        var controllers = Input.GetConnectedJoypads();
        _sight.Visible = _game!.UsesZapper;
        if (_game.UsesZapper)
            ReadAimOnConnect();
        _blockedPlayer1 = ReadButtons(controllers.FirstOrDefault(-1), keyboard: true, _game!);
        _blockedPlayer2 = ReadButtons(controllers.Count > 1 ? controllers[1] : -1, keyboard: false, _game);
        _blockedCButtons.Clear();
        _blockedCButtons.UnionWith(HeldCButtons(controllers.FirstOrDefault(-1), _game.Gamepad));
        StartSpeaker();
    }

    private void SaveGame()
    {
        try
        {
            _game!.SaveResume();
            ShowStatus("Saved", 2_000);
        }
        catch (Exception error) when (IsSessionError(error))
        {
            GD.PushWarning(error.ToString());
            ShowStatus("Could not save", 2_000);
        }
    }

    private void RestartGame()
    {
        try { _game!.Reset(); }
        catch (Exception error) when (IsSessionError(error))
        {
            GD.PushWarning(error.ToString());
            ShowStatus("Could not restart the game.");
            return;
        }

        if (_pickingStart)
            StartGame();
        else
            ResumeGame();
    }

    private void BuildMenu()
    {
        AddChild(_menu);
        _menu.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _menu.AddChild(_menuCenter);
        _menuCenter.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        var panel = new PanelContainer();
        var surface = Surface(SurfaceColor);
        surface.ContentMarginLeft = surface.ContentMarginRight = 38;
        surface.ContentMarginTop = surface.ContentMarginBottom = 26;
        panel.AddThemeStyleboxOverride("panel", surface);
        _menuCenter.AddChild(panel);
        var content = new VBoxContainer { CustomMinimumSize = new Vector2(338, 0) };
        content.AddThemeConstantOverride("separation", 13);
        panel.AddChild(content);
        _menuTitle.CustomMinimumSize = new Vector2(0, 44);
        _menuTitle.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _menuTitle.AddThemeFontOverride("font", GetThemeFont("font", "Button"));
        _menuTitle.AddThemeFontSizeOverride("font_size", 27);
        content.AddChild(_menuTitle);
        content.AddChild(_menuPicture);
        _menuButtons.AddThemeConstantOverride("separation", 13);
        content.AddChild(_menuButtons);
        _menuStatus.CustomMinimumSize = new Vector2(0, 20);
        content.AddChild(_menuStatus);
        _menuHelp.Alignment = BoxContainer.AlignmentMode.Center;
        content.AddChild(_menuHelp);
        _menu.AddChild(_controls);
        _controls.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _menu.Hide();
    }

    private void ShowMenu(string help, params (string Text, Action Activate)[] choices)
    {
        foreach (var child in _menuButtons.GetChildren())
        {
            _menuButtons.RemoveChild(child);
            child.QueueFree();
        }
        foreach (var (text, activate) in choices)
        {
            var button = new Button { Text = text, CustomMinimumSize = new Vector2(0, 45) };
            button.Pressed += activate;
            _menuButtons.AddChild(button);
        }
        _menuTitle.Text = _title;
        SetHints(_menuHelp, ("A", "Choose"), ("B", help));
        ShowStatus(string.Empty);
        _controls.Hide();
        _menuCenter.Show();
        _sight.Hide();
        _menu.Show();
        _menuButtons.GetChild<Button>(0).GrabFocus();
    }

    private void ShowStatus(string message, ulong autoClearAfter = 0)
    {
        _menuStatus.Text = message;
        _statusUntil = autoClearAfter == 0 ? 0 : Time.GetTicksMsec() + autoClearAfter;
    }

    private static bool IsSessionError(Exception error) => error is IOException or InvalidDataException or
        UnauthorizedAccessException or InvalidOperationException;

    public override void _Process(double delta)
    {
        if (_game is not { } game || _frozen)
            return;

        ulong now = Time.GetTicksMsec();
        if (_menu.Visible)
        {
            if (_statusUntil != 0 && now >= _statusUntil)
                ShowBatteryChangeWarning();
            return;
        }
        if (_hintUntil != 0 && now >= _hintUntil)
        {
            _hintUntil = 0;
            AnimateCenteredHintOut();
        }
        if (_startHold is { } hold && now - hold.PressedAt >= StartHoldMilliseconds)
        {
            Pause();
            return;
        }

        double frameTime = 1 / game.FramesPerSecond;
        _pendingTime = Math.Min(_pendingTime + delta, frameTime * 4);
        var controllers = Input.GetConnectedJoypads();
        var player1 = ReadButtons(controllers.FirstOrDefault(-1), keyboard: true, game);
        var player2 = ReadButtons(controllers.Count > 1 ? controllers[1] : -1, keyboard: false, game);
        GamepadAxes player1Axes = default, player2Axes = default;
        if (game.System is GameSystem.N64 or GameSystem.PlayStation)
        {
            player1Axes = ReadAnalogSticks(controllers.FirstOrDefault(-1), keyboard: true, game.GetStickRouting());
            var cButtons = HeldCButtons(controllers.FirstOrDefault(-1), game.Gamepad);
            _blockedCButtons.IntersectWith(cButtons);
            foreach (var button in cButtons.Where(button => !_blockedCButtons.Contains(button)))
                player1Axes = WithCButton(game.Gamepad.Assigned(button), player1Axes);
            player2Axes = ReadAnalogSticks(controllers.Count > 1 ? controllers[1] : -1, keyboard: false);
        }
        else if (game.System == GameSystem.Dreamcast)
        {
            player1Axes = ReadDreamcastAxes(controllers.FirstOrDefault(-1), keyboard: true, game.Gamepad);
            player2Axes = ReadDreamcastAxes(controllers.Count > 1 ? controllers[1] : -1, keyboard: false);
        }
        else if (game.Gamepad.ArcadeDriving)
        {
            player1Axes = ReadDriving(controllers.FirstOrDefault(-1), game.Gamepad, keyboard: true);
            player2Axes = ReadDriving(controllers.Count > 1 ? controllers[1] : -1, game.Gamepad, keyboard: false);
        }
        _blockedPlayer1 &= player1;
        _blockedPlayer2 &= player2;
        player1 &= ~_blockedPlayer1;
        player2 &= ~_blockedPlayer2;
        try
        {
            NesFrame frame = default;
            while (_pendingTime >= frameTime)
            {
                _pendingTime -= frameTime;
                var (buttons, axes) = (player1, player1Axes);
                var buttons2 = player2;
                if (_startTapFrames > 0 && _startsTwoPlayers)
                {
                    buttons2 |= NesButtons.Start;
                    _startTapFrames--;
                }
                else if (_startTapFrames > 0)
                {
                    var start = game.Gamepad.Replaces(PadButton.Start) ? game.Gamepad.Assigned(PadButton.Start) : new("start", NesButtons.Start);
                    buttons |= start.Buttons;
                    axes = WithCButton(start, axes);
                    _startTapFrames--;
                }
                if (_resetKeyTapFrames > 0)
                {
                    buttons |= NesButtons.Start;
                    _resetKeyTapFrames--;
                }
                if (_selectTapFrames > 0)
                {
                    buttons |= NesButtons.Select;
                    _selectTapFrames--;
                }
                var shot = game.UsesZapper ? ReadZapper((float)frameTime) : default;
                frame = game.Step(buttons, buttons2, shot, axes, player2Axes);
                frameTime = 1 / game.FramesPerSecond;
                if ((float)game.SampleRate != _audioRate)
                {
                    ConfigureSpeaker((float)game.SampleRate);
                    StartSpeaker();
                }
                PlayAudio(frame.StereoPcm.Span);
                if (game.ShutdownRequested)
                {
                    Close();
                    return;
                }
            }
            if (!frame.Rgba.IsEmpty)
                ShowFrame(frame.Rgba.Span, frame.Width, frame.Height, game.AspectRatio);
            _diskActivity.Place(Size, _picture.Ratio);
            _diskActivity.Advance(game.DiskActive, delta);
        }
        catch (Exception error) when (IsSessionError(error))
        {
            GD.PushWarning(error.ToString());
            Close("Playback stopped.");
        }
    }

    private void ReadAimOnConnect()
    {
        int device = Input.GetConnectedJoypads().FirstOrDefault(-1);
        _aimStick = device < 0 ? Vector2.Zero : new Vector2(Input.GetJoyAxis(device, JoyAxis.RightX), Input.GetJoyAxis(device, JoyAxis.RightY));
        _blockTrigger = _trigger = device >= 0 && Input.GetJoyAxis(device, JoyAxis.TriggerRight) > 0.5f;
        _triggerFrames = 0;
    }

    private ZapperInput ReadZapper(float seconds)
    {
        var stick = _aimStick;
        const float deadzone = 0.18f;
        if (stick.Length() > deadzone)
        {
            var velocity = stick.Normalized() * ((Mathf.Min(stick.Length(), 1) - deadzone) / (1 - deadzone));
            _aim = (_aim + velocity * new Vector2(1f / _picture.Ratio, 1f) * seconds).Clamp(Vector2.Zero, Vector2.One);
            _sight.QueueRedraw();
        }
        bool trigger = _triggerFrames > 0 || (_trigger && !_blockTrigger);
        if (_triggerFrames > 0)
            _triggerFrames--;
        return new ZapperInput((short)Mathf.RoundToInt((_aim.X * 2 - 1) * short.MaxValue),
            (short)Mathf.RoundToInt((_aim.Y * 2 - 1) * short.MaxValue), trigger);
    }

    private void DrawSight()
    {
        var center = _aim * _sight.Size;
        _sight.DrawArc(center, 8, 0, Mathf.Tau, 24, Colors.Black, 4, true);
        _sight.DrawArc(center, 8, 0, Mathf.Tau, 24, Colors.White, 2, true);
        _sight.DrawCircle(center, 1.5f, Colors.White);
    }

    private void ShowFrame(ReadOnlySpan<byte> rgba, int width, int height, float aspectRatio)
    {
        _picture.Ratio = aspectRatio > 0 ? aspectRatio : (float)width / height;
        using var image = Image.CreateFromData(width, height, false, Image.Format.Rgba8, rgba.ToArray());
        if (_texture is null || _texture.GetWidth() != width || _texture.GetHeight() != height)
        {
            _texture = ImageTexture.CreateFromImage(image);
            _video.Texture = _texture;
        }
        else
            _texture.Update(image);
    }

    private void PlayAudio(ReadOnlySpan<short> samples)
    {
        if (_audio is not { } audio)
            return;
        int frames = Math.Min(samples.Length / 2, audio.GetFramesAvailable());
        StereoAudio.PushFrames(audio, samples[..(2 * frames)]);
    }

    private void ConfigureSpeaker(float mixRate)
    {
        _speaker.Stop();
        _audioRate = mixRate;
        _speaker.Stream = new AudioStreamGenerator
        {
            MixRateMode = AudioStreamGenerator.AudioStreamGeneratorMixRate.Custom,
            MixRate = mixRate,
            BufferLength = 0.12f,
        };
    }

    private void StartSpeaker()
    {
        _speaker.Play();
        _audio = _speaker.GetStreamPlayback() as AudioStreamGeneratorPlayback;
    }

    private static uint C64Key(Key key) => key switch
    {
        >= Key.A and <= Key.Z => (uint)key + ('a' - 'A'),
        >= Key.F1 and <= Key.F8 => 282 + (uint)(key - Key.F1),
        Key.Enter or Key.KpEnter => 13,
        Key.Backspace => 8,
        Key.Tab => 9,
        Key.Delete => 127,
        Key.Up => 273, Key.Down => 274, Key.Right => 275, Key.Left => 276,
        Key.Insert => 277, Key.Home => 278, Key.End => 279, Key.Pageup => 280,
        Key.Shift => 304, Key.Ctrl => 306, Key.Alt => 308,
        _ when (uint)key is >= 32 and <= 126 => (uint)key,
        _ => 0,
    };

    private static NesButtons ReadButtons(int controller, bool keyboard, NesSession game)
    {
        var system = game.System;
        // A button the release assigns sends only that. Assignments apply to the first controller, and in Arcade games to
        // both, because the two players share a layout.
        var pad = keyboard || system == GameSystem.Arcade ? game.Gamepad : null;
        bool Usual(PadButton button) => controller >= 0 && pad?.Replaces(button) != true && Held(controller, button);
        bool Pressed(JoyButton button, Key key) => Usual(PadButtonFor(button)) || keyboard && Input.IsPhysicalKeyPressed(key);

        bool useStickForDpad = controller >= 0 && !game.Gamepad.ArcadeDriving && system is not (GameSystem.N64 or GameSystem.PlayStation or GameSystem.Dreamcast);
        float x = useStickForDpad ? Input.GetJoyAxis(controller, JoyAxis.LeftX) : 0;
        float y = useStickForDpad ? Input.GetJoyAxis(controller, JoyAxis.LeftY) : 0;
        NesButtons buttons = NesButtons.None;
        if (system == GameSystem.Atari2600)
        {
            if (Pressed(JoyButton.A, Key.Z)) buttons |= NesButtons.B;
            if (keyboard)
            {
                if (Pressed(JoyButton.LeftShoulder, Key.Q)) buttons |= NesButtons.TiaLeftDifficultyA;
                if (Pressed(JoyButton.RightShoulder, Key.W)) buttons |= NesButtons.TiaLeftDifficultyB;
                if (Usual(PadButton.L2))
                    buttons |= NesButtons.TiaRightDifficultyA;
                if (Usual(PadButton.R2))
                    buttons |= NesButtons.TiaRightDifficultyB;
                if (Pressed(JoyButton.LeftStick, Key.None)) buttons |= NesButtons.TiaColour;
                if (Pressed(JoyButton.RightStick, Key.None)) buttons |= NesButtons.TiaBlackAndWhite;
            }
        }
        else if (system == GameSystem.Amiga)
        {
            var mapped = game.MappedButtons;
            bool Bound(NesButtons mask, JoyButton button) => (mapped & mask) != 0 && Pressed(button, Key.None);
            if (Bound(NesButtons.A, JoyButton.B)) buttons |= NesButtons.A;
            if (Bound(NesButtons.Y, JoyButton.Y)) buttons |= NesButtons.Y;
            if (Bound(NesButtons.Select, JoyButton.Back)) buttons |= NesButtons.Select;
            if (Bound(NesButtons.L3, JoyButton.LeftStick)) buttons |= NesButtons.L3;
            if (!game.CanChangeDisk)
            {
                if (Bound(NesButtons.L, JoyButton.LeftShoulder)) buttons |= NesButtons.L;
                if (Bound(NesButtons.R, JoyButton.RightShoulder)) buttons |= NesButtons.R;
            }
            if (controller >= 0)
            {
                if (Usual(PadButton.L2)) buttons |= mapped & NesButtons.L2;
                if (Usual(PadButton.R2)) buttons |= mapped & NesButtons.R2;
            }
            if (Pressed(JoyButton.A, Key.Z)) buttons |= NesButtons.B;
            if (Pressed(JoyButton.X, Key.Space)) buttons |= NesButtons.X;
            if (Pressed(JoyButton.RightStick, Key.Shift)) buttons |= NesButtons.R3;
        }
        else if (system == GameSystem.C64)
        {
            var mapped = game.MappedButtons;
            bool Bound(NesButtons mask, JoyButton button) => (mapped & mask) != 0 && Pressed(button, Key.None);
            if (Pressed(JoyButton.A, Key.None)) buttons |= NesButtons.B;
            if (Bound(NesButtons.A, JoyButton.B)) buttons |= NesButtons.A;
            if (Bound(NesButtons.X, JoyButton.X)) buttons |= NesButtons.X;
            if (Bound(NesButtons.Y, JoyButton.Y)) buttons |= NesButtons.Y;
            if (Bound(NesButtons.Select, JoyButton.Back)) buttons |= NesButtons.Select;
            if (Bound(NesButtons.L, JoyButton.LeftShoulder)) buttons |= NesButtons.L;
            if (Bound(NesButtons.R, JoyButton.RightShoulder)) buttons |= NesButtons.R;
            if (Bound(NesButtons.L3, JoyButton.LeftStick)) buttons |= NesButtons.L3;
            if (controller >= 0)
            {
                if (Usual(PadButton.L2)) buttons |= mapped & NesButtons.L2;
                if (Usual(PadButton.R2)) buttons |= mapped & NesButtons.R2;
            }
            if (Pressed(JoyButton.RightStick, Key.None)) buttons |= NesButtons.R3;
        }
        else
        {
            if (system == GameSystem.N64)
            {
                var map = game.N64Bindings;
                if (Pressed(JoyButton.A, Key.X)) buttons |= map.South.Input;
                if (Pressed(JoyButton.X, Key.Z)) buttons |= map.West.Input;
                if (Pressed(JoyButton.LeftShoulder, Key.Q)) buttons |= map.LeftBumper.Input;
                if (Pressed(JoyButton.RightShoulder, Key.E)) buttons |= map.RightBumper.Input;
                if (controller >= 0)
                {
                    if (Usual(PadButtonFor(JoyButton.B))) buttons |= map.East.Input;
                    if (Usual(PadButtonFor(JoyButton.Y))) buttons |= map.North.Input;
                    if (Usual(PadButton.L2)) buttons |= map.LeftTrigger.Input;
                    if (Usual(PadButton.R2)) buttons |= map.RightTrigger.Input;
                }
                if (keyboard && Input.IsPhysicalKeyPressed(Key.C)) buttons |= N64PadBindings.Standard.LeftTrigger.Input;
            }
            else if (system == GameSystem.MegaDrive)
            {
                if (Pressed(JoyButton.X, Key.Z)) buttons |= NesButtons.B;
                if (Pressed(JoyButton.A, Key.X)) buttons |= NesButtons.A;
                if (Pressed(JoyButton.B, Key.C)) buttons |= NesButtons.R;
                if (Pressed(JoyButton.LeftShoulder, Key.A)) buttons |= NesButtons.Y;
                if (Pressed(JoyButton.Y, Key.S)) buttons |= NesButtons.X;
                if (Pressed(JoyButton.RightShoulder, Key.D)) buttons |= NesButtons.L;
            }
            else if (system == GameSystem.Dreamcast)
            {
                if (Pressed(JoyButton.A, Key.X)) buttons |= NesButtons.B;
                if (Pressed(JoyButton.B, Key.C)) buttons |= NesButtons.A;
                if (Pressed(JoyButton.X, Key.Z)) buttons |= NesButtons.Y;
                if (Pressed(JoyButton.Y, Key.V)) buttons |= NesButtons.X;
            }
            else if (system == GameSystem.PlayStation)
            {
                if (Pressed(JoyButton.A, Key.X)) buttons |= NesButtons.B;
                if (Pressed(JoyButton.B, Key.C)) buttons |= NesButtons.A;
                if (Pressed(JoyButton.X, Key.Z)) buttons |= NesButtons.Y;
                if (Pressed(JoyButton.Y, Key.V)) buttons |= NesButtons.X;
                if (Pressed(JoyButton.LeftShoulder, Key.Q)) buttons |= NesButtons.L;
                if (Pressed(JoyButton.RightShoulder, Key.E)) buttons |= NesButtons.R;
                if (Pressed(JoyButton.LeftStick, Key.F)) buttons |= NesButtons.L3;
                if (Pressed(JoyButton.RightStick, Key.G)) buttons |= NesButtons.R3;
                if (Usual(PadButton.L2) ||
                    keyboard && Input.IsPhysicalKeyPressed(Key.R))
                    buttons |= NesButtons.L2;
                if (Usual(PadButton.R2) ||
                    keyboard && Input.IsPhysicalKeyPressed(Key.T))
                    buttons |= NesButtons.R2;
            }
            else if (system == GameSystem.Arcade)
            {
                if (Pressed(JoyButton.A, Key.Z)) buttons |= NesButtons.B;
                if (Pressed(JoyButton.B, Key.X)) buttons |= NesButtons.A;
                if (Pressed(JoyButton.X, Key.A)) buttons |= NesButtons.Y;
                if (Pressed(JoyButton.Y, Key.S)) buttons |= NesButtons.X;
                if (Pressed(JoyButton.LeftShoulder, Key.Q)) buttons |= NesButtons.L;
                if (Pressed(JoyButton.RightShoulder, Key.W)) buttons |= NesButtons.R;
            }
            else if (system == GameSystem.Snes)
            {
                var map = game.SnesBindings;
                if (controller >= 0)
                {
                    if (Usual(PadButtonFor(JoyButton.A))) buttons |= map.South.Input;
                    if (Usual(PadButtonFor(JoyButton.B))) buttons |= map.East.Input;
                    if (Usual(PadButtonFor(JoyButton.X))) buttons |= map.West.Input;
                    if (Usual(PadButtonFor(JoyButton.Y))) buttons |= map.North.Input;
                    if (Usual(PadButtonFor(JoyButton.LeftShoulder))) buttons |= map.LeftBumper.Input;
                    if (Usual(PadButtonFor(JoyButton.RightShoulder))) buttons |= map.RightBumper.Input;
                    if (Usual(PadButton.L2)) buttons |= map.LeftTrigger.Input;
                    if (Usual(PadButton.R2)) buttons |= map.RightTrigger.Input;
                }
                if (keyboard)
                {
                    if (Input.IsPhysicalKeyPressed(Key.Z)) buttons |= NesButtons.B;
                    if (Input.IsPhysicalKeyPressed(Key.X)) buttons |= NesButtons.A;
                    if (Input.IsPhysicalKeyPressed(Key.A)) buttons |= NesButtons.Y;
                    if (Input.IsPhysicalKeyPressed(Key.S)) buttons |= NesButtons.X;
                    if (Input.IsPhysicalKeyPressed(Key.Q)) buttons |= NesButtons.L;
                    if (Input.IsPhysicalKeyPressed(Key.W)) buttons |= NesButtons.R;
                }
            }
            else
            {
                if (Pressed(JoyButton.A, Key.X)) buttons |= NesButtons.A;
                if (Pressed(JoyButton.X, Key.Z) || Pressed(JoyButton.B, Key.Z)) buttons |= NesButtons.B;
            }
            // The first controller's Start is handled by the hold gesture.
            if (keyboard ? Input.IsPhysicalKeyPressed(Key.Enter) : Pressed(JoyButton.Start, Key.None))
                buttons |= NesButtons.Start;
            if (Pressed(JoyButton.Back, Key.Shift)) buttons |= NesButtons.Select;
        }
        if (Pressed(JoyButton.DpadUp, system == GameSystem.C64 ? Key.None : Key.Up) || y < -0.5f && pad?.Replaces(PadButton.Up) != true) buttons |= NesButtons.Up;
        if (Pressed(JoyButton.DpadDown, system == GameSystem.C64 ? Key.None : Key.Down) || y > 0.5f && pad?.Replaces(PadButton.Down) != true) buttons |= NesButtons.Down;
        if (Pressed(JoyButton.DpadLeft, system == GameSystem.C64 ? Key.None : Key.Left) || x < -0.5f && pad?.Replaces(PadButton.Left) != true) buttons |= NesButtons.Left;
        if (Pressed(JoyButton.DpadRight, system == GameSystem.C64 ? Key.None : Key.Right) || x > 0.5f && pad?.Replaces(PadButton.Right) != true) buttons |= NesButtons.Right;
        if (system == GameSystem.Atari7800 && keyboard)
        {
            if (Pressed(JoyButton.Y, Key.R)) buttons |= NesButtons.AtariReset;
            if (Pressed(JoyButton.LeftShoulder, Key.Q)) buttons |= NesButtons.AtariLeftDifficultyB;
            if (Pressed(JoyButton.RightShoulder, Key.E)) buttons |= NesButtons.AtariRightDifficultyB;
        }
        if (pad is not null && controller >= 0)
        {
            foreach (var button in Enum.GetValues<PadButton>())
            {
                // The first controller's Start reaches the game as a tap, because holding it opens the menu.
                bool stick = button switch
                {
                    PadButton.Up => y < -0.5f, PadButton.Down => y > 0.5f,
                    PadButton.Left => x < -0.5f, PadButton.Right => x > 0.5f,
                    _ => false,
                };
                if ((!keyboard || button != PadButton.Start) && pad.Replaces(button) && (stick || Held(controller, button)))
                    buttons |= pad.Assigned(button).Buttons;
            }
        }
        return buttons;
    }

    private static PadButton PadButtonFor(JoyButton button) => button switch
    {
        JoyButton.A => PadButton.A, JoyButton.B => PadButton.B, JoyButton.X => PadButton.X, JoyButton.Y => PadButton.Y,
        JoyButton.Start => PadButton.Start, JoyButton.Back => PadButton.Select,
        JoyButton.DpadUp => PadButton.Up, JoyButton.DpadDown => PadButton.Down,
        JoyButton.DpadLeft => PadButton.Left, JoyButton.DpadRight => PadButton.Right,
        JoyButton.LeftShoulder => PadButton.L, JoyButton.RightShoulder => PadButton.R,
        JoyButton.LeftStick => PadButton.L3, JoyButton.RightStick => PadButton.R3,
        _ => throw new ArgumentOutOfRangeException(nameof(button)),
    };

    private static bool Held(int controller, PadButton button) => button switch
    {
        PadButton.L2 => Input.GetJoyAxis(controller, JoyAxis.TriggerLeft) > 0.5f,
        PadButton.R2 => Input.GetJoyAxis(controller, JoyAxis.TriggerRight) > 0.5f,
        _ => Input.IsJoyButtonPressed(controller, button switch
        {
            PadButton.A => JoyButton.A, PadButton.B => JoyButton.B, PadButton.X => JoyButton.X, PadButton.Y => JoyButton.Y,
            PadButton.Start => JoyButton.Start, PadButton.Select => JoyButton.Back,
            PadButton.Up => JoyButton.DpadUp, PadButton.Down => JoyButton.DpadDown,
            PadButton.Left => JoyButton.DpadLeft, PadButton.Right => JoyButton.DpadRight,
            PadButton.L => JoyButton.LeftShoulder, PadButton.R => JoyButton.RightShoulder,
            PadButton.L3 => JoyButton.LeftStick, _ => JoyButton.RightStick,
        }),
    };

    private static PadButton[] HeldCButtons(int controller, GamepadBindings pad) => controller < 0 ? [] :
        [.. Enum.GetValues<PadButton>().Where(button => button != PadButton.Start &&
            pad.Assigned(button) is { CStickX: not 0 } or { CStickY: not 0 } && Held(controller, button))];

    /// <summary>Hold the right stick where an assigned C button points.</summary>
    private static GamepadAxes WithCButton(PadInput input, GamepadAxes axes)
    {
        if (input.CStickX != 0) axes = axes with { CStickX = (short)(input.CStickX * short.MaxValue) };
        if (input.CStickY != 0) axes = axes with { CStickY = (short)(input.CStickY * short.MaxValue) };
        return axes;
    }

    private static GamepadAxes ReadDriving(int controller, GamepadBindings gamepad, bool keyboard)
    {
        float Read(JoyAxis axis) => controller < 0 ? 0 : Input.GetJoyAxis(controller, axis);
        return gamepad.DrivingAxes(Read(JoyAxis.LeftX),
            keyboard && Input.IsPhysicalKeyPressed(Key.R) ? 1 : Read(JoyAxis.TriggerLeft),
            keyboard && Input.IsPhysicalKeyPressed(Key.T) ? 1 : Read(JoyAxis.TriggerRight));
    }

    private static GamepadAxes ReadDreamcastAxes(int controller, bool keyboard, GamepadBindings? bindings = null)
    {
        short Trigger(PadButton button, JoyAxis axis, Key key)
        {
            if (keyboard && Input.IsPhysicalKeyPressed(key))
                return short.MaxValue;
            if (controller < 0 || bindings?.Replaces(button) == true)
                return 0;
            return (short)Math.Round(Math.Clamp(Input.GetJoyAxis(controller, axis), 0, 1) * short.MaxValue);
        }

        return ReadAnalogSticks(controller, keyboard) with
        {
            LeftTrigger = Trigger(PadButton.L2, JoyAxis.TriggerLeft, Key.R),
            RightTrigger = Trigger(PadButton.R2, JoyAxis.TriggerRight, Key.T),
        };
    }

    private static GamepadAxes ReadAnalogSticks(int controller, bool keyboard, N64StickRouting routing = default)
    {
        short Read(JoyAxis axis) => controller < 0 ? (short)0 :
            (short)Math.Round(Math.Clamp(Input.GetJoyAxis(controller, axis), -1, 1) * short.MaxValue);

        var axes = routing.Apply(new(Read(JoyAxis.LeftX), Read(JoyAxis.LeftY), Read(JoyAxis.RightX), Read(JoyAxis.RightY)));
        if (!keyboard) return axes;

        static short WithKeys(short value, Key negative, Key positive)
        {
            int delta = (Input.IsPhysicalKeyPressed(positive) ? short.MaxValue : 0) -
                (Input.IsPhysicalKeyPressed(negative) ? short.MaxValue : 0);
            return (short)Math.Clamp(value + delta, -short.MaxValue, short.MaxValue);
        }
        return new(WithKeys(axes.StickX, Key.A, Key.D), WithKeys(axes.StickY, Key.W, Key.S),
            WithKeys(axes.CStickX, Key.J, Key.L), WithKeys(axes.CStickY, Key.I, Key.K));
    }

    public void Close(string? error = null)
    {
        _controls.Hide();
        _controlsFocus = null;
        _menu.Hide();
        HideHint();
        _startBar.Hide();
        _frozen = false;
        if (!Stop())
            error = "Could not write the game's battery save.";
        Hide();
        Closed?.Invoke(error);
    }

    private void ClearMenuPicture()
    {
        _menuPicture.Hide();
        _menuPicture.Texture = null;
    }

    private bool Stop()
    {
        var game = _game;
        _game = null;
        ClearConsoleTaps();
        _speaker.Stop();
        _audio = null;
        _video.Texture = null;
        _texture = null;
        ClearMenuPicture();
        try
        {
            game?.Dispose();
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            GD.PushWarning(error.ToString());
            return false;
        }
    }

    public override void _ExitTree()
    {
        Input.JoyConnectionChanged -= OnJoyConnectionChanged;
        Stop();
    }
}
