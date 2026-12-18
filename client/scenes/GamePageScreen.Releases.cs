using Arcadary.Core;
using Godot;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

internal sealed partial class GamePageScreen
{
    // Year, copy, last played and icons take what they need. The release and its publisher share the rest.
    private static readonly int[] ReleaseWidths = [0, 72, 0, 136, 126, DeviceBadge.Current.ShowsVerification() ? 172 : 125];
    private static readonly Color ReleaseAccent = new("#ffbc74"), ReleaseMuted = new("#bdbcc8");
    private static readonly Color ReleaseSecondary = new("#a6a4b1");
    private const int HeadingHeight = 77;
    private bool _installedOnly;
    private Label _filterHint = null!;
    private Control _defaultKey = null!, _footageKey = null!, _replayKey = null!;
    private Control _filterAction = null!, _defaultHint = null!, _playHint = null!, _manageReleaseHint = null!;

    private static readonly Texture2D DefaultIcon = LoadIcon("""
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 17 17">
          <path fill="#ffbc74" d="M3 1.5L15 8.5 3 15.5Z"/>
        </svg>
        """);
    private static readonly Texture2D FootageIcon = LoadIcon("""
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" fill="#ffffff">
          <rect x="1" y="5" width="14" height="14" rx="3"/>
          <path d="M17 10l6-4v12l-6-4Z"/>
        </svg>
        """);
    private static readonly Texture2D ReplayIcon = LoadReplayIcon("""
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24">
          <path fill="#ffffff" d="M7 4h10q4 0 5 5l1.5 8c.7 4-2.5 6-5.5 3l-3-3H9l-3 3c-3 3-6.2 1-5.5-3L2 9q1-5 5-5Z"/>
          <path fill="#101017" d="M6 8h2v2h2v2H8v2H6v-2H4v-2h2Z M13 7l7 4-7 4Z"/>
        </svg>
        """);
    private static readonly Texture2D TapeIcon = LoadIcon("""
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" fill="none" stroke="#fff" stroke-width="2">
          <rect x="2" y="4.5" width="20" height="15" rx="2"/>
          <circle cx="7.5" cy="10.5" r="2"/>
          <circle cx="16.5" cy="10.5" r="2"/>
          <path d="M9.5 10.5h5M6 19.5l2.5-3.5h7l2.5 3.5"/>
        </svg>
        """);
    private static readonly Texture2D FloppyDiskIcon = LoadIcon("""
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" fill="none" stroke="#fff" stroke-width="2" stroke-linejoin="round">
          <path d="M3 3h14l4 4v14H3Z M7 3v6h9V3 M7 21v-7h10v7 M13 4v3"/>
        </svg>
        """);

    private bool CanFilterReleases => _details.Releases.Any(release => release.LocalGame is null);

    private bool HandleReleaseInput(InputEvent input)
    {
        var focus = GetViewport().GuiGetFocusOwner();
        var (button, release) = _releaseRows.FirstOrDefault(row => row.Button == focus);
        if (release?.LocalGame is not null && IsShortcut(input, JoyButton.DpadRight, Key.Right))
        {
            OpenManageRelease(button, release);
            return true;
        }

        bool toggle = IsShortcut(input, JoyButton.X, Key.X);
        if (!toggle && !IsShortcut(input, JoyButton.Y, Key.Y))
            return false;
        if (toggle)
        {
            if (!CanFilterReleases)
                return true;
            _installedOnly = !_installedOnly;
            _body.RemoveChild(_releases);
            _releases.QueueFree();
            _releaseRows.Clear();
            _releases = BuildReleases();
            _body.AddChild(_releases);
            var target = release?.LocalGame is not null ? release : _details.Default;
            _releaseRows.First(row => row.Release == target).Button.GrabFocus();
        }
        else if (release is not null)
            SetDefaultRelease(release);
        return true;
    }

    private ScrollContainer BuildReleases()
    {
        // Each filtered list has one legend, independent of focus and scroll position.
        _defaultKey.Hide();
        _footageKey.Hide();
        _replayKey.Hide();
        _filterAction.Visible = CanFilterReleases;
        _filterHint.Text = _installedOnly ? "All releases" : "Installed only";
        var content = Stack(20);
        // Godot hit-tests later siblings first, regardless of ZIndex. Only headings intercept input.
        var table = new MarginContainer();
        var headings = new Control { MouseFilter = MouseFilterEnum.Ignore };
        table.AddChild(content);
        table.AddChild(headings);
        var scroll = Scrolling(table);
        scroll.AddThemeStyleboxOverride("panel", Surface(new Color("#101017"), 0, 0));
        scroll.VerticalScrollMode = ScrollContainer.ScrollMode.ShowNever;
        var systems = _details.Releases.Where(release => !_installedOnly || release.LocalGame is not null)
            .GroupBy(release => release.SystemLabel).ToArray();
        foreach (var system in systems)
        {
            var section = Stack(2);
            content.AddChild(section);
            string name = system.Key == "SNES" ? "Super NES" : system.Key;
            var slot = new Control { CustomMinimumSize = new Vector2(0, HeadingHeight), MouseFilter = MouseFilterEnum.Ignore };
            section.AddChild(slot);
            var heading = ReleaseHeading(name, system.Count());
            heading.Name = "ReleaseHeading";
            heading.MouseFilter = MouseFilterEnum.Stop;
            headings.AddChild(heading);
            slot.Resized += () => heading.Size = slot.Size;

            // The slot reserves space while each heading travels only within its own section.
            void PinHeading()
            {
                float top = section.Position.Y;
                float bottom = top + Math.Max(0, section.Size.Y - HeadingHeight);
                heading.Position = new Vector2(0, Math.Clamp(scroll.ScrollVertical - PageVerticalInset, top, bottom));
            }
            scroll.GetVScrollBar().ValueChanged += _ => PinHeading();
            section.ItemRectChanged += PinHeading;
            foreach (var release in system)
                section.AddChild(ReleaseRow(release, systems.Length > 1 ? $"{name} · {release.Label}" : release.Label));
        }
        SetVerticalFocus(_releaseRows.Select(row => row.Button).ToArray());
        return scroll;
    }

    private static Control ReleaseHeading(string name, int count)
    {
        var heading = Stack(2);
        var system = Row(9);
        system.CustomMinimumSize = new Vector2(0, 40);
        foreach (var label in new[] { Text(name, 19, ReleaseAccent, bold: true), Text($"({count})", 15, ReleaseMuted) })
        {
            label.VerticalAlignment = VerticalAlignment.Center;
            system.AddChild(label);
        }
        var background = Surface(new Color("#191922"), 0, 0);
        heading.AddChild(Panel(system, background, 12, 0));
        string[] labels = ["REGION / RELEASE", "YEAR", "PUBLISHER", "YOUR COPY", "LAST PLAYED", ""];
        var columnLabels = labels.Select(label => Text(label, 13, ReleaseMuted, bold: true)).ToArray();
        columnLabels[0].Name = "ReleaseName";
        var titles = ReleaseColumns(false, columnLabels);
        titles.CustomMinimumSize = new Vector2(0, 35);
        heading.AddChild(Panel(titles, background, 0, 0));
        return heading;
    }

    private Control ReleaseRow(NesReleaseDetails release, string accessibleName)
    {
        bool installed = release.LocalGame is not null;
        var disks = release.AmigaDisks;
        bool canPlay = installed && disks is not { MissingDiskNumbers.Count: > 0 };
        bool isDefault = !_lookingUp && release == _details.Default;
        var (footage, replay) = release.VideoIndicators(_details.Catalog?.Videos);
        var symbols = Row(9);
        if (DeviceBadge.Current.ShowsVerification())
            symbols.AddChild(DeviceBadge.Pair(release.DeviceResult?.Status));
        if (footage)
        {
            symbols.AddChild(MediaIcon(FootageIcon));
            _footageKey.Show();
        }
        if (replay)
        {
            symbols.AddChild(MediaIcon(ReplayIcon));
            _replayKey.Show();
        }

        if (installed)
            symbols.AddChild(new Control { CustomMinimumSize = new Vector2(30, 0) });

        string year = release.Catalog?.Year?.ToString() ?? "—";
        string publisher = release.Catalog?.Publisher ?? "—";
        string played = installed ? Played(release.LastPlayed) : "—";
        string displayName = release.DisplayName;
        string subtitle = release.Subtitle;
        string title = subtitle.Length == 0 ? displayName : $"{displayName} · {subtitle}";
        var name = Text(displayName, 18, ReleaseMuted, bold: true);
        name.Name = "ReleaseName";
        name.MaxLinesVisible = 1;
        name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        var releaseText = Stack(0);
        releaseText.AddChild(name);
        if (subtitle.Length > 0)
        {
            var subtitleLabel = Text(subtitle, 14, ReleaseSecondary);
            subtitleLabel.MaxLinesVisible = 1;
            subtitleLabel.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            releaseText.AddChild(subtitleLabel);
        }
        if (isDefault)
            _defaultKey.Show();
        var yearLabel = Text(year, 16, ReleaseMuted);
        var publisherLabel = Paragraph(publisher, 16, ReleaseMuted);
        var playedLabel = Paragraph(played, 16, ReleaseMuted);
        string installedText = disks is not null ? $"{disks.Slots.Count - disks.MissingDiskNumbers.Count}/{disks.Slots.Count} disks"
            : installed ? "Installed" : "Not installed";
        var installedLabel = Text(installedText, 16, ReleaseMuted);
        installedLabel.VerticalAlignment = VerticalAlignment.Center;
        var copyStatus = Row(7);
        copyStatus.AddChild(installedLabel);
        (Texture2D? texture, string? format) = release.LocalGame?.C64MediaType switch
        {
            C64MediaType.Tape => (TapeIcon, "Cassette tape"),
            C64MediaType.FloppyDisk => (FloppyDiskIcon, "Floppy disk"),
            _ => (null, null),
        };
        if (texture is not null)
        {
            var copyIcon = Icon(texture);
            copyIcon.CustomMinimumSize = new Vector2(22, 22);
            copyIcon.Modulate = ReleaseSecondary;
            copyStatus.AddChild(copyIcon);
        }
        var copy = Stack(0);
        copy.AddChild(copyStatus);
        if (disks is { MissingDiskNumbers.Count: > 0 })
            copy.AddChild(Text("Missing disks", 13, ReleaseAccent));
        else if (installed)
            copy.AddChild(Text(release.VerifiedCopy ? "Verified" : "Unverified", 13,
                release.VerifiedCopy ? ReleaseMuted : ReleaseAccent));
        var columns = ReleaseColumns(isDefault, releaseText, yearLabel, publisherLabel, copy, playedLabel, symbols);

        var detail = new List<string>();
        if (isDefault)
            detail.Add("Default for launch.");
        string? verdict = DeviceBadge.Current.ShowsVerification()
            ? $"{DeviceBadge.StatusText(release.DeviceResult?.Status)} on {DeviceBadge.Name}" : null;
        string? reason = release.DeviceResult?.Reason?.Trim();
        if (!string.IsNullOrEmpty(reason))
            detail.Add(reason);
        detail.Add(disks is not null ? $"{installedText} installed."
            : installed ? (release.VerifiedCopy ? "Verified copy." : "Unverified copy.") : "Not installed.");
        if (installed)
            detail.Add("Press right to manage release.");
        if (footage)
            detail.Add("Recorded on this release.");
        if (replay)
            detail.Add(installed ? "Play from here is available." : "Install this release to use Play from here.");
        string description = string.Join(" ", detail);

        var row = new PanelContainer();
        row.AddThemeStyleboxOverride("panel", new StyleBoxEmpty());
        var button = new Button
        {
            CustomMinimumSize = new Vector2(0, 53),
            AccessibilityName = accessibleName,
            TooltipText = format is null ? title : $"{title}\n{format}",
            AccessibilityDescription = string.Join(" ", new[] {
                year == "—" ? null : $"Released in {year}.", publisher == "—" ? null : $"Published by {publisher}.",
                installed ? "Installed." : null, format is null ? null : $"{format}.",
                installed ? $"Last played: {played}." : null, verdict is null ? null : $"{verdict}.", description,
            }.Where(part => part is not null)),
        };
        var normal = Surface(new Color("#1c1c25"), 0);
        foreach (string state in new[] { "normal", "hover", "pressed" })
            button.AddThemeStyleboxOverride(state, normal);
        button.AddThemeStyleboxOverride("focus", Surface(new Color("#342c27"), 0));
        if (canPlay && release.LocalGame is { } game)
            button.Pressed += () => Play(game, release.Catalog, savepoint: null);

        Label[] facts = [name, yearLabel, publisherLabel, installedLabel, playedLabel];
        void Tint(Color color)
        {
            foreach (var label in facts)
                label.AddThemeColorOverride("font_color", color);
        }
        button.FocusEntered += () =>
        {
            Tint(Colors.White);
            _playHint.Visible = canPlay;
            _manageReleaseHint.Visible = installed;
            _defaultHint.Visible = CanSetDefaultRelease(release);
            _ = RevealReleaseAsync(button);
        };
        button.FocusExited += () => Tint(ReleaseMuted);
        row.AddChild(button);
        _releaseRows.Add((button, release));
        var body = Stack(3);
        body.Alignment = BoxContainer.AlignmentMode.Center;
        body.AddChild(columns);
        if (verdict is not null && (!string.IsNullOrEmpty(reason) || release.DeviceResult?.Status is "attention" or "does_not_work"))
        {
            var note = Inset(12, 0);
            note.AddChild(Paragraph(string.IsNullOrEmpty(reason) ? verdict : $"{verdict}. {reason}", 15, ReleaseAccent));
            body.AddChild(note);
        }
        var padding = Inset(0, subtitle.Length > 0 ? 3 : 5);
        padding.MouseBehaviorRecursive = MouseBehaviorRecursiveEnum.Disabled;
        padding.AddChild(body);
        row.AddChild(padding);
        if (installed)
            row.AddChild(ManageReleaseChevron(button, release));
        return row;
    }

    private async Task RevealReleaseAsync(Button button)
    {
        // Filtering rebuilds the list. Wait for the new row positions before scrolling.
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (!GodotObject.IsInstanceValid(button) || !button.HasFocus())
            return;
        float top = button.GlobalPosition.Y - _releases.GlobalPosition.Y;
        if (top < HeadingHeight + 2)
            _releases.ScrollVertical += (int)top - HeadingHeight - 2;
        else
            _releases.EnsureControlVisible(button);
    }

    private static Control ReleaseIdentity(Control content, bool isDefault)
    {
        // Reserve the same leading space for every release and its column heading.
        var identity = Row(11);
        Control marker = isDefault ? Icon(DefaultIcon) : new Control();
        if (isDefault)
            marker.Name = "DefaultRelease";
        marker.CustomMinimumSize = new Vector2(17, 17);
        identity.AddChild(marker);
        content.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        identity.AddChild(content);
        return identity;
    }

    private static HBoxContainer ReleaseColumns(bool isDefault, params Control[] cells)
    {
        var line = Row(0);
        for (int i = 0; i < cells.Length; i++)
        {
            var padding = Inset(12, 0);
            padding.CustomMinimumSize = new Vector2(ReleaseWidths[i], 0);
            if (ReleaseWidths[i] == 0)
            {
                padding.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                padding.SizeFlagsStretchRatio = i == 0 ? 1.7f : 1;
            }
            var cell = i == 0 ? ReleaseIdentity(cells[i], isDefault) : cells[i];
            cell.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            padding.AddChild(cell);
            line.AddChild(padding);
        }
        return line;
    }

    private static ImageTexture LoadReplayIcon(string svg)
    {
        // The 24px mip keeps the D-pad sharp at 720p. At 1080p the 36px icon
        // blends the 24px and 48px levels. Extend edge colors to avoid dark fringes.
        using var image = new Image();
        image.LoadSvgFromString(svg, 8f);
        image.FixAlphaEdges();
        image.GenerateMipmaps();
        return ImageTexture.CreateFromImage(image);
    }

    private static Control MediaIcon(Texture2D texture)
    {
        var icon = Icon(texture);
        icon.CustomMinimumSize = new Vector2(24, 24);
        if (texture == ReplayIcon)
            icon.TextureFilter = TextureFilterEnum.LinearWithMipmaps;
        return icon;
    }

    private Control BuildReleaseFooter()
    {
        var footer = Row(22);
        // The legend wraps when the keys beside it leave too little room, so the footer never widens the page.
        var legend = new HFlowContainer { Name = "ReleaseLegend" };
        legend.AddThemeConstantOverride("h_separation", 19);
        legend.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        legend.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        footer.AddChild(legend);
        Control Key(Control icon, string label)
        {
            var entry = Row(6);
            entry.AddChild(icon);
            entry.AddChild(Text(label, 14, ReleaseMuted));
            legend.AddChild(entry);
            return entry;
        }
        _defaultKey = Key(Icon(DefaultIcon), "Default");
        _footageKey = Key(MediaIcon(FootageIcon), "Recorded here");
        _replayKey = Key(MediaIcon(ReplayIcon), "Play from here");
        _filterHint = Text("", 15);
        _filterAction = Hint("X", _filterHint);
        footer.AddChild(_filterAction);
        _defaultHint = Hint("Y", Text("Set default", 15));
        footer.AddChild(_defaultHint);
        _manageReleaseHint = Hint("→", Text("Manage", 15));
        _manageReleaseHint.Hide();
        footer.AddChild(_manageReleaseHint);
        footer.AddChild(Hint("B", Text("Back", 15)));
        _playHint = Hint("A", Text("Play", 15));
        footer.AddChild(_playHint);
        return Bar(footer, footer: true, verticalPadding: 15);
    }
}
