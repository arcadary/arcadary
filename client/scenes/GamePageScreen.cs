using Arcadary.Core;
using Godot;
using System.Text.Json;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

internal sealed partial class GamePageScreen : VBoxContainer
{
    private enum PageTab { Info, Releases, Playthrough }

    private const float ScrollStickDeadZone = 0.2f;
    private const float ScrollSpeed = 720;
    private static readonly (string Label, int Width, bool Expand)[] ReleaseColumns =
    [
        ("Release", 175, true), ("Year", 55, false), ("Publisher", 140, true),
        ($"On {DeviceBadge.Name}", 212, true), ("Your copy", 122, false), ("Last played", 117, false), ("", 72, false),
    ];

    private readonly NesCore _core;
    private readonly System.Action<NesLibraryGame, NesGamePage?, NesSavepoint?> _playGame;
    private readonly System.Action _back;
    private readonly List<(Button Button, NesReleaseDetails Release)> _owned = [];
    private readonly List<(string Url, TextureRect Texture, Label Placeholder, string Fallback)> _pictures = [];
    private readonly Dictionary<string, Texture2D> _pictureTextures = [];
    private readonly HashSet<string> _pictureLoads = [];
    private readonly VBoxContainer _body = PageViewport();
    private Button _infoTab = null!, _releasesTab = null!, _playthroughTab = null!, _play = null!, _favorite = null!;
    private readonly HBoxContainer _hint = Hints();
    private Label _error = null!;
    private ScrollContainer _info = null!, _releases = null!;
    private PlaythroughTab? _playthrough;
    private NesGameDetails _details = null!;
    private NesGameDetails? _pendingDetails;
    private (string GameId, string FileSha1)? _chosenDefault;
    private CancellationTokenSource? _visit;
    private PageTab _activeTab;
    private bool _lookingUp;
    private Tween? _infoScrollTween;
    private int _scrollJoypad;
    private PanelContainer _tabBar = null!;

    internal GamePageScreen(NesCore core, System.Action<NesLibraryGame, NesGamePage?, NesSavepoint?> playGame,
        System.Action back)
    {
        _core = core;
        _playGame = playGame;
        _back = back;
    }

    public override void _Ready()
    {
        AddThemeConstantOverride("separation", 0);
        var tabs = Row(26);
        tabs.AddChild(Glyph("L1"));
        _infoTab = Tab("GAME INFO", PageTab.Info);
        _releasesTab = Tab("RELEASES", PageTab.Releases);
        _playthroughTab = Tab("PLAYTHROUGH", PageTab.Playthrough);
        tabs.AddChild(_infoTab);
        tabs.AddChild(_releasesTab);
        tabs.AddChild(_playthroughTab);
        tabs.AddChild(Glyph("R1"));
        _tabBar = Bar(tabs, footer: false, verticalPadding: 16);
        AddChild(_tabBar);

        AddChild(_body);
        _error = Text("", 16, ErrorColor);
        var errorInset = Inset(PageSideInset, 5);
        errorInset.AddChild(_error);
        AddChild(errorInset);
        errorInset.Hide();
        AddChild(HintBar(_hint));
        BuildGalleryViewer();
    }

    internal void Open(NesLibraryGame game, bool catalogEnabled)
    {
        var cached = catalogEnabled ? _core.GetCachedGameDetails(game, DeviceBadge.IsDeck) : null;
        _details = cached ?? NesGameDetails.Local(game);
        _lookingUp = catalogEnabled && _details.Catalog is null;
        _activeTab = PageTab.Info;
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

    internal void Close()
    {
        EndVisit();
        Hide();
        ResetBody();
    }

    private void Play(NesLibraryGame game, NesSavepoint? savepoint = null) =>
        _playGame(game, _details.Catalog, savepoint);

    private void EndVisit()
    {
        _visit?.Cancel();
        _visit?.Dispose();
        _visit = null;
        _pendingDetails = null;
        _chosenDefault = null;
        _pictureLoads.Clear();
        _pictureTextures.Clear();
    }

    public override void _ExitTree() => EndVisit();

    public override void _Process(double delta)
    {
        if (!IsVisibleInTree() || _activeTab != PageTab.Info || IsGalleryOpen)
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
        if (_playthrough is { SavepointOpen: true } waiting)
            return waiting.HandleInput(input);

        if (_activeTab == PageTab.Info && input is InputEventJoypadMotion { Axis: JoyAxis.LeftY or JoyAxis.LeftX } motion)
        {
            if (motion.Axis == JoyAxis.LeftY && Mathf.Abs(motion.AxisValue) > ScrollStickDeadZone)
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
            int count = _playthrough is null ? 2 : 3;
            SelectTab((PageTab)(((int)_activeTab + (previous ? count - 1 : 1)) % count));
            return true;
        }

        if (_activeTab == PageTab.Playthrough)
            return _playthrough!.HandleInput(input);
        if (_activeTab == PageTab.Releases && IsShortcut(input, JoyButton.X, Key.X))
        {
            var focus = GetViewport().GuiGetFocusOwner();
            if (_owned.FirstOrDefault(row => row.Button == focus).Release is { } release)
                SetDefaultRelease(release);
            return true;
        }
        if (_activeTab == PageTab.Info && HandleGalleryNavigation(input))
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

        // Scroll past the final owned row so other releases can be read without taking focus.
        if (down && GetViewport().GuiGetFocusOwner() == _owned[^1].Button)
        {
            _releases.ScrollVertical += 105;
            return true;
        }
        if (up && (_owned[^1].Button.GetGlobalRect().End.Y < _releases.GlobalPosition.Y ||
            (_releases.ScrollVertical > 0 && GetViewport().GuiGetFocusOwner() == _owned[0].Button)))
        {
            _releases.ScrollVertical -= 105;
            return true;
        }
        return false;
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
            details = await Task.Run(() => _core.GetGameDetailsAsync(game, DeviceBadge.IsDeck, token), token);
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
        if (IsGalleryOpen || _activeTab == PageTab.Playthrough)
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
        bool favoriteFocused = focus == _favorite;
        var screenshot = _galleryPictures.FirstOrDefault(picture => picture.Button == focus).Url;
        var release = _owned.FirstOrDefault(row => row.Button == focus).Release?.LocalGame?.FileSha1;
        // A lookup started earlier in this visit can still carry the previous default.
        if (_chosenDefault is { } chosen && details.GameId == chosen.GameId &&
            details.Releases.FirstOrDefault(row => row.LocalGame?.FileSha1 == chosen.FileSha1) is { } selected)
            details = details with { Default = selected };

        _details = details;
        _lookingUp = false;
        Render();
        if (releasesActive && release is not null)
            _owned.FirstOrDefault(row => row.Release.LocalGame?.FileSha1 == release).Button?.GrabFocus();
        else if (!releasesActive && favoriteFocused)
            _favorite.GrabFocus();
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

    private void LoadPictures(CancellationToken token)
    {
        foreach (string url in _pictures.Select(picture => picture.Url).Distinct())
        {
            if (_pictureTextures.TryGetValue(url, out var texture))
                ShowPicture(url, texture);
            else if (_core.GetCachedScreenshotPath(url) is { } path)
            {
                using var image = Image.LoadFromFile(path);
                ShowPicture(url, ArtworkTexture(image));
            }
            else if (_pictureLoads.Add(url))
                _ = LoadPictureAsync(url, token);
        }
    }

    private async Task LoadPictureAsync(string url, CancellationToken token)
    {
        Texture2D? texture = null;
        try
        {
            var path = await _core.GetScreenshotPathAsync(url, token);
            if (path is not null && !token.IsCancellationRequested)
            {
                using var picture = await Task.Run(() => Image.LoadFromFile(path), token);
                if (!token.IsCancellationRequested)
                    texture = ArtworkTexture(picture);
            }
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

    private void ShowPicture(string url, Texture2D? texture)
    {
        if (texture is not null)
        {
            _pictureTextures[url] = texture;
            SizeGalleryPictures(url, texture);
        }
        foreach (var tile in _pictures.Where(picture => picture.Url == url))
        {
            tile.Texture.Texture = texture;
            tile.Placeholder.Text = tile.Fallback;
            tile.Placeholder.Visible = texture is null;
        }
        if (IsGalleryOpen)
            UpdateGalleryViewer();
    }

    private void Render()
    {
        ResetBody();
        _info = Scrolling(BuildInfo());
        _info.FollowFocus = true;
        _releases = Scrolling(BuildReleases());
        _releases.FollowFocus = true;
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
        _releasesTab.Text = $"RELEASES ({_details.OwnedReleaseCount})";
        SelectTab(_activeTab == PageTab.Playthrough && _playthrough is null ? PageTab.Info : _activeTab);
    }

    private void ResetBody()
    {
        CloseGallery(restoreFocus: false);
        Clear(_body);
        _playthrough = null;
        _owned.Clear();
        _pictures.Clear();
        _galleryPictures.Clear();
    }

    private void SelectTab(PageTab tab)
    {
        StopGameInfoScroll();
        _activeTab = tab;
        _infoTab.SetPressedNoSignal(tab == PageTab.Info);
        _releasesTab.SetPressedNoSignal(tab == PageTab.Releases);
        _playthroughTab.SetPressedNoSignal(tab == PageTab.Playthrough);
        _info.Visible = tab == PageTab.Info;
        _releases.Visible = tab == PageTab.Releases;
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
                FocusGameInfoStart();
                SetHints(_hint, ("L-Stick", "Scroll"), ("D-Pad", "Move"), ("B", "Back"), ("A", "Select"));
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

    private bool CanSetDefaultRelease(NesReleaseDetails release) =>
        _details.GameId is not null && release.LocalGame is not null && release != _details.Default;

    private void UpdateReleaseHint(NesReleaseDetails release)
    {
        if (CanSetDefaultRelease(release))
            SetHints(_hint, ("X", "Set as default"), ("B", "Back"), ("A", "Play"));
        else
            SetHints(_hint, ("B", "Back"), ("A", "Play"));
    }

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
        // The reference lists X first among the actions (game-playthrough).
        var hints = new List<(string Mark, string Action)>();
        if (tab.OffersContinue)
            hints.Add(("X", "Play from here"));
        if (tab.CanSwitchVideo)
            hints.Add(("L2|R2", tab.SelectorHint));
        hints.AddRange([("RS", "Hold ◀ ▶: rewind / fast 4–12×"), ("L1|R1", "Tabs"), ("B", "Back"), ("A", tab.Hint)]);
        SetHints(_hint, hints.ToArray());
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
        _chosenDefault = (gameId, fileSha1);
        ApplyDetails(_details with { Default = release }, visit.Token);
    }

    private void FocusGameInfoStart()
    {
        _play.GrabFocus();
        RevealScrollStart(_info);
    }

    private void FocusReleaseStart()
    {
        var preferred = _owned.First(pair => pair.Release == _details.Default).Button;
        preferred.GrabFocus();
        UpdateReleaseHint(_details.Default);
        var scroll = _releases;
        Callable.From(() =>
        {
            if (!GodotObject.IsInstanceValid(preferred) || !preferred.HasFocus())
                return;

            // Keep a saved default outside the initial viewport in view.
            float bottomAtStart = preferred.GetGlobalRect().End.Y - scroll.GlobalPosition.Y + scroll.ScrollVertical;
            // ApplyDetails queues its saved offset after this callback.
            if (bottomAtStart <= scroll.Size.Y)
                scroll.ScrollVertical = 0;
        }).CallDeferred();
    }

    private VBoxContainer BuildInfo()
    {
        var catalog = _details.Catalog;
        var content = Stack(24);
        var header = Row(48);
        content.AddChild(header);
        var cover = Picture(catalog?.DetailsPictureFor(_details.System)?.Url, _details.Title, out _, out _);
        cover.CustomMinimumSize = new Vector2(554, 416);
        cover.SizeFlagsVertical = SizeFlags.ShrinkBegin;
        header.AddChild(cover);

        var summary = Stack(12);
        summary.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        header.AddChild(summary);
        summary.AddChild(Paragraph(_details.Title, 39, bold: true));
        int? year = catalog?.Year ?? _details.Default.Catalog?.Year;
        string system = _details.System.Label();
        summary.AddChild(IdentityLine(year is { } value ? $"{system} · {value}" : system, _details.AllTimeRank));

        var actions = Row(14);
        summary.AddChild(actions);
        _play = new Button
        {
            Text = _lookingUp ? "Play local copy" : "Play",
            CustomMinimumSize = new Vector2(206, 48),
            SizeFlagsHorizontal = SizeFlags.ShrinkBegin,
        };
        _play.AddThemeFontSizeOverride("font_size", 21);
        _play.AddThemeColorOverride("font_color", Colors.White);
        _play.AddThemeColorOverride("font_focus_color", Colors.White);
        _play.AddThemeStyleboxOverride("normal", Surface(new Color("#2f9e44"), 0));
        _play.AddThemeStyleboxOverride("hover", Surface(new Color("#36a54b"), 0));
        _play.AddThemeStyleboxOverride("pressed", Surface(new Color("#27863a"), 0));
        _play.Pressed += () => Play(_details.Default.LocalGame!);
        actions.AddChild(_play);

        _favorite = new Button
        {
            Name = "FavoriteGame",
            CustomMinimumSize = new Vector2(148, 48),
        };
        _favorite.AddThemeFontSizeOverride("font_size", 16);
        _favorite.Pressed += ToggleFavorite;
        actions.AddChild(_favorite);
        _play.FocusNeighborLeft = _play.GetPathTo(_play);
        _play.FocusNeighborRight = _play.GetPathTo(_favorite);
        _favorite.FocusNeighborLeft = _favorite.GetPathTo(_play);
        _favorite.FocusNeighborRight = _favorite.GetPathTo(_favorite);
        SetFavoriteLabel(false);
        RefreshFavorite();

        if (_lookingUp)
            summary.AddChild(Text("Looking up game info…", 16, QuietColor));
        else if (_details.CatalogState == NesCatalogState.NotFound)
            summary.AddChild(Text("Not in the database", 17, QuietColor));
        else if (_details.CatalogState == NesCatalogState.Unavailable)
            summary.AddChild(Text("Game info unavailable", 17, QuietColor));
        else if (_details.CatalogState == NesCatalogState.Found && !_details.Default.VerifiedCopy)
            summary.AddChild(UnverifiedNote());

        var lastPlayed = Stack(2);
        lastPlayed.AddChild(Text("LAST PLAYED", 11, QuietColor));
        lastPlayed.AddChild(Text(Played(_details.LastPlayed), 16));
        summary.AddChild(lastPlayed);

        var facts = Stack(0);
        summary.AddChild(facts);
        AddFact(facts, "Developer", catalog?.Developer);
        AddFact(facts, "Publisher", _details.Default.Catalog?.Publisher);
        AddFact(facts, "Genre", catalog?.Genre);
        AddFact(facts, "Players", catalog?.Players?.ToString());

        if (!string.IsNullOrWhiteSpace(catalog?.About))
        {
            var about = Stack(7);
            about.AddChild(Text("About", 20, bold: true));
            about.AddChild(Paragraph(catalog.About, 18));
            content.AddChild(about);
        }

        if (!string.IsNullOrWhiteSpace(catalog?.Impact) || !string.IsNullOrWhiteSpace(catalog?.Significance))
        {
            var section = Stack(7);
            section.AddChild(Text("Why it matters", 20, bold: true));
            var prose = Stack(4);
            if (!string.IsNullOrWhiteSpace(catalog!.Impact))
                prose.AddChild(Paragraph(catalog.Impact, 18, bold: true));
            if (!string.IsNullOrWhiteSpace(catalog.Significance))
                prose.AddChild(Paragraph(catalog.Significance, 18));
            var emphasis = Surface(TileColor, 0);
            emphasis.BorderWidthLeft = 3;
            section.AddChild(Panel(prose, emphasis, 14, 11));
            content.AddChild(section);
        }

        AddGallery(content, catalog?.GalleryPicturesFor(_details.System));
        return content;
    }

    internal void RefreshFavorite()
    {
        if (_visit is null)
            return;
        try { SetFavoriteLabel(_core.IsFavorite(_details)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            GD.PushWarning(error.Message);
        }
    }

    private void ToggleFavorite()
    {
        try
        {
            bool favorite = !_core.IsFavorite(_details);
            _core.SetFavorite(_details, favorite);
            SetFavoriteLabel(favorite);
            ShowError(null);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            GD.PushWarning(error.Message);
            ShowError("Could not save your Favorites.");
        }
    }

    private void SetFavoriteLabel(bool favorite)
    {
        _favorite.Text = favorite ? "★  Favorited" : "☆  Favorite";
        _favorite.AccessibilityName = favorite ? "Remove from Favorites" : "Add to Favorites";
    }

    private VBoxContainer BuildReleases()
    {
        var content = Stack(11);
        int ownedReleases = _details.OwnedReleaseCount;
        int ownedFiles = _details.Releases.Sum(row => row.OwnedFiles.Count);
        var heading = Row(8);
        var ownedTitle = Text("RELEASES YOU OWN", 14, QuietColor);
        ownedTitle.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        heading.AddChild(ownedTitle);
        heading.AddChild(Text($"{ownedReleases} {(ownedReleases == 1 ? "release" : "releases")} · " +
            $"{ownedFiles} {(ownedFiles == 1 ? "file" : "files")}", 14, QuietColor));
        content.AddChild(heading);
        content.AddChild(Panel(Columns(ReleaseColumns.Select(column => column.Label).ToArray(), true),
            new StyleBoxEmpty(), 14, 0));

        bool showingOther = false;
        bool mixedSystems = _details.Releases.Any(release => release.SystemLabel != _details.Default.SystemLabel);
        foreach (var release in _details.Releases)
        {
            if (release.LocalGame is null && !showingOther)
            {
                showingOther = true;
                content.AddChild(Text("OTHER RELEASES", 14, QuietColor));
            }

            var catalog = release.Catalog;
            string releaseLabel = mixedSystems
                ? $"{release.SystemLabel} · {release.Label}" : release.Label;
            var columns = Columns(
            [
                releaseLabel,
                catalog?.Year?.ToString() ?? "—",
                catalog?.Publisher ?? "—",
                "",
                release.LocalGame is null ? "—" : release.VerifiedCopy ? "Verified copy" : "Unverified copy",
                release.LocalGame is null ? "—" : Played(release.LastPlayed),
                !_lookingUp && release == _details.Default ? "Default" : "",
            ], false, release);
            var row = new PanelContainer();
            var padding = Inset(14, 11);
            padding.MouseFilter = MouseFilterEnum.Ignore;
            padding.AddChild(columns);

            if (release.LocalGame is not null)
            {
                var style = Surface(SurfaceColor);
                style.SetContentMarginAll(0);
                row.AddThemeStyleboxOverride("panel", style);
                var button = new Button
                {
                    Flat = true,
                    CustomMinimumSize = new Vector2(0, 65),
                    AccessibilityName = releaseLabel,
                    AccessibilityDescription = DeviceBadge.StatusText(release.DeviceResult?.Status),
                };
                button.Pressed += () => Play(release.LocalGame);
                button.FocusEntered += () => UpdateReleaseHint(release);
                row.AddChild(button);
                if (_owned.Count == 0)
                    button.FocusEntered += () => RevealScrollStart(_releases);
                _owned.Add((button, release));
            }
            else
            {
                row.AddThemeStyleboxOverride("panel", new StyleBoxEmpty());
                DashedOutline(row, 3);
                columns.Modulate = new Color(1, 1, 1, 0.72f);
            }

            row.AddChild(padding);
            content.AddChild(row);
        }
        return content;
    }

    internal void ShowError(string? message)
    {
        _error.Text = message ?? "";
        ((Control)_error.GetParent()).Visible = message is not null;
    }

    private static Control DeviceStatus(NesCatalogVerificationResult? result)
    {
        var column = Stack(2);
        var verdict = Row(6);
        verdict.AddChild(DeviceBadge.StatusIcon(result?.Status));
        verdict.AddChild(Text(DeviceBadge.StatusText(result?.Status), 16));
        column.AddChild(verdict);
        if (!string.IsNullOrWhiteSpace(result?.Reason))
            column.AddChild(Paragraph(result.Reason, 13, QuietColor));
        column.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        return column;
    }

    private static string Played(DateTimeOffset? lastPlayed)
    {
        if (lastPlayed is null)
            return "Never";
        int days = (DateTimeOffset.Now.Date - lastPlayed.Value.LocalDateTime.Date).Days;
        return days switch { <= 0 => "Today", 1 => "Yesterday", _ => $"{days} days ago" };
    }

    private HBoxContainer IdentityLine(string subtitle, AllTimeRank? rank = null)
    {
        var line = Row(10);
        line.AddChild(Text(subtitle, 17, QuietColor));
        if (rank is not null)
        {
            var chip = Surface(ButtonColor, radius: 4);
            line.AddChild(Panel(Text($"#{rank.Rank} of the all-time best", 14, bold: true), chip, 8, 4));
        }
        if (_details.ShowVerifiedChip)
        {
            var verification = Row(6);
            verification.AddChild(DeviceBadge.Pair(_details.Default.DeviceResult?.Status));
            verification.AddChild(Text($"Verified on {DeviceBadge.Name}", 14));
            line.AddChild(Panel(verification, Surface(ButtonColor, radius: 4), 8, 4));
        }
        return line;
    }

    private HBoxContainer Columns(string[] values, bool headings, NesReleaseDetails? release = null)
    {
        var line = Row(12);
        line.MouseFilter = MouseFilterEnum.Ignore;
        for (int index = 0; index < ReleaseColumns.Length; index++)
        {
            var column = ReleaseColumns[index];
            var cell = ReleaseCell(index, values[index], headings, release?.DeviceResult);
            cell.CustomMinimumSize = new Vector2(column.Width, 0);
            if (column.Expand)
                cell.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            line.AddChild(cell);
        }
        line.MouseBehaviorRecursive = MouseBehaviorRecursiveEnum.Disabled;
        return line;
    }

    private static Control ReleaseCell(int index, string value, bool heading, NesCatalogVerificationResult? result)
    {
        if (index == 3 && !heading)
            return DeviceStatus(result);
        if (index == 6 && value.Length > 0)
        {
            var badge = Panel(Text(value.ToUpperInvariant(), 12), Surface(ButtonColor, radius: 3), 7, 2);
            badge.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
            badge.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            var column = new MarginContainer();
            column.AddChild(badge);
            return column;
        }

        var label = Paragraph(heading ? value.ToUpperInvariant() : value, heading ? 12 : 16,
            heading ? QuietColor : null, bold: !heading && index == 0);
        label.VerticalAlignment = VerticalAlignment.Center;
        if (index != 3)
            return label;

        var device = Row(5);
        device.AddChild(DeviceBadge.DeviceIcon());
        label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        device.AddChild(label);
        return device;
    }

    private void AddFact(VBoxContainer facts, string name, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;
        var line = Row(12);
        var title = Text(name, 16, QuietColor);
        title.CustomMinimumSize = new Vector2(114, 0);
        line.AddChild(title);
        var detail = Paragraph(value, 16);
        detail.HorizontalAlignment = HorizontalAlignment.Right;
        detail.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        line.AddChild(detail);
        var rule = new StyleBoxFlat { DrawCenter = false, BorderWidthBottom = 1, BorderColor = LineColor };
        facts.AddChild(Panel(line, rule, 0, 6));
    }

    private Button Tab(string name, PageTab tab) => TabButton(name, () => SelectTab(tab));

    private PanelContainer Picture(string? url, string fallback, out TextureRect texture, out Label placeholder)
    {
        var style = Surface(TileColor);
        var panel = new PanelContainer();
        panel.AddThemeStyleboxOverride("panel", style);
        bool available = !string.IsNullOrWhiteSpace(url);
        placeholder = Paragraph(available ? "Loading picture…" : fallback, 18, bold: true);
        placeholder.HorizontalAlignment = HorizontalAlignment.Center;
        placeholder.VerticalAlignment = VerticalAlignment.Center;
        placeholder.MouseFilter = MouseFilterEnum.Ignore;
        panel.AddChild(placeholder);
        texture = Artwork();
        panel.AddChild(texture);
        if (available)
            _pictures.Add((url!, texture, placeholder, fallback));
        return panel;
    }

    private PanelContainer UnverifiedNote()
    {
        var style = Surface(SurfaceColor, 0);
        var panel = Panel(Paragraph("Unverified · This file is not a known good copy.", 16), style, 10, 8);
        DashedOutline(panel, 3);
        return panel;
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
