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
    internal static readonly bool SteamDeck = System.Environment.GetEnvironmentVariable("SteamDeck") == "1";
    private static readonly string DeviceName = NesCore.DeviceName(SteamDeck);
    private static readonly Color Quiet = new("#626262");
    private static readonly Color Line = new("#b7b7b7");
    private static readonly (string Label, int Width, bool Expand)[] ReleaseColumns =
    [
        ("Version", 175, true), ("Year", 55, false), ("Publisher", 140, true),
        (DeviceName, 210, true), ("Your copy", 98, false), ("Last played", 117, false), ("", 72, false),
    ];

    private readonly NesCore _core;
    private readonly System.Action<NesLibraryGame> _playGame;
    private readonly System.Action _back;
    private readonly List<(Button Button, NesReleaseDetails Release)> _owned = [];
    private readonly List<(string Url, TextureRect Texture, Label Placeholder, string Fallback)> _pictures = [];
    private readonly Dictionary<string, Texture2D> _pictureTextures = [];
    private readonly HashSet<string> _pictureLoads = [];
    private readonly VBoxContainer _body = PageViewport();
    private Button _infoTab = null!, _releasesTab = null!, _playthroughTab = null!, _play = null!;
    private Label _hint = null!, _error = null!;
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

    internal GamePageScreen(NesCore core, System.Action<NesLibraryGame> playGame, System.Action back)
    {
        _core = core;
        _playGame = playGame;
        _back = back;
    }

    public override void _Ready()
    {
        AddThemeConstantOverride("separation", 0);
        var tabs = Row(8);
        tabs.AddChild(Text("L1", 14, Quiet));
        _infoTab = Tab("Game info", PageTab.Info);
        _releasesTab = Tab("Releases", PageTab.Releases);
        _playthroughTab = Tab("Playthrough", PageTab.Playthrough);
        tabs.AddChild(_infoTab);
        tabs.AddChild(_releasesTab);
        tabs.AddChild(_playthroughTab);
        tabs.AddChild(Text("R1", 14, Quiet));
        AddChild(Bar(tabs, footer: false, verticalPadding: 10));

        AddChild(_body);
        _error = Text("", 16, new Color("#803127"));
        var errorInset = Inset(PageSideInset, 5);
        errorInset.AddChild(_error);
        AddChild(errorInset);
        errorInset.Hide();
        _hint = Text("", 14, Quiet);
        _hint.HorizontalAlignment = HorizontalAlignment.Right;
        AddChild(Bar(_hint, footer: true, verticalPadding: 10));
        BuildGalleryViewer();
    }

    internal void Open(NesLibraryGame game, bool catalogEnabled)
    {
        var cached = catalogEnabled ? _core.GetCachedGameDetails(game, SteamDeck) : null;
        _details = cached ?? NesGameDetails.Local(game);
        _lookingUp = catalogEnabled && cached is null;
        _activeTab = PageTab.Info;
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
            details = await Task.Run(() => _core.GetGameDetailsAsync(game, SteamDeck, token), token);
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
                ShowPicture(url, image is not null && !image.IsEmpty() ? ImageTexture.CreateFromImage(image) : null);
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
                if (!token.IsCancellationRequested && picture is not null && !picture.IsEmpty())
                    texture = ImageTexture.CreateFromImage(picture);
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
            _pictureTextures[url] = texture;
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
        if (_details.Playthrough is { } playthrough)
        {
            _playthrough = new PlaythroughTab(_core, playthrough);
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
                playthrough.Stop();
        }
        switch (tab)
        {
            case PageTab.Info:
                FocusGameInfoStart();
                _hint.Text = _galleryPictures.Count == 0
                    ? "L-Stick   Scroll     Ⓑ   Back     Ⓐ   Play"
                    : "L-Stick   Scroll     D-Pad   Pictures     Ⓑ   Back     Ⓐ   Select";
                break;
            case PageTab.Releases:
                FocusReleaseStart();
                break;
            case PageTab.Playthrough:
                _hint.Text = "Ⓧ   Pause / resume     ← / →   Seek 10 s     Ⓑ   Back     Ⓐ   Go to chapter";
                break;
        }
        if (tab != PageTab.Playthrough && !IsGalleryOpen)
            ApplyPendingDetails();
    }

    private bool CanSetDefaultRelease(NesReleaseDetails release) =>
        _details.GameId is not null && release.LocalGame is not null && release != _details.Default;

    private void UpdateReleaseHint(NesReleaseDetails release)
    {
        _hint.Text = CanSetDefaultRelease(release)
            ? "Ⓧ   Set as default     Ⓑ   Back     Ⓐ   Play"
            : "Ⓑ   Back     Ⓐ   Play";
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
        var header = Row(36);
        content.AddChild(header);
        var cover = Picture(catalog?.CoverPicture?.Url, _details.Title, out _, out _);
        cover.CustomMinimumSize = new Vector2(496, 372);
        cover.SizeFlagsVertical = SizeFlags.ShrinkBegin;
        header.AddChild(cover);

        var summary = Stack(12);
        summary.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        header.AddChild(summary);
        summary.AddChild(Paragraph(_details.Title, 43, bold: true));
        int? year = catalog?.Year ?? _details.Default.Catalog?.Year;
        summary.AddChild(IdentityLine(year is { } value ? $"NES · {value}" : "NES", _details.AllTimeRank));

        _play = new Button
        {
            Text = _lookingUp ? "Play local copy" : "Play",
            CustomMinimumSize = new Vector2(206, 48),
            SizeFlagsHorizontal = SizeFlags.ShrinkBegin,
        };
        _play.AddThemeFontSizeOverride("font_size", 21);
        _play.Pressed += () => _playGame(_details.Default.LocalGame!);
        summary.AddChild(_play);

        if (_lookingUp)
            summary.AddChild(Text("Looking up game info…", 16, Quiet));
        else if (_details.CatalogState == NesCatalogState.NotFound)
            summary.AddChild(Text("Not in the database", 17, Quiet));
        else if (_details.CatalogState == NesCatalogState.Unavailable)
            summary.AddChild(Text("Game info unavailable", 17, Quiet));
        else if (_details.CatalogState == NesCatalogState.Found && !_details.Default.VerifiedCopy)
            summary.AddChild(UnverifiedNote());

        var facts = Stack(0);
        summary.AddChild(facts);
        AddFact(facts, "Developer", catalog?.Developer);
        AddFact(facts, "Publisher", _details.Default.Catalog?.Publisher);
        AddFact(facts, "Genre", catalog?.Genre);
        AddFact(facts, "Players", catalog?.Players?.ToString());
        AddFact(facts, "Last played", Played(_details.Releases.Max(release => release.LastPlayed)));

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
            var emphasis = new StyleBoxFlat { BgColor = new Color("#eeeeee"), BorderColor = Quiet, BorderWidthLeft = 3 };
            section.AddChild(Panel(prose, emphasis, 14, 11));
            content.AddChild(section);
        }

        AddGallery(content, catalog?.Pictures);
        return content;
    }

    private VBoxContainer BuildReleases()
    {
        var content = Stack(11);
        var heading = Row(14);
        var title = Text(_details.Title, 26, bold: true);
        title.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        heading.AddChild(title);
        heading.AddChild(IdentityLine("NES"));
        content.AddChild(heading);
        content.AddChild(Text("Releases you own", 18, bold: true));
        content.AddChild(Panel(Columns(ReleaseColumns.Select(column => column.Label).ToArray(), true),
            new StyleBoxEmpty(), 14, 0));

        bool showingOther = false;
        foreach (var release in _details.Releases)
        {
            if (release.LocalGame is null && !showingOther)
            {
                showingOther = true;
                content.AddChild(Text("Other releases", 18, bold: true));
            }

            var catalog = release.Catalog;
            var columns = Columns(
            [
                release.Label,
                catalog?.Year?.ToString() ?? "—",
                catalog?.Publisher ?? "—",
                DeviceStatus(release.DeviceResult),
                release.LocalGame is null ? "—" : release.VerifiedCopy ? "Verified" : "Unverified",
                release.LocalGame is null ? "—" : Played(release.LastPlayed),
                !_lookingUp && release == _details.Default ? "Default" : "",
            ], false);
            var style = new StyleBoxFlat
            {
                BgColor = release.LocalGame is null ? new Color("#dfdfdf") : new Color("#efefef"),
                BorderColor = Line,
            };
            style.SetBorderWidthAll(1);
            var row = new PanelContainer();
            row.AddThemeStyleboxOverride("panel", style);
            var padding = Inset(13, 11);
            padding.MouseFilter = MouseFilterEnum.Ignore;
            padding.AddChild(columns);

            if (release.LocalGame is not null)
            {
                var button = new Button
                {
                    Flat = true,
                    CustomMinimumSize = new Vector2(0, 50),
                    AccessibilityName = release.Label,
                };
                button.Pressed += () => _playGame(release.LocalGame);
                button.FocusEntered += () => UpdateReleaseHint(release);
                row.AddChild(button);
                if (_owned.Count == 0)
                    button.FocusEntered += () => RevealScrollStart(_releases);
                _owned.Add((button, release));
            }
            else
                columns.Modulate = new Color(1, 1, 1, 0.65f);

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

    private static string DeviceStatus(NesCatalogVerificationResult? result)
    {
        string verdict = result?.Status switch
        {
            "works" => "✓ Works",
            "attention" => "! Needs attention",
            "does_not_work" => "⊘ Does not work",
            _ => "? Unknown",
        };
        return string.IsNullOrWhiteSpace(result?.Reason) ? verdict : $"{verdict}\n{result.Reason}";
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
        line.AddChild(Text(subtitle, 17, Quiet));
        if (rank is not null)
        {
            var chip = new StyleBoxFlat { BgColor = new Color("#eeeeee"), BorderColor = Line };
            chip.SetBorderWidthAll(1);
            chip.SetCornerRadiusAll(4);
            line.AddChild(Panel(Text($"#{rank.Rank} of the all-time best", 14, bold: true), chip, 8, 4));
        }
        if (_details.ShowVerifiedChip)
        {
            var chip = new StyleBoxFlat { BgColor = new Color("#dce9de"), BorderColor = new Color("#90aa95") };
            chip.SetBorderWidthAll(1);
            chip.SetCornerRadiusAll(4);
            line.AddChild(Panel(Text($"✓ Verified on {DeviceName}", 14, new Color("#244a30"), bold: true), chip, 8, 4));
        }
        return line;
    }

    private HBoxContainer Columns(string[] values, bool headings)
    {
        var line = Row(12);
        line.MouseFilter = MouseFilterEnum.Ignore;
        for (int index = 0; index < ReleaseColumns.Length; index++)
        {
            var column = ReleaseColumns[index];
            var label = Paragraph(values[index], headings ? 13 : 16, bold: headings || index == 0 || index == 6);
            label.MouseFilter = MouseFilterEnum.Ignore;
            label.CustomMinimumSize = new Vector2(column.Width, 0);
            label.VerticalAlignment = VerticalAlignment.Center;
            if (column.Expand)
                label.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            line.AddChild(label);
        }
        return line;
    }

    private void AddFact(VBoxContainer facts, string name, string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return;
        var line = Row(12);
        var title = Text(name, 16, Quiet);
        title.CustomMinimumSize = new Vector2(114, 0);
        line.AddChild(title);
        var detail = Paragraph(value, 16);
        detail.HorizontalAlignment = HorizontalAlignment.Right;
        detail.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        line.AddChild(detail);
        var rule = new StyleBoxFlat { DrawCenter = false, BorderWidthBottom = 1, BorderColor = Line };
        facts.AddChild(Panel(line, rule, 0, 6));
    }

    private Button Tab(string name, PageTab tab)
    {
        var button = new Button { Text = name, ToggleMode = true, FocusMode = FocusModeEnum.None };
        button.CustomMinimumSize = new Vector2(134, 36);
        button.AddThemeFontSizeOverride("font_size", 17);
        button.Pressed += () => SelectTab(tab);
        return button;
    }

    private PanelContainer Picture(string? url, string fallback, out TextureRect texture, out Label placeholder)
    {
        var style = new StyleBoxFlat { BgColor = new Color("#d7d7d7"), BorderColor = Line };
        style.SetBorderWidthAll(1);
        var panel = new PanelContainer();
        panel.AddThemeStyleboxOverride("panel", style);
        bool available = !string.IsNullOrWhiteSpace(url);
        placeholder = Paragraph(available ? "Loading picture…" : fallback, 18, bold: true);
        placeholder.HorizontalAlignment = HorizontalAlignment.Center;
        placeholder.VerticalAlignment = VerticalAlignment.Center;
        placeholder.MouseFilter = MouseFilterEnum.Ignore;
        panel.AddChild(placeholder);
        texture = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            MouseFilter = MouseFilterEnum.Ignore,
            TextureFilter = TextureFilterEnum.Nearest,
        };
        panel.AddChild(texture);
        if (available)
            _pictures.Add((url!, texture, placeholder, fallback));
        return panel;
    }

    private PanelContainer UnverifiedNote()
    {
        var style = new StyleBoxFlat { BgColor = new Color("#efefef") };
        var panel = Panel(Paragraph("Unverified · This file is not a known good copy.", 16), style, 10, 8);
        panel.Draw += () =>
        {
            var corner = new Vector2(0.5f, 0.5f);
            var topRight = new Vector2(panel.Size.X - 0.5f, 0.5f);
            var bottomLeft = new Vector2(0.5f, panel.Size.Y - 0.5f);
            var end = panel.Size - corner;
            panel.DrawDashedLine(corner, topRight, Line, dash: 3);
            panel.DrawDashedLine(topRight, end, Line, dash: 3);
            panel.DrawDashedLine(end, bottomLeft, Line, dash: 3);
            panel.DrawDashedLine(bottomLeft, corner, Line, dash: 3);
        };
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
