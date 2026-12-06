using Arcadary.Core;
using Godot;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

internal sealed partial class GamePageScreen
{
    private static readonly int[] ColumnWidths = [260, 68, 160, 130, 120, 115];
    private Control _releaseLegend = null!;
    private Label _releaseDetail = null!, _legendVerdict = null!;
    private TextureRect _legendStatusIcon = null!;

    private static readonly Texture2D FootageIcon = LoadIcon("""
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" fill="none" stroke="#eef2f7" stroke-width="1.65" stroke-linejoin="round"><rect x="2" y="6" width="13" height="12" rx="2"/><path d="m15 10 6-3v10l-6-3"/></svg>
        """);
    private static readonly Texture2D ReplayIcon = LoadIcon("""
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24" fill="none" stroke="#eef2f7" stroke-width="1.65" stroke-linecap="round" stroke-linejoin="round"><path d="M7.5 5.5h9c2.4 0 3.8 1.7 4.3 4l1.2 6.7c.5 2.8-1.6 4.2-3.7 2.5L15 16h-6l-3.3 2.7c-2.1 1.7-4.2.3-3.7-2.5l1.2-6.7c.5-2.3 1.9-4 4.3-4Z M6 10.6h4m-2-2v4"/><path d="m14 8.6 4 2.3-4 2.3Z" fill="#eef2f7" stroke="none"/></svg>
        """);

    private VBoxContainer BuildReleases()
    {
        var content = Stack(9);
        var systems = _details.Releases.Select(release => release.SystemLabel).Distinct().ToArray();
        content.AddChild(Paragraph(_details.Title, 36, bold: true));
        content.AddChild(Text(string.Join(" · ", systems), 17, QuietColor));

        foreach (var ownership in _details.Releases.GroupBy(release => release.LocalGame is not null))
        {
            var heading = Row(8);
            var title = Text(ownership.Key ? "Releases you own" : "Other releases", 22, bold: true);
            title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            heading.AddChild(title);
            if (ownership.Key)
            {
                int releases = _details.OwnedReleaseCount;
                int files = ownership.Sum(release => release.OwnedFiles.Count);
                heading.AddChild(Text($"{releases} {(releases == 1 ? "release" : "releases")} · " +
                    $"{files} {(files == 1 ? "file" : "files")}", 14, QuietColor));
            }
            content.AddChild(heading);
            var headings = new[] { "REGION / RELEASE", "YEAR", "PUBLISHER", "YOUR COPY", "LAST PLAYED", "" };
            content.AddChild(Panel(ReleaseColumns(headings.Select(name => Text(name, 13, QuietColor)).ToArray()),
                new StyleBoxEmpty(), 15, 0));
            foreach (var system in ownership.GroupBy(release => release.SystemLabel))
            {
                if (systems.Length > 1)
                    content.AddChild(Text(system.Key, 17, bold: true));
                foreach (var release in system)
                    content.AddChild(ReleaseRow(release, systems.Length > 1));
            }
        }
        SetVerticalFocus(_releaseRows.Select(row => row.Button).ToArray());
        return content;
    }

    private Control ReleaseRow(NesReleaseDetails release, bool mixedSystems)
    {
        bool installed = release.LocalGame is not null;
        bool isDefault = !_lookingUp && release == _details.Default;
        var (footage, replay) = release.VideoIndicators(_details.Catalog?.Videos);
        var symbols = Row(9);
        symbols.AddChild(DeviceBadge.Pair(release.DeviceResult?.Status));
        if (footage)
            symbols.AddChild(MediaIcon(FootageIcon));
        if (replay)
            symbols.AddChild(MediaIcon(ReplayIcon));

        string year = release.Catalog?.Year?.ToString() ?? "—";
        string publisher = release.Catalog?.Publisher ?? "—";
        string copy = installed ? "Installed" : "Not installed";
        string played = installed ? Played(release.LastPlayed) : "—";
        var columns = ReleaseColumns(ReleaseIdentity(release, isDefault), Text(year, 16), Paragraph(publisher, 16), Text(copy, 16),
            Paragraph(played, 16), symbols);

        var detail = new List<string>();
        if (isDefault)
            detail.Add("Default for launch.");
        string verdict = $"{DeviceBadge.StatusText(release.DeviceResult?.Status)} on {DeviceBadge.Name}";
        if (!string.IsNullOrWhiteSpace(release.DeviceResult?.Reason))
            detail.Add(release.DeviceResult.Reason);
        detail.Add(installed ? (release.VerifiedCopy ? "Verified copy." : "Unverified copy.") : "Not installed.");
        if (footage)
            detail.Add("Recorded on this release.");
        if (replay)
            detail.Add(installed ? "Play from here is available." : "Install this release to use Play from here.");
        string description = string.Join(" ", detail);

        var row = new PanelContainer();
        var styleBox = installed ? Surface(SurfaceColor) : Surface(Colors.Transparent, 0);
        styleBox.SetContentMarginAll(0);
        row.AddThemeStyleboxOverride("panel", styleBox);
        if (!installed)
            DashedOutline(row, 4);
        var button = new Button
        {
            Flat = true,
            CustomMinimumSize = new Vector2(0, 62),
            AccessibilityName = mixedSystems ? $"{release.SystemLabel} · {release.Label}" : release.Label,
            AccessibilityDescription = string.Join(" ", new[] {
                year == "—" ? null : $"Released in {year}.", publisher == "—" ? null : $"Published by {publisher}.",
                installed ? $"Installed. Last played: {played}." : null, $"{verdict}.", description,
            }.Where(part => part is not null)),
        };
        if (release.LocalGame is { } game)
            button.Pressed += () => Play(game);
        button.FocusEntered += () =>
        {
            UpdateReleaseHint(release);
            _releaseDetail.Text = description;
            _legendVerdict.Text = verdict;
            _legendStatusIcon.Texture = DeviceBadge.StatusTexture(release.DeviceResult?.Status);
            var scroll = _releases;
            Callable.From(() =>
            {
                if (GodotObject.IsInstanceValid(button) && button.HasFocus() &&
                    button.GetGlobalRect().End.Y - scroll.GlobalPosition.Y + scroll.ScrollVertical <= scroll.Size.Y)
                    scroll.ScrollVertical = 0;
            }).CallDeferred();
        };
        row.AddChild(button);
        _releaseRows.Add((button, release));
        var padding = Inset(15, 9);
        padding.MouseBehaviorRecursive = MouseBehaviorRecursiveEnum.Disabled;
        columns.MouseBehaviorRecursive = MouseBehaviorRecursiveEnum.Disabled;
        padding.AddChild(columns);
        row.AddChild(padding);
        return row;
    }

    private static Control ReleaseIdentity(NesReleaseDetails release, bool isDefault)
    {
        var identity = Stack(2);
        var names = new HFlowContainer();
        names.AddThemeConstantOverride("h_separation", 8);
        names.AddThemeConstantOverride("v_separation", 2);
        var name = Text(release.DisplayName, 18, bold: true);
        if (name.GetMinimumSize().X > ColumnWidths[0])
        {
            name.CustomMinimumSize = new Vector2(ColumnWidths[0], 0);
            name.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        }
        names.AddChild(name);
        if (isDefault)
        {
            var style = Surface(new Color("#283646"), radius: 14);
            style.BorderColor = new Color("#718398");
            var pill = Panel(Text("DEFAULT", 11), style, 7, 1);
            pill.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            names.AddChild(pill);
        }
        identity.AddChild(names);
        if (release.Subtitle.Length > 0)
            identity.AddChild(Paragraph(release.Subtitle, 15, QuietColor));
        return identity;
    }

    private static HBoxContainer ReleaseColumns(params Control[] cells)
    {
        var line = Row(14);
        for (int i = 0; i < cells.Length; i++)
        {
            var cell = cells[i];
            cell.CustomMinimumSize = new Vector2(ColumnWidths[i], 0);
            cell.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            if (i is 0 or 2)
            {
                cell.SizeFlagsHorizontal = SizeFlags.ExpandFill;
                cell.SizeFlagsStretchRatio = i == 0 ? 1.6f : 1;
            }
            line.AddChild(cell);
        }
        return line;
    }

    private static Control MediaIcon(Texture2D texture)
    {
        var icon = Icon(texture);
        icon.CustomMinimumSize = new Vector2(24, 24);
        return icon;
    }

    private Control BuildReleaseLegend()
    {
        var content = Stack(10);
        _releaseDetail = Paragraph("", 16);
        content.AddChild(_releaseDetail);
        content.AddChild(new HSeparator());
        var legend = Row(32);
        void Key(Control icon, string label)
        {
            var entry = Row(8);
            entry.AddChild(icon);
            entry.AddChild(Text(label, 15, QuietColor));
            legend.AddChild(entry);
        }
        var device = Row(4);
        device.AddChild(DeviceBadge.DeviceIcon());
        _legendStatusIcon = DeviceBadge.StatusIcon(null);
        device.AddChild(_legendStatusIcon);
        var deviceKey = Row(8);
        deviceKey.AddChild(device);
        _legendVerdict = Text("", 15, QuietColor);
        deviceKey.AddChild(_legendVerdict);
        legend.AddChild(deviceKey);
        Key(MediaIcon(FootageIcon), "Recorded on this release");
        Key(MediaIcon(ReplayIcon), "Play from here");
        content.AddChild(legend);
        var margin = Inset(PageSideInset, 12);
        margin.AddChild(content);
        return margin;
    }
}
