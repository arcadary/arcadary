using Arcadary.Core;
using Godot;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

internal sealed partial class GamePageScreen
{
    private PanelContainer _diskManager = null!;
    private VBoxContainer _diskSlots = null!;
    private Label _diskSummary = null!, _diskError = null!;
    private Button _closeDisks = null!;
    private bool _diskPreferenceChanged;

    private void BuildDiskManager(CanvasLayer layer)
    {
        _diskManager = new PanelContainer { Name = "ManageDisks", Visible = false, Theme = CreateTheme() };
        _diskManager.AddThemeStyleboxOverride("panel", new StyleBoxFlat { BgColor = new Color("#121820") });
        layer.AddChild(_diskManager);
        _diskManager.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var page = Stack(0);
        _diskManager.AddChild(page);
        var inset = Inset(PageSideInset, 22);
        inset.SizeFlagsVertical = SizeFlags.ExpandFill;
        page.AddChild(inset);
        var content = Stack(12);
        inset.AddChild(content);
        content.AddChild(Text("Manage disks", 32, InkColor, bold: true));
        _diskSummary = Text("", 17, QuietColor);
        content.AddChild(_diskSummary);
        _diskSlots = Stack(10);
        var scroll = Scrolling(_diskSlots);
        scroll.FollowFocus = true;
        content.AddChild(scroll);
        _diskError = Text("", 16, ErrorColor);
        _diskError.Hide();
        content.AddChild(_diskError);
        _closeDisks = ChoiceButton("Back to releases", CloseOverlays);
        _closeDisks.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
        content.AddChild(_closeDisks);
        page.AddChild(HintBar(Hints(("B", "Back"), ("A", "Choose"))));
    }

    private Control ManageReleaseChevron(Button returnFocus, NesReleaseDetails release)
    {
        var padding = Inset(8, 0);
        padding.MouseFilter = MouseFilterEnum.Ignore;
        var button = new Button
        {
            Text = "›",
            AccessibilityName = "Manage release",
            TooltipText = "Manage release",
            FocusMode = FocusModeEnum.None,
            SizeFlagsHorizontal = SizeFlags.ShrinkEnd,
            SizeFlagsVertical = SizeFlags.ShrinkCenter,
            CustomMinimumSize = new Vector2(32, 38),
        };
        button.AddThemeFontSizeOverride("font_size", 26);
        button.Pressed += () => OpenManageRelease(returnFocus, release);
        padding.AddChild(button);
        return padding;
    }

    private void OpenDiskManager(NesReleaseDetails release)
    {
        _manageScrim.Hide();
        _diskError.Hide();
        _diskManager.Show();
        RenderDiskSlots(release);
    }

    private void RenderDiskSlots(NesReleaseDetails release, string? focusFile = null)
    {
        Clear(_diskSlots);
        var disks = release.AmigaDisks!;
        _diskSummary.Text = $"{release.Label}  ·  {disks.Slots.Count - disks.MissingDiskNumbers.Count} of {disks.Slots.Count} disks installed";
        var buttons = new List<Button>();
        Button? requestedFocus = null;
        foreach (var slot in disks.Slots)
        {
            string name = slot.Number == 1 ? "Disk 1 · Boot disk" : $"Disk {slot.Number}";
            if (slot.Number <= disks.DriveCount)
                name += $" · DF{slot.Number - 1}";
            var section = Stack(4);
            section.AddChild(Text(name, 19, InkColor, bold: true));
            _diskSlots.AddChild(Panel(section, Surface(new Color("#1c1c25")), 12, 10));
            if (slot.Preferred is null)
            {
                section.AddChild(Text("Missing · Add games", 15, ReleaseAccent));
                continue;
            }
            if (slot.UsesSharedDisk)
            {
                section.AddChild(Paragraph($"{slot.Preferred.Title}{slot.Preferred.Extension} · Shared disk", 16, QuietColor));
                continue;
            }
            if (slot.OwnedFiles.Count == 1)
            {
                section.AddChild(Paragraph(slot.Preferred.Title + slot.Preferred.Extension, 16, QuietColor));
                continue;
            }

            var copyNumbers = slot.OwnedFiles.GroupBy(file => file.Title + file.Extension, StringComparer.OrdinalIgnoreCase)
                .Where(group => group.Count() > 1)
                .SelectMany(group => group.OrderBy(file => file.FileSha1, StringComparer.Ordinal)
                    .Select((file, index) => (file.FileSha1, Number: index + 1)))
                .ToDictionary(copy => copy.FileSha1, copy => copy.Number, StringComparer.Ordinal);
            foreach (var file in slot.OwnedFiles)
            {
                string filename = file.Title + file.Extension;
                if (copyNumbers.TryGetValue(file.FileSha1, out int copyNumber))
                    filename += $" · Copy {copyNumber}";
                bool preferred = file.FileSha1 == slot.Preferred.FileSha1;
                var button = ChoiceButton(preferred ? $"{filename} · Preferred" : filename, () => ChooseAmigaDisk(file));
                button.Alignment = HorizontalAlignment.Left;
                button.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
                section.AddChild(button);
                buttons.Add(button);
                if (file.FileSha1 == focusFile)
                    requestedFocus = button;
            }
        }
        buttons.Add(_closeDisks);
        SetVerticalFocus(buttons);
        foreach (var button in buttons)
            button.FocusNeighborLeft = button.FocusNeighborRight = button.GetPathTo(button);
        (requestedFocus ?? buttons[0]).GrabFocus();
    }

    private void ChooseAmigaDisk(NesLibraryGame file)
    {
        try { _core.SetPreferredAmigaDisk(file.FileSha1); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            GD.PushWarning(error.Message);
            _diskError.Text = "Could not save the preferred disk.";
            _diskError.Show();
            return;
        }
        _diskPreferenceChanged = true;
        LibraryChanged = true;
        _diskError.Hide();
        if (_core.GetCachedGameDetails(_openedGame, DeviceBadge.Current)?.Releases.FirstOrDefault(release =>
            release.AmigaDisks is not null && release.OwnedFiles.Any(owned => owned.FileSha1 == file.FileSha1)) is { } updated)
            RenderDiskSlots(updated, file.FileSha1);
    }
}
