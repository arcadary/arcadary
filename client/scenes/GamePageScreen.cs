using Arcadary.Core;
using Godot;
using System.Text.Json;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

internal sealed partial class GamePageScreen : VBoxContainer
{
    private enum PageTab { Info, Releases, Playthrough }

    private const int ContentInset = 48;
    private static readonly bool SteamDeck = System.Environment.GetEnvironmentVariable("SteamDeck") == "1";
    private static readonly string DeviceName = SteamDeck ? "Steam Deck" : "Steam Machine";
    private static readonly Color Quiet = new("#626262");
    private static readonly Color Line = new("#b7b7b7");
    private static readonly (string Label, int Width, bool Expand)[] ReleaseColumns =
    [
        ("Version", 175, true), ("Year", 55, false), ("Publisher", 140, true),
        (DeviceName, 210, true), ("Your copy", 98, false), ("Last played", 117, false), ("", 72, false),
    ];

    private readonly NesCore _core;
    private readonly System.Action<NesLibraryGame, string?> _playGame;
    private readonly System.Action _back;
    private readonly List<(Button Button, NesReleaseDetails Release)> _owned = [];
    private readonly List<(string Url, TextureRect Texture, Label Placeholder)> _pictures = [];
    private readonly VBoxContainer _body = Stack(0);
    private Button _infoTab = null!, _releasesTab = null!, _playthroughTab = null!, _play = null!;
    private Label _hint = null!, _error = null!;
    private ScrollContainer _info = null!, _releases = null!;
    private PlaythroughTab? _playthrough;
    private NesGameDetails _details = null!;
    private CancellationTokenSource? _visit;
    private PageTab _activeTab;
    private bool _lookingUp;

    internal GamePageScreen(NesCore core, System.Action<NesLibraryGame, string?> playGame, System.Action back)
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
        _releasesTab = Tab("Releases (1)", PageTab.Releases);
        _playthroughTab = Tab("Playthrough", PageTab.Playthrough);
        tabs.AddChild(_infoTab);
        tabs.AddChild(_releasesTab);
        tabs.AddChild(_playthroughTab);
        tabs.AddChild(Text("R1", 14, Quiet));
        AddChild(Bar(tabs, footer: false, verticalPadding: 10));

        _body.SizeFlagsVertical = SizeFlags.ExpandFill;
        AddChild(_body);
        _error = Text("", 16, new Color("#803127"));
        var errorInset = Inset(ContentInset, 5);
        errorInset.AddChild(_error);
        AddChild(errorInset);
        errorInset.Hide();
        _hint = Text("", 14, Quiet);
        _hint.HorizontalAlignment = HorizontalAlignment.Right;
        AddChild(Bar(_hint, footer: true, verticalPadding: 10));
    }

    internal void Open(NesLibraryGame game, bool catalogEnabled)
    {
        _details = NesGameDetails.Local(game);
        _lookingUp = catalogEnabled;
        _activeTab = PageTab.Info;
        _visit = new CancellationTokenSource();
        ShowError(null);
        Show();
        Render();
        if (catalogEnabled)
            _ = LoadDetailsAsync(game, _visit.Token);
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
    }

    public override void _ExitTree() => EndVisit();

    internal bool HandleInput(InputEvent input)
    {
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

        bool down = input.IsActionPressed("ui_down", allowEcho: true);
        bool up = input.IsActionPressed("ui_up", allowEcho: true);
        if (!down && !up)
            return false;
        if (_activeTab == PageTab.Info)
        {
            _info.ScrollVertical += down ? 110 : -110;
            return true;
        }

        // Scroll past the final owned row so other releases can be read without taking focus.
        if (down && GetViewport().GuiGetFocusOwner() == _owned[^1].Button)
        {
            _releases.ScrollVertical += 105;
            return true;
        }
        if (up && _owned[^1].Button.GetGlobalRect().End.Y < _releases.GlobalPosition.Y)
        {
            _releases.ScrollVertical -= 105;
            return true;
        }
        return false;
    }

    private async Task LoadDetailsAsync(NesLibraryGame game, CancellationToken token)
    {
        try
        {
            var details = await Task.Run(() => _core.GetGameDetailsAsync(game, SteamDeck, token), token);
            if (token.IsCancellationRequested)
                return;
            _details = details;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException or
            InvalidDataException or JsonException)
        {
            if (token.IsCancellationRequested)
                return;
            GD.PushWarning(error.ToString());
            _details = NesGameDetails.Local(game, NesCatalogState.Unavailable);
        }

        _lookingUp = false;
        Render();
        await Task.WhenAll(_pictures.Select(picture =>
            LoadPictureAsync(picture.Url, picture.Texture, picture.Placeholder, token)));
    }

    private async Task LoadPictureAsync(string url, TextureRect texture, Label placeholder, CancellationToken token)
    {
        try
        {
            var path = await _core.GetMediaPathAsync(url, token);
            if (path is null || token.IsCancellationRequested)
                return;
            using var picture = await Task.Run(() => Image.LoadFromFile(path), token);
            if (token.IsCancellationRequested || picture is null || picture.IsEmpty())
                return;

            var tile = (PanelContainer)texture.GetParent();
            var border = tile.GetThemeStylebox("panel").GetMinimumSize();
            var bounds = texture.Size.Max(tile.CustomMinimumSize - border);
            if (bounds.X <= 0 && tile.GetParent() is GridContainer grid)
            {
                // The gallery may finish loading while the Releases tab is visible.
                float gutters = (grid.Columns - 1) * grid.GetThemeConstant("h_separation");
                float width = Size.X - 2 * ContentInset - _info.GetVScrollBar().GetCombinedMinimumSize().X - gutters;
                bounds.X = Math.Max(1, width / grid.Columns - border.X);
            }
            var size = picture.GetSize();
            float scale = Math.Min(bounds.Y / size.Y, bounds.X / size.X);
            if (scale < 1)
                picture.Resize(Math.Max(1, (int)(size.X * scale)), Math.Max(1, (int)(size.Y * scale)));
            texture.Texture = ImageTexture.CreateFromImage(picture);
            placeholder.Hide();
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or HttpRequestException or
            InvalidDataException or OperationCanceledException or ArgumentException)
        {
            GD.PushWarning(error.ToString());
        }
    }

    private void Render()
    {
        ResetBody();
        _releasesTab.Text = $"Releases ({_details.Releases.Count})";
        _info = Scrolling(BuildInfo());
        _releases = Scrolling(BuildReleases());
        _releases.FollowFocus = true;
        _body.AddChild(_info);
        _body.AddChild(_releases);
        if (_details.Playthrough is { } playthrough)
        {
            _playthrough = new PlaythroughTab(_core, playthrough, ContentInset);
            _playthrough.Hide();
            _body.AddChild(_playthrough);
        }
        _playthroughTab.Visible = _playthrough is not null;
        SelectTab(_activeTab == PageTab.Playthrough && _playthrough is null ? PageTab.Info : _activeTab);
    }

    private void ResetBody()
    {
        Clear(_body);
        _playthrough = null;
        _owned.Clear();
        _pictures.Clear();
    }

    private void SelectTab(PageTab tab)
    {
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
                _play.GrabFocus();
                _hint.Text = "↑ / ↓   Scroll     L1 / R1   Tabs     Ⓑ   Back     Ⓐ   Play";
                break;
            case PageTab.Releases:
                _owned.First(pair => pair.Release == _details.Default).Button.GrabFocus();
                _hint.Text = "L1 / R1   Tabs     Ⓑ   Back     Ⓐ   Play and make default";
                break;
            case PageTab.Playthrough:
                _hint.Text = "Ⓧ   Pause / resume     ← / →   Seek 10 s     L1 / R1   Tabs     Ⓑ   Back     Ⓐ   Go to chapter";
                break;
        }
    }

    private VBoxContainer BuildInfo()
    {
        var catalog = _details.Catalog;
        var content = Stack(24);
        var header = Row(36);
        content.AddChild(header);
        var cover = Picture(catalog?.CoverPicture?.Url, Title);
        cover.CustomMinimumSize = new Vector2(496, 372);
        cover.SizeFlagsVertical = SizeFlags.ShrinkBegin;
        header.AddChild(cover);

        var summary = Stack(12);
        summary.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        header.AddChild(summary);
        summary.AddChild(Paragraph(Title, 43, bold: true));
        int? year = catalog?.Year ?? _details.Default.Catalog?.Year;
        summary.AddChild(IdentityLine(year is { } value ? $"NES · {value}" : "NES", _details.AllTimeRank));

        _play = new Button
        {
            Text = _lookingUp ? "Play local copy" : "Play",
            CustomMinimumSize = new Vector2(206, 48),
            SizeFlagsHorizontal = SizeFlags.ShrinkBegin,
        };
        _play.AddThemeFontSizeOverride("font_size", 21);
        _play.Pressed += () => _playGame(_details.Default.LocalGame!, null);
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

        var pictures = catalog?.Pictures?.Where(picture => !string.IsNullOrWhiteSpace(picture.Url)).ToArray();
        if (pictures is { Length: > 0 })
        {
            var gallery = Stack(8);
            gallery.AddChild(Text("Pictures", 20, bold: true));
            var grid = new GridContainer { Columns = 4 };
            grid.AddThemeConstantOverride("h_separation", 12);
            grid.AddThemeConstantOverride("v_separation", 12);
            foreach (var picture in pictures)
            {
                var tile = Picture(picture.Url, "Picture unavailable");
                tile.CustomMinimumSize = new Vector2(0, 198);
                tile.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                grid.AddChild(tile);
            }
            gallery.AddChild(grid);
            content.AddChild(gallery);
        }
        return content;
    }

    private VBoxContainer BuildReleases()
    {
        var content = Stack(11);
        var heading = Row(14);
        var title = Text(Title, 26, bold: true);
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
            string version = string.Join(" · ", new[] { catalog?.Region, catalog?.Revision, catalog?.Label }
                .Where(part => !string.IsNullOrWhiteSpace(part)));
            var columns = Columns(
            [
                version.Length != 0 ? version : catalog is null ? "Local copy" : "—",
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
                    AccessibilityName = version.Length != 0 ? version : "Local copy",
                };
                button.Pressed += () => _playGame(release.LocalGame, _details.GameId);
                row.AddChild(button);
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

    private string Title => string.IsNullOrWhiteSpace(_details.Catalog?.Title)
        ? _details.Default.LocalGame!.Title : _details.Catalog.Title;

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

    private PanelContainer Picture(string? url, string fallback)
    {
        var style = new StyleBoxFlat { BgColor = new Color("#d7d7d7"), BorderColor = Line };
        style.SetBorderWidthAll(1);
        var panel = new PanelContainer();
        panel.AddThemeStyleboxOverride("panel", style);
        var placeholder = Paragraph(fallback, 18, bold: true);
        placeholder.HorizontalAlignment = HorizontalAlignment.Center;
        placeholder.VerticalAlignment = VerticalAlignment.Center;
        panel.AddChild(placeholder);
        var texture = new TextureRect
        {
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
            MouseFilter = MouseFilterEnum.Ignore,
        };
        panel.AddChild(texture);
        if (!string.IsNullOrWhiteSpace(url))
            _pictures.Add((url, texture, placeholder));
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
        var margin = Inset(ContentInset, 22);
        margin.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        margin.AddChild(child);
        scroll.AddChild(margin);
        return scroll;
    }
}
