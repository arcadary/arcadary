using Arcadary.Core;
using Godot;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

internal sealed partial class GamePageScreen
{
    private readonly NesControlsScreen _controls = new() { Name = "GameControlsScreen", Visible = false };
    private ColorRect _manageScrim = null!;
    private PanelContainer _managePopup = null!, _removePage = null!;
    private Label _manageTitle = null!, _removeTitle = null!, _removeSystem = null!, _removeQuestion = null!, _removeDetail = null!;
    private Button _manageDisksChoice = null!, _removeChoice = null!, _cancelRemove = null!, _confirmRemove = null!;
    private Button? _overlayReturnFocus;
    private NesReleaseDetails? _managedRelease;

    private bool IsOverlayOpen => _controls.Visible || _manageScrim.Visible || _removePage.Visible || _diskManager.Visible;

    private void BuildOverlays()
    {
        var layer = new CanvasLayer();
        AddChild(layer);
        layer.AddChild(_controls);
        _controls.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        _manageScrim = new ColorRect { Name = "ManagePopup", Color = new Color(0, 0, 0, 0.55f), Visible = false };
        layer.AddChild(_manageScrim);
        _manageScrim.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var menu = Stack(10);
        _manageTitle = Text("", 13, ProseColor);
        _manageTitle.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        menu.AddChild(_manageTitle);
        _manageDisksChoice = ManageChoice("Manage disks", () =>
        {
            if (_managedRelease is { AmigaDisks: not null } release)
                OpenDiskManager(release);
        });
        menu.AddChild(_manageDisksChoice);
        _removeChoice = ManageChoice("", OpenRemoval);
        menu.AddChild(_removeChoice);
        var popupStyle = Surface(SurfaceColor);
        popupStyle.BorderColor = new Color("#4b5668");
        _managePopup = Panel(menu, popupStyle, 14, 14);
        _managePopup.CustomMinimumSize = new Vector2(384, 0);
        _manageScrim.AddChild(_managePopup);

        _removePage = new PanelContainer { Name = "RemoveGame", Visible = false };
        // A CanvasLayer does not pass on the launcher's theme.
        _controls.Theme = _manageScrim.Theme = _removePage.Theme = CreateTheme();
        _removePage.AddThemeStyleboxOverride("panel", new StyleBoxFlat { BgColor = new Color("#121820") });
        layer.AddChild(_removePage);
        _removePage.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var page = Stack(0);
        _removePage.AddChild(page);
        var center = new CenterContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        page.AddChild(center);
        var column = Stack(12);
        column.CustomMinimumSize = new Vector2(800, 0);
        center.AddChild(column);
        _removeTitle = Text("", 38, InkColor, bold: true);
        _removeTitle.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        column.AddChild(_removeTitle);
        _removeSystem = Paragraph("", 18, QuietColor);
        column.AddChild(_removeSystem);
        column.AddChild(new Control { CustomMinimumSize = new Vector2(0, 14), MouseFilter = MouseFilterEnum.Ignore });
        _removeQuestion = Paragraph("", 18, bold: true);
        column.AddChild(_removeQuestion);
        _removeDetail = Paragraph("", 16, QuietColor);
        column.AddChild(_removeDetail);
        var buttons = Row(32);
        _cancelRemove = ChoiceButton("Cancel", CloseOverlays);
        _confirmRemove = ChoiceButton("", ConfirmRemoval);
        buttons.AddChild(_cancelRemove);
        buttons.AddChild(_confirmRemove);
        column.AddChild(new Control { CustomMinimumSize = new Vector2(0, 18), MouseFilter = MouseFilterEnum.Ignore });
        column.AddChild(buttons);
        page.AddChild(HintBar(Hints(("B", "Back"), ("A", "Choose"))));

        _cancelRemove.FocusNeighborLeft = _cancelRemove.GetPathTo(_cancelRemove);
        _cancelRemove.FocusNeighborRight = _cancelRemove.GetPathTo(_confirmRemove);
        _confirmRemove.FocusNeighborLeft = _confirmRemove.GetPathTo(_cancelRemove);
        _confirmRemove.FocusNeighborRight = _confirmRemove.GetPathTo(_confirmRemove);
        foreach (var button in new[] { _cancelRemove, _confirmRemove })
            button.FocusNeighborTop = button.FocusNeighborBottom = button.GetPathTo(button);
        BuildDiskManager(layer);
    }

    private static Button ManageChoice(string text, System.Action pressed)
    {
        var button = new Button
        {
            Text = text,
            Alignment = HorizontalAlignment.Left,
            CustomMinimumSize = new Vector2(0, 44),
        };
        button.AddThemeFontSizeOverride("font_size", 16);
        button.Pressed += pressed;
        return button;
    }

    private static Button ChoiceButton(string text, System.Action pressed)
    {
        var button = new Button { Text = text, CustomMinimumSize = new Vector2(224, 54) };
        button.AddThemeFontSizeOverride("font_size", 18);
        button.Pressed += pressed;
        return button;
    }

    private void OpenOverlay(Button returnFocus)
    {
        StopGameInfoScroll();
        _overlayReturnFocus = returnFocus;
        // Focus stays within the overlay while the page behind it is visible.
        _body.FocusBehaviorRecursive = FocusBehaviorRecursiveEnum.Disabled;
    }

    private void OpenControls(Button returnFocus)
    {
        OpenOverlay(returnFocus);
        _controls.Open(_details.Title);
    }

    private void OpenManage()
    {
        OpenOverlay(_manage);
        ShowManageMenu(_manage, _details.Title.ToUpperInvariant(), "Remove from library", showDisks: false);
    }

    private void OpenManageRelease(Button returnFocus, NesReleaseDetails release)
    {
        OpenOverlay(returnFocus);
        _managedRelease = release;
        ShowManageMenu(returnFocus, "Manage release", "Remove release", release.AmigaDisks is not null);
    }

    private void ShowManageMenu(Button anchorButton, string title, string removeLabel, bool showDisks)
    {
        _manageTitle.Text = title;
        _removeChoice.Text = removeLabel;
        _manageDisksChoice.Visible = showDisks;
        Button[] choices = showDisks ? [_manageDisksChoice, _removeChoice] : [_removeChoice];
        SetVerticalFocus(choices);
        foreach (var button in choices)
            button.FocusNeighborLeft = button.FocusNeighborRight = button.GetPathTo(button);
        _manageScrim.Show();
        _managePopup.ResetSize();
        var anchor = anchorButton.GetGlobalRect();
        float below = anchor.End.Y + 8;
        float top = below + _managePopup.Size.Y <= _manageScrim.Size.Y ? below : anchor.Position.Y - _managePopup.Size.Y - 8;
        _managePopup.Position = new Vector2(Math.Max(PageSideInset, anchor.End.X - _managePopup.Size.X), Math.Max(PageVerticalInset, top));
        choices[0].GrabFocus();
        _releaseFooter.Hide();
        _pageFooter.Show();
        SetHints(_hint, ("B", "Back"), ("A", "Choose"));
    }

    private void OpenRemoval()
    {
        _removeTitle.Text = _details.Title;
        if (_managedRelease is { } release)
        {
            _removeSystem.Text = $"{release.SystemLabel} · {release.Label}";
            _removeQuestion.Text = "Remove this release from your library?";
            _removeDetail.Text = "This deletes files used only by this release. Your saved progress and files used by other releases will be kept.";
            _confirmRemove.Text = "Remove release";
        }
        else
        {
            int files = NesCore.InstalledMedia(_details).Count();
            _removeSystem.Text = string.Join(" · ", _details.Releases.Where(release => release.OwnedFiles.Count > 0)
                .Select(release => release.SystemLabel).Distinct());
            _removeQuestion.Text = "Remove this game from your library?";
            _removeDetail.Text = (files == 1 ? "The game file and its" : $"All {files} files of this game and their") +
                $" saved progress will be deleted from your {DeviceBadge.Name}. This can't be undone.";
            _confirmRemove.Text = "Remove";
        }
        _manageScrim.Hide();
        _removePage.Show();
        _cancelRemove.GrabFocus();
    }

    private void ConfirmRemoval()
    {
        if (_managedRelease is { } release)
            RemoveRelease(release);
        else
            RemoveGame();
    }

    private void RemoveRelease(NesReleaseDetails release)
    {
        try
        {
            if (!_core.RemoveInstalledRelease(_details, release))
            {
                CloseOverlays();
                ShowError("Could not remove this release.");
                return;
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            GD.PushWarning(error.Message);
            CloseOverlays();
            ShowError("Could not remove this release.");
            return;
        }

        LibraryChanged = true;
        HideOverlays();
        RefreshAfterReleaseRemoval();
    }

    private void RefreshAfterReleaseRemoval()
    {
        var ownedFiles = NesCore.OwnedFiles(_details).Select(file => file.FileSha1).ToHashSet(StringComparer.Ordinal);
        var updated = _core.ListLibraryGames(DeviceBadge.Current).FirstOrDefault(game => _details.GameId is { } gameId
            ? game.GameId == gameId
            : NesCore.OwnedFiles(game).Any(file => ownedFiles.Contains(file.FileSha1)));
        if (updated?.Default.LocalGame is not { } nextGame)
        {
            _back();
            return;
        }

        // A catalog lookup that started before removal may still contain the old releases.
        _visit?.Cancel();
        _visit?.Dispose();
        _visit = new CancellationTokenSource();
        _pendingDetails = null;
        _chosenDefault = null;
        _pictureLoads.Clear();
        _overlayReturnFocus = null;
        _openedGame = nextGame;
        ShowError(null);
        ApplyDetails(updated, _visit.Token);
    }

    private void RemoveGame()
    {
        try { _core.RemoveLibraryFiles(NesCore.InstalledMedia(_details).Select(file => file.FileSha1)); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            GD.PushWarning(error.Message);
            CloseOverlays();
            ShowError("Could not remove this game.");
            return;
        }
        LibraryChanged = true;
        HideOverlays();
        _back();
    }

    private bool HandleOverlayInput(InputEvent input)
    {
        if (IsShortcut(input, JoyButton.B, Key.Escape))
        {
            CloseOverlays();
            return true;
        }
        // Focus moves and A reach the overlay's own buttons. Tab and system switches wait until it closes.
        return IsShortcut(input, JoyButton.LeftShoulder, Key.Bracketleft) ||
            IsShortcut(input, JoyButton.RightShoulder, Key.Bracketright) ||
            input is InputEventJoypadMotion { Axis: JoyAxis.TriggerLeft or JoyAxis.TriggerRight };
    }

    private void HideOverlays()
    {
        _controls.Hide();
        _manageScrim.Hide();
        _removePage.Hide();
        _diskManager.Hide();
        _diskPreferenceChanged = false;
        _managedRelease = null;
        _body.FocusBehaviorRecursive = FocusBehaviorRecursiveEnum.Inherited;
        _pageFooter.Visible = _activeTab != PageTab.Releases;
        _releaseFooter.Visible = _activeTab == PageTab.Releases;
    }

    private void CloseOverlays()
    {
        bool refreshDisks = _diskManager.Visible && _diskPreferenceChanged;
        HideOverlays();
        if (_overlayReturnFocus is { } focus && IsInstanceValid(focus) && focus.IsVisibleInTree())
            focus.GrabFocus();
        _overlayReturnFocus = null;
        ShowInfoHints();
        if (refreshDisks && _core.GetCachedGameDetails(_openedGame, DeviceBadge.Current) is { } updated)
            _pendingDetails = updated;
        ApplyPendingDetails();
    }
}
