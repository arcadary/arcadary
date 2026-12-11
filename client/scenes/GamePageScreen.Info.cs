using Arcadary.Core;
using Godot;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

internal sealed partial class GamePageScreen
{
    private const int LongTitleLength = 22;
    private static readonly Color ProseColor = new("#b8c2cf");
    private static readonly Color OwnedSystemBorder = new("#8995a6");
    private static readonly Color UnownedSystemColor = new("#7d8898");
    private static readonly Texture2D StarIcon = LoadIcon("""
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24"><path d="M12 3l2.7 5.6 6.1.8-4.5 4.2 1.1 6.1L12 16.8 6.6 19.7l1.1-6.1-4.5-4.2 6.1-.8z" fill="none" stroke="#eef2f7" stroke-width="1.8" stroke-linejoin="round"/></svg>
        """);
    private static readonly Texture2D StarredIcon = LoadIcon("""
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24"><path d="M12 3l2.7 5.6 6.1.8-4.5 4.2 1.1 6.1L12 16.8 6.6 19.7l1.1-6.1-4.5-4.2 6.1-.8z" fill="#fbc531" stroke="#fbc531" stroke-width="1.8" stroke-linejoin="round"/></svg>
        """);
    private static readonly Texture2D ControlsIcon = LoadIcon("""
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24"><path d="M7 7h10a5 5 0 0 1 4.9 6l-.8 4a2.6 2.6 0 0 1-4.5 1.2L14.5 16h-5l-2.1 2.2A2.6 2.6 0 0 1 2.9 17l-.8-4A5 5 0 0 1 7 7z" fill="none" stroke="#eef2f7" stroke-width="1.8"/><path d="M7 10.5v3M5.5 12h3" stroke="#eef2f7" stroke-width="1.8"/><circle cx="16" cy="11" r="1.1" fill="#eef2f7"/><circle cx="18" cy="13" r="1.1" fill="#eef2f7"/></svg>
        """);
    private static readonly Texture2D ManageIcon = LoadIcon("""
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24"><circle cx="12" cy="12" r="3.2" fill="none" stroke="#eef2f7" stroke-width="1.8"/><path d="M12 2.5v3M12 18.5v3M2.5 12h3M18.5 12h3M5.3 5.3l2.1 2.1M16.6 16.6l2.1 2.1M5.3 18.7l2.1-2.1M16.6 7.4l2.1-2.1" stroke="#eef2f7" stroke-width="2.2" stroke-linecap="round"/><circle cx="12" cy="12" r="6.5" fill="none" stroke="#eef2f7" stroke-width="1.8"/></svg>
        """);
    private static readonly Texture2D UnverifiedIcon = LoadIcon("""
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24"><path d="M12 3.5 21.5 20h-19z" fill="none" stroke="#eef2f7" stroke-width="1.8" stroke-linejoin="round"/></svg>
        """);
    private readonly List<Button> _actions = [];
    private Button _play = null!, _favorite = null!, _manage = null!;

    private VBoxContainer BuildInfo()
    {
        var catalog = _details.Catalog;
        SetBackdrop(catalog?.LandscapePicture?.Url);
        var content = Stack(36);
        var header = Row(42);
        content.AddChild(header);
        header.AddChild(Poster(catalog));

        var summary = Stack(14);
        summary.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        header.AddChild(summary);
        var title = Paragraph(_details.Title, _details.Title.Length > LongTitleLength ? 39 : 50, bold: true);
        title.MaxLinesVisible = 2;
        title.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        summary.AddChild(title);
        summary.AddChild(Chips(catalog));
        summary.AddChild(Actions(catalog));

        if (_lookingUp)
            summary.AddChild(Text("Looking up game info…", 16, QuietColor));
        else if (_details.CatalogState == NesCatalogState.NotFound)
            summary.AddChild(Notice("[b]Not in the database.[/b] This file's checksum is not known, so there is no picture " +
                "or information. The title is taken from the file name; you can still play it."));
        else if (_details.CatalogState == NesCatalogState.Unavailable)
            summary.AddChild(Text("Game info unavailable", 17, QuietColor));
        else if (_details.CatalogState == NesCatalogState.Found && !_details.Default.VerifiedCopy)
            summary.AddChild(Notice("This file is not verified: it is not a known good copy of this game. It may not play correctly."));

        if (Prose(catalog) is { } prose)
        {
            summary.AddChild(new Control { CustomMinimumSize = new Vector2(0, 10), MouseFilter = MouseFilterEnum.Ignore });
            summary.AddChild(prose);
        }

        AddGallery(content, catalog?.GalleryPicturesFor(_details.System));
        return content;
    }

    private bool ShowsUnverified => !_lookingUp && !_details.Default.VerifiedCopy &&
        _details.CatalogState is NesCatalogState.Found or NesCatalogState.NotFound;

    private PanelContainer Poster(NesGamePage? catalog)
    {
        var picture = catalog?.PosterPictureFor(_details.System) ?? catalog?.DetailsPictureFor(_details.System);
        var poster = Picture(picture?.Url, _details.Title, out _, out var placeholder, cover: true);
        placeholder.AddThemeFontSizeOverride("font_size", 26);
        poster.CustomMinimumSize = new Vector2(256, 384);
        poster.SizeFlagsVertical = SizeFlags.ShrinkBegin;
        if (ShowsUnverified)
            DashedOutline(poster, 3);
        if (_details.AllTimeRank is { } rank)
        {
            var label = Text($"#{rank.Rank}", 13, InkColor);
            label.AccessibilityName = $"All-time rank {rank.Rank}";
            var badge = Panel(label, Surface(new Color(FooterColor, 0.82f), 0, 3), 5, 1);
            badge.Name = "DetailRankBadge";
            badge.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
            badge.SizeFlagsVertical = SizeFlags.ShrinkBegin;
            var corner = Inset(8, 8);
            corner.MouseBehaviorRecursive = MouseBehaviorRecursiveEnum.Disabled;
            corner.AddChild(badge);
            poster.AddChild(corner);
        }
        return poster;
    }

    private HFlowContainer Chips(NesGamePage? catalog)
    {
        var chips = new HFlowContainer();
        chips.AddThemeConstantOverride("h_separation", 8);
        chips.AddThemeConstantOverride("v_separation", 8);

        // Play starts the default release's system. Other systems follow, owned ones before those only the catalog knows.
        string current = _details.System.Label();
        var owned = _details.Releases.Where(release => release.LocalGame is not null)
            .Select(release => release.SystemLabel).ToHashSet();
        var systems = _details.Releases.Select(release => release.SystemLabel).Prepend(current).Distinct()
            .OrderBy(system => system != current).ThenBy(system => !owned.Contains(system)).ToArray();
        foreach (string system in systems)
            chips.AddChild(SystemChip(system, systems.Length > 1 && system == current, owned.Contains(system)));

        int? year = systems.Length > 1
            ? _details.Releases.Where(release => release.SystemLabel == current).Min(release => release.Catalog?.Year) ?? catalog?.Year
            : catalog?.Year ?? _details.Default.Catalog?.Year;
        if (year is { } value)
            chips.AddChild(Chip(Text(value.ToString(), 15)));
        if (!string.IsNullOrWhiteSpace(catalog?.Genre))
            chips.AddChild(Chip(Text(catalog.Genre, 15)));

        if (ShowsUnverified)
        {
            var unverified = Row(6);
            unverified.AddChild(Icon(UnverifiedIcon));
            unverified.AddChild(Text("Unverified", 15));
            chips.AddChild(Chip(unverified));
        }
        else if (_details.CatalogState == NesCatalogState.Found && !_lookingUp)
        {
            string? status = _details.Default.DeviceResult?.Status;
            var device = Chip(DeviceBadge.Pair(status));
            device.TooltipText = device.AccessibilityName = $"{DeviceBadge.StatusText(status)} on {DeviceBadge.Name}";
            chips.AddChild(device);
        }
        return chips;
    }

    private static PanelContainer SystemChip(string system, bool selected, bool owned)
    {
        if (selected)
            return Chip(Text(system, 15, FooterColor, bold: true), Surface(InkColor, 0, 4));
        if (owned)
        {
            var style = ChipStyle();
            style.BorderColor = OwnedSystemBorder;
            return Chip(Text(system, 15), style);
        }
        var chip = Chip(Text(system, 15, UnownedSystemColor), Surface(Colors.Transparent, 0, 4));
        chip.TooltipText = $"{system}: not in your library";
        DashedOutline(chip, 3);
        return chip;
    }

    private static StyleBoxFlat ChipStyle() => Surface(new Color(ButtonColor, 0.8f), 1, 4);

    private static PanelContainer Chip(Control content, StyleBoxFlat? style = null)
    {
        content.MouseFilter = MouseFilterEnum.Ignore;
        return Panel(content, style ?? ChipStyle(), 11, 5);
    }

    private HBoxContainer Actions(NesGamePage? catalog)
    {
        _actions.Clear();
        var row = Row(14);
        _play = new Button
        {
            Name = "PlayGame",
            Text = _lookingUp ? "▶  Play local copy" : "▶  Play",
            AccessibilityName = _lookingUp ? "Play local copy" : "Play",
            CustomMinimumSize = new Vector2(160, 44),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        _play.AddThemeFontSizeOverride("font_size", 20);
        _play.AddThemeColorOverride("font_color", Colors.White);
        _play.AddThemeColorOverride("font_focus_color", Colors.White);
        _play.AddThemeStyleboxOverride("normal", Surface(new Color("#2f9e44"), 0));
        _play.AddThemeStyleboxOverride("hover", Surface(new Color("#36a54b"), 0));
        _play.AddThemeStyleboxOverride("pressed", Surface(new Color("#27863a"), 0));
        _play.Pressed += () => Play(_details.Default.LocalGame!);
        row.AddChild(_play);
        _actions.Add(_play);
        row.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore });

        _favorite = IconButton("FavoriteGame", StarIcon, "Add to Favorites", ToggleFavorite);
        row.AddChild(_favorite);
        var overrides = _details.Default.Catalog?.InputOverrides;
        _controls.SetMapping(_details.System, catalog?.ControlsFor(_details.System),
            NesSession.UsesZapperWith(_details.System, overrides), new SnesPadBindings(overrides), new N64PadBindings(overrides));
        if (_controls.HasMapping)
        {
            var controls = IconButton("GameControls", ControlsIcon, "Controls", () => { });
            controls.Pressed += () => OpenControls(controls);
            row.AddChild(controls);
        }
        _manage = IconButton("ManageGame", ManageIcon, "Manage", OpenManage);
        row.AddChild(_manage);

        for (int i = 0; i < _actions.Count; i++)
        {
            var button = _actions[i];
            button.FocusNeighborLeft = button.GetPathTo(_actions[Math.Max(0, i - 1)]);
            button.FocusNeighborRight = button.GetPathTo(_actions[Math.Min(_actions.Count - 1, i + 1)]);
        }
        SetFavoriteLabel(false);
        RefreshFavorite();
        return row;
    }

    private Button IconButton(string name, Texture2D icon, string action, System.Action pressed)
    {
        var button = new Button
        {
            Name = name,
            Icon = icon,
            IconAlignment = HorizontalAlignment.Center,
            AccessibilityName = action,
            TooltipText = action,
            CustomMinimumSize = new Vector2(44, 44),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        button.AddThemeConstantOverride("icon_max_width", 22);
        button.Pressed += pressed;
        _actions.Add(button);
        return button;
    }

    private static Control? Prose(NesGamePage? catalog)
    {
        bool about = !string.IsNullOrWhiteSpace(catalog?.About);
        bool impact = !string.IsNullOrWhiteSpace(catalog?.Impact);
        bool significance = !string.IsNullOrWhiteSpace(catalog?.Significance);
        if (!about && !impact && !significance)
            return null;

        var columns = Row(38);
        if (about)
            columns.AddChild(Section("About", Clamped(catalog!.About!, 6)));
        if (impact || significance)
        {
            var why = Stack(2);
            if (impact)
                why.AddChild(Clamped(catalog!.Impact!, 2, bold: true));
            if (significance)
                why.AddChild(Clamped(catalog!.Significance!, impact ? 4 : 6));
            columns.AddChild(Section("Why it matters", why));
        }
        return columns;
    }

    private static VBoxContainer Section(string heading, Control body)
    {
        var section = Stack(8);
        section.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        section.AddChild(Text(heading, 16, bold: true));
        section.AddChild(body);
        return section;
    }

    private static Label Clamped(string text, int lines, bool bold = false)
    {
        var label = Paragraph(text, 15, bold ? InkColor : ProseColor, bold);
        label.MaxLinesVisible = lines;
        label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        return label;
    }

    private static PanelContainer Notice(string bbcode)
    {
        var text = new RichTextLabel
        {
            BbcodeEnabled = true,
            FitContent = true,
            ScrollActive = false,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MouseFilter = MouseFilterEnum.Ignore,
            Text = bbcode,
        };
        text.AddThemeFontSizeOverride("normal_font_size", 16);
        text.AddThemeFontSizeOverride("bold_font_size", 16);
        text.AddThemeFontOverride("bold_font", BoldFont);
        text.AddThemeColorOverride("default_color", ProseColor);
        var panel = Panel(text, Surface(Colors.Transparent, 0, 0), 18, 12);
        DashedOutline(panel, 3);
        return panel;
    }

    private void SetBackdrop(string? url)
    {
        if (url == _backdropUrl)
            return;
        _backdropUrl = url;
        _backdrop = url is not null && _pictureTextures.TryGetValue(url, out var texture) ? texture : null;
        QueueRedraw();
    }

    // The game's landscape picture fills the page behind the Game info tab, softened and darkened so the text stays readable.
    public override void _Draw()
    {
        if (_activeTab != PageTab.Info || _backdrop is not { } backdrop || Size.X <= 0 || Size.Y <= 0)
            return;
        // The artwork has a printed frame, so its edges are left out. The crop keeps the top and, of a wide picture, the right side:
        // the left holds its printed title and sits behind the poster.
        var source = backdrop.GetSize();
        float frame = source.Y * 0.05f;
        var scene = source - new Vector2(frame, frame) * 2;
        var shown = Size / Math.Max(Size.X / scene.X, Size.Y / scene.Y);
        var origin = new Vector2(frame + scene.X - shown.X, frame);
        DrawTextureRectRegion(backdrop, new Rect2(Vector2.Zero, Size), new Rect2(origin, shown));
        // What is left of the printed title ends up in the solid lower part.
        for (int i = 1; i < BackdropShade.Length; i++)
        {
            var (from, fromAlpha) = BackdropShade[i - 1];
            var (to, toAlpha) = BackdropShade[i];
            var top = new Color(FooterColor, fromAlpha);
            var bottom = new Color(FooterColor, toAlpha);
            DrawPolygon([new(0, Size.Y * from), new(Size.X, Size.Y * from), new(Size.X, Size.Y * to), new(0, Size.Y * to)],
                [top, top, bottom, bottom]);
        }
    }

    private static readonly (float Y, float Alpha)[] BackdropShade = [(0, 0.45f), (0.55f, 0.9f), (0.7f, 1), (1, 1)];

    private static Image? LoadPicture(string path, bool backdrop)
    {
        var image = Image.LoadFromFile(path);
        if (backdrop && image is not null && !image.IsEmpty())
        {
            // Shrinking and scaling back up softens the picture cheaply and keeps the scene recognisable.
            const int Small = 480;
            int height = Math.Max(1, (int)Math.Round((double)Small * image.GetHeight() / image.GetWidth()));
            image.Resize(Small, height, Image.Interpolation.Lanczos);
            image.Resize(Small * 4, height * 4, Image.Interpolation.Cubic);
        }
        return image;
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
            LibraryChanged = true;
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
        _favorite.Icon = favorite ? StarredIcon : StarIcon;
        _favorite.AccessibilityName = _favorite.TooltipText = favorite ? "Remove from Favorites" : "Add to Favorites";
    }

    private Button Tab(string name, PageTab tab)
    {
        var button = TabButton(name, () => SelectTab(tab));
        button.CustomMinimumSize = new Vector2(0, 32);
        button.AddThemeFontSizeOverride("font_size", 15);
        return button;
    }

    private PanelContainer Picture(string? url, string fallback, out TextureRect texture, out Label placeholder, bool cover = false)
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
        // A poster frame fills with same-orientation art and keeps a wide fallback whole over a soft fill.
        texture = cover ? TileArtwork(null, glow: false) : Artwork();
        panel.AddChild(texture);
        if (available)
            _pictures.Add((url!, texture, placeholder, fallback));
        return panel;
    }
}
