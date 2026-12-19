using Arcadary.Core;
using Godot;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

internal sealed partial class GamePageScreen
{
    private const int LongTitleLength = 22;
    private static readonly Color ProseColor = new("#d0ced6");
    private static readonly Color Amber = new("#ffbc74");
    private static readonly Color Paper = new("#fff8ee");
    private static readonly Texture2D StarIcon = LoadIcon("""
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24"><path d="M12 3l2.7 5.6 6.1.8-4.5 4.2 1.1 6.1L12 16.8 6.6 19.7l1.1-6.1-4.5-4.2 6.1-.8z" fill="none" stroke="#eef2f7" stroke-width="1.8" stroke-linejoin="round"/></svg>
        """);
    private static readonly Texture2D StarredIcon = LoadIcon("""
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24"><path d="M12 3l2.7 5.6 6.1.8-4.5 4.2 1.1 6.1L12 16.8 6.6 19.7l1.1-6.1-4.5-4.2 6.1-.8z" fill="#ffbc74" stroke="#ffbc74" stroke-width="1.8" stroke-linejoin="round"/></svg>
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
        var content = Stack(24);
        var hero = Inset(0, 0);
        content.AddChild(hero);
        hero.AddChild(BackdropLayer(catalog?.LandscapePicture?.Url));
        var header = Row(32);
        hero.AddChild(header);
        header.AddChild(Poster(catalog));

        var summary = Stack(10);
        summary.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        summary.SizeFlagsVertical = SizeFlags.ShrinkEnd;
        header.AddChild(summary);
        var title = Paragraph(_details.Title, _details.Title.Length > LongTitleLength ? 39 : 49, Paper, bold: true);
        title.MaxLinesVisible = 2;
        title.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        title.AddThemeColorOverride("font_shadow_color", new Color(0, 0, 0, 0.65f));
        title.AddThemeConstantOverride("shadow_offset_y", 2);
        summary.AddChild(title);
        summary.AddChild(Chips(catalog));
        var actions = Inset(0, 0);
        actions.AddThemeConstantOverride("margin_top", 11);
        actions.AddThemeConstantOverride("margin_bottom", 6);
        actions.AddChild(Actions(catalog));
        summary.AddChild(actions);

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
            content.AddChild(prose);

        AddGallery(content);
        return content;
    }

    private bool ShowsUnverified => !_lookingUp && !_details.Default.VerifiedCopy &&
        _details.CatalogState is NesCatalogState.Found or NesCatalogState.NotFound;

    private PanelContainer Poster(NesGamePage? catalog)
    {
        var picture = catalog?.PosterPictureFor(_details.System) ?? catalog?.DetailsPictureFor(_details.System);
        var poster = Picture(picture?.Url, _details.Title, out _, out var placeholder, cover: true);
        placeholder.AddThemeFontSizeOverride("font_size", 26);
        placeholder.MaxLinesVisible = 6;
        placeholder.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        poster.Name = "DetailPoster";
        poster.CustomMinimumSize = new Vector2(198, 297);
        var frame = Surface(new Color("#21212b"), 0, 7);
        frame.ShadowColor = new Color(0, 0, 0, 0.45f);
        frame.ShadowSize = 18;
        frame.ShadowOffset = new Vector2(0, 7);
        poster.AddThemeStyleboxOverride("panel", frame);
        poster.SizeFlagsVertical = SizeFlags.ShrinkBegin;
        if (ShowsUnverified)
            DashedOutline(poster, 3);
        if (_details.AllTimeRank is { } rank)
        {
            var label = Text($"#{rank.Rank}", 13, Paper, bold: true);
            label.AccessibilityName = $"All-time rank {rank.Rank}";
            var badge = Panel(label, Surface(new Color("#13141ded"), 1, 4), 5, 1);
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
        var chips = new HFlowContainer { Name = "GameSystems" };
        chips.AddThemeConstantOverride("h_separation", 6);
        chips.AddThemeConstantOverride("v_separation", 6);

        string current = _details.System.Key();
        var installed = NesCore.OwnedFiles(_details).Select(file => file.System.LibraryGroup().Key())
            .Prepend(_details.System.LibraryGroup().Key()).Distinct().ToArray();
        foreach (string system in installed)
        {
            var owned = Surface(new Color("#2c2119ef"), 1, 5);
            owned.BorderColor = Amber;
            var chip = Panel(Text(AllTimeBest.ChipLabel(system), 15, Amber, bold: true), owned, 8, 3);
            chip.AccessibilityName = chip.TooltipText = AllTimeBest.Label(system);
            chips.AddChild(chip);
        }
        var other = (catalog?.Releases ?? []).Select(release => release?.System)
            .OfType<string>().Where(id => !string.IsNullOrWhiteSpace(id))
            .Concat(_details.AllTimeRank?.Systems ?? []).Select(GameSystems.LibraryGroupKey).Except(installed).ToArray();
        if (other.Length > 0)
        {
            var more = Panel(Text($"+{other.Length}", 15, bold: true), Surface(new Color("#13131bcc"), 1, 5), 8, 3);
            more.AccessibilityName = more.TooltipText = string.Join(", ", other.Select(AllTimeBest.Label));
            chips.AddChild(more);
        }

        int? year = _details.Releases.Where(release => release.Catalog?.System == current)
            .Min(release => release.Catalog?.Year) ?? catalog?.Year;
        var facts = string.Join("  ·  ", new[] { year?.ToString(), catalog?.Genre }.Where(value => !string.IsNullOrWhiteSpace(value)));
        if (facts.Length > 0)
        {
            var label = Text(facts, 17, Paper);
            label.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            label.CustomMinimumSize = new Vector2(Math.Min(490, label.GetThemeFont("font").GetStringSize(facts, fontSize: 17).X + 2), 0);
            chips.AddChild(label);
        }
        if (ShowsUnverified)
        {
            var unverified = Row(6);
            unverified.AddChild(Icon(UnverifiedIcon));
            unverified.AddChild(Text("Unverified", 15));
            chips.AddChild(Panel(unverified, Surface(ButtonColor), 8, 3));
        }
        if (_details.Default.DeviceResult?.Status is { } status)
        {
            var device = Panel(DeviceBadge.Pair(status), Surface(ButtonColor), 8, 3);
            device.Name = "DeviceVerdict";
            device.TooltipText = device.AccessibilityName = $"{DeviceBadge.StatusText(status)} on {DeviceBadge.Name}";
            chips.AddChild(device);
        }
        return chips;
    }

    private HBoxContainer Actions(NesGamePage? catalog)
    {
        _actions.Clear();
        var row = Row(10);
        _play = new Button
        {
            Name = "PlayGame",
            Text = _lookingUp ? "▶  Play local copy" : "▶  Play",
            AccessibilityName = _lookingUp ? "Play local copy" : "Play",
            CustomMinimumSize = new Vector2(166, 49),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        _play.AddThemeFontSizeOverride("font_size", 20);
        foreach (string state in new[] { "font_color", "font_hover_color", "font_pressed_color", "font_focus_color" })
            _play.AddThemeColorOverride(state, new Color("#281708"));
        _play.AddThemeStyleboxOverride("normal", Surface(Amber, 0, 8));
        _play.AddThemeStyleboxOverride("hover", Surface(new Color("#ffd097"), 0, 8));
        _play.AddThemeStyleboxOverride("pressed", Surface(new Color("#f0a458"), 0, 8));
        var ring = FocusRing(4, glow: false);
        ring.BorderColor = Paper;
        ring.SetBorderWidthAll(2);
        _play.AddThemeStyleboxOverride("focus", ring);
        _play.Pressed += () => Play(_details.Default.LocalGame!);
        row.AddChild(_play);
        _actions.Add(_play);
        row.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore });

        _favorite = IconButton("FavoriteGame", StarIcon, "Add to Favorites", ToggleFavorite);
        row.AddChild(_favorite);
        var overrides = _details.Default.Catalog?.InputOverrides;
        _controls.SetMapping(_details.System, catalog?.ControlsFor(_details.System, _details.Default.Catalog),
            NesSession.UsesZapperWith(_details.System, overrides), new GamepadBindings(_details.System, overrides,
                _details.Default.Catalog?.MameShortname ?? _details.Default.LocalGame?.Title), new N64PadBindings(overrides),
            _details.Default.AmigaDisks is { } disks && disks.Slots.Count > disks.DriveCount,
            overrides?.GetValueOrDefault("r3_action") is null or "keyboard");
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
            CustomMinimumSize = new Vector2(49, 49),
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        button.AddThemeConstantOverride("icon_max_width", 22);
        button.AddThemeStyleboxOverride("normal", Surface(new Color("#24242cea"), 1, 8));
        var ring = FocusRing(4, glow: false);
        ring.BorderColor = Amber;
        button.AddThemeStyleboxOverride("focus", ring);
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

        var columns = Row(50);
        if (about)
        {
            var text = Paragraph(catalog!.About!, 17, ProseColor);
            text.AddThemeConstantOverride("line_spacing", 3);
            columns.AddChild(Section("About", text));
        }
        if (impact || significance)
        {
            var why = new RichTextLabel
            {
                Name = "GameImpact", FitContent = true, ScrollActive = false, MouseFilter = MouseFilterEnum.Ignore,
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
            };
            why.AddThemeFontSizeOverride("normal_font_size", 17);
            why.AddThemeFontSizeOverride("bold_font_size", 17);
            why.AddThemeFontOverride("bold_font", BoldFont);
            why.AddThemeColorOverride("default_color", ProseColor);
            why.AddThemeConstantOverride("line_separation", 3);
            // Catalog prose is literal text, even when it contains brackets.
            if (impact)
            {
                why.PushBold();
                why.PushColor(Paper);
                why.AddText(catalog!.Impact!);
                why.Pop();
                why.Pop();
            }
            if (significance)
                why.AddText((impact ? " " : "") + catalog!.Significance);
            columns.AddChild(Section("Why it matters", why));
        }
        return columns;
    }

    private static VBoxContainer Section(string heading, Control body)
    {
        var section = Stack(8);
        section.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        section.AddChild(Text(heading, 22, Paper, bold: true));
        section.AddChild(body);
        return section;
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

    public override void _Draw()
    {
        if (_activeTab is PageTab.Info or PageTab.Releases)
            DrawRect(new Rect2(Vector2.Zero, Size), new Color("#101017"));
    }

    private Control BackdropLayer(string? landscape)
    {
        _backdropUrl = landscape;
        var layer = new Control { MouseFilter = MouseFilterEnum.Ignore };
        _backdrop = new TextureRect
        {
            Name = "DetailBackdrop",
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
            StretchMode = TextureRect.StretchModeEnum.Scale,
            TextureFilter = TextureFilterEnum.LinearWithMipmaps,
            MouseFilter = MouseFilterEnum.Ignore,
            Material = new ShaderMaterial { Shader = GD.Load<Shader>("res://scenes/GameBackdrop.gdshader") },
        };
        layer.AddChild(_backdrop);
        _backdrop.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _backdrop.OffsetLeft = -PageSideInset;
        _backdrop.OffsetRight = PageSideInset;
        _backdrop.OffsetTop = -PageVerticalInset;
        _backdrop.OffsetBottom = 22;
        return layer;
    }

    private void UpdateBackdrop()
    {
        if (_backdrop is null || _backdrop.Texture is not null)
            return;
        foreach (string url in PictureUrls)
        {
            // Wait for higher-priority artwork instead of flashing a faster fallback.
            if (!_pictureTextures.TryGetValue(url, out var texture))
                return;
            if (texture is null)
                continue;
            ((ShaderMaterial)_backdrop.Material).SetShaderParameter("soft", url != _backdropUrl);
            _backdrop.Texture = texture;
            return;
        }
    }

    private static Image? LoadPicture(string path, bool backdrop)
    {
        var image = ReadArtwork(path);
        if (image is not null)
            FitArtwork(image, backdrop ? 1280 : 1600);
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
