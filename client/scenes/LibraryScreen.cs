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
    private const string TileRankName = "AllTimeRank";

    private NesPlayback _playback = null!;
    private GamePageScreen _gamePage = null!;
    private SettingsScreen _settings = null!;
    private bool _settingsFromGamePage;
    private Label _playError = null!;
    private NesCore _core = null!;
    private LanGameImportSession? _session;
    private PairingPrompt _pairingPrompt = null!;
    private VBoxContainer _library = null!;
    private VBoxContainer _add = null!;
    private VBoxContainer _results = null!;
    private CenterContainer _empty = null!;
    private MarginContainer _owned = null!;
    private ScrollContainer _libraryScroll = null!;
    private Label _gameCount = null!;
    private NesGameDetails? _focusedLibraryGame;
    private Label _secondaryHint = null!, _favoriteHint = null!, _acceptHint = null!;
    private Control _secondaryHintGroup = null!, _favoriteHintGroup = null!;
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
    private Task _libraryScrollRestore = Task.CompletedTask;
    private IReadOnlyList<NesGameDetails> _listedGames = [];
    private readonly LibraryArtwork _tileCovers = new();
    private bool _libraryUnavailable;
    private PosixSignalRegistration? _terminationSignal;
    private volatile bool _quitRequested;

    private sealed record TileFocus(Control Shelf, string Name, string FileSha1, int Index);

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
        _settings = new SettingsScreen(_core, CloseSettings, SetAutoCompressionPending) { Name = "SettingsScreen" };
        _settings.Hide();
        AddChild(_settings);
        _settings.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        ReadAutoCompressionPreference();
        _gamePage = new GamePageScreen(_core, Play, CloseGamePage, OpenSettings);
        _gamePage.Hide();
        AddChild(_gamePage);
        _gamePage.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _playback = new NesPlayback();
        _playback.Hide();
        AddChild(_playback);
        _playback.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _playback.Closed += ReturnFromGame;
        _playback.Started += RecordPlay;
        // Pairing also covers the game page's own overlays on layer 1.
        var pairingLayer = new CanvasLayer { Layer = 2 };
        AddChild(pairingLayer);
        _pairingPrompt = new PairingPrompt { Name = "PairingPrompt", Theme = Theme };
        pairingLayer.AddChild(_pairingPrompt);
        _pairingPrompt.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _pairingPrompt.VisibilityChanged += OnPairingPromptVisibilityChanged;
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
            _pairingPrompt.HandleInput(input);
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
        else if (_library.Visible && !BestSelected && IsShortcut(input, JoyButton.X, Key.X))
        {
            GetViewport().SetInputAsHandled();
            OpenAddGames();
        }
        else if (_library.Visible && IsShortcut(input, JoyButton.Y, Key.Y))
        {
            GetViewport().SetInputAsHandled();
            ToggleLibraryFavorite();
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
        _tileCovers.Update(_core, FavoritesSelected ? _favoritesScroll : _libraryScroll,
            FavoritesSelected ? _favoritesGrid : _games, FavoritesSelected ? null : _recent, GridCardHeight + CardGap);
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
            : session.IsPaired ? "●  Connected" : WaitingToConnect);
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
        var subtitle = Text(LanGameImportSession.ThisComputerOnly
            ? "Add game files in a browser on this computer." : "Add game files from a laptop or phone on the same network.", 17, QuietColor);
        subtitle.HorizontalAlignment = HorizontalAlignment.Center;
        empty.AddChild(subtitle);
        _emptyAdd = Action("Ⓧ  Add games", OpenAddGames, 20, 205, 54);
        _emptyAdd.SizeFlagsHorizontal = SizeFlags.ShrinkCenter;
        empty.AddChild(_emptyAdd);

        _playError = Text(string.Empty, 16);
        var errorBanner = Inset(PageSideInset, 8);
        errorBanner.AddChild(_playError);
        errorBanner.Hide();
        body.AddChild(errorBanner);

        _owned = Inset(0, 0);
        _owned.SizeFlagsVertical = SizeFlags.ExpandFill;
        body.AddChild(_owned);
        _libraryScroll = Scroll();
        _libraryScroll.VerticalScrollMode = ScrollContainer.ScrollMode.ShowNever;
        _owned.AddChild(_libraryScroll);
        var inset = Inset(PageSideInset, 12);
        inset.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _libraryScroll.AddChild(inset);
        var content = Stack(5);
        inset.AddChild(content);
        content.AddChild(BuildRecentSection());
        _games = GamesGrid("AllGames");
        _systemPicker = CreatePicker("SystemPicker");
        content.AddChild(GridSection("All games", _libraryScroll, _games, _systemPicker, out _gameCount));

        _libraryFooter = BuildLibraryFooter();
        _library.AddChild(_libraryFooter);
        BuildFavoritesTab(body);
        BuildBestTab(body);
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
        _secondaryHint = Text("ADD GAMES", 12);
        _secondaryHintGroup = FooterHint("X", _secondaryHint, () =>
        {
            if (BestSelected)
                ToggleBestFilter();
            else
                OpenAddGames();
        });
        footer.AddChild(_secondaryHintGroup);
        _favoriteHint = Text("FAVORITE", 12);
        _favoriteHintGroup = FooterHint("Y", _favoriteHint, ToggleLibraryFavorite);
        footer.AddChild(_favoriteHintGroup);
        _acceptHint = Text(string.Empty, 12);
        _acceptHintGroup = FooterHint("A", _acceptHint);
        footer.AddChild(_acceptHintGroup);
        return Bar(footer, footer: true, verticalPadding: 8);
    }

    private void SetFocusedLibraryGame(NesGameDetails? game)
    {
        _focusedLibraryGame = game;
        UpdateLibraryFooter();
    }

    private NesGameDetails? SelectedLibraryGame =>
        !CanNavigateLibrary || CurrentPicker.PickerFocused || _empty.Visible ||
        (FavoritesSelected && _emptyFavorites.Visible) || GetViewport().GuiGetFocusOwner() is not Button
            ? null : _focusedLibraryGame;

    private void UpdateLibraryFooter()
    {
        var game = SelectedLibraryGame;
        _secondaryHintGroup.Visible = !BestSelected || _bestSystemPicker.Visible;
        SetText(_secondaryHint, !BestSelected ? "ADD GAMES" : _bestOwnedOnly ? "SHOW ALL GAMES" : "IN LIBRARY ONLY");
        _favoriteHintGroup.Visible = game is not null;
        SetText(_favoriteHint, game is not null && _favoriteEntries.Contains(game) ? "UNFAVORITE" : "FAVORITE");
        _acceptHintGroup.Visible = _empty.Visible || CurrentPicker.PickerFocused || game is not null;
        SetText(_acceptHint, _empty.Visible ? "ADD GAMES" : CurrentPicker.PickerFocused ? "SELECT SYSTEM" : "OPEN GAME");
    }

    private void ToggleLibraryFavorite()
    {
        if (SelectedLibraryGame is not { } game)
            return;
        try
        {
            _core.SetFavorite(game, !_core.IsFavorite(game));
            // Coalesce with any pending snapshot without starting a catalog refresh.
            _libraryDirty = true;
            ShowPlayError(null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            GD.PushWarning(error.Message);
            ShowPlayError("Could not save your Favorites.");
        }
    }

    private Control FooterHint(string mark, Label action, System.Action? pressed = null)
    {
        var row = Hint(mark, action);
        if (pressed is null)
            return row;

        // The whole hint responds to pointer input without entering controller focus.
        var hitArea = new Button { Flat = true, FocusMode = FocusModeEnum.None, AccessibilityName = action.Text };
        action.MinimumSizeChanged += () => hitArea.AccessibilityName = action.Text;
        hitArea.Pressed += pressed;
        var wrapper = new PanelContainer { MouseFilter = MouseFilterEnum.Ignore };
        wrapper.AddThemeStyleboxOverride("panel", new StyleBoxEmpty());
        wrapper.AddChild(hitArea);
        wrapper.AddChild(row);
        return wrapper;
    }

    private void OpenSettings()
    {
        _settingsFromGamePage = _gamePage.Visible;
        if (_settingsFromGamePage)
            _gamePage.SuspendForSettings();
        else
        {
            RememberLibraryScroll();
            _library.Hide();
        }
        _settings.Open();
    }

    private void CloseSettings()
    {
        if (_settingsFromGamePage)
            _gamePage.ReturnFromSettings(_core.CatalogConsent is true);
        else
            ShowLibrary();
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
        steps.AddChild(Step("1", LanGameImportSession.ThisComputerOnly
            ? "In a browser on this computer, open" : "On a laptop or phone on the same network, open", Box(_address, 14, 9)));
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

    private static string WaitingToConnect => LanGameImportSession.ThisComputerOnly
        ? "Waiting for a browser to connect…" : "Waiting for a laptop or phone to connect…";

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
            var session = LanGameImportSession.Start(_core, DeviceBadge.Current, pairingOpen);
            _session = session;
            _address.Text = "Finding address…";
            _code.Text = $"{session.Code[..3]}   {session.Code[3..]}";
            _connection.Text = WaitingToConnect;
            _receiving.Text = string.Empty;
            _end.Disabled = false;
            _ = ShowAddressAsync(session);
        }
        catch (Exception exception) when (exception is HttpListenerException or InvalidOperationException or
            NetworkInformationException or System.Net.Sockets.SocketException)
        {
            _address.Text = "Unavailable";
            _code.Text = "—";
            _connection.Text = LanGameImportSession.StartupError(exception, OperatingSystem.IsWindows());
            GD.PushWarning($"Add games startup failed. {_connection.Text} {exception}");
            _end.Disabled = true;
        }
    }

    private void UpdatePairingPrompt(LanGameImportSession session)
    {
        if (_pairingPrompt.Visible)
            _pairingPrompt.UpdateStatus();
        else if ((_library.IsVisibleInTree() || _gamePage.IsVisibleInTree()) && session.TakePairingRequest())
            _pairingPrompt.Open(session, _address.Text, _code.Text);
    }

    private void OnPairingPromptVisibilityChanged()
    {
        _heldLibraryDirection = null;
        if (_gamePage.IsVisibleInTree())
            _gamePage.SetPairingPromptOpen(_pairingPrompt.Visible);
        else if (!_pairingPrompt.Visible && _library.IsVisibleInTree())
            FocusLibrary();
    }

    private async Task ShowAddressAsync(LanGameImportSession session)
    {
        var address = await session.Address;
        if (!IsInsideTree() || _session != session)
            return;
        _address.Text = address.GetLeftPart(UriPartial.Authority);
        _pairingPrompt.UpdateAddress(_address.Text);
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

    private static LibrarySnapshot ReadLibrary(NesCore core, LauncherDevice device)
    {
        var games = core.ListLibraryGames(device).OrderBy(game => game.Title, StringComparer.OrdinalIgnoreCase)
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
        _libraryDirty |= FinishRefresh(ref _libraryCatalogRefresh);
        if (_libraryRead is { IsCompleted: false })
            return;
        if (_libraryDirty)
        {
            _libraryDirty = false;
            var core = _core;
            var device = DeviceBadge.Current;
            _libraryRead = Task.Run(() => ReadLibrary(core, device));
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
        _listedGames = snapshot.Games;
        StartCatalogRefresh();
        _favoriteEntries = snapshot.Favorites;
        UpdateSystemChoices(_listedGames);
        _tileCovers.Clear();
        BuildAllGames();

        RefreshRecentGames();
        ShowLibraryTabContent();
        if (!CurrentPicker.PickerFocused)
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

    private Button AddTile(Control parent, NesGameDetails game, int width, int height, int fontSize, int recentOffset = 0)
    {
        var release = game.Default;
        if ((parent == _games || parent == _favoritesGrid) && _systemFilter is { } system &&
            release.LocalGame?.System.LibraryGroup() != system)
            release = game.Releases.First(row => row.LocalGame?.System.LibraryGroup() == system);
        var file = release.LocalGame!;
        string tileName = TileName(game);
        bool featured = parent == _recent && recentOffset == 0;
        var tile = Action(game.Title, () =>
        {
            if (recentOffset != 0)
                MoveRecent(recentOffset);
            else
                OpenGamePage(file);
        }, fontSize, width, height);
        tile.Name = tileName;
        tile.TooltipText = file.System == GameSystem.Nes ? game.Title : $"{game.Title} · {file.System.LibraryGroup().Label()}";
        tile.AccessibilityName = game.Title;
        string verdict = DeviceBadge.Current.ShowsVerification()
            ? $" {DeviceBadge.Name}: {DeviceBadge.StatusText(release.DeviceResult?.Status)}." : string.Empty;
        bool favorite = _favoriteEntries.Contains(game);
        tile.AccessibilityDescription = $"{(release.VerifiedCopy ? "Verified copy" : "Unverified copy")}." +
            verdict + (favorite ? " Favorite." : string.Empty);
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

        var focusRing = FocusRing(7, glow: false);
        focusRing.ShadowSize = featured ? 24 : 14;
        focusRing.ShadowColor = new Color(FocusColor, 0.22f);
        tile.AddThemeStyleboxOverride("focus", focusRing);

        var poster = game.Catalog?.LibraryPictureFor(file.System)?.Url;
        var landscape = featured ? game.Catalog?.LandscapePicture?.Url : null;
        if (landscape is not null || poster is not null)
            _tileCovers.Add(tile, landscape, poster);
        else if (!release.VerifiedCopy)
            DashedOutline(tile, 1);
        if (game.AllTimeRank is { } rank)
            AddTileRank(tile, rank.Rank, featured);
        if (favorite)
            AddFavoriteStar(tile, featured);

        parent.AddChild(tile);
        if (parent == _recent)
        {
            tile.SetMeta("featured", featured);
            if (!featured)
                tile.FocusMode = FocusModeEnum.None;
        }
        else
        {
            // Keep horizontal moves within the tile row when a nearby pill is closer.
            int index = tile.GetIndex();
            tile.FocusNeighborLeft = tile.FocusNeighborRight = tile.GetPathTo(tile);
            if (index % GridColumns != 0)
            {
                var previous = parent.GetChild<Button>(index - 1);
                previous.FocusNeighborRight = previous.GetPathTo(tile);
                tile.FocusNeighborLeft = tile.GetPathTo(previous);
            }
        }
        tile.FocusEntered += () =>
        {
            var focus = new TileFocus(parent, tileName, file.FileSha1, tile.GetIndex());
            if (parent == _favoritesGrid)
                _favoritesFocus = focus;
            else
                _libraryFocus = focus;
            SetFocusedLibraryGame(game);
            if (parent == _recent)
                RevealScrollStart(_libraryScroll);
            else
                RevealGridTile(tile);
        };
        return tile;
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

    private void Play(NesLibraryGame game, string? catalogTitle, IReadOnlyList<NesCatalogControl>? controls,
        NesSavepoint? savepoint)
    {
        _gamePage.ShowError(null);
        string stage = "recording the launch attempt";
        NesSession? pendingSession = null;
        try
        {
            // Play from here records the request before it starts preparing the savepoint.
            if (savepoint is null)
                _core.RecordLaunchAttempt(game, catalogTitle);
            stage = "opening the emulator session";
            pendingSession = _core.Start(NativeLibraryPath.ForSystem(game.System), game.FileSha1, savepoint);
            stage = "opening playback";
            // Savepoint preparation can finish while the pairing dialog owns focus.
            if (_pairingPrompt.Visible)
                _pairingPrompt.Close();
            _gamePage.SuspendForPlayback();
            string title = string.IsNullOrWhiteSpace(catalogTitle) ? game.Title : catalogTitle;
            _playback.Open(pendingSession, title, game.FileSha1, controls, savepoint?.Picture);
            pendingSession = null;
        }
        catch (LibraryFileMissingException error)
        {
            LogLaunchFailure(game, savepoint, stage, error);
            _gamePage.Close();
            ReturnFromGame("This game file was removed from the library.");
        }
        catch (LibraryPathRedirectedException refusal)
        {
            LogLaunchFailure(game, savepoint, stage, refusal);
            _gamePage.ShowError(refusal.Message);
        }
        catch (Exception error) when (error is IOException or InvalidDataException or
            UnauthorizedAccessException or InvalidOperationException)
        {
            LogLaunchFailure(game, savepoint, stage, error);
            string message = error is AmigaFirmwareException or ArcadePartsException ? error.Message : "Could not start this game.";
            if (_gamePage.Visible)
                _gamePage.ShowError(message);
            else
                _playback.Close(message);
        }
        finally
        {
            try { pendingSession?.Dispose(); }
            catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException or InvalidOperationException)
            {
                LogLaunchFailure(game, savepoint, "closing the failed emulator session", error);
            }
        }
    }

    private static void LogLaunchFailure(NesLibraryGame game, NesSavepoint? savepoint, string stage, Exception error)
    {
        string action = savepoint is null ? "Play" : "Play from here";
        GD.PushWarning($"{action} failed while {stage} ({game.System.Key()}, {game.Extension}, SHA-1 {game.FileSha1}): {error}");
    }

    private void RecordPlay(string fileSha1)
    {
        try
        {
            _core.RecordPlay(fileSha1);
            _gamePage.MarkPlayed(fileSha1);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            GD.PushWarning(error.ToString());
        }
    }

    private void ReturnFromGame(string? error)
    {
        RequestLibraryRefresh();
        if (_gamePage.ReturnFromPlayback(error))
            return;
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
            if (_recentCenter is not null && (_libraryFocus is null || _libraryFocus.Shelf == _recent))
                _recentCenter.GrabFocus();
            else
                FocusGameGrid(_libraryFocus, _games.GetChild<Button>(0), _libraryScroll, _libraryScrollOffset);
        }
        else if (_favorites.Visible)
        {
            if (_filteredFavoriteCount == 0)
                _favoriteSystemPicker.FocusSelection();
            else
                FocusGameGrid(_favoritesFocus, _favoritesGrid.GetChild<Button>(Math.Min(_favoritesFocus?.Index ?? 0, _filteredFavoriteCount - 1)),
                    _favoritesScroll, _favoritesScrollOffset);
        }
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
        // Preserve manual scroll only while the tile is still on the same row.
        // A catalog rename can move it behind the pinned heading or out of view.
        if (previous is not null && focus?.Index / GridColumns == previous.GetIndex() / GridColumns)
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

    private static StyleBoxFlat CoverBadgeStyle()
    {
        var style = Surface(new Color("#13141ded"), radius: 4);
        style.BorderColor = new Color("#ffffff36");
        return style;
    }

    private static void AddTileRank(Button tile, int rank, bool featured)
    {
        var label = Text($"#{rank}", 13, new Color("#fff9ed"), bold: true);
        label.AccessibilityName = $"All-time rank {rank}";
        var badge = Panel(label, CoverBadgeStyle(), 5, 1);
        badge.Name = TileRankName;
        badge.Position = Vector2.One * (featured ? 13 : 7);
        badge.MouseBehaviorRecursive = MouseBehaviorRecursiveEnum.Disabled;
        tile.AddChild(badge);
    }

    private static void AddFavoriteStar(Button tile, bool featured = false)
    {
        var star = Text("★", 16, FocusColor);
        star.HorizontalAlignment = HorizontalAlignment.Center;
        star.VerticalAlignment = VerticalAlignment.Center;
        var badge = Panel(star, CoverBadgeStyle(), 0, 0);
        badge.Name = "FavoriteStar";
        badge.MouseBehaviorRecursive = MouseBehaviorRecursiveEnum.Disabled;
        tile.AddChild(badge);
        int inset = featured ? 13 : 7;
        badge.SetAnchorsPreset(LayoutPreset.TopRight);
        badge.OffsetLeft = -inset - 23;
        badge.OffsetRight = -inset;
        badge.OffsetTop = inset;
        badge.OffsetBottom = inset + 23;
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

    private static void SetText(Label label, string value)
    {
        if (label.Text != value)
            label.Text = value;
    }
}
