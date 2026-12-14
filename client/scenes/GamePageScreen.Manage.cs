using Arcadary.Core;
using Godot;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

internal sealed partial class GamePageScreen
{
    private readonly NesControlsScreen _controls = new() { Name = "GameControlsScreen", Visible = false };
    private ColorRect _manageScrim = null!;
    private PanelContainer _managePopup = null!, _removePage = null!;
    private Label _manageTitle = null!, _removeTitle = null!, _removeSystem = null!, _removeDetail = null!;
    private Button _removeChoice = null!, _cancelRemove = null!;
    private Button? _overlayReturnFocus;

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
        menu.AddChild(_manageTitle);
        _removeChoice = new Button
        {
            Text = "Remove from library",
            Alignment = HorizontalAlignment.Left,
            CustomMinimumSize = new Vector2(0, 44),
        };
        _removeChoice.AddThemeFontSizeOverride("font_size", 16);
        _removeChoice.Pressed += OpenRemoval;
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
        _removeSystem = Text("", 18, QuietColor);
        column.AddChild(_removeSystem);
        column.AddChild(new Control { CustomMinimumSize = new Vector2(0, 14), MouseFilter = MouseFilterEnum.Ignore });
        column.AddChild(Paragraph("Remove this game from your library?", 18, bold: true));
        _removeDetail = Paragraph("", 16, QuietColor);
        column.AddChild(_removeDetail);
        var buttons = Row(32);
        _cancelRemove = ChoiceButton("Cancel", CloseOverlays);
        var remove = ChoiceButton("Remove", RemoveGame);
        buttons.AddChild(_cancelRemove);
        buttons.AddChild(remove);
        column.AddChild(new Control { CustomMinimumSize = new Vector2(0, 18), MouseFilter = MouseFilterEnum.Ignore });
        column.AddChild(buttons);
        page.AddChild(HintBar(Hints(("B", "Back"), ("A", "Choose"))));

        var self = _removeChoice.GetPathTo(_removeChoice);
        _removeChoice.FocusNeighborLeft = _removeChoice.FocusNeighborRight = self;
        _removeChoice.FocusNeighborTop = _removeChoice.FocusNeighborBottom = self;
        _cancelRemove.FocusNeighborLeft = _cancelRemove.GetPathTo(_cancelRemove);
        _cancelRemove.FocusNeighborRight = _cancelRemove.GetPathTo(remove);
        remove.FocusNeighborLeft = remove.GetPathTo(_cancelRemove);
        remove.FocusNeighborRight = remove.GetPathTo(remove);
        foreach (var button in new[] { _cancelRemove, remove })
            button.FocusNeighborTop = button.FocusNeighborBottom = button.GetPathTo(button);
        BuildDiskManager(layer);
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
        _manageTitle.Text = _details.Title.ToUpperInvariant();
        _manageScrim.Show();
        _managePopup.ResetSize();
        var anchor = _manage.GetGlobalRect();
        _managePopup.Position = new Vector2(Math.Max(PageSideInset, anchor.End.X - _managePopup.Size.X), anchor.End.Y + 8);
        _removeChoice.GrabFocus();
        SetHints(_hint, ("B", "Back"), ("A", "Choose"));
    }

    private void OpenRemoval()
    {
        int files = NesCore.OwnedFiles(_details).Count();
        _removeTitle.Text = _details.Title;
        _removeSystem.Text = string.Join(" · ", _details.Releases.Where(release => release.OwnedFiles.Count > 0)
            .Select(release => release.SystemLabel).Distinct());
        _removeDetail.Text = (files == 1 ? "The game file and its" : $"All {files} files of this game and their") +
            $" saved progress will be deleted from your {DeviceBadge.Name}. This can't be undone.";
        _manageScrim.Hide();
        _removePage.Show();
        _cancelRemove.GrabFocus();
    }

    private void RemoveGame()
    {
        try { _core.RemoveLibraryFiles(NesCore.OwnedFiles(_details).Select(file => file.FileSha1)); }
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
        _body.FocusBehaviorRecursive = FocusBehaviorRecursiveEnum.Inherited;
    }

    private void CloseOverlays()
    {
        bool refreshDisks = _diskManager.Visible && _diskPreferenceChanged;
        HideOverlays();
        if (_overlayReturnFocus is { } focus && IsInstanceValid(focus) && focus.IsVisibleInTree())
            focus.GrabFocus();
        _overlayReturnFocus = null;
        ShowInfoHints();
        if (refreshDisks && _core.GetCachedGameDetails(_openedGame, DeviceBadge.IsDeck) is { } updated)
            _pendingDetails = updated;
        ApplyPendingDetails();
    }
}
