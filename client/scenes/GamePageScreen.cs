using Arcadary.Core;
using Godot;
using System.Text.Json;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

internal sealed partial class GamePageScreen : VBoxContainer
{
    private enum PageTab { Info, Playthrough, Releases }

    private const float ScrollStickDeadZone = 0.2f;
    private const float ScrollSpeed = 720;
    private readonly NesCore _core;
    private readonly System.Action<NesLibraryGame, string?, IReadOnlyList<NesCatalogControl>?, NesSavepoint?> _playGame;
    private readonly System.Action _back;
    private readonly System.Action _openSettings;
    private readonly List<(Button Button, NesReleaseDetails Release)> _releaseRows = [];
    private readonly List<(string Url, TextureRect Texture, Label Placeholder, string Fallback)> _pictures = [];
    // A null entry records a failed request until the page closes, including across catalog refreshes.
    private readonly Dictionary<string, Texture2D?> _pictureTextures = [];
    private readonly HashSet<string> _pictureLoads = [];
    private readonly SemaphoreSlim _pictureSlots = new(2);
    private readonly VBoxContainer _body = PageViewport();
    private Button _infoTab = null!, _releasesTab = null!, _playthroughTab = null!;
    private readonly HBoxContainer _hint = Hints();
    private Control _pageFooter = null!, _releaseFooter = null!;
    private Label _error = null!;
    private ScrollContainer _info = null!, _releases = null!;
    private PlaythroughTab? _playthrough;
    private NesGameDetails _details = null!;
    private NesGameDetails? _pendingDetails;
    private (string GameId, string FileSha1)? _chosenDefault;
    private CancellationTokenSource? _visit;
    private PageTab _activeTab;
    private Control? _focusBeforeSuspend;
    private Control? _focusBeforePairing;
    private bool _pairingPromptOpen;
    private bool _lookingUp;
    private Tween? _infoScrollTween;
    private int _scrollJoypad, _iconStickDirection;
    private Control _tabBar = null!;
    private NesLibraryGame _openedGame = null!;
    private bool _catalogEnabled;
    private string? _backdropUrl;
    private TextureRect? _backdrop;

    internal GamePageScreen(NesCore core, System.Action<NesLibraryGame, string?, IReadOnlyList<NesCatalogControl>?, NesSavepoint?> playGame,
        System.Action back, System.Action openSettings)
    {
        _core = core;
        _playGame = playGame;
        _back = back;
        _openSettings = openSettings;
    }

    public override void _Ready()
    {
        AddThemeConstantOverride("separation", 0);
        Resized += QueueRedraw;
        _infoTab = LauncherHeader.Tab("Game Info", () => SelectTab(PageTab.Info));
        _playthroughTab = LauncherHeader.Tab("Playthrough", () => SelectTab(PageTab.Playthrough));
        _releasesTab = LauncherHeader.Tab("Releases", () => SelectTab(PageTab.Releases));
        _tabBar = LauncherHeader.Build(_back, _infoTab, _playthroughTab, _releasesTab);
        AddChild(_tabBar);

        AddChild(_body);
        _error = Text("", 16, ErrorColor);
        var errorInset = Inset(PageSideInset, 5);
        errorInset.AddChild(_error);
        AddChild(errorInset);
        errorInset.Hide();
        _pageFooter = HintBar(_hint);
        AddChild(_pageFooter);
        _releaseFooter = BuildReleaseFooter();
        AddChild(_releaseFooter);
        BuildGalleryViewer();
        BuildOverlays();
    }

    internal bool LibraryChanged { get; private set; }

    internal void Open(NesLibraryGame game, bool catalogEnabled)
    {
        _openedGame = game;
        _catalogEnabled = catalogEnabled;
        LibraryChanged = false;
        _installedOnly = true;
        var cached = catalogEnabled ? _core.GetCachedGameDetails(game, DeviceBadge.Current) : null;
        _details = cached ?? NesGameDetails.Local(game);
        _lookingUp = catalogEnabled && _details.Catalog is null;
        _activeTab = PageTab.Info;
        _selectedGallerySystem = null;
        _tabBar.Show();
        _visit = new CancellationTokenSource();
        ShowError(null);
        Show();
        Render();
        if (catalogEnabled)
        {
            LoadPictures(_visit.Token);
            _ = LoadDetailsAsync(game, _visit.Token);
        }
    }

    // Keep the visit alive, including the selected release or paused Play from here frame.
    internal void SuspendForPlayback()
    {
        if (_visit is null)
            return;
        ResetPairingState();
        Suspend();
    }

    internal void SuspendForSettings()
    {
        Suspend();
        if (_activeTab == PageTab.Playthrough)
            _playthrough!.SuspendVideo();
    }

    private void Suspend()
    {
        StopGameInfoScroll();
        _focusBeforeSuspend = GetViewport().GuiGetFocusOwner();
        Hide();
        ProcessMode = ProcessModeEnum.Disabled;
    }

    internal void MarkPlayed(string fileSha1)
    {
        if (_visit is null)
            return;
        var details = _pendingDetails ?? _details;
        var played = details.Releases.FirstOrDefault(row => row.LocalGame?.FileSha1 == fileSha1);
        if (played is null)
            return;
        var updated = played with { LastPlayed = DateTimeOffset.Now };
        _pendingDetails = details with
        {
            Releases = details.Releases.Select(row => row == played ? updated : row).ToArray(),
            Default = details.Default == played ? updated : details.Default,
        };
    }

    internal bool ReturnFromPlayback(string? error)
    {
        if (_visit is null)
            return false;
        Resume();
        ShowError(error);
        return true;
    }

    internal void ReturnFromSettings(bool catalogEnabled)
    {
        if (catalogEnabled != _catalogEnabled)
        {
            Close();
            ProcessMode = ProcessModeEnum.Inherit;
            Open(_openedGame, catalogEnabled);
            LibraryChanged = true;
            return;
        }

        Resume();
        if (_activeTab == PageTab.Playthrough)
            _playthrough!.ResumeVideo();
    }

    private void Resume()
    {
        ProcessMode = ProcessModeEnum.Inherit;
        Show();
        if (_focusBeforeSuspend is { } focus && IsInstanceValid(focus) && focus.IsVisibleInTree())
            focus.GrabFocus();
        _focusBeforeSuspend = null;
        if (_activeTab != PageTab.Playthrough)
            ApplyPendingDetails();
    }

    internal void Close()
    {
        EndVisit();
        _focusBeforeSuspend = null;
        HideOverlays();
        _overlayReturnFocus = null;
        Hide();
        ResetBody();
    }

    private void Play(NesLibraryGame game, NesSavepoint? savepoint = null)
    {
        var release = _details.Default.LocalGame?.FileSha1 == game.FileSha1
            ? _details.Default
            : _details.Releases.FirstOrDefault(row => row.OwnedFiles.Any(file => file.FileSha1 == game.FileSha1));
        if (savepoint is null && release?.AmigaDisks?.MissingDiskMessage is { } missing)
        {
            ShowError(missing);
            return;
        }
        Play(game, release?.Catalog, savepoint);
    }

    private void Play(NesLibraryGame game, NesCatalogRelease? release, NesSavepoint? savepoint) =>
        _playGame(game, _details.Catalog?.Title, _details.Catalog?.ControlsFor(game.System, release), savepoint);

    private void EndVisit()
    {
        ResetPairingState();
        _visit?.Cancel();
        _visit?.Dispose();
        _visit = null;
        _pendingDetails = null;
        _chosenDefault = null;
        _pictureLoads.Clear();
        _pictureTextures.Clear();
        _backdropUrl = null;
        _backdrop = null;
        QueueRedraw();
    }

    public override void _ExitTree() => EndVisit();

    private void ResetPairingState()
    {
        _pairingPromptOpen = false;
        _focusBeforePairing = null;
        if (_playthrough is not null)
            _playthrough.PairingPromptOpen = false;
    }

    internal void SetPairingPromptOpen(bool open)
    {
        _pairingPromptOpen = open;
        if (_playthrough is not null)
            _playthrough.PairingPromptOpen = open;
        if (open)
        {
            _focusBeforePairing = GetViewport().GuiGetFocusOwner();
            StopGameInfoScroll();
            return;
        }

        if (_focusBeforePairing is { } focus && IsInstanceValid(focus) && focus.IsVisibleInTree())
            focus.GrabFocus();
        _focusBeforePairing = null;
        if (!IsGalleryOpen && !IsOverlayOpen && _activeTab != PageTab.Playthrough)
            ApplyPendingDetails();
    }

    public override void _Process(double delta)
    {
        if (!IsVisibleInTree() || _pairingPromptOpen || _activeTab != PageTab.Info || IsGalleryOpen || IsOverlayOpen)
            return;

        float axis = Input.GetJoyAxis(_scrollJoypad, JoyAxis.LeftY);
        float strength = (Mathf.Abs(axis) - ScrollStickDeadZone) / (1 - ScrollStickDeadZone);
        if (strength <= 0)
            return;

        StopGameInfoScroll();
        double speed = ScrollSpeed * strength * (0.35f + 0.65f * strength);
        _info.GetVScrollBar().Value += Math.CopySign(speed, axis) * delta;
    }

    internal bool HandleInput(InputEvent input)
    {
        if (IsGalleryOpen)
            return HandleGalleryViewerInput(input);
        if (IsOverlayOpen)
            return HandleOverlayInput(input);
        if (_playthrough is { SavepointOpen: true } waiting)
            return waiting.HandleInput(input);

        if (IsShortcut(input, JoyButton.Start, Key.F1))
        {
            _openSettings();
            return true;
        }

        if (_activeTab == PageTab.Info && input is InputEventJoypadMotion { Axis: JoyAxis.LeftY or JoyAxis.LeftX } motion)
        {
            if (motion.Axis == JoyAxis.LeftX)
                MoveInfoIconFocus(motion.AxisValue);
            else if (Mathf.Abs(motion.AxisValue) > ScrollStickDeadZone)
                _scrollJoypad = motion.Device;
            return true;
        }

        if (IsShortcut(input, JoyButton.B, Key.Escape))
        {
            _back();
            return true;
        }

        bool previous = IsShortcut(input, JoyButton.LeftShoulder, Key.Bracketleft);
        if (previous || IsShortcut(input, JoyButton.RightShoulder, Key.Bracketright))
        {
            var next = _activeTab;
            do
            {
                next = (PageTab)(((int)next + (previous ? 2 : 1)) % 3);
            } while (next == PageTab.Playthrough && _playthrough is null);
            SelectTab(next);
            return true;
        }

        if (_activeTab == PageTab.Playthrough)
            return _playthrough!.HandleInput(input);
        if (_activeTab == PageTab.Releases && HandleReleaseInput(input))
            return true;
        if (_activeTab == PageTab.Info && (HandleGallerySystemInput(input) || HandleGalleryNavigation(input)))
            return true;

        bool down = input.IsActionPressed("ui_down", allowEcho: true);
        bool up = input.IsActionPressed("ui_up", allowEcho: true);
        if (!down && !up)
            return false;
        if (_activeTab == PageTab.Info)
        {
            ScrollGameInfo(down ? 110 : -110);
            return true;
        }

        if (up && _releases.ScrollVertical > 0 && GetViewport().GuiGetFocusOwner() == _releaseRows[0].Button)
        {
            RevealScrollStart(_releases);
            return true;
        }
        return false;
    }

    private void MoveInfoIconFocus(float axis)
    {
        if (Mathf.Abs(axis) < 0.35f)
            _iconStickDirection = 0;
        if (Mathf.Abs(axis) < 0.65f || Math.Sign(axis) == _iconStickDirection)
            return;

        _iconStickDirection = Math.Sign(axis);
        if (GetViewport().GuiGetFocusOwner() is not Button button)
            return;
        int index = _actions.IndexOf(button);
        if (index >= 0)
        {
            _actions[Math.Clamp(index + _iconStickDirection, 0, _actions.Count - 1)].GrabFocus();
            return;
        }
        int pictureIndex = _galleryPictures.FindIndex(picture => picture.Button == button);
        if (pictureIndex >= 0)
            _galleryPictures[Math.Clamp(pictureIndex + _iconStickDirection, 0, _galleryPictures.Count - 1)].Button.GrabFocus();
    }

    private void ScrollGameInfo(int distance)
    {
        var scrollBar = _info.GetVScrollBar();
        double target = scrollBar.Value + distance;
        StopGameInfoScroll();
        _infoScrollTween = _info.CreateTween();
        _infoScrollTween.TweenProperty(scrollBar, "value", target, 0.16)
            .SetTrans(Tween.TransitionType.Sine).SetEase(Tween.EaseType.Out);
    }

    private void StopGameInfoScroll()
    {
        _infoScrollTween?.Kill();
        _infoScrollTween = null;
    }

    private async Task LoadDetailsAsync(NesLibraryGame game, CancellationToken token)
    {
        NesGameDetails details;
        try
        {
            details = await Task.Run(() => _core.GetGameDetailsAsync(game, DeviceBadge.Current, token), token);
            if (token.IsCancellationRequested)
                return;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException or
            InvalidDataException or JsonException)
        {
            if (token.IsCancellationRequested)
                return;
            GD.PushWarning(error.ToString());
            details = NesGameDetails.Local(game, NesCatalogState.Unavailable);
        }

        if (_details.Catalog is not null && (details.CatalogState == NesCatalogState.Unavailable ||
            JsonElement.DeepEquals(JsonSerializer.SerializeToElement(_details), JsonSerializer.SerializeToElement(details))))
            return;
        LibraryChanged |= details.Catalog is not null;
        if (!Visible || _pairingPromptOpen || IsGalleryOpen || IsOverlayOpen || _activeTab == PageTab.Playthrough)
        {
            _pendingDetails = details;
            return;
        }
        ApplyDetails(details, token);
    }

    private void ApplyDetails(NesGameDetails details, CancellationToken token)
    {
        bool releasesActive = _activeTab == PageTab.Releases;
        int scroll = (releasesActive ? _releases : _info).ScrollVertical;
        var focus = GetViewport().GuiGetFocusOwner();
        string? action = focus is Button focused && _actions.Contains(focused) ? focused.Name.ToString() : null;
        var screenshot = _galleryPictures.FirstOrDefault(picture => picture.Button == focus).Url;
        var release = _releaseRows.FirstOrDefault(row => row.Button == focus).Release;
        // A lookup started earlier in this visit can still carry the previous default.
        if (_chosenDefault is { } chosen && details.GameId == chosen.GameId &&
            details.Releases.FirstOrDefault(row => row.OwnedFiles.Any(file => file.FileSha1 == chosen.FileSha1)) is { } selected)
            details = details with { Default = selected, HasExplicitDefault = true };

        _details = details;
        _lookingUp = false;
        Render();
        if (releasesActive && release is not null)
            _releaseRows.FirstOrDefault(row => release.LocalGame is { } file
                ? row.Release.OwnedFiles.Any(owned => owned.FileSha1 == file.FileSha1)
                : row.Release.LocalGame is null && row.Release.SystemLabel == release.SystemLabel &&
                    row.Release.Label == release.Label).Button?.GrabFocus();
        else if (!releasesActive && _actions.FirstOrDefault(candidate => candidate.Name.ToString() == action) is { } focusedAction)
            focusedAction.GrabFocus();
        else if (!releasesActive && screenshot is not null)
            _galleryPictures.FirstOrDefault(picture => picture.Url == screenshot).Button?.GrabFocus();
        (releasesActive ? _releases : _info).SetDeferred(ScrollContainer.PropertyName.ScrollVertical, scroll);
        LoadPictures(token);
    }

    private void ApplyPendingDetails()
    {
        if (_pendingDetails is not { } details || _visit is not { } visit)
            return;
        _pendingDetails = null;
        ApplyDetails(details, visit.Token);
    }

    // Load in the same order used to choose the backdrop: landscape, poster, then screenshots.
    private IEnumerable<string> PictureUrls =>
        _pictures.Select(picture => picture.Url).Prepend(_backdropUrl).OfType<string>().Distinct();

    private void LoadPictures(CancellationToken token)
    {
        foreach (string url in PictureUrls)
        {
            if (_pictureTextures.TryGetValue(url, out var texture))
                ShowPicture(url, texture);
            else if (_pictureLoads.Add(url))
                _ = LoadPictureAsync(url, token);
        }
    }

    private async Task LoadPictureAsync(string url, CancellationToken token)
    {
        Texture2D? texture = null;
        try
        {
            texture = await ReadTextureAsync(url, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException or
            InvalidDataException or OperationCanceledException or ArgumentException)
        {
            GD.PushWarning(error.ToString());
        }
        if (token.IsCancellationRequested)
            return;
        _pictureLoads.Remove(url);
        ShowPicture(url, texture);
    }

    private async Task<Texture2D?> ReadTextureAsync(string url, CancellationToken token)
    {
        var path = _core.GetCachedScreenshotPath(url) ?? await _core.GetScreenshotPathAsync(url, token);
        if (path is null || token.IsCancellationRequested)
            return null;
        // A slow download must never occupy a decode slot needed by cached artwork.
        await _pictureSlots.WaitAsync(token);
        try
        {
            bool backdrop = url == _backdropUrl;
            using var picture = await Task.Run(() => LoadPicture(path, backdrop), token);
            return token.IsCancellationRequested ? null : ArtworkTexture(picture);
        }
        finally { _pictureSlots.Release(); }
    }

    private void ShowPicture(string url, Texture2D? texture)
    {
        _pictureTextures[url] = texture;
        if (texture is not null)
            SizeGalleryPictures(url, texture);
        foreach (var tile in _pictures.Where(picture => picture.Url == url))
        {
            tile.Texture.Texture = texture;
            tile.Placeholder.Text = tile.Fallback;
            tile.Placeholder.Visible = texture is null;
        }
        UpdateBackdrop();
        if (IsGalleryOpen)
            UpdateGalleryViewer();
    }

    private void Render()
    {
        ResetBody();
        _info = Scrolling(BuildInfo());
        _info.VerticalScrollMode = ScrollContainer.ScrollMode.ShowNever;
        _info.FollowFocus = true;
        _releases = BuildReleases();
        _body.AddChild(_info);
        _body.AddChild(_releases);
        var playthroughs = _details.GetPlaythroughs();
        if (playthroughs.Systems.Count > 0)
        {
            _playthrough = new PlaythroughTab(_core, playthroughs, _details.Title, Play);
            _playthroughTab.Text = _playthrough.TabTitle;
            _playthrough.PresentationChanged += () =>
            {
                if (_activeTab == PageTab.Playthrough)
                    ShowPlaythroughHints();
            };
            _playthrough.Hide();
            _body.AddChild(_playthrough);
        }
        _playthroughTab.Visible = _playthrough is not null;
        SelectTab(_activeTab == PageTab.Playthrough && _playthrough is null ? PageTab.Info : _activeTab);
    }

    private void ResetBody()
    {
        CloseGallery(restoreFocus: false);
        Clear(_body);
        _playthrough = null;
        _releaseRows.Clear();
        _pictures.Clear();
        _galleryPictures.Clear();
        _gallerySystems = [];
    }

    private void SelectTab(PageTab tab)
    {
        StopGameInfoScroll();
        _activeTab = tab;
        _infoTab.SetPressedNoSignal(tab == PageTab.Info);
        _releasesTab.SetPressedNoSignal(tab == PageTab.Releases);
        _playthroughTab.SetPressedNoSignal(tab == PageTab.Playthrough);
        _hint.CustomMinimumSize = new Vector2(0, tab == PageTab.Playthrough ? 38 : 0);
        _info.Visible = tab == PageTab.Info;
        QueueRedraw();
        _pageFooter.Visible = tab != PageTab.Releases;
        _releases.Visible = _releaseFooter.Visible = tab == PageTab.Releases;
        if (_playthrough is { } playthrough && playthrough.Visible != (tab == PageTab.Playthrough))
        {
            playthrough.Visible = tab == PageTab.Playthrough;
            if (playthrough.Visible)
                playthrough.Start();
            else
            {
                playthrough.Stop();
                _playthroughTab.Text = playthrough.TabTitle;
            }
        }
        switch (tab)
        {
            case PageTab.Info:
                _galleryTriggers.Sync();
                FocusGameInfoStart();
                ShowInfoHints();
                break;
            case PageTab.Releases:
                FocusReleaseStart();
                break;
            case PageTab.Playthrough:
                ShowPlaythroughHints();
                break;
        }
        if (tab != PageTab.Playthrough && !IsGalleryOpen)
            ApplyPendingDetails();
    }

    private void ShowInfoHints() =>
        SetHints(_hint, ("L-Stick", "Scroll"), ("D-Pad", "Move"), ("B", "Back"), ("A", "Select"));

    private bool CanSetDefaultRelease(NesReleaseDetails release) =>
        _details.GameId is not null && release.LocalGame is not null &&
        (!_details.HasExplicitDefault || release != _details.Default);

    private void ShowPlaythroughHints()
    {
        var tab = _playthrough!;
        _playthroughTab.Text = tab.TabTitle;
        // The savepoint page is full screen like Continue / Start over, so the tab row steps aside.
        _tabBar.Visible = !tab.SavepointOpen;
        if (tab.SavepointOpen)
        {
            SetHints(_hint, ("B", tab.Hint));
            return;
        }
        Clear(_hint);
        void Add(string glyph, string action)
        {
            var hint = Hint(glyph, Text(action, 16, bold: true));
            _hint.AddChild(hint);
        }
        Add("RS", "Seek");
        if (tab.OffersContinue)
            Add("X", "Play from here");
        Add("Y", tab.Muted ? "Unmute" : "Mute");
        Add("B", "Back");
        Add("A", tab.Hint);
    }

    private void SetDefaultRelease(NesReleaseDetails release)
    {
        if (!CanSetDefaultRelease(release) || _visit is not { } visit)
            return;

        string gameId = _details.GameId!;
        string fileSha1 = release.LocalGame!.FileSha1;
        try { _core.SetDefaultRelease(gameId, fileSha1); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            GD.PushWarning(error.ToString());
            ShowError("Could not save the default release.");
            return;
        }

        ShowError(null);
        LibraryChanged = true;
        _chosenDefault = (gameId, fileSha1);
        ApplyDetails(_details with { Default = release, HasExplicitDefault = true }, visit.Token);
    }

    private void FocusGameInfoStart()
    {
        _play.GrabFocus();
        RevealScrollStart(_info);
    }

    private void FocusReleaseStart()
    {
        var preferred = _releaseRows.First(pair => pair.Release == _details.Default).Button;
        preferred.GrabFocus();
    }

    internal void ShowError(string? message)
    {
        _error.Text = message ?? "";
        ((Control)_error.GetParent()).Visible = message is not null;
    }

    private static string Played(DateTimeOffset? lastPlayed)
    {
        if (lastPlayed is null)
            return "Never";
        int days = (DateTimeOffset.Now.Date - lastPlayed.Value.LocalDateTime.Date).Days;
        return days switch { <= 0 => "Today", 1 => "Yesterday", _ => $"{days} days ago" };
    }

    private static ScrollContainer Scrolling(Control child)
    {
        var scroll = Scroll();
        var margin = Inset(PageSideInset, PageVerticalInset);
        margin.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        margin.AddChild(child);
        scroll.AddChild(margin);
        return scroll;
    }
}
