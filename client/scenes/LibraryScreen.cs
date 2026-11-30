using System.Net;
using System.Net.NetworkInformation;
using System.Runtime.InteropServices;
using System.Text;
using Godot;
using Arcadary.Core;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

public partial class LibraryScreen : Control
{
    private const int GridColumns = 6;
    private const int CardGap = 16;
    private const int GridCardWidth = 184;
    private const string TileRankName = "AllTimeRank";

    private readonly Color _ink = new("#151515");
    private readonly Color _quiet = new("#626262");
    private readonly Color _outline = new("#858585");
    private NesPlayback _playback = null!;
    private GamePageScreen _gamePage = null!;
    private SettingsScreen _settings = null!;
    private Label _playError = null!;
    private NesCore _core = null!;
    private LanGameImportSession? _session;
    private VBoxContainer _library = null!;
    private VBoxContainer _add = null!;
    private VBoxContainer _results = null!;
    private CenterContainer _empty = null!;
    private MarginContainer _owned = null!;
    private ScrollContainer _libraryScroll = null!;
    private VBoxContainer _recentSection = null!;
    private HBoxContainer _recent = null!;
    private Label _recentTitle = null!;
    private Label _recentTime = null!;
    private Label _gameCount = null!;
    private Label _acceptHint = null!;
    private Control _acceptHintGroup = null!;
    private Control _libraryFooter = null!;
    private NodePath? _libraryFocus;
    private int _libraryScrollBeforeDetails;
    private GridContainer _games = null!;
    private Button _emptyAdd = null!;
    private Button _close = null!;
    private Button _end = null!;
    private Label _address = null!;
    private Label _code = null!;
    private Label _connection = null!;
    private Label _receiving = null!;
    private Label _summary = null!;
    private int _added, _unsupported, _duplicate;
    private VBoxContainer _catalogPrompt = null!;
    private Label _catalogError = null!;
    private Button _catalogEnable = null!, _catalogDisable = null!;
    private bool _savingCatalogChoice;
    private Task<bool>? _libraryCatalogRefresh;
    private Task _libraryScrollRestore = Task.CompletedTask;
    private (Container Shelf, string FileSha1)? _libraryFocusCopy;
    private IReadOnlyList<NesGameDetails> _listedGames = [];
    private bool _libraryUnavailable;
    private PosixSignalRegistration? _terminationSignal;
    private volatile bool _quitRequested;

    public override void _Ready()
    {
        if (OperatingSystem.IsLinux())
        {
            _terminationSignal = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
            {
                context.Cancel = true;
                // Let Godot tear down playback and flush battery RAM on the session thread.
                _quitRequested = true;
            });
        }

        var argument = OS.GetCmdlineUserArgs().FirstOrDefault(value => value.StartsWith("--data=", StringComparison.Ordinal));
        var data = argument is null ? ProjectSettings.GlobalizePath("user://") : argument[7..];
        _core = new NesCore(data);
        Theme = CreateTheme();

        var background = new ColorRect { Color = SurfaceColor, MouseFilter = MouseFilterEnum.Ignore };
        AddChild(background);
        background.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _library = Screen();
        _library.VisibilityChanged += OnLibraryVisibilityChanged;
        _add = Screen();
        BuildLibrary();
        BuildAddGames();
        _add.Hide();
        BuildCatalogPrompt();
        _settings = new SettingsScreen(_core, ShowLibrary) { Name = "SettingsScreen" };
        _settings.Hide();
        AddChild(_settings);
        _settings.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _gamePage = new GamePageScreen(_core, Play, CloseGamePage);
        _gamePage.Hide();
        AddChild(_gamePage);
        _gamePage.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _playback = new NesPlayback();
        _playback.Hide();
        AddChild(_playback);
        _playback.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _playback.Closed += ReturnFromGame;
        _playback.Started += RecordPlay;
        BuildPairingPrompt();
        _pairingPrompt.VisibilityChanged += () => _heldLibraryDirection = null;
        Input.JoyConnectionChanged += OnLibraryJoyConnectionChanged;
        if (!RefreshLibrary())
            return;
        try
        {
            if (_core.StartAddGamesAutomatically)
                StartAddGames(pairingOpen: false);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            GD.PushWarning(error.Message);
        }
        if (_core.CatalogConsent is null)
            OpenCatalogPrompt();
        else
            FocusLibrary();
    }

    public override void _Input(InputEvent input)
    {
        if (HandleLibraryDirection(input))
        {
            GetViewport().SetInputAsHandled();
            return;
        }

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

        if ((_gamePage.Visible && _gamePage.HandleInput(input)) || (_settings.Visible && _settings.HandleInput(input)))
        {
            GetViewport().SetInputAsHandled();
            return;
        }

        if (_library.Visible && HandleBestTabInput(input))
        {
            GetViewport().SetInputAsHandled();
            return;
        }

        // Godot's built-in accept action is not used for gamepad A on this screen.
        if (input is InputEventJoypadButton { ButtonIndex: JoyButton.A, Pressed: true } &&
            GetViewport().GuiGetFocusOwner() is Button { Disabled: false } focused)
        {
            GetViewport().SetInputAsHandled();
            focused.EmitSignal(Button.SignalName.Pressed);
        }
        else if (_library.Visible && !_bestSelected && IsShortcut(input, JoyButton.Y, Key.Y))
        {
            GetViewport().SetInputAsHandled();
            OpenAddGames();
        }
        else if (_library.Visible && IsShortcut(input, JoyButton.Start, Key.F1))
        {
            GetViewport().SetInputAsHandled();
            OpenSettings();
        }
        else if (_catalogPrompt.Visible && IsShortcut(input, JoyButton.B, Key.Escape))
        {
            // The first-start choice has no Back: swallow B until the player answers.
            GetViewport().SetInputAsHandled();
        }
        else if (_add.Visible && IsShortcut(input, JoyButton.B, Key.Escape))
        {
            GetViewport().SetInputAsHandled();
            CloseAddGames();
        }
    }

    public override void _Process(double delta)
    {
        RepeatLibraryDirection(delta);
        if (_quitRequested)
        {
            GetTree().Quit();
            return;
        }

        if (_libraryCatalogRefresh is { IsCompleted: true } refresh && _libraryScrollRestore.IsCompleted)
        {
            _libraryCatalogRefresh = null;
            if (refresh.IsCompletedSuccessfully && refresh.Result)
                RefreshAfterCatalogLookup();
        }

        if (_session is not { } session)
            return;

        UpdatePairingPrompt(session);
        SetText(_connection, session.IsPairingLocked ? "Too many attempts. End the session to get a new code."
            : session.IsPaired ? "●  Connected" : "Waiting for a laptop or phone to connect…");
        bool libraryChanged = session.TakeLibraryChange();
        while (session.TryReadResult(out GameImportResult result))
        {
            ShowResult(result);
            libraryChanged |= result.Status == GameImportStatus.Added;
        }

        if (libraryChanged)
        {
            RefreshLibrary();
            if (_library.Visible && !_pairingPrompt.Visible)
                FocusLibrary();
        }
    }

    public override void _ExitTree()
    {
        Input.JoyConnectionChanged -= OnLibraryJoyConnectionChanged;
        _terminationSignal?.Dispose();
        _session?.Dispose();
        StopBestRefresh();
        _core?.Dispose();
    }

    private void BuildLibrary()
    {
        _library.AddChild(BuildLibraryTabs());

        var body = PageViewport();
        _library.AddChild(body);
        _empty = new CenterContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        body.AddChild(_empty);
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
        var errorBanner = Inset(PageSideInset, 8);
        errorBanner.AddChild(_playError);
        errorBanner.Hide();
        body.AddChild(errorBanner);

        const int focusGutter = 5;
        _owned = Inset(PageSideInset - focusGutter, 0);
        _owned.SizeFlagsVertical = SizeFlags.ExpandFill;
        body.AddChild(_owned);
        _libraryScroll = Scroll();
        _libraryScroll.FollowFocus = true;
        _libraryScroll.VerticalScrollMode = ScrollContainer.ScrollMode.ShowNever;
        _owned.AddChild(_libraryScroll);
        // Give the scroll area enough padding to show the focus border on its edges.
        var inset = Inset(focusGutter, 16);
        inset.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _libraryScroll.AddChild(inset);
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

        _libraryFooter = BuildLibraryFooter();
        _library.AddChild(_libraryFooter);
        BuildBestTab(body, focusGutter);
    }

    private Control BuildLibraryFooter()
    {
        var footer = Row(24);
        footer.AddChild(FooterHint("MENU", Text("SETTINGS", 12), round: false, OpenSettings));
        _receiving = Text(string.Empty, 12, _quiet);
        _receiving.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _receiving.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _receiving.VerticalAlignment = VerticalAlignment.Center;
        footer.AddChild(_receiving);
        footer.AddChild(FooterHint("Y", Text("ADD GAMES", 12), round: true, OpenAddGames));
        _acceptHint = Text(string.Empty, 12);
        _acceptHintGroup = FooterHint("A", _acceptHint, round: true);
        footer.AddChild(_acceptHintGroup);
        return Bar(footer, footer: true, verticalPadding: 8);
    }

    private Control FooterHint(string mark, Label action, bool round, System.Action? pressed = null)
    {
        var row = Row(round ? 8 : 24);
        row.MouseFilter = MouseFilterEnum.Ignore;
        row.CustomMinimumSize = new Vector2(0, 24);

        var glyph = Text(mark, 11, bold: true);
        glyph.HorizontalAlignment = HorizontalAlignment.Center;
        glyph.VerticalAlignment = VerticalAlignment.Center;
        var badgeStyle = Surface(new Color("#f2f2f2"));
        badgeStyle.BorderColor = new Color("#565656");
        badgeStyle.SetCornerRadiusAll(round ? 11 : 3);
        var badge = new PanelContainer
        {
            CustomMinimumSize = new Vector2(round ? 21 : 44, 21),
            MouseFilter = MouseFilterEnum.Ignore,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        badge.AddThemeStyleboxOverride("panel", badgeStyle);
        badge.AddChild(glyph);
        row.AddChild(badge);
        action.VerticalAlignment = VerticalAlignment.Center;
        row.AddChild(action);

        if (pressed is null)
            return row;

        // The whole hint responds to pointer input without entering controller focus.
        var hitArea = new Button { Flat = true, FocusMode = FocusModeEnum.None, AccessibilityName = action.Text };
        hitArea.Pressed += pressed;
        var wrapper = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore };
        wrapper.AddThemeStyleboxOverride("panel", new StyleBoxEmpty());
        wrapper.AddChild(hitArea);
        wrapper.AddChild(row);
        return wrapper;
    }

    private void OpenSettings()
    {
        _library.Hide();
        _settings.Open();
    }

    private void BuildCatalogPrompt()
    {
        _catalogPrompt = Screen();
        var center = new CenterContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        _catalogPrompt.AddChild(center);
        var content = Stack(16);
        content.CustomMinimumSize = new Vector2(520, 0);
        center.AddChild(Box(content, 30, 26));
        content.AddChild(Text("Look up game info?", 28, bold: true));
        var explanation = Paragraph("Arcadary sends a checksum of a game file to look up its details, releases and pictures. " +
            "You can change this choice in Settings.", 17, _quiet);
        content.AddChild(explanation);
        _catalogError = Text(string.Empty, 15, _quiet);
        content.AddChild(_catalogError);
        _catalogError.Hide();
        _catalogEnable = Action("Use the catalog", () => _ = SaveCatalogChoiceAsync(true), 17, 0, 44);
        _catalogDisable = Action("Keep game info local", () => _ = SaveCatalogChoiceAsync(false), 17, 0, 44);
        content.AddChild(_catalogEnable);
        content.AddChild(_catalogDisable);
        _catalogPrompt.Hide();
    }

    private void OpenCatalogPrompt()
    {
        _library.Hide();
        _catalogPrompt.Show();
        _catalogDisable.GrabFocus();
    }

    private void ShowLibrary()
    {
        RefreshLibrary();
        _library.Show();
        FocusLibrary();
    }

    private async Task SaveCatalogChoiceAsync(bool enabled)
    {
        if (_savingCatalogChoice)
            return;
        _savingCatalogChoice = true;
        _catalogEnable.Disabled = _catalogDisable.Disabled = true;
        try
        {
            await _core.SetCatalogConsentAsync(enabled);
            if (IsInsideTree())
            {
                _catalogPrompt.Hide();
                ShowLibrary();
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (IsInsideTree())
            {
                GD.PushWarning(error.ToString());
                _catalogError.Text = "Could not save your catalog choice.";
                _catalogError.Show();
            }
        }
        finally
        {
            _savingCatalogChoice = false;
            if (IsInsideTree())
            {
                _catalogEnable.Disabled = _catalogDisable.Disabled = false;
                if (_catalogPrompt.Visible)
                    (enabled ? _catalogEnable : _catalogDisable).GrabFocus();
            }
        }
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
        _connection = Paragraph(string.Empty, 16, _quiet);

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

    private void StartAddGames(bool pairingOpen)
    {
        ResetResults();
        try
        {
            var session = LanGameImportSession.Start(_core, GamePageScreen.SteamDeck, pairingOpen);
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

    private bool RefreshLibrary(bool refreshCatalog = true)
    {
        IReadOnlyList<NesGameDetails> library;
        try { library = _core.ListLibraryGames(GamePageScreen.SteamDeck); }
        catch (LibraryPathRedirectedException refusal)
        {
            _libraryUnavailable = true;
            _listedGames = [];
            ShowLibraryTabContent();
            _acceptHintGroup.Hide();
            ShowPlayError(refusal.Message);
            return false;
        }
        if (_libraryUnavailable)
            ShowPlayError(null);
        _libraryUnavailable = false;
        if (refreshCatalog)
        {
            var catalogRefresh = _core.RefreshLibraryCatalogAsync(library.SelectMany(NesCore.OwnedFiles).ToArray());
            _libraryCatalogRefresh = _core.CatalogConsent is true && library.Count > 0 ? catalogRefresh : null;
        }
        _acceptHint.Text = library.Count == 0 ? "ADD GAMES" : "OPEN GAME";
        _acceptHintGroup.Show();
        _gameCount.Text = $"ALL GAMES ({library.Count})";
        _listedGames = library;
        Clear(_games);
        foreach (var game in library.OrderBy(game => game.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(TileName, StringComparer.Ordinal))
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
            .OrderByDescending(game => game.LastPlayed).ThenBy(TileName, StringComparer.Ordinal)
            .Take(GridColumns).ToArray();
        _recentSection.Visible = recent.Length != 0;
        Clear(_recent);
        for (int index = 0; index < recent.Length; index++)
        {
            bool featured = index == 0;
            var game = recent[index];
            var tile = AddTile(_recent, game, featured ? 432 : 134, 208, featured ? 21 : 15, featured);
            tile.FocusEntered += () => ShowRecentDetail(game);
        }
        if (recent.Length != 0)
            ShowRecentDetail(recent[0]);
        ShowLibraryTabContent();
        return true;
    }

    private static string TileName(NesGameDetails game) => game.GameId is { } id
        ? $"Game_Catalog_{Convert.ToHexString(Encoding.UTF8.GetBytes(id))}"
        : $"Game_{game.Default.LocalGame!.FileSha1}";

    private Button AddTile(Container parent, NesGameDetails game, int width, int height, int fontSize, bool featured = false)
    {
        var file = game.Default.LocalGame!;
        string tileName = TileName(game);
        var tile = Action(game.Title, () => OpenGamePage(file), fontSize, width, height);
        tile.Name = tileName;
        tile.TooltipText = game.Title;
        tile.AccessibilityName = game.Title;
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

        ImageTexture? cover = null;
        if (game.Catalog?.LibraryPicture?.Url is { } url && _core.GetCachedScreenshotPath(url) is { } path)
        {
            using var image = Image.LoadFromFile(path);
            cover = ArtworkTexture(image);
        }

        if (cover is not null)
        {
            var artwork = Artwork();
            if (!featured && cover.GetWidth() < cover.GetHeight())
                artwork.StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered;
            artwork.Texture = cover;
            tile.AddChild(artwork);
            artwork.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            tile.Text = string.Empty;
        }
        else
        {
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
        }
        if (game.AllTimeRank is { } rank)
            AddTileRank(tile, rank.Rank);

        parent.AddChild(tile);
        tile.FocusEntered += () =>
        {
            _libraryFocus = _owned.GetPathTo(tile);
            _libraryFocusCopy = (parent, file.FileSha1);
            // FollowFocus reveals the tile but can leave its heading above the viewport.
            if (parent == _recent || (parent == _games && !_recentSection.Visible && tile.GetIndex() < GridColumns))
                RevealScrollStart(_libraryScroll);
        };
        return tile;
    }

    private void ShowRecentDetail(NesGameDetails game)
    {
        _recentTitle.Text = game.Title;
        float titleWidth = BoldFont.GetStringSize(game.Title, fontSize: _recentTitle.GetThemeFontSize("font_size")).X;
        _recentTitle.CustomMinimumSize = new Vector2(Math.Min(titleWidth + 1, 430), 0);
        int days = (DateTimeOffset.Now.Date - game.LastPlayed!.Value.LocalDateTime.Date).Days;
        _recentTime.Text = days switch
        {
            <= 0 => "Last played today",
            1 => "Last played yesterday",
            _ => $"Last played {days} days ago",
        };
    }

    private void OpenGamePage(NesLibraryGame game)
    {
        _libraryScrollBeforeDetails = _libraryScroll.ScrollVertical;
        ShowPlayError(null);
        _library.Hide();
        _gamePage.Open(game, _core.CatalogConsent is true);
    }

    private void CloseGamePage()
    {
        _gamePage.Close();
        RefreshLibrary();
        _library.Show();
        FocusLibrary(_libraryScrollBeforeDetails);
    }

    private void Play(NesLibraryGame game)
    {
        _gamePage.ShowError(null);
        var mesen = NativeLibraryPath.BesideExecutable("mesen_libretro.so");
        try
        {
            var session = _core.Start(mesen, game.FileSha1);
            _gamePage.Close();
            _playback.Open(session, game.Title, game.FileSha1);
        }
        catch (LibraryFileMissingException)
        {
            _gamePage.Close();
            ReturnFromGame("This game file was removed from the library.");
        }
        catch (LibraryPathRedirectedException refusal)
        {
            _gamePage.ShowError(refusal.Message);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or
            UnauthorizedAccessException or InvalidOperationException)
        {
            GD.PushWarning(error is MesenLoadException ? error.Message : "Could not start this game.");
            if (_gamePage.Visible)
                _gamePage.ShowError("Could not start this game.");
            else
                _playback.Close("Could not start this game.");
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
        if (RefreshLibrary())
            ShowPlayError(error);
        _library.Show();
        FocusLibrary();
    }

    private void ShowPlayError(string? error)
    {
        _playError.Text = error ?? string.Empty;
        _playError.GetParent<MarginContainer>().Visible = error is not null;
    }

    private void FocusLibrary(int? scrollVertical = null)
    {
        if (_bestSelected)
        {
            FocusBestTab();
            StartBestRefresh();
            return;
        }
        if (_empty.Visible)
        {
            _emptyAdd.GrabFocus();
            return;
        }
        if (!_owned.Visible)
            return;

        var previous = _libraryFocus is { } path ? _owned.GetNodeOrNull<Button>(path) : null;
        if (previous is null && _libraryFocusCopy is { } focus)
        {
            var game = _listedGames.FirstOrDefault(game => NesCore.OwnedFiles(game)
                .Any(file => file.FileSha1 == focus.FileSha1));
            if (game is not null)
                previous = focus.Shelf.GetNodeOrNull<Button>(TileName(game));
        }
        var first = _recent.GetChildCount() > 0 ? _recent.GetChild<Button>(0) : _games.GetChild<Button>(0);
        (previous ?? first).GrabFocus();
        if (previous is not null && scrollVertical is { } offset)
            _libraryScrollRestore = RestoreLibraryScroll(previous, offset);
    }

    private async Task RestoreLibraryScroll(Button tile, int offset)
    {
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (!GodotObject.IsInstanceValid(tile) || !tile.HasFocus())
            return;
        _libraryScroll.ScrollVertical = offset;

        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (GodotObject.IsInstanceValid(tile) && tile.HasFocus() &&
            !_libraryScroll.GetGlobalRect().Intersects(tile.GetGlobalRect()))
            _libraryScroll.EnsureControlVisible(tile);
    }

    private void RefreshAfterCatalogLookup()
    {
        var focused = GetViewport().GuiGetFocusOwner();
        bool restoreFocus = focused is not null && (_owned.IsAncestorOf(focused) || _bestRows.IsAncestorOf(focused));
        int scrollVertical = _libraryScroll.ScrollVertical;
        if (RefreshLibrary(refreshCatalog: false) && restoreFocus)
            FocusLibrary(scrollVertical);
    }

    private static void AddTileRank(Button? tile, int rank)
    {
        if (tile is null || tile.HasNode(TileRankName))
            return;
        var style = new StyleBoxFlat { BgColor = new Color("#f2f2f2"), BorderColor = new Color("#565656") };
        style.SetBorderWidthAll(1);
        style.SetCornerRadiusAll(3);
        var label = Text($"#{rank}", 11, new Color("#333333"), bold: true);
        label.AccessibilityName = $"All-time rank {rank}";
        var badge = Panel(label, style, 5, 0);
        badge.Name = TileRankName;
        badge.Position = new Vector2(7, 7);
        badge.MouseBehaviorRecursive = MouseBehaviorRecursiveEnum.Disabled;
        tile.AddChild(badge);
    }

    private void ResetResults()
    {
        Clear(_results);
        _added = _unsupported = _duplicate = 0;
        _summary.Text = string.Empty;
        var hint = Paragraph("Nothing yet. Files appear here as they arrive.", 17, _quiet);
        hint.HorizontalAlignment = HorizontalAlignment.Center;
        hint.VerticalAlignment = VerticalAlignment.Center;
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
        var title = Paragraph(result.Title, 17, bold: true);
        file.AddChild(title);
        var detail = Paragraph(result.Detail, 13, _quiet);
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
        StyleBoxFlat circle = Surface(SurfaceColor);
        circle.SetCornerRadiusAll(18);
        ring.AddThemeStyleboxOverride("panel", circle);
        row.AddChild(ring);
        var content = Stack(6);
        content.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        content.AddChild(Paragraph(instruction, 17));
        if (detail is not null)
            content.AddChild(detail);
        row.AddChild(content);
        return row;
    }

    private PanelContainer Box(Control child, int horizontal, int vertical) =>
        Panel(child, Surface(new Color("#efefef")), horizontal, vertical);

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
        theme.SetFont("font", "Button", BoldFont);
        foreach (var state in new[] { "font_color", "font_hover_color", "font_focus_color", "font_pressed_color" })
            theme.SetColor(state, "Button", _ink);
        theme.SetColor("font_disabled_color", "Button", _quiet);
        theme.SetStylebox("normal", "Button", Surface(new Color("#eeeeee")));
        theme.SetStylebox("hover", "Button", Surface(new Color("#d3d3d3")));
        theme.SetStylebox("pressed", "Button", Surface(new Color("#bababa")));
        theme.SetStylebox("disabled", "Button", Surface(SurfaceColor));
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

    private static void SetText(Label label, string value)
    {
        if (label.Text != value)
            label.Text = value;
    }
}
