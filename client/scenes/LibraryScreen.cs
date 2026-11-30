using System.Net;
using System.Net.NetworkInformation;
using Godot;
using Arcadary.Core;

namespace Arcadary.Client;

public partial class LibraryScreen : Control
{
    private const int GridColumns = 6;
    private const int CardGap = 16;
    private const int GridCardWidth = 184;

    private readonly Color _ink = new("#151515");
    private readonly Color _quiet = new("#626262");
    private readonly Color _surface = new("#e7e7e7");
    private readonly Color _outline = new("#858585");
    private FontVariation _bold = null!;
    private NesPlayback _playback = null!;
    private Label _playError = null!;
    private NesCore _core = null!;
    private LanGameImportSession? _session;
    private VBoxContainer _library = null!;
    private VBoxContainer _add = null!;
    private VBoxContainer _results = null!;
    private CenterContainer _empty = null!;
    private MarginContainer _owned = null!;
    private VBoxContainer _recentSection = null!;
    private HBoxContainer _recent = null!;
    private Label _recentTitle = null!;
    private Label _recentTime = null!;
    private Label _gameCount = null!;
    private Label _acceptHint = null!;
    private NodePath? _libraryFocus;
    private GridContainer _games = null!;
    private Button _emptyAdd = null!;
    private Button _close = null!;
    private Button _end = null!;
    private CheckButton _autoStart = null!;
    private Label _autoStartHint = null!;
    private Label _address = null!;
    private Label _code = null!;
    private Label _connection = null!;
    private Label _receiving = null!;
    private Label _summary = null!;
    private int _added, _unsupported, _duplicate;

    public override void _Ready()
    {
        _bold = new FontVariation { BaseFont = ThemeDB.FallbackFont, VariationEmbolden = 1.1f };
        var argument = OS.GetCmdlineUserArgs().FirstOrDefault(value => value.StartsWith("--data=", StringComparison.Ordinal));
        var data = argument is null ? ProjectSettings.GlobalizePath("user://") : argument[7..];
        _core = new NesCore(data);
        Theme = CreateTheme();

        var background = new ColorRect { Color = _surface, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(background);
        background.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _library = Screen();
        _add = Screen();
        BuildLibrary();
        BuildAddGames();
        _add.Hide();
        _playback = new NesPlayback();
        _playback.Hide();
        AddChild(_playback);
        _playback.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _playback.Closed += ReturnFromGame;
        _playback.Started += RecordPlay;
        BuildPairingPrompt();
        try { _autoStart.SetPressedNoSignal(_core.StartAddGamesAutomatically); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            GD.PushWarning(error.Message);
        }
        if (_autoStart.ButtonPressed)
            StartAddGames(pairingOpen: false);
        RefreshLibrary();
        FocusLibrary();
    }

    public override void _Input(InputEvent input)
    {
        if (_playback.Visible)
        {
            _playback.HandleInput(input);
            return;
        }

        if (_pairingPrompt.Visible)
        {
            if (IsShortcut(input, JoyButton.B, Key.Escape))
                ClosePairingPrompt();
            if (input is not InputEventMouse)
                GetViewport().SetInputAsHandled();
            return;
        }

        // Godot's built-in accept action is not used for gamepad A on this screen.
        if (input is InputEventJoypadButton { ButtonIndex: JoyButton.A, Pressed: true } &&
            GetViewport().GuiGetFocusOwner() is Button { Disabled: false } focused)
        {
            GetViewport().SetInputAsHandled();
            if (focused.ToggleMode)
                focused.ButtonPressed = !focused.ButtonPressed;
            focused.EmitSignal(Button.SignalName.Pressed);
        }
        else if (_library.Visible && IsShortcut(input, JoyButton.Y, Key.Y))
        {
            GetViewport().SetInputAsHandled();
            OpenAddGames();
        }
        else if (_add.Visible && IsShortcut(input, JoyButton.B, Key.Escape))
        {
            GetViewport().SetInputAsHandled();
            CloseAddGames();
        }
    }

    private static bool IsShortcut(InputEvent input, JoyButton button, Key key) =>
        input is InputEventJoypadButton { Pressed: true } joy && joy.ButtonIndex == button ||
        input is InputEventKey { Pressed: true, Echo: false } keyboard && keyboard.Keycode == key;

    public override void _Process(double delta)
    {
        if (_session is not { } session)
            return;

        UpdatePairingPrompt(session);
        SetText(_connection, session.IsPairingLocked ? "Too many attempts. End the session to get a new code."
            : session.IsPaired ? "●  Connected" : "Waiting for a laptop or phone to connect…");
        bool hasNewGames = false;
        while (session.TryReadResult(out GameImportResult result))
        {
            ShowResult(result);
            hasNewGames |= result.Status == GameImportStatus.Added;
        }

        if (hasNewGames)
        {
            RefreshLibrary();
            if (_library.Visible && !_pairingPrompt.Visible)
                FocusLibrary();
        }
    }

    public override void _ExitTree()
    {
        _session?.Dispose();
        _core?.Dispose();
    }

    private void BuildLibrary()
    {
        var heading = Stack(5);
        heading.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
        heading.AddChild(Text("LIBRARY", 13, bold: true));
        heading.AddChild(new ColorRect { Color = _ink, CustomMinimumSize = new Vector2(0, 2) });
        _library.AddChild(Bar(heading, footer: false, verticalPadding: 16));

        _empty = new CenterContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        _library.AddChild(_empty);
        var empty = Stack(16);
        _empty.AddChild(empty);
        var title = Text("No games yet", 37, bold: true);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        empty.AddChild(title);
        var subtitle = Text("Add game files from a laptop or phone on the same network.", 17, _quiet);
        subtitle.HorizontalAlignment = HorizontalAlignment.Center;
        empty.AddChild(subtitle);
        _emptyAdd = Action("Ⓨ  Add games", OpenAddGames, 20, 205, 54);
        _emptyAdd.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
        empty.AddChild(_emptyAdd);

        _playError = Text(string.Empty, 16);
        var errorBanner = Inset(48, 8);
        errorBanner.AddChild(_playError);
        errorBanner.Hide();
        _library.AddChild(errorBanner);

        _owned = Inset(43, 0);
        _owned.SizeFlagsVertical = SizeFlags.ExpandFill;
        _library.AddChild(_owned);
        var scroll = Scroll();
        scroll.FollowFocus = true;
        scroll.VerticalScrollMode = ScrollContainer.ScrollMode.ShowNever;
        _owned.AddChild(scroll);
        // Give the scroll area enough padding to show the focus border on its edges.
        var inset = Inset(5, 16);
        inset.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(inset);
        var content = Stack(22);
        inset.AddChild(content);

        _recentSection = Stack(10);
        _recentSection.AddChild(Text("RECENTLY PLAYED", 13, _quiet));
        _recent = new HBoxContainer { Name = "RecentGames" };
        _recent.AddThemeConstantOverride("separation", CardGap);
        _recentSection.AddChild(_recent);
        var recentDetail = new HBoxContainer();
        recentDetail.AddThemeConstantOverride("separation", CardGap);
        _recentTitle = Text(string.Empty, 16, bold: true);
        _recentTitle.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _recentTime = Text(string.Empty, 13, _quiet);
        _recentTime.VerticalAlignment = VerticalAlignment.Center;
        recentDetail.AddChild(_recentTitle);
        recentDetail.AddChild(_recentTime);
        _recentSection.AddChild(recentDetail);
        content.AddChild(_recentSection);

        var all = Stack(10);
        _gameCount = Text(string.Empty, 13, _quiet);
        all.AddChild(_gameCount);
        _games = new GridContainer { Name = "AllGames", Columns = GridColumns };
        _games.AddThemeConstantOverride("h_separation", CardGap);
        _games.AddThemeConstantOverride("v_separation", CardGap);
        all.AddChild(_games);
        content.AddChild(all);

        var footer = new HBoxContainer();
        footer.AddThemeConstantOverride("separation", 24);
        _receiving = Text(string.Empty, 12, _quiet);
        _receiving.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _receiving.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _receiving.VerticalAlignment = VerticalAlignment.Center;
        footer.AddChild(_receiving);
        var add = Action("Ⓨ  ADD GAMES", OpenAddGames, 12, 0, 24);
        add.Flat = true;
        add.FocusMode = FocusModeEnum.None;
        footer.AddChild(add);
        _acceptHint = Text(string.Empty, 12, _quiet);
        _acceptHint.VerticalAlignment = VerticalAlignment.Center;
        footer.AddChild(_acceptHint);
        _library.AddChild(Bar(footer, footer: true, verticalPadding: 8));
    }

    private void BuildAddGames()
    {
        var margin = Inset(48, 30);
        margin.SizeFlagsVertical = SizeFlags.ExpandFill;
        _add.AddChild(margin);
        var columns = new HBoxContainer();
        columns.AddThemeConstantOverride("separation", 64);
        margin.AddChild(columns);
        var steps = Stack(19);
        steps.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        steps.SizeFlagsStretchRatio = 1.1f;
        columns.AddChild(steps);
        steps.AddChild(Text("Add games", 38, bold: true));

        _address = Text(string.Empty, 27, bold: true);
        steps.AddChild(Step("1", "On a laptop or phone on the same network, open", Box(_address, 14, 9)));
        _code = Text(string.Empty, 36, bold: true);
        steps.AddChild(Step("2", "Enter this code", Box(_code, 14, 7)));
        steps.AddChild(Step("3", "Drop game files onto the page"));
        _connection = Text(string.Empty, 16, _quiet);
        _connection.AutowrapMode = TextServer.AutowrapMode.WordSmart;

        var actions = new HBoxContainer();
        actions.AddThemeConstantOverride("separation", 18);
        _close = Action("Close", CloseAddGames, 16, 88, 40);
        _end = Action("End session", EndSession, 16, 132, 40);
        actions.AddChild(_close);
        actions.AddChild(_end);
        _close.FocusNeighborRight = _close.GetPathTo(_end);
        _end.FocusNeighborLeft = _end.GetPathTo(_close);
        var status = Inset(54, 0);
        var statusItems = Stack(14);
        statusItems.AddChild(_connection);
        statusItems.AddChild(actions);
        _autoStart = new CheckButton { Text = "Start automatically" };
        _autoStart.AddThemeColorOverride("font_color", _ink);
        _autoStart.AddThemeColorOverride("font_hover_color", _ink);
        _autoStart.AddThemeColorOverride("font_pressed_color", _ink);
        _autoStart.AddThemeStyleboxOverride("focus", Theme.GetStylebox("focus", "Button"));
        _autoStart.Toggled += SetAddGamesAutoStart;
        statusItems.AddChild(_autoStart);
        _autoStartHint = Text(AutoStartHint, 15, _quiet);
        _autoStartHint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        statusItems.AddChild(_autoStartHint);
        status.AddChild(statusItems);
        steps.AddChild(status);

        var received = Stack(10);
        received.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        columns.AddChild(received);
        received.AddChild(Text("RECEIVED", 14, _quiet));
        var scroll = Scroll();
        received.AddChild(scroll);
        _results = Stack(8);
        _results.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(_results);
        _summary = Text(string.Empty, 16, _quiet);
        received.AddChild(_summary);

        var hint = Text("B   BACK     A   SELECT", 13, _quiet);
        hint.HorizontalAlignment = HorizontalAlignment.Right;
        _add.AddChild(Bar(hint, footer: true));
        ResetResults();
    }

    private void OpenAddGames()
    {
        _library.Hide();
        _add.Show();
        _close.GrabFocus();
        if (_session is { } session)
            session.SetPairingOpen(true);
        else
            StartAddGames(pairingOpen: true);
    }

    private const string AutoStartHint = "Receive games whenever Arcadary is running, without opening this screen.";

    private void SetAddGamesAutoStart(bool enabled)
    {
        try { _core.StartAddGamesAutomatically = enabled; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _autoStart.SetPressedNoSignal(!enabled);
            _autoStartHint.Text = "Could not save the automatic start setting.";
            GD.PushWarning(error.Message);
            return;
        }
        _autoStartHint.Text = AutoStartHint;
        if (enabled && _session is null)
            StartAddGames(pairingOpen: true);
    }

    private void StartAddGames(bool pairingOpen)
    {
        ResetResults();
        try
        {
            var session = LanGameImportSession.Start(ImportGame, pairingOpen);
            _session = session;
            _address.Text = "Finding address…";
            _code.Text = $"{session.Code[..3]}   {session.Code[3..]}";
            _connection.Text = "Waiting for a laptop or phone to connect…";
            _receiving.Text = string.Empty;
            _end.Disabled = false;
            _ = ShowAddressAsync(session);
        }
        catch (Exception exception) when (exception is HttpListenerException or InvalidOperationException or
            NetworkInformationException or System.Net.Sockets.SocketException)
        {
            _address.Text = "Unavailable";
            _code.Text = "—";
            _connection.Text = "Could not start Add games. Check your local network and try again.";
            _end.Disabled = true;
        }
    }

    private async Task ShowAddressAsync(LanGameImportSession session)
    {
        var address = await session.Address;
        if (!IsInsideTree() || _session != session)
            return;
        _address.Text = address.GetLeftPart(UriPartial.Authority);
        _promptAddress.Text = _address.Text;
        _receiving.Text = $"Receiving games at {_address.Text}";
    }

    private GameImportResult ImportGame(Stream content, string fileName)
    {
        var library = _core.ListGames();
        var identity = _core.Import(content, fileName);
        var existing = library.FirstOrDefault(game => game.FileSha1 == identity.FileSha1);
        if (existing is not null)
            return new GameImportResult(existing.Title, GameImportStatus.AlreadyInLibrary, "NES");
        string title = _core.ListGames().FirstOrDefault(game => game.FileSha1 == identity.FileSha1)?.Title
            ?? Path.GetFileNameWithoutExtension(fileName);
        return new GameImportResult(title, GameImportStatus.Added, "NES");
    }

    private void CloseAddGames()
    {
        _session?.SetPairingOpen(false);
        _add.Hide();
        _library.Show();
        FocusLibrary();
    }

    private void EndSession()
    {
        _session?.Dispose();
        _session = null;
        _receiving.Text = string.Empty;
        RefreshLibrary();
        CloseAddGames();
    }

    private void RefreshLibrary()
    {
        var library = _core.ListGames();
        _empty.Visible = library.Count == 0;
        _owned.Visible = library.Count != 0;
        _acceptHint.Text = _empty.Visible ? "Ⓐ  ADD GAMES" : "Ⓐ  PLAY";
        _gameCount.Text = $"ALL GAMES ({library.Count})";
        Clear(_games);
        foreach (var game in library)
        {
            var tile = AddTile(_games, game, GridCardWidth, 276, 16);
            tile.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        }
        // Keep a partial first row the same width as a full row.
        for (int column = library.Count; column < GridColumns; column++)
        {
            _games.AddChild(new Control
            {
                CustomMinimumSize = new Vector2(GridCardWidth, 0),
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                MouseFilter = MouseFilterEnum.Ignore,
            });
        }

        var recent = library.Where(game => game.LastPlayed.HasValue)
            .OrderByDescending(game => game.LastPlayed).Take(GridColumns).ToArray();
        _recentSection.Visible = recent.Length != 0;
        Clear(_recent);
        for (int index = 0; index < recent.Length; index++)
        {
            bool featured = index == 0;
            var game = recent[index];
            var tile = AddTile(_recent, game, featured ? 432 : 134, 208, featured ? 21 : 15);
            tile.FocusEntered += () => ShowRecentDetail(game);
        }
        if (recent.Length != 0)
            ShowRecentDetail(recent[0]);
    }

    private Button AddTile(Container parent, NesLibraryGame game, int width, int height, int fontSize)
    {
        var tile = Action(game.Title, () => Play(game), fontSize, width, height);
        tile.Name = $"Game_{game.FileSha1}";
        tile.TooltipText = game.Title;
        tile.AccessibilityDescription = "Unverified";
        tile.ClipText = true;
        tile.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        var fill = Surface(new Color("#dddddd"), 0);
        fill.ContentMarginLeft = 8;
        fill.ContentMarginRight = 8;
        tile.AddThemeStyleboxOverride("normal", fill);
        tile.AddThemeStyleboxOverride("hover", fill);
        tile.AddThemeStyleboxOverride("pressed", fill);
        foreach (var state in new[] { "font_color", "font_hover_color", "font_focus_color", "font_pressed_color" })
            tile.AddThemeColorOverride(state, new Color("#595959"));

        tile.Draw += () =>
        {
            var topLeft = new Vector2(0.5f, 0.5f);
            var topRight = new Vector2(tile.Size.X - 0.5f, 0.5f);
            var bottomLeft = new Vector2(0.5f, tile.Size.Y - 0.5f);
            var bottomRight = tile.Size - topLeft;
            tile.DrawDashedLine(topLeft, topRight, _outline, 1, 1);
            tile.DrawDashedLine(topRight, bottomRight, _outline, 1, 1);
            tile.DrawDashedLine(bottomRight, bottomLeft, _outline, 1, 1);
            tile.DrawDashedLine(bottomLeft, topLeft, _outline, 1, 1);
        };

        parent.AddChild(tile);
        tile.FocusEntered += () => _libraryFocus = _owned.GetPathTo(tile);
        return tile;
    }

    private void ShowRecentDetail(NesLibraryGame game)
    {
        _recentTitle.Text = game.Title;
        float titleWidth = _bold.GetStringSize(game.Title, fontSize: _recentTitle.GetThemeFontSize("font_size")).X;
        _recentTitle.CustomMinimumSize = new Vector2(Math.Min(titleWidth + 1, 430), 0);
        int days = (DateTimeOffset.Now.Date - game.LastPlayed!.Value.LocalDateTime.Date).Days;
        _recentTime.Text = days switch
        {
            <= 0 => "Last played today",
            1 => "Last played yesterday",
            _ => $"Last played {days} days ago",
        };
    }

    private void Play(NesLibraryGame game)
    {
        ShowPlayError(null);
        var directory = Path.GetDirectoryName(OS.GetExecutablePath())!;
        var mesen = Path.Combine(directory, "mesen_libretro.so");
        try
        {
            _library.Hide();
            _playback.Open(_core.Start(mesen, game.FileSha1), game.Title, game.FileSha1);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or
            UnauthorizedAccessException or InvalidOperationException or DllNotFoundException or
            EntryPointNotFoundException or BadImageFormatException)
        {
            GD.PushWarning(error.ToString());
            _library.Show();
            ShowPlayError("Could not start this game.");
            FocusLibrary();
        }
    }

    private void RecordPlay(string fileSha1)
    {
        try { _core.RecordPlay(fileSha1); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            GD.PushWarning(error.ToString());
        }
    }

    private void ReturnFromGame(string? error)
    {
        RefreshLibrary();
        _library.Show();
        ShowPlayError(error);
        FocusLibrary();
    }

    private void ShowPlayError(string? error)
    {
        _playError.Text = error ?? string.Empty;
        _playError.GetParent<MarginContainer>().Visible = error is not null;
    }

    private void FocusLibrary()
    {
        if (_empty.Visible)
        {
            _emptyAdd.GrabFocus();
            return;
        }

        var previous = _libraryFocus is { } path ? _owned.GetNodeOrNull<Button>(path) : null;
        var first = _recent.GetChildCount() > 0 ? _recent.GetChild<Button>(0) : _games.GetChild<Button>(0);
        (previous ?? first).GrabFocus();
    }

    private void ResetResults()
    {
        Clear(_results);
        _added = _unsupported = _duplicate = 0;
        _summary.Text = string.Empty;
        var hint = Text("Nothing yet. Files appear here as they arrive.", 17, _quiet);
        hint.HorizontalAlignment = HorizontalAlignment.Center;
        hint.VerticalAlignment = VerticalAlignment.Center;
        hint.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        hint.CustomMinimumSize = new Vector2(0, 145);
        _results.AddChild(Box(hint, 14, 5));
    }

    private void ShowResult(GameImportResult result)
    {
        if (_added + _unsupported + _duplicate == 0)
            Clear(_results);
        string outcome;
        switch (result.Status)
        {
            case GameImportStatus.Added:
                _added++;
                outcome = "Added · Unverified";
                break;
            case GameImportStatus.AlreadyInLibrary:
                _duplicate++;
                outcome = "Already in the library";
                break;
            default:
                _unsupported++;
                outcome = "Not supported";
                break;
        }

        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 12);
        var file = Stack(1);
        file.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var title = Text(result.Title, 17, bold: true);
        title.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        file.AddChild(title);
        var detail = Text(result.Detail, 13, _quiet);
        detail.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        file.AddChild(detail);
        row.AddChild(file);
        var badge = Text(outcome, 14, _quiet);
        badge.VerticalAlignment = VerticalAlignment.Center;
        row.AddChild(badge);
        _results.AddChild(Box(row, 12, 9));
        var counts = new List<string>();
        if (_added != 0) counts.Add(_added == 1 ? "1 game added" : $"{_added} games added");
        if (_unsupported != 0) counts.Add($"{_unsupported} not supported");
        if (_duplicate != 0) counts.Add($"{_duplicate} already there");
        _summary.Text = string.Join(", ", counts);
    }

    private VBoxContainer Screen()
    {
        var screen = Stack(0);
        AddChild(screen);
        screen.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        return screen;
    }

    private HBoxContainer Step(string number, string instruction, Control? detail = null)
    {
        var row = new HBoxContainer();
        row.AddThemeConstantOverride("separation", 18);
        var badge = Text(number, 16, _quiet, bold: true);
        badge.HorizontalAlignment = HorizontalAlignment.Center;
        badge.VerticalAlignment = VerticalAlignment.Center;
        var ring = Box(badge, 1, 1);
        ring.CustomMinimumSize = new Vector2(36, 36);
        ring.SizeFlagsVertical = SizeFlags.ShrinkBegin;
        StyleBoxFlat circle = Surface(_surface);
        circle.SetCornerRadiusAll(18);
        ring.AddThemeStyleboxOverride("panel", circle);
        row.AddChild(ring);
        var content = Stack(6);
        content.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        var title = Text(instruction, 17);
        title.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        content.AddChild(title);
        if (detail is not null)
            content.AddChild(detail);
        row.AddChild(content);
        return row;
    }

    private PanelContainer Bar(Control contents, bool footer, int? verticalPadding = null)
    {
        var bar = new PanelContainer();
        var style = Surface(footer ? new Color("#dadada") : _surface, 0);
        style.BorderColor = new Color("#adadad");
        style.BorderWidthTop = footer ? 1 : 0;
        style.BorderWidthBottom = footer ? 0 : 1;
        bar.AddThemeStyleboxOverride("panel", style);
        var padding = Inset(48, verticalPadding ?? (footer ? 12 : 20));
        padding.AddChild(contents);
        bar.AddChild(padding);
        return bar;
    }

    private PanelContainer Box(Control child, int horizontal, int vertical)
    {
        var box = new PanelContainer();
        box.AddThemeStyleboxOverride("panel", Surface(new Color("#efefef")));
        var padding = Inset(horizontal, vertical);
        padding.AddChild(child);
        box.AddChild(padding);
        return box;
    }

    private Button Action(string label, System.Action pressed, int size, int width, int height)
    {
        var button = new Button { Text = label, CustomMinimumSize = new Vector2(width, height) };
        button.AddThemeFontSizeOverride("font_size", size);
        button.Pressed += pressed;
        return button;
    }

    private Theme CreateTheme()
    {
        var theme = new Theme();
        theme.SetColor("font_color", "Label", _ink);
        theme.SetFont("font", "Button", _bold);
        foreach (var state in new[] { "font_color", "font_hover_color", "font_focus_color", "font_pressed_color" })
            theme.SetColor(state, "Button", _ink);
        theme.SetColor("font_disabled_color", "Button", _quiet);
        theme.SetStylebox("normal", "Button", Surface(new Color("#eeeeee")));
        theme.SetStylebox("hover", "Button", Surface(new Color("#d3d3d3")));
        theme.SetStylebox("pressed", "Button", Surface(new Color("#bababa")));
        theme.SetStylebox("disabled", "Button", Surface(_surface));
        var focus = Surface(Colors.Transparent, 3);
        focus.BorderColor = new Color("#2678ff");
        focus.SetExpandMarginAll(5);
        theme.SetStylebox("focus", "Button", focus);
        return theme;
    }

    private StyleBoxFlat Surface(Color fill, int border = 1)
    {
        var style = new StyleBoxFlat { BgColor = fill, BorderColor = _outline };
        style.SetBorderWidthAll(border);
        return style;
    }

    private Label Text(string value, int size, Color? color = null, bool bold = false)
    {
        var label = new Label { Text = value };
        label.AddThemeFontSizeOverride("font_size", size);
        if (color is { } custom)
            label.AddThemeColorOverride("font_color", custom);
        if (bold)
            label.AddThemeFontOverride("font", _bold);
        return label;
    }

    private static VBoxContainer Stack(int separation)
    {
        var stack = new VBoxContainer();
        stack.AddThemeConstantOverride("separation", separation);
        return stack;
    }

    private static ScrollContainer Scroll() => new()
    {
        SizeFlagsVertical = SizeFlags.ExpandFill,
        HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled,
    };

    private static MarginContainer Inset(int horizontal, int vertical)
    {
        var margin = new MarginContainer();
        margin.AddThemeConstantOverride("margin_left", horizontal);
        margin.AddThemeConstantOverride("margin_right", horizontal);
        margin.AddThemeConstantOverride("margin_top", vertical);
        margin.AddThemeConstantOverride("margin_bottom", vertical);
        return margin;
    }

    private static void Clear(Container parent)
    {
        foreach (var child in parent.GetChildren())
        {
            parent.RemoveChild(child);
            child.QueueFree();
        }
    }

    private static void SetText(Label label, string value)
    {
        if (label.Text != value)
            label.Text = value;
    }
}
