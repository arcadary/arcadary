using Arcadary.Core;
using Godot;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

public partial class LibraryScreen
{
    private enum LibraryTab { Library, Favorites, Best }

    private const double DirectionRepeatDelay = 0.35;
    private const double DirectionRepeatInterval = 0.10;
    private const float StickPressThreshold = 0.50f;
    private const float StickReleaseThreshold = 0.35f;

    private readonly Dictionary<int, (Vector2 Axes, Side? Direction)> _librarySticks = [];
    private (int Device, Side Direction, bool FromStick)? _heldLibraryDirection;
    private double _directionRepeatRemaining;
    private LibraryTab _activeTab;
    private GameSystem? _systemFilter;
    private GameSystem?[] _systemChoices = [];
    private readonly TriggerPresses _systemTriggers = new();
    private HFlowContainer _systemPicker = null!;
    private Button _libraryTab = null!, _favoritesTab = null!, _bestTab = null!;

    private bool CanNavigateLibrary => _library.IsVisibleInTree() && !_pairingPrompt.Visible;
    private bool BestSelected => _activeTab == LibraryTab.Best;
    private bool FavoritesSelected => _activeTab == LibraryTab.Favorites;

    private Control BuildLibraryTabs()
    {
        var tabs = Row(26);
        _libraryTab = TabButton("LIBRARY", () => SelectLibraryTab(LibraryTab.Library));
        _favoritesTab = TabButton("FAVORITES", () => SelectLibraryTab(LibraryTab.Favorites));
        _bestTab = TabButton("ALL-TIME BEST", () => SelectLibraryTab(LibraryTab.Best));
        foreach (var tab in new[] { _libraryTab, _favoritesTab, _bestTab })
            tab.FocusMode = FocusModeEnum.All;
        tabs.AddChild(Glyph("L1"));
        tabs.AddChild(_libraryTab);
        tabs.AddChild(_favoritesTab);
        tabs.AddChild(_bestTab);
        tabs.AddChild(Glyph("R1"));
        return Bar(tabs, footer: false, verticalPadding: 16);
    }

    private bool HandleLibraryTabInput(InputEvent input)
    {
        if (BestSelected && _bestSystemPicker.HasFocus() && IsShortcut(input, JoyButton.A, Key.Enter))
        {
            _bestSystemPicker.ShowPopup();
            return true;
        }
        if (BestSelected && input is InputEventKey { Pressed: true } key)
        {
            if (key.IsActionPressed("ui_up", allowEcho: true) || key.IsActionPressed("ui_down", allowEcho: true))
                return MoveBestFocus(key.IsActionPressed("ui_up", allowEcho: true) ? -1 : 1);
            if (key.IsActionPressed("ui_focus_prev", allowEcho: true) || key.IsActionPressed("ui_focus_next", allowEcho: true))
                return MoveBestFocus(key.ShiftPressed ? -1 : 1, allowExit: true);
        }
        if (BestSelected && input is InputEventJoypadMotion { Axis: JoyAxis.TriggerLeft or JoyAxis.TriggerRight } trigger)
        {
            HandleBestTrigger(trigger);
            return true;
        }
        if (IsShortcut(input, JoyButton.RightShoulder, Key.E))
            SelectLibraryTab(BestSelected ? LibraryTab.Best : _activeTab + 1);
        else if (IsShortcut(input, JoyButton.LeftShoulder, Key.Q))
            SelectLibraryTab(_activeTab == LibraryTab.Library ? LibraryTab.Library : _activeTab - 1);
        else if (_activeTab != LibraryTab.Library && IsShortcut(input, JoyButton.B, Key.Escape))
            SelectLibraryTab(LibraryTab.Library);
        else if (BestSelected && IsShortcut(input, JoyButton.X, Key.X))
            ToggleBestFilter();
        else
            return false;
        return true;
    }

    private void ResizeSystemPicker() => _systemPicker.CustomMaximumSize =
        new Vector2(Math.Max(1, GetViewportRect().Size.X - 2 * PageSideInset), -1);

    private bool PickerFocused() => _systemPicker.IsVisibleInTree() &&
        GetViewport().GuiGetFocusOwner() is { } focus && _systemPicker.IsAncestorOf(focus);

    private bool HandleLibrarySystemTrigger(InputEvent input)
    {
        if (input is not InputEventJoypadMotion { Axis: JoyAxis.TriggerLeft or JoyAxis.TriggerRight } motion)
            return false;

        // Track releases on other screens so returning mid-press never changes the filter.
        int step = _systemTriggers.Step(motion);
        if (!CanNavigateLibrary || !_systemPicker.IsVisibleInTree())
            return false;
        if (step != 0)
            CycleSystem(step);
        return true;
    }

    private void UpdateSystemChoices(IReadOnlyList<NesGameDetails> library)
    {
        GameSystem?[] choices = [null, .. library.SelectMany(NesCore.OwnedFiles).Select(file => file.System)
            .Distinct().OrderBy(system => system.Label(), StringComparer.Ordinal)];
        if (_systemChoices.SequenceEqual(choices))
            return;

        bool hadFocus = PickerFocused();
        _systemChoices = choices;
        if (!choices.Contains(_systemFilter))
            _systemFilter = null;
        Clear(_systemPicker);
        var normal = Surface(ButtonColor, 1, 17);
        normal.ContentMarginLeft = normal.ContentMarginRight = 16;
        var selected = (StyleBoxFlat)normal.Duplicate();
        selected.BgColor = new Color("#aadfff");
        selected.BorderColor = selected.BgColor;
        foreach (var system in choices)
        {
            var pill = Action(system?.Label() ?? "All systems", () => SelectSystem(system), 15, 0, 34);
            pill.ToggleMode = true;
            foreach (var state in new[] { "normal", "hover" })
                pill.AddThemeStyleboxOverride(state, normal);
            foreach (var state in new[] { "pressed", "hover_pressed" })
            {
                pill.AddThemeStyleboxOverride(state, selected);
                pill.AddThemeColorOverride($"font_{state}_color", FooterColor);
            }
            pill.FocusEntered += () => _acceptHint.Text = "SELECT SYSTEM";
            pill.FocusExited += () => _acceptHint.Text = "OPEN GAME";
            _systemPicker.AddChild(pill);
        }
        if (hadFocus)
            _systemPicker.GetChild<Button>(Array.IndexOf(choices, _systemFilter)).GrabFocus();
    }

    private void CycleSystem(int step)
    {
        int count = _systemChoices.Length;
        int next = (Array.IndexOf(_systemChoices, _systemFilter) + step + count) % count;
        SelectSystem(_systemChoices[next]);
        if (PickerFocused())
            _systemPicker.GetChild<Button>(next).GrabFocus();
    }

    private void SelectSystem(GameSystem? system)
    {
        _systemFilter = system;
        var focus = GetViewport().GuiGetFocusOwner();
        string? tile = focus is not null && _games.IsAncestorOf(focus) ? focus.Name.ToString() : null;
        BuildAllGames();
        if (tile is not null)
            (_games.GetNodeOrNull<Button>(tile) ?? _games.GetChild<Button>(0)).GrabFocus();
    }

    private void BuildAllGames()
    {
        var games = _listedGames;
        if (_systemFilter is { } system)
            games = games.Where(game => NesCore.OwnedFiles(game).Any(file => file.System == system)).ToArray();
        _gameCount.Text = $"ALL GAMES ({games.Count})";
        for (int i = 0; i < _systemChoices.Length; i++)
            _systemPicker.GetChild<Button>(i).SetPressedNoSignal(_systemChoices[i] == _systemFilter);
        BuildGameGrid(_games, games);
    }

    private void SelectLibraryTab(LibraryTab tab)
    {
        if (_activeTab == tab)
        {
            SetPressedLibraryTab();
            return;
        }
        RememberLibraryScroll();
        _heldLibraryDirection = null;
        if (BestSelected)
            StopBestRefresh();
        _activeTab = tab;
        if (BestSelected)
            ResetBestTriggers();
        ShowLibraryTabContent();
        FocusLibrary();
    }

    private void SetPressedLibraryTab()
    {
        _libraryTab.SetPressedNoSignal(_activeTab == LibraryTab.Library);
        _favoritesTab.SetPressedNoSignal(FavoritesSelected);
        _bestTab.SetPressedNoSignal(BestSelected);
    }

    private void ShowLibraryTabContent()
    {
        SetPressedLibraryTab();
        bool library = _activeTab == LibraryTab.Library && !_libraryUnavailable;
        bool favorites = FavoritesSelected && !_libraryUnavailable;
        _empty.Visible = library && _listedGames.Count == 0;
        _owned.Visible = library && _listedGames.Count != 0;
        _favorites.Visible = favorites && _favoriteEntries.Count != 0;
        _emptyFavorites.Visible = favorites && _favoriteEntries.Count == 0;
        _libraryFooter.Visible = !BestSelected;
        _acceptHint.Text = _empty.Visible ? "ADD GAMES" :
            PickerFocused() ? "SELECT SYSTEM" : "OPEN GAME";
        _acceptHintGroup.Visible = library || _favorites.Visible;
        _best.Visible = BestSelected && !_libraryUnavailable;
        _bestFooter.Visible = BestSelected;
        if (_favorites.Visible)
            BuildGameGrid(_favoritesGrid, _listedGames.Where(_favoriteEntries.Contains).ToArray());
        else
            Clear(_favoritesGrid);
        if (BestSelected)
            BuildBestRows();
    }

    private bool HandleLibraryDirection(InputEvent input)
    {
        bool canNavigate = CanNavigateLibrary;
        if (input is InputEventJoypadButton button && DpadDirection(button.ButtonIndex) is { } dpad)
        {
            if (canNavigate)
                SetLibraryDirection(button.Device, dpad, fromStick: false, button.Pressed);
            return canNavigate;
        }

        if (input is not InputEventJoypadMotion { Axis: JoyAxis.LeftX or JoyAxis.LeftY } motion)
            return false;

        // Observe both axes outside the Library too, so returning mid-gesture doesn't start a hold.
        var (axes, previous) = _librarySticks.GetValueOrDefault(motion.Device);
        if (motion.Axis == JoyAxis.LeftX)
            axes.X = motion.AxisValue;
        else
            axes.Y = motion.AxisValue;

        var direction = StickDirection(axes, previous);
        _librarySticks[motion.Device] = (axes, direction);
        if (canNavigate && direction != previous)
        {
            if (previous is { } released)
                SetLibraryDirection(motion.Device, released, fromStick: true, pressed: false);
            if (direction is { } pressed)
                SetLibraryDirection(motion.Device, pressed, fromStick: true, pressed: true);
        }
        return canNavigate;
    }

    private static Side? DpadDirection(JoyButton button) => button switch
    {
        JoyButton.DpadLeft => Side.Left,
        JoyButton.DpadUp => Side.Top,
        JoyButton.DpadRight => Side.Right,
        JoyButton.DpadDown => Side.Bottom,
        _ => null,
    };

    private static Side? StickDirection(Vector2 axes, Side? previous)
    {
        bool horizontal = Mathf.Abs(axes.X) >= Mathf.Abs(axes.Y);
        float value = horizontal ? axes.X : axes.Y;
        Side direction = horizontal
            ? (value < 0 ? Side.Left : Side.Right)
            : (value < 0 ? Side.Top : Side.Bottom);
        float threshold = direction == previous ? StickReleaseThreshold : StickPressThreshold;
        return Mathf.Abs(value) >= threshold ? direction : null;
    }

    private void SetLibraryDirection(int device, Side direction, bool fromStick, bool pressed)
    {
        var input = (device, direction, fromStick);
        if (_heldLibraryDirection == input)
        {
            if (!pressed)
                _heldLibraryDirection = null;
        }
        else if (pressed)
        {
            _heldLibraryDirection = input;
            _directionRepeatRemaining = DirectionRepeatDelay;
            MoveLibraryFocus(direction);
        }
    }

    private void RepeatLibraryDirection(double delta)
    {
        if (_heldLibraryDirection is not { } held || !CanNavigateLibrary)
            return;

        _directionRepeatRemaining -= delta;
        if (_directionRepeatRemaining > 0)
            return;

        _directionRepeatRemaining = DirectionRepeatInterval;
        MoveLibraryFocus(held.Direction);
    }

    private void MoveLibraryFocus(Side direction)
    {
        if (direction is Side.Top or Side.Bottom && MoveBestFocus(direction == Side.Top ? -1 : 1))
            return;
        var focused = GetViewport().GuiGetFocusOwner();
        if (focused?.FindValidFocusNeighbor(direction) is { } next && _library.IsAncestorOf(next))
            next.GrabFocus();
    }

    private void OnLibraryJoyConnectionChanged(long device, bool connected)
    {
        if (connected)
            return;
        _librarySticks.Remove((int)device);
        _systemTriggers.Forget((int)device);
        if (_heldLibraryDirection is { } held && held.Device == device)
            _heldLibraryDirection = null;
    }

    public override void _Notification(int what)
    {
        if (what == NotificationApplicationFocusOut)
            _heldLibraryDirection = null;
    }
}
