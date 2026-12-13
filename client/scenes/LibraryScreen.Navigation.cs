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
    private double _directionRepeatRemaining, _rankStickSeconds;
    private LibraryTab _activeTab;
    private GameSystem? _systemFilter;
    private GameSystem?[] _systemChoices = [];
    private readonly TriggerPresses _systemTriggers = new();
    private SystemPicker _systemPicker = null!;
    private const int GridHeadingHeight = 60;
    private Button _libraryTab = null!, _favoritesTab = null!, _bestTab = null!;

    private bool CanNavigateLibrary => _library.IsVisibleInTree() && !_pairingPrompt.Visible;
    private bool BestSelected => _activeTab == LibraryTab.Best;
    private bool FavoritesSelected => _activeTab == LibraryTab.Favorites;

    private Control BuildLibraryTabs()
    {
        var header = Row(0);
        header.CustomMinimumSize = new Vector2(0, 59);
        var brand = Row(8);
        var logo = Icon(LoadIcon("""
            <svg xmlns="http://www.w3.org/2000/svg" width="34" height="29" viewBox="0 0 34 29">
              <path fill="#ffbc74" d="M0 28 13 1h8L8 28zM24 6l10 22h-8l-6-13zM12 28l5-10 5 10z"/>
            </svg>
            """));
        logo.CustomMinimumSize = new Vector2(30, 25);
        brand.AddChild(logo);
        brand.AddChild(Text("Arcadary", 24, bold: true));
        brand.MouseBehaviorRecursive = MouseBehaviorRecursiveEnum.Disabled;
        var home = new Button { Flat = true, FocusMode = FocusModeEnum.None, AccessibilityName = "Arcadary home" };
        home.Pressed += () => SelectLibraryTab(LibraryTab.Library);
        home.AddChild(brand);
        brand.SetAnchorsAndOffsetsPreset(LayoutPreset.CenterLeft);
        home.CustomMinimumSize = new Vector2(165, 0);
        header.AddChild(home);
        var tabs = Row(33);
        tabs.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        tabs.Alignment = BoxContainer.AlignmentMode.Center;
        _libraryTab = HeaderTab("Library", LibraryTab.Library);
        _favoritesTab = HeaderTab("Favorites", LibraryTab.Favorites);
        _bestTab = HeaderTab("All-Time Best", LibraryTab.Best);
        tabs.AddChild(SystemPicker.TriggerGlyph("LB"));
        tabs.AddChild(_libraryTab);
        tabs.AddChild(_favoritesTab);
        tabs.AddChild(_bestTab);
        tabs.AddChild(SystemPicker.TriggerGlyph("RB"));
        header.AddChild(tabs);
        var clock = Text("", 18, new Color("#dddbe1"), bold: true);
        clock.CustomMinimumSize = new Vector2(194, 0);
        clock.HorizontalAlignment = HorizontalAlignment.Right;
        clock.VerticalAlignment = VerticalAlignment.Center;
        void SetTime() => clock.Text = DateTime.Now.ToString("HH:mm");
        SetTime();
        var timer = new Godot.Timer { WaitTime = 10, Autostart = true };
        timer.Timeout += SetTime;
        clock.AddChild(timer);
        header.AddChild(clock);
        var edge = new StyleBoxFlat { BgColor = Colors.Transparent, BorderWidthBottom = 1, BorderColor = new Color("#ffffff14") };
        var strip = new Control { CustomMinimumSize = new Vector2(0, 60), ClipContents = true };
        var panel = Panel(header, edge, PageSideInset, 0);
        strip.AddChild(panel);
        strip.Resized += () =>
        {
            home.Visible = clock.Visible = strip.Size.X >= 980;
            panel.Size = strip.Size;
        };
        return strip;
    }

    private Button HeaderTab(string name, LibraryTab tab)
    {
        var button = TabButton(name, () => SelectLibraryTab(tab));
        button.SizeFlagsVertical = SizeFlags.Fill;
        button.AddThemeFontSizeOverride("font_size", 20);
        button.AddThemeColorOverride("font_color", QuietColor);
        var active = new StyleBoxFlat { DrawCenter = false, BorderWidthBottom = 3, BorderColor = FocusColor, ContentMarginBottom = 0 };
        button.AddThemeStyleboxOverride("pressed", active);
        button.AddThemeStyleboxOverride("hover_pressed", active);
        return button;
    }

    private bool HandleLibraryTabInput(InputEvent input)
    {
        if (input is InputEventKey { Pressed: true } navigation)
        {
            Side? direction = navigation.IsActionPressed("ui_left", allowEcho: true) ? Side.Left :
                navigation.IsActionPressed("ui_right", allowEcho: true) ? Side.Right :
                navigation.IsActionPressed("ui_up", allowEcho: true) ? Side.Top :
                navigation.IsActionPressed("ui_down", allowEcho: true) ? Side.Bottom : null;
            if (direction is { } side && (MoveCarouselFocus(side) || MovePickerOrGrid(side)))
                return true;
        }
        if (BestSelected && input is InputEventKey { Pressed: true } key)
        {
            if (key.IsActionPressed("ui_up", allowEcho: true) || key.IsActionPressed("ui_down", allowEcho: true))
                return MoveBestFocus(key.IsActionPressed("ui_up", allowEcho: true) ? -1 : 1);
            if (key.IsActionPressed("ui_focus_prev", allowEcho: true) || key.IsActionPressed("ui_focus_next", allowEcho: true))
                return MoveBestFocus(key.ShiftPressed ? -1 : 1, allowExit: true);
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

    private SystemPicker CreatePicker(string name)
    {
        var picker = new SystemPicker(name, index => SelectSystem(_systemChoices[index]));
        foreach (var button in picker.GetChildren().OfType<Button>())
        {
            button.FocusEntered += UpdateLibraryFooter;
            button.FocusExited += UpdateLibraryFooter;
        }
        return picker;
    }

    private static VBoxContainer GridSection(string name, ScrollContainer scroll, GridContainer grid,
        SystemPicker picker, out Label count)
    {
        var section = Stack(0);
        var slot = new Control { CustomMinimumSize = new Vector2(0, GridHeadingHeight), ZIndex = 2 };
        section.AddChild(slot);
        var row = Row(7);
        var title = Text(name, 25, bold: true);
        title.VerticalAlignment = VerticalAlignment.Center;
        row.AddChild(title);
        count = Text("", 25, new Color("#aaa9b7"), bold: true);
        count.VerticalAlignment = VerticalAlignment.Center;
        count.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        row.AddChild(count);
        row.AddChild(picker);
        var style = new StyleBoxFlat { BgColor = Colors.Transparent, BorderColor = new Color("#ffffff12") };
        var bar = Panel(row, style, PageSideInset, 0);
        slot.AddChild(bar);
        // The panel has a minimum size before its parent receives its first layout.
        // Set the final width explicitly so that minimum never becomes an extra offset.
        slot.Resized += () => bar.Size = new Vector2(slot.Size.X + 2 * PageSideInset, GridHeadingHeight);

        // The layout reserves the heading's original position while the same buttons
        // stay interactive at the top edge of the scrolling viewport.
        void PinHeading()
        {
            float y = Math.Max(0, scroll.GlobalPosition.Y - slot.GlobalPosition.Y);
            bar.Position = new Vector2(-PageSideInset, y);
            bool pinned = y > 0;
            if (pinned != (style.BorderWidthBottom != 0))
            {
                style.BgColor = pinned ? new Color("#17171ffb") : Colors.Transparent;
                style.BorderWidthBottom = pinned ? 1 : 0;
            }
        }
        scroll.GetChild<Control>(0).ItemRectChanged += PinHeading;
        section.ItemRectChanged += PinHeading;
        section.AddChild(grid);
        return section;
    }

    private SystemPicker CurrentPicker => BestSelected ? _bestSystemPicker : FavoritesSelected ? _favoriteSystemPicker : _systemPicker;

    private bool HandleLibrarySystemTrigger(InputEvent input)
    {
        if (input is not InputEventJoypadMotion { Axis: JoyAxis.TriggerLeft or JoyAxis.TriggerRight } motion)
            return false;

        // Track releases on other screens so returning mid-press never changes the filter.
        int step = _systemTriggers.Step(motion);
        if (!CanNavigateLibrary || !CurrentPicker.IsVisibleInTree())
            return false;
        if (step != 0)
            CurrentPicker.Cycle(step);
        return true;
    }

    private void UpdateSystemChoices(IReadOnlyList<NesGameDetails> library)
    {
        _systemChoices = [null, .. library.SelectMany(NesCore.OwnedFiles).Select(file => file.System.LibraryGroup())
            .Distinct().OrderBy(system => system.Label(), StringComparer.Ordinal)];
        if (!_systemChoices.Contains(_systemFilter))
            _systemFilter = null;
        UpdatePickerLabels();
    }

    private void UpdatePickerLabels()
    {
        var labels = _systemChoices.Select(system => system is { } choice
            ? AllTimeBest.ChipLabel(choice.Key()) : "All systems").ToArray();
        int selected = Array.IndexOf(_systemChoices, _systemFilter);
        _systemPicker.SetChoices(labels, selected);
        _favoriteSystemPicker.SetChoices(labels, selected);
    }

    private void SelectSystem(GameSystem? system)
    {
        var grid = FavoritesSelected ? _favoritesGrid : _games;
        var focus = GetViewport().GuiGetFocusOwner();
        string? tile = focus?.GetParent() == grid ? focus.Name.ToString() : null;
        _systemFilter = system;
        UpdatePickerLabels();
        BuildAllGames();
        if (FavoritesSelected)
            BuildFavoriteGames();
        if (tile is not null)
        {
            if (grid.GetChildCount() == 0)
                CurrentPicker.FocusSelection();
            else
                (grid.GetNodeOrNull<Button>(tile) ?? grid.GetChild<Button>(0)).GrabFocus();
        }
        UpdateLibraryFooter();
    }

    private bool MatchesSystem(NesGameDetails game) => _systemFilter is null ||
        NesCore.OwnedFiles(game).Any(file => file.System.LibraryGroup() == _systemFilter);

    private void BuildAllGames()
    {
        var games = _listedGames.Where(MatchesSystem).ToArray();
        _gameCount.Text = $"({games.Length})";
        BuildGameGrid(_games, games);
    }

    private void RevealGridTile(Button tile)
    {
        bool favorite = tile.GetParent() == _favoritesGrid;
        var scroll = favorite ? _favoritesScroll : _libraryScroll;
        Callable.From(() =>
        {
            if (!GodotObject.IsInstanceValid(tile) || !tile.HasFocus())
                return;
            if (tile.GetIndex() < GridColumns && (favorite || !_recentSection.Visible))
            {
                scroll.ScrollVertical = 0;
                return;
            }
            var top = tile.GlobalPosition.Y - scroll.GlobalPosition.Y;
            var bottom = top + tile.Size.Y;
            if (top < GridHeadingHeight + 8)
                scroll.ScrollVertical += (int)top - GridHeadingHeight - 8;
            else if (bottom > scroll.Size.Y - 8)
                scroll.ScrollVertical += (int)(bottom - scroll.Size.Y) + 8;
        }).CallDeferred();
    }

    private bool MovePickerOrGrid(Side direction)
    {
        if (CurrentPicker.PickerFocused)
        {
            if (direction is Side.Left or Side.Right)
                CurrentPicker.MoveFocus(direction == Side.Left ? -1 : 1);
            else if (BestSelected)
                return false;
            else if (direction == Side.Bottom)
            {
                var grid = FavoritesSelected ? _favoritesGrid : _games;
                if (grid.GetChildCount() > 0)
                    grid.GetChild<Button>(0).GrabFocus();
            }
            else if (!FavoritesSelected)
                _recentCenter?.GrabFocus();
            return true;
        }
        if (BestSelected || direction is Side.Left or Side.Right || GetViewport().GuiGetFocusOwner() is not Button tile)
            return false;
        var shelf = FavoritesSelected ? _favoritesGrid : _games;
        if (tile.GetParent() != shelf)
            return false;
        int index = tile.GetIndex();
        if (direction == Side.Top && index < GridColumns)
        {
            CurrentPicker.FocusSelection();
            return true;
        }

        // Godot only searches visible neighbors. A row just below the viewport is
        // still reachable, and a short final row lands on its last game.
        int next = index + (direction == Side.Top ? -GridColumns : GridColumns);
        if (next >= shelf.GetChildCount() && index / GridColumns == (shelf.GetChildCount() - 1) / GridColumns)
            return true;
        int target = Math.Min(next, shelf.GetChildCount() - 1);
        if (shelf.GetChild(target) is Button neighbor)
            neighbor.GrabFocus();
        return true;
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
        _emptyFavorites.Hide();
        _best.Visible = BestSelected && !_libraryUnavailable;
        if (favorites)
            BuildFavoriteGames();
        else
            Clear(_favoritesGrid);
        if (BestSelected)
            BuildBestRows();
        UpdateLibraryFooter();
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
            _rankStickSeconds = 0;
            MoveLibraryFocus(direction);
        }
    }

    private void RepeatLibraryDirection(double delta)
    {
        if (_heldLibraryDirection is not { } held || !CanNavigateLibrary)
            return;

        bool ranking = BestSelected && held.FromStick && held.Direction is Side.Top or Side.Bottom;
        if (ranking)
        {
            // Keep the normal delay and speed for one second, then ramp from 10 to 50 rows/s over two seconds.
            _rankStickSeconds += delta;
            delta *= Math.Clamp(1 + 2 * (_rankStickSeconds - 1), 1, 5);
        }
        _directionRepeatRemaining -= delta;
        if (_directionRepeatRemaining > 0)
            return;

        if (ranking)
        {
            // Coalesce repeats on slower displays without jumping a full screen after a stall.
            int steps = 1 + (int)(-_directionRepeatRemaining / DirectionRepeatInterval);
            _directionRepeatRemaining += steps * DirectionRepeatInterval;
            if (MoveBestFocus((held.Direction == Side.Top ? -1 : 1) * Math.Min(steps, 5)))
                return;
        }
        _directionRepeatRemaining = DirectionRepeatInterval;
        MoveLibraryFocus(held.Direction);
    }

    private void MoveLibraryFocus(Side direction)
    {
        if (MoveCarouselFocus(direction) || MovePickerOrGrid(direction))
            return;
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
