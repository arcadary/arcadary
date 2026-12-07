using System.Globalization;
using Arcadary.Core;
using Godot;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

internal sealed partial class DiskUsageScreen(NesCore core, System.Action<long> totalChanged, System.Action back,
    System.Action<bool> compressionChanged) : Control
{
    private const string SystemHelp = "The game files in Arcadary's library folder, all releases together. Saves are counted separately.";
    private const string SystemFollowUp = "To free space, remove a game on its game page under Manage, or sort by Size on the web page.";
    private const string MediaBudgetHelp = "Arcadary keeps up to 500 MB of videos and pictures together and removes the oldest when it needs room.";
    private static readonly Color HelpColor = new("#b8c2cf");
    private static readonly Color ClearedColor = new("#5cb83c");
    private static readonly string[] SizeUnits = ["B", "KB", "MB", "GB", "TB"];

    private readonly Dictionary<GameSystem, UsageRow> _systems = [];
    private readonly List<UsageRow> _rows = [];
    private readonly HBoxContainer _hints = Hints();
    private UsageRow _saves = null!, _videos = null!, _pictures = null!, _gameInfo = null!;
    private UsageRow? _focused, _cleared;
    private Label _budget = null!, _heading = null!, _help = null!, _followUp = null!, _notice = null!, _error = null!;
    private readonly SettingsScreen.ToggleIndicator _compression = new();
    private Label _compressionStatus = null!;
    private Button _compress = null!;
    private double _compressionPoll;
    private long _compressionSaved;
    private bool _compressionFailed;
    private RichTextLabel _subline = null!;
    private Control _bar = null!;
    private long _totalBytes, _freedBytes;
    private Task? _refresh;
    private bool _clearing;

    private sealed record UsageRow(Button Button, Label Value, Color Color, string Title, string Help,
        string FollowUp, Func<long>? Clear, Label? Count)
    {
        internal long Bytes { get; set; }
    }

    public override void _Ready()
    {
        // The launcher scales a 1280px-wide canvas, so one spec rem is 16 logical pixels.
        var page = Stack(0);
        AddChild(page);
        page.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var inset = Inset(PageSideInset, 0);
        inset.AddThemeConstantOverride("margin_top", 38);
        inset.SizeFlagsVertical = SizeFlags.ExpandFill;
        page.AddChild(inset);
        var content = Stack(16);
        inset.AddChild(content);

        var header = Stack(4);
        header.AddChild(Text("Disk usage", 38, bold: true));
        _subline = new RichTextLabel { BbcodeEnabled = true, FitContent = true, ScrollActive = false };
        _subline.AddThemeFontSizeOverride("normal_font_size", 17);
        _subline.AddThemeFontSizeOverride("bold_font_size", 17);
        _subline.AddThemeFontOverride("bold_font", BoldFont);
        _subline.AddThemeColorOverride("default_color", QuietColor);
        header.AddChild(_subline);
        content.AddChild(header);
        SetSubline("—", "—");

        _bar = new Control { CustomMinimumSize = new Vector2(0, 18), MouseFilter = MouseFilterEnum.Ignore };
        _bar.Draw += DrawBar;
        _bar.Resized += _bar.QueueRedraw;
        content.AddChild(_bar);

        var body = Row(48);
        content.AddChild(body);
        var list = Stack(5);
        list.CustomMinimumSize = new Vector2(704, 0);
        body.AddChild(list);

        list.AddChild(Text("GAMES AND PROGRESS", 13, QuietColor, bold: true));
        foreach (var system in Enum.GetValues<GameSystem>())
        {
            Color color = system switch
            {
                GameSystem.Atari7800 => new Color("#9a7cf2"),
                GameSystem.Atari2600 => new Color("#b96bb8"),
                GameSystem.Snes => new Color("#529bb6"),
                GameSystem.N64 => new Color("#61a37c"),
                GameSystem.PlayStation => new Color("#bd87bf"),
                _ => new Color("#5b8def"),
            };
            var row = AddRow(list, system.Label(), color, SystemHelp, SystemFollowUp, count: Text("", 15, QuietColor));
            row.Button.Hide();
            _systems.Add(system, row);
        }
        _saves = AddRow(list, "Saves and resume states", new Color("#4fbf8f"),
            "Saves and resume states store your progress. They are removed with their game.");

        var downloaded = Row(12);
        var section = Text("DOWNLOADED FROM THE ARCADARY SERVICE", 13, QuietColor, bold: true);
        section.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        downloaded.AddChild(section);
        _budget = Text("up to 500 MB, oldest removed first", 13, QuietColor);
        downloaded.AddChild(_budget);
        list.AddChild(Panel(downloaded, new StyleBoxEmpty(), 0, 5));
        _videos = AddRow(list, "Playthrough videos", new Color("#f0a93b"),
            $"Videos you have watched, kept so they play again without waiting. {MediaBudgetHelp}",
            "A video downloads again the next time you watch it.", core.ClearCachedVideos);
        _pictures = AddRow(list, "Pictures", new Color("#e06c8a"),
            $"Pictures you have viewed, kept so they appear again without waiting. {MediaBudgetHelp}",
            "A picture downloads again the next time you view it.", core.ClearCachedPictures);
        _gameInfo = AddRow(list, "Game info", new Color("#8995a6"),
            "Game details downloaded from the Arcadary service. They use little space and are refreshed as needed.");

        var explanation = Stack(8);
        var helpInset = Inset(0, 8);
        helpInset.AddThemeConstantOverride("margin_left", 32);
        helpInset.AddChild(explanation);
        var helpPanel = new PanelContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ShrinkBegin };
        helpPanel.AddThemeStyleboxOverride("panel", new StyleBoxFlat
        {
            DrawCenter = false, BorderWidthLeft = 1, BorderColor = new Color("#2c3542"),
        });
        helpPanel.AddChild(helpInset);
        body.AddChild(helpPanel);
        _heading = Paragraph("", 16, bold: true);
        _help = Paragraph("", 14, HelpColor);
        _notice = Paragraph("", 14, ClearedColor, bold: true);
        _followUp = Paragraph("", 14, HelpColor);
        var switchContent = Row(14);
        var switchTitle = Text("Auto-compress ROMs", 16, bold: true);
        switchTitle.VerticalAlignment = VerticalAlignment.Center;
        switchTitle.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        switchContent.AddChild(switchTitle);
        switchContent.AddChild(_compression.Track);
        _compress = ListButton(switchContent, 48, ToggleCompression);
        _compress.AccessibilityName = "Auto-compress ROMs";
        _compress.Disabled = !core.CanCompressGameFiles;
        _compress.FocusEntered += DescribeCompressionSwitch;
        explanation.AddChild(_compress);
        explanation.AddChild(Paragraph(core.CanCompressGameFiles
            ? "Compress new and existing cartridges to save space."
            : "ROM compression is unavailable on this device.", 14, HelpColor));
        _compressionStatus = Paragraph("", 14, HelpColor);
        explanation.AddChild(_compressionStatus);
        explanation.AddChild(_heading);
        explanation.AddChild(_help);
        explanation.AddChild(_notice);
        explanation.AddChild(_followUp);
        UpdateFocusOrder();
        SetProcess(false);

        _error = Text("", 16, ErrorColor);
        page.AddChild(HintBar(_hints, _error));
    }

    internal void Open()
    {
        _cleared = null;
        Show();
        if (_compress.Disabled)
            _videos.Button.GrabFocus();
        else
            _compress.GrabFocus();
        UpdateCompressionStatus();
        SetProcess(true);
        Refresh();
    }

    internal bool HandleInput(InputEvent input)
    {
        if (!IsShortcut(input, JoyButton.B, Key.Escape))
            return false;

        SetProcess(false);
        Hide();
        back();
        return true;
    }

    internal void Refresh()
    {
        if (!_clearing && _refresh is not { IsCompleted: false })
            _refresh = UpdateAsync();
    }

    public override void _Process(double delta)
    {
        _compressionPoll -= delta;
        if (_compressionPoll > 0)
            return;
        _compressionPoll = 0.5;
        UpdateCompressionStatus();
    }

    private void ToggleCompression()
    {
        try
        {
            bool enabled = !core.CompressGameFiles;
            core.CompressGameFiles = enabled;
            _compressionFailed = false;
            _error.Text = "";
            compressionChanged(enabled);
            UpdateCompressionStatus();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            GD.PushWarning(error.Message);
            _error.Text = "Could not save compression settings.";
        }
    }

    internal void CompressionPassFailed() => _compressionFailed = true;

    private void UpdateCompressionStatus()
    {
        GameCompressionStatus status;
        try { status = core.GetGameCompressionStatus(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            _compressionStatus.Text = "Could not read compression progress.";
            return;
        }

        _compression.Set(status.Enabled);
        _compress.AccessibilityDescription = status.Enabled ? "On" : "Off";
        _compressionStatus.Visible = status.Enabled && !_compress.Disabled;
        if (!_compressionStatus.Visible)
            return;
        if (_compressionFailed)
        {
            _compressionStatus.Text = "Compression paused after an error. Turn the switch off and on to retry.";
            return;
        }

        string saved = $"About {FormatSize(status.SavedBytes)} saved";
        _compressionStatus.Text = status.Complete
            ? $"{saved}. Library checked."
            : status.Total == 0 ? "Waiting for the launcher to be idle."
            : $"{status.Checked} of {status.Total} checked. {saved}.";
        if (status.Failed > 0)
            _compressionStatus.Text += $" Could not compress {status.Failed}.";
        if (_compressionSaved != status.SavedBytes && !_clearing && _refresh is not { IsCompleted: false })
        {
            _compressionSaved = status.SavedBytes;
            Refresh();
        }
    }

    private async Task ClearAsync(UsageRow row)
    {
        if (_clearing)
            return;

        _clearing = true;
        try
        {
            if (_refresh is { } pending)
                await pending;
            await UpdateAsync(row);
        }
        finally { _clearing = false; }
    }

    private async Task UpdateAsync(UsageRow? clear = null)
    {
        _error.Text = "";
        try
        {
            if (clear?.Clear is { } delete)
            {
                _freedBytes = await Task.Run(delete);
                _cleared = clear;
            }
            ApplyReport(await Task.Run(core.GetDiskUsage));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            GD.PushWarning(error.Message);
            _error.Text = "Could not update disk usage.";
        }
        finally
        {
            if (_compress.HasFocus())
                DescribeCompressionSwitch();
            else if (_focused is { } focused)
                Describe(focused);
        }
    }

    private void ApplyReport(DiskUsageReport report)
    {
        foreach (var (system, row) in _systems)
        {
            var usage = report.GameFiles.FirstOrDefault(entry => entry.System == system);
            row.Button.Visible = usage is not null;
            SetBytes(row, usage?.Bytes ?? 0);
            if (usage is not null)
                row.Count!.Text = $"{usage.GameFileCount} {(usage.GameFileCount == 1 ? "game" : "games")}";
        }
        UpdateFocusOrder();
        if (IsVisibleInTree() && !_compress.HasFocus() && _focused is { Button.Visible: false })
            _videos.Button.GrabFocus();

        SetBytes(_saves, report.SavesBytes + report.ResumeStatesBytes);
        SetBytes(_videos, report.PlaythroughVideosBytes);
        SetBytes(_pictures, report.PicturesBytes);
        SetBytes(_gameInfo, report.GameInfoBytes);
        _budget.Text = $"up to {FormatSize(report.MediaCacheLimitBytes)}, oldest removed first";
        _totalBytes = report.TotalBytes;
        SetSubline(FormatSize(_totalBytes), FormatSize(report.AvailableFreeSpaceBytes));
        _bar.QueueRedraw();
        totalChanged(_totalBytes);
    }

    private UsageRow AddRow(VBoxContainer list, string title, Color color, string help, string followUp = "",
        Func<long>? clear = null, Label? count = null)
    {
        var content = Row(12);
        var swatch = new Panel
        {
            CustomMinimumSize = new Vector2(13, 13), SizeFlagsVertical = SizeFlags.ShrinkCenter,
        };
        swatch.AddThemeStyleboxOverride("panel", Surface(color, 0, 3));
        content.AddChild(swatch);
        content.AddChild(Text(title, 16, bold: true));
        if (count is not null)
            content.AddChild(count);
        var value = Text("—", 16, bold: true);
        value.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        value.HorizontalAlignment = HorizontalAlignment.Right;
        content.AddChild(value);
        foreach (var label in content.GetChildren().OfType<Label>())
            label.VerticalAlignment = VerticalAlignment.Center;

        var button = ListButton(content, 48, null, sideInset: 22);
        content.MouseBehaviorRecursive = MouseBehaviorRecursiveEnum.Disabled;
        button.AccessibilityName = title;
        var normal = Surface(SurfaceColor);
        var highlighted = Surface(new Color("#303d4e"));
        button.AddThemeStyleboxOverride("normal", normal);
        var row = new UsageRow(button, value, color, title, help, followUp, clear, count);
        button.FocusEntered += () =>
        {
            button.AddThemeStyleboxOverride("normal", highlighted);
            Describe(row);
        };
        button.FocusExited += () => button.AddThemeStyleboxOverride("normal", normal);
        if (clear is not null)
            button.Pressed += () => _ = ClearAsync(row);
        list.AddChild(button);
        _rows.Add(row);
        return row;
    }

    private void Describe(UsageRow row)
    {
        _focused = row;
        _compress.FocusNeighborLeft = _compress.GetPathTo(row.Button);
        bool cleared = row == _cleared;
        _heading.Visible = true;
        _heading.Text = row.Title;
        _help.Text = row.Help;
        _help.Visible = !cleared;
        _notice.Text = cleared ? $"Cleared, {FormatSize(_freedBytes)} freed." : "";
        _notice.Visible = cleared;
        _followUp.Text = row.Clear is not null && !cleared ? "Clear frees the space now. " + row.FollowUp : row.FollowUp;
        _followUp.Visible = row.FollowUp.Length > 0;
        if (row.Clear is null)
            SetHints(_hints, ("B", "Back"));
        else
            SetHints(_hints, ("A", "Clear"), ("B", "Back"));
    }

    private void DescribeCompressionSwitch()
    {
        _heading.Hide();
        _help.Hide();
        _notice.Hide();
        _followUp.Hide();
        SetHints(_hints, ("A", "Switch"), ("B", "Back"));
    }

    private void UpdateFocusOrder()
    {
        var buttons = _rows.Where(row => row.Button.Visible).Select(row => row.Button).ToArray();
        SetVerticalFocus(buttons);
        if (_compress.Disabled)
            return;
        foreach (var button in buttons)
            button.FocusNeighborRight = button.GetPathTo(_compress);
        Button side = _focused is { Button.Visible: true } focused ? focused.Button : _saves.Button;
        _compress.FocusNeighborLeft = _compress.GetPathTo(side);
    }

    private void SetSubline(string total, string free) => _subline.Text =
        $"Arcadary uses [color=#ffffff][b]{total}[/b][/color] · {free} free on this {DeviceBadge.Name}";

    private static void SetBytes(UsageRow row, long bytes)
    {
        row.Bytes = bytes;
        row.Value.Text = bytes == 0 && row.Clear is not null ? "0 MB" : FormatSize(bytes);
        row.Value.AddThemeColorOverride("font_color", bytes == 0 ? QuietColor : InkColor);
    }

    private void DrawBar()
    {
        const float minimumWidth = 4;
        const int radius = 6;
        _bar.DrawStyleBox(Surface(new Color("#2a333f"), 0, radius), new Rect2(Vector2.Zero, _bar.Size));
        var segments = _rows.Where(row => row.Bytes > 0).ToArray();
        long total = segments.Sum(row => row.Bytes);
        float remainingWidth = Math.Max(0, _bar.Size.X - minimumWidth * segments.Length);
        float x = 0;
        foreach (var row in segments)
        {
            float width = minimumWidth + remainingWidth * (float)((double)row.Bytes / total);
            var shape = Surface(row.Color, 0, 0);
            if (x == 0)
                shape.CornerRadiusTopLeft = shape.CornerRadiusBottomLeft = radius;
            if (row == segments[^1])
                shape.CornerRadiusTopRight = shape.CornerRadiusBottomRight = radius;
            _bar.DrawStyleBox(shape, new Rect2(x, 0, width, _bar.Size.Y));
            x += width;
        }
    }

    internal static string FormatSize(long bytes)
    {
        double value = bytes;
        int unit = 0;
        while (value >= 1000 && unit < SizeUnits.Length - 1)
        {
            value /= 1000;
            unit++;
        }
        return value.ToString("0.#", CultureInfo.InvariantCulture) + " " + SizeUnits[unit];
    }
}
