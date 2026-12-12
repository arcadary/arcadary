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
    private const int GridCardHeight = 276;
    private const int RecentCardHeight = 208;
    private const int RecentCardWidth = (GridCardWidth * RecentCardHeight + GridCardHeight / 2) / GridCardHeight;
    private const int FeaturedCardWidth = GridColumns * GridCardWidth - (GridColumns - 1) * RecentCardWidth;
    private const string TileRankName = "AllTimeRank";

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
    private TileFocus? _libraryFocus, _favoritesFocus;
    private int _libraryScrollOffset, _favoritesScrollOffset;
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
    private bool _starting = true;
    private bool _libraryDirty;
    private bool _refreshCatalog;
    private Task<LibrarySnapshot>? _libraryRead;
    private Label _loadingLibrary = null!;
    private string? _featuredArtworkUrl;
    private Task<bool>? _featuredArtworkLoad;
    private Task _libraryScrollRestore = Task.CompletedTask;
    private IReadOnlyList<NesGameDetails> _listedGames = [];
    private readonly Dictionary<string, ImageTexture> _tileCovers = new(StringComparer.Ordinal);
    private bool _libraryUnavailable;
    private PosixSignalRegistration? _terminationSignal;
    private volatile bool _quitRequested;

    private sealed record TileFocus(Container Shelf, string Name, string FileSha1);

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

        var background = Backdrop();
        AddChild(background);
        background.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _library = Screen();
        _library.VisibilityChanged += OnLibraryVisibilityChanged;
        _add = Screen();
        BuildLibrary();
        BuildAddGames();
        _add.Hide();
        BuildCatalogPrompt();
        _settings = new SettingsScreen(_core, ShowLibrary, SetAutoCompressionPending) { Name = "SettingsScreen" };
        _settings.Hide();
        AddChild(_settings);
        _settings.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        ReadAutoCompressionPreference();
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
        _systemTriggers.Sync();
        Input.JoyConnectionChanged += OnLibraryJoyConnectionChanged;
        _loadingLibrary = Text("Loading library…", 22, QuietColor);
        _loadingLibrary.HorizontalAlignment = HorizontalAlignment.Center;
        _loadingLibrary.VerticalAlignment = VerticalAlignment.Center;
        AddChild(_loadingLibrary);
        _loadingLibrary.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _library.Hide();
        ShowLibrary();
    }

    private void FinishStartup()
    {
        _starting = false;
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
    }

    public override void _Input(InputEvent input)
    {
        ObserveCompressionInput(input);
        if (HandleLibraryDirection(input) || HandleLibrarySystemTrigger(input))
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

        if (_library.Visible && HandleLibraryTabInput(input))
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
        else if (_library.Visible && !BestSelected && IsShortcut(input, JoyButton.Y, Key.Y))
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
        if (BestSelected && _best.IsVisibleInTree())
            UpdateBestWindow();
        RepeatLibraryDirection(delta);
        if (_quitRequested)
        {
            GetTree().Quit();
            return;
        }

        UpdateAutoCompression();
        if (_session is { } session)
            UpdateSession(session);
        if ((_loadingLibrary.Visible || CanNavigateLibrary) && _libraryScrollRestore.IsCompleted)
            UpdateLibrary();
    }

    private void UpdateSession(LanGameImportSession session)
    {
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
            _gamePage.RefreshFavorite();
            RequestLibraryRefresh();
        }
    }

    private static bool FinishRefresh(ref Task<bool>? pending)
    {
        if (pending is not { IsCompleted: true } finished)
            return false;
        pending = null;
        return finished.IsCompletedSuccessfully && finished.Result;
    }

    public override void _ExitTree()
    {
        GetViewport().SizeChanged -= ResizeSystemPicker;
        Input.JoyConnectionChanged -= OnLibraryJoyConnectionChanged;
        _terminationSignal?.Dispose();
        _session?.Dispose();
        PauseAutoCompression();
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
        var subtitle = Text("Add game files from a laptop or phone on the same network.", 17, QuietColor);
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

        const int focusGutter = 24;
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
        _recentSection.AddChild(Text("RECENTLY PLAYED", 13, QuietColor));
        _recent = new HBoxContainer { Name = "RecentGames" };
        _recent.AddThemeConstantOverride("separation", CardGap);
        _recentSection.AddChild(_recent);
        var recentDetail = new HBoxContainer();
        recentDetail.AddThemeConstantOverride("separation", CardGap);
        _recentTitle = Text(string.Empty, 16, bold: true);
        _recentTitle.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _recentTime = Text(string.Empty, 13, QuietColor);
        _recentTime.VerticalAlignment = VerticalAlignment.Center;
        recentDetail.AddChild(_recentTitle);
        recentDetail.AddChild(_recentTime);
        _recentSection.AddChild(recentDetail);
        content.AddChild(_recentSection);

        var all = Stack(10);
        all.AddChild(BuildSystemPicker());
        _games = GamesGrid("AllGames");
        all.AddChild(_games);
        content.AddChild(all);

        _libraryFooter = BuildLibraryFooter();
        _library.AddChild(_libraryFooter);
        BuildFavoritesTab(body, focusGutter);
        BuildBestTab(body, focusGutter);
    }

    private Control BuildLibraryFooter()
    {
        var footer = Row(24);
        footer.AddChild(FooterHint("MENU", Text("SETTINGS", 12), OpenSettings));
        _receiving = Text(string.Empty, 12, QuietColor);
        _receiving.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _receiving.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _receiving.VerticalAlignment = VerticalAlignment.Center;
        footer.AddChild(_receiving);
        footer.AddChild(FooterHint("Y", Text("ADD GAMES", 12), OpenAddGames));
        _acceptHint = Text(string.Empty, 12);
        _acceptHintGroup = FooterHint("A", _acceptHint);
        footer.AddChild(_acceptHintGroup);
        return Bar(footer, footer: true, verticalPadding: 8);
    }

    private Control FooterHint(string mark, Label action, System.Action? pressed = null)
    {
        var row = Hint(mark, action);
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
        RememberLibraryScroll();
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
            "You can change this choice in Settings.", 17, QuietColor);
        content.AddChild(explanation);
        _catalogError = Text(string.Empty, 15, QuietColor);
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
        // Never expose the previous catalog after opting out or a removed game while reloading.
        _loadingLibrary.Show();
        RequestLibraryRefresh();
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
        _connection = Paragraph(string.Empty, 16, QuietColor);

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
        received.AddChild(Text("RECEIVED", 14, QuietColor));
        var scroll = Scroll();
        received.AddChild(scroll);
        _results = Stack(8);
        _results.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(_results);
        _summary = Text(string.Empty, 16, QuietColor);
        received.AddChild(_summary);

        _add.AddChild(HintBar(Hints(("B", "Back"), ("A", "Select"))));
        ResetResults();
    }

    private void OpenAddGames()
    {
        RememberLibraryScroll();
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
            var session = LanGameImportSession.Start(_core, DeviceBadge.IsDeck, pairingOpen);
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
        RequestLibraryRefresh();
        CloseAddGames();
    }

    private sealed record LibrarySnapshot(NesGameDetails[] Games, HashSet<NesGameDetails> Favorites);

    private static LibrarySnapshot ReadLibrary(NesCore core, bool steamDeck)
    {
        var games = core.ListLibraryGames(steamDeck).OrderBy(game => game.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(TileName, StringComparer.Ordinal).ToArray();
        try { return new(games, core.ListFavorites(games).ToHashSet()); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.TraceWarning(error.Message);
            return new(games, []);
        }
    }

    private void RequestLibraryRefresh()
    {
        _libraryDirty = true;
        _refreshCatalog = true;
    }

    // Only poll on the library screen. Coalesce notifications behind one read, and never
    // publish a stale snapshot after an import, removal or change of catalog consent.
    private void UpdateLibrary()
    {
        _libraryDirty |= FinishRefresh(ref _featuredArtworkLoad);
        _libraryDirty |= FinishRefresh(ref _libraryCatalogRefresh);
        if (_libraryRead is { IsCompleted: false })
            return;
        if (_libraryDirty)
        {
            _libraryDirty = false;
            var core = _core;
            bool steamDeck = DeviceBadge.IsDeck;
            _libraryRead = Task.Run(() => ReadLibrary(core, steamDeck));
            return;
        }
        if (_libraryRead is not { } read)
        {
            StartCatalogRefresh();
            return;
        }

        _libraryRead = null;
        RememberLibraryScroll();
        _loadingLibrary.Hide();
        _library.Show();
        if (read.Exception?.GetBaseException() is { } error)
        {
            GD.PushWarning(error.Message);
            _refreshCatalog = false;
            _libraryUnavailable = true;
            _listedGames = [];
            _favoriteEntries.Clear();
            ShowLibraryTabContent();
            ShowPlayError(error is LibraryPathRedirectedException ? error.Message : "Could not read the library.");
            return;
        }
        if (_libraryUnavailable)
            ShowPlayError(null);
        _libraryUnavailable = false;
        if (_starting)
        {
            FinishStartup();
            if (_catalogPrompt.Visible)
                return;
        }
        ApplyLibrary(read.Result);
    }

    private void StartCatalogRefresh()
    {
        // The core reuses the active task. Keep the request pending until it can see new imports.
        if (!_refreshCatalog || _libraryCatalogRefresh is not null)
            return;
        _refreshCatalog = false;
        if (_listedGames.Count > 0 && _core.CatalogConsent is true)
            _libraryCatalogRefresh = _core.RefreshLibraryCatalogAsync(_listedGames.SelectMany(NesCore.OwnedFiles).ToArray());
    }

    private void ApplyLibrary(LibrarySnapshot snapshot)
    {
        bool refreshCatalog = _refreshCatalog;
        _listedGames = snapshot.Games;
        StartCatalogRefresh();
        _favoriteEntries = snapshot.Favorites;
        UpdateSystemChoices(_listedGames);
        _favoritesCount.Text = $"FAVORITES ({_favoriteEntries.Count})";
        _tileCovers.Clear();
        BuildAllGames();

        var recent = _listedGames.Where(game => game.LastPlayed.HasValue)
            .OrderByDescending(game => game.LastPlayed).ThenBy(TileName, StringComparer.Ordinal)
            .Take(GridColumns).ToArray();
        _recentSection.Visible = recent.Length != 0;
        string? featuredArtwork = recent.FirstOrDefault()?.Catalog?.LandscapePicture?.Url;
        bool newFeaturedArtwork = _featuredArtworkUrl != featuredArtwork;
        if (newFeaturedArtwork)
        {
            _featuredArtworkUrl = featuredArtwork;
            _featuredArtworkLoad = null;
        }
        if (featuredArtwork is not null && _featuredArtworkLoad is null && (newFeaturedArtwork || refreshCatalog) &&
            _core.GetCachedScreenshotPath(featuredArtwork) is null)
            _featuredArtworkLoad = LoadFeaturedArtworkAsync(featuredArtwork);
        Clear(_recent);
        for (int index = 0; index < recent.Length; index++)
        {
            bool featured = index == 0;
            var game = recent[index];
            var tile = AddTile(_recent, game, featured ? FeaturedCardWidth : RecentCardWidth, RecentCardHeight,
                featured ? 21 : 15, featured ? featuredArtwork : null);
            tile.FocusEntered += () => ShowRecentDetail(game);
        }
        if (recent.Length != 0)
            ShowRecentDetail(recent[0]);
        ShowLibraryTabContent();
        if (!PickerFocused() && !_bestSystemPicker.HasFocus())
            FocusLibrary();
    }

    private static GridContainer GamesGrid(string name)
    {
        var grid = new GridContainer { Name = name, Columns = GridColumns };
        grid.AddThemeConstantOverride("h_separation", CardGap);
        grid.AddThemeConstantOverride("v_separation", CardGap);
        return grid;
    }

    private void BuildGameGrid(GridContainer grid, IReadOnlyList<NesGameDetails> games)
    {
        Clear(grid);
        foreach (var game in games)
            AddTile(grid, game, GridCardWidth, GridCardHeight, 16).SizeFlagsHorizontal = SizeFlags.ExpandFill;
        // Keep a partial first row the same width as a full row.
        for (int column = games.Count; column < GridColumns; column++)
        {
            grid.AddChild(new Control
            {
                CustomMinimumSize = new Vector2(GridCardWidth, 0),
                SizeFlagsHorizontal = SizeFlags.ExpandFill,
                MouseFilter = MouseFilterEnum.Ignore,
            });
        }
    }

    private static string TileName(NesGameDetails game) => game.GameId is { } id
        ? $"Game_Catalog_{Convert.ToHexString(Encoding.UTF8.GetBytes(id))}"
        : $"Game_{game.Default.LocalGame!.FileSha1}";

    private Button AddTile(Container parent, NesGameDetails game, int width, int height, int fontSize,
        string? preferredArtwork = null)
    {
        var release = game.Default;
        if (parent == _games && _systemFilter is { } system && release.LocalGame?.System != system)
            release = game.Releases.First(row => row.LocalGame?.System == system);
        var file = release.LocalGame!;
        string tileName = TileName(game);
        var tile = Action(game.Title, () => OpenGamePage(file), fontSize, width, height);
        tile.Name = tileName;
        tile.TooltipText = file.System == GameSystem.Nes ? game.Title : $"{game.Title} · {file.System.Label()}";
        tile.AccessibilityName = game.Title;
        string? status = release.DeviceResult?.Status;
        bool favorite = _favoriteEntries.Contains(game);
        tile.AccessibilityDescription = $"{(release.VerifiedCopy ? "Verified copy" : "Unverified copy")}. " +
            $"{DeviceBadge.Name}: {DeviceBadge.StatusText(status)}." + (favorite ? " Favorite." : string.Empty);
        tile.ClipText = true;
        tile.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        var fill = release.VerifiedCopy ? Surface(TileColor) : Surface(new Color("#161c24"), 0);
        fill.ContentMarginLeft = 8;
        fill.ContentMarginRight = 8;
        tile.AddThemeStyleboxOverride("normal", fill);
        tile.AddThemeStyleboxOverride("hover", fill);
        tile.AddThemeStyleboxOverride("pressed", fill);
        if (!release.VerifiedCopy)
            foreach (var state in new[] { "font_color", "font_hover_color", "font_focus_color", "font_pressed_color" })
                tile.AddThemeColorOverride(state, QuietColor);

        TextureRect? backlight = null;
        if ((TileCover(preferredArtwork) ?? TileCover(game.Catalog?.LibraryPictureFor(file.System)?.Url)) is { } cover)
        {
            backlight = TileArtwork(cover, glow: true);
            backlight.ShowBehindParent = true;
            backlight.Hide();
            tile.AddChild(backlight);
            backlight.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            const float bleed = 23;
            backlight.OffsetLeft = backlight.OffsetTop = -bleed;
            backlight.OffsetRight = backlight.OffsetBottom = bleed;
            tile.AddThemeStyleboxOverride("focus", FocusRing(4, glow: false));
            var artwork = TileArtwork(cover, glow: false);
            tile.AddChild(artwork);
            artwork.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
            tile.Text = string.Empty;
        }
        else if (!game.Default.VerifiedCopy)
            DashedOutline(tile, 1);
        if (game.AllTimeRank is { } rank)
            AddTileRank(tile, rank.Rank);
        if (favorite)
            AddFavoriteStar(tile);

        var badge = Panel(DeviceBadge.Pair(status), Surface(new Color(FooterColor, 0.82f), 0, 15), 6, 4);
        var corner = Inset(8, 8);
        badge.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
        badge.SizeFlagsVertical = SizeFlags.ShrinkEnd;
        corner.AddChild(badge);
        corner.MouseBehaviorRecursive = MouseBehaviorRecursiveEnum.Disabled;
        corner.Hide();
        tile.AddChild(corner);
        corner.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        parent.AddChild(tile);
        // Keep horizontal moves within the tile row when a nearby pill is closer.
        int index = tile.GetIndex();
        tile.FocusNeighborLeft = tile.FocusNeighborRight = tile.GetPathTo(tile);
        if (index % GridColumns != 0)
        {
            var previous = parent.GetChild<Button>(index - 1);
            previous.FocusNeighborRight = previous.GetPathTo(tile);
            tile.FocusNeighborLeft = tile.GetPathTo(previous);
        }
        tile.FocusEntered += () =>
        {
            backlight?.Show();
            corner.Show();
            var focus = new TileFocus(parent, tileName, file.FileSha1);
            if (parent == _favoritesGrid)
                _favoritesFocus = focus;
            else
                _libraryFocus = focus;
            // FollowFocus reveals the tile but can leave its heading above the viewport.
            if (parent == _favoritesGrid && tile.GetIndex() < GridColumns)
                RevealScrollStart(_favoritesScroll);
            else if (parent == _recent || (parent == _games && !_recentSection.Visible && tile.GetIndex() < GridColumns))
                RevealScrollStart(_libraryScroll);
        };
        tile.FocusExited += () =>
        {
            backlight?.Hide();
            corner.Hide();
        };
        return tile;
    }

    private ImageTexture? TileCover(string? url)
    {
        if (url is null)
            return null;
        if (_tileCovers.TryGetValue(url, out var cover))
            return cover;
        if (_core.GetCachedScreenshotPath(url) is not { } path)
            return null;

        using var image = Image.LoadFromFile(path);
        cover = ArtworkTexture(image);
        if (cover is not null)
            _tileCovers[url] = cover;
        return cover;
    }

    private async Task<bool> LoadFeaturedArtworkAsync(string url)
    {
        try { return await _core.GetScreenshotPathAsync(url) is not null; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException or
            InvalidDataException or OperationCanceledException or ArgumentException)
        {
            return false;
        }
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
        RememberLibraryScroll();
        ShowPlayError(null);
        _library.Hide();
        _gamePage.Open(game, _core.CatalogConsent is true);
    }

    private void CloseGamePage()
    {
        int offset = _bestScroll.ScrollVertical;
        bool changed = _gamePage.LibraryChanged;
        _gamePage.Close();
        if (changed)
        {
            ShowLibrary();
            return;
        }
        if (!BestSelected)
            RequestLibraryRefresh();
        _library.Show();
        FocusLibrary();
        if (BestSelected && GetViewport().GuiGetFocusOwner() is Button row && row.GetParent() == _bestRows)
            _libraryScrollRestore = RestoreLibraryScroll(row, _bestScroll, offset);
    }

    private void Play(NesLibraryGame game, NesGamePage? catalog, NesSavepoint? savepoint)
    {
        _gamePage.ShowError(null);
        try
        {
            // Play from here records the request before it starts preparing the savepoint.
            if (savepoint is null)
                _core.RecordLaunchAttempt(game, catalog?.Title);
            var session = _core.Start(NativeLibraryPath.ForSystem(game.System), game.FileSha1, savepoint);
            _gamePage.Close();
            string title = string.IsNullOrWhiteSpace(catalog?.Title) ? game.Title : catalog.Title;
            _playback.Open(session, title, game.FileSha1, catalog?.ControlsFor(game.System), savepoint?.Picture);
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
            GD.PushWarning(error is EmulatorLoadException ? error.Message : "Could not start this game.");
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
        RequestLibraryRefresh();
        ShowPlayError(error);
        _library.Show();
        FocusLibrary();
    }

    private void ShowPlayError(string? error)
    {
        _playError.Text = error ?? string.Empty;
        _playError.GetParent<MarginContainer>().Visible = error is not null;
    }

    private void RememberLibraryScroll()
    {
        if (!_library.Visible || !_libraryScrollRestore.IsCompleted)
            return;
        if (_owned.Visible)
            _libraryScrollOffset = _libraryScroll.ScrollVertical;
        else if (_favorites.Visible)
            _favoritesScrollOffset = _favoritesScroll.ScrollVertical;
    }

    private void FocusLibrary()
    {
        if (BestSelected)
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
        if (_owned.Visible)
        {
            var first = _recent.GetChildCount() > 0 ? _recent.GetChild<Button>(0) : _games.GetChild<Button>(0);
            FocusGameGrid(_libraryFocus, first, _libraryScroll, _libraryScrollOffset);
        }
        else if (_favorites.Visible)
            FocusGameGrid(_favoritesFocus, _favoritesGrid.GetChild<Button>(0), _favoritesScroll, _favoritesScrollOffset);
    }

    private void FocusGameGrid(TileFocus? focus, Button first, ScrollContainer scroll, int offset)
    {
        var previous = focus?.Shelf.GetNodeOrNull<Button>(focus.Name);
        if (previous is null && focus is not null)
        {
            var game = _listedGames.FirstOrDefault(game => NesCore.OwnedFiles(game)
                .Any(file => file.FileSha1 == focus.FileSha1));
            if (game is not null)
                previous = focus.Shelf.GetNodeOrNull<Button>(TileName(game));
        }
        (previous ?? first).GrabFocus();
        if (previous is not null)
            _libraryScrollRestore = RestoreLibraryScroll(previous, scroll, offset);
    }

    private async Task RestoreLibraryScroll(Button tile, ScrollContainer scroll, int offset)
    {
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (!GodotObject.IsInstanceValid(tile) || !tile.HasFocus())
            return;
        scroll.ScrollVertical = offset;

        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (GodotObject.IsInstanceValid(tile) && tile.HasFocus() &&
            !scroll.GetGlobalRect().Intersects(tile.GetGlobalRect()))
            scroll.EnsureControlVisible(tile);
    }

    private static void AddTileRank(Button? tile, int rank)
    {
        if (tile is null || tile.HasNode(TileRankName))
            return;
        var style = Surface(ButtonColor, radius: 3);
        var label = Text($"#{rank}", 11, bold: true);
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
        var hint = Paragraph("Nothing yet. Files appear here as they arrive.", 17, QuietColor);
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
        var detail = Paragraph(result.Detail, 13, QuietColor);
        file.AddChild(detail);
        row.AddChild(file);
        var badge = Text(outcome, 14, QuietColor);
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
        var badge = Text(number, 16, QuietColor, bold: true);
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
        Panel(child, Surface(SurfaceColor), horizontal, vertical);

    private Button Action(string label, System.Action pressed, int size, int width, int height)
    {
        var button = new Button { Text = label, CustomMinimumSize = new Vector2(width, height) };
        button.AddThemeFontSizeOverride("font_size", size);
        button.Pressed += pressed;
        return button;
    }

    private static void SetText(Label label, string value)
    {
        if (label.Text != value)
            label.Text = value;
    }
}
