using System.Text.Json;
using Arcadary.Core;
using Godot;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

public partial class LibraryScreen
{
    private static readonly IReadOnlyList<RankedGame> BestRanks = AllTimeRanking.Entries;
    private static readonly Color OwnedChipColor = new("#dfe5ec");
    private string?[] _bestSystems = [null];
    private OptionButton _bestSystemPicker = null!;
    private readonly HashSet<(int Device, JoyAxis Axis)> _heldBestTriggers = [];
    private const int BestRowHeight = 46;
    private const int BestOverscan = 2;
    private readonly Dictionary<int, BestRow> _bestButtons = [];
    private readonly Stack<BestRow> _spareBestRows = [];
    private IReadOnlyList<BestListRow> _displayedRanks = [];
    private Dictionary<string, NesGameDetails> _rankedOwned = [];
    private (int Start, int End) _bestWindow = (-1, -1);
    private readonly Dictionary<string, NesGamePage> _bestPages = new(StringComparer.Ordinal);
    private readonly HashSet<string> _bestChecked = new(StringComparer.Ordinal);
    private MarginContainer _best = null!;
    private Control _bestFooter = null!, _bestOpenHint = null!, _bestFilter = null!, _bestFilterAction = null!, _bestTable = null!;
    private Label _bestCount = null!, _bestStatus = null!, _bestFilterLabel = null!, _bestFilterHint = null!;
    private ProgressBar _bestProgress = null!;
    private Control _bestRows = null!;
    private ScrollContainer _bestScroll = null!;
    private CancellationTokenSource? _bestRefresh;
    private int? _bestFocus;
    private bool _bestOwnedOnly;
    private string? _bestSystem;

    private sealed record BestRow(Button Button, Label Rank, Label Title, Label Year, Label Players,
        Control Chips)
    {
        public int Index;
        public BestListRow? Listed;
        public NesGameDetails? Owned;
    }

    private void BuildBestTab(Container viewport, int focusGutter)
    {
        _best = Inset(PageSideInset - focusGutter, 0);
        _best.SizeFlagsVertical = SizeFlags.ExpandFill;
        viewport.AddChild(_best);
        _bestScroll = Scroll();
        _bestScroll.FollowFocus = true;
        _bestScroll.VerticalScrollMode = ScrollContainer.ScrollMode.ShowNever;
        _best.AddChild(_bestScroll);
        var inset = Inset(focusGutter, 16);
        inset.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _bestScroll.AddChild(inset);
        var body = Stack(14);
        inset.AddChild(body);

        var summary = Row(24);
        body.AddChild(summary);
        var description = Stack(4);
        description.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        summary.AddChild(description);
        var heading = Text($"The {BestRanks.Count} all-time best games", 24, bold: true);
        heading.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        description.AddChild(heading);

        var progress = Stack(6);
        progress.CustomMinimumSize = new Vector2(240, 0);
        progress.SizeFlagsVertical = SizeFlags.ShrinkEnd;
        summary.AddChild(progress);
        _bestCount = Text(string.Empty, 16, bold: true);
        _bestCount.HorizontalAlignment = HorizontalAlignment.Right;
        progress.AddChild(_bestCount);
        _bestProgress = new ProgressBar { MaxValue = BestRanks.Count, ShowPercentage = false,
            CustomMinimumSize = new Vector2(0, 8), MouseFilter = MouseFilterEnum.Ignore };
        _bestProgress.AddThemeStyleboxOverride("background", Surface(ButtonColor));
        _bestProgress.AddThemeStyleboxOverride("fill", Surface(FocusColor, 0));
        progress.AddChild(_bestProgress);

        var filters = Row(8);
        filters.AddChild(Glyph("L2"));
        _bestSystemPicker = new OptionButton { Name = "BestSystemPicker", AccessibilityName = "Filter by system", FitToLongestItem = false };
        _bestSystemPicker.AddThemeFontOverride("font", ThemeDB.FallbackFont);
        _bestSystemPicker.AddThemeFontSizeOverride("font_size", 17);
        var bestSystemMenu = _bestSystemPicker.GetPopup();
        bestSystemMenu.AddThemeFontSizeOverride("font_size", 17);
        bestSystemMenu.WindowInput += HandleBestMenuInput;
        _bestSystemPicker.ItemSelected += index => SelectBestSystem(_bestSystems[index]);
        filters.AddChild(_bestSystemPicker);
        filters.AddChild(Glyph("R2"));
        filters.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        _bestFilterLabel = Text(string.Empty, 14, QuietColor);
        filters.AddChild(FooterHint("X", _bestFilterLabel, ToggleBestFilter));
        _bestFilter = filters;
        body.AddChild(_bestFilter);
        _bestStatus = Paragraph(string.Empty, 15, QuietColor);
        body.AddChild(_bestStatus);
        _bestTable = Stack(0);
        body.AddChild(_bestTable);
        var legend = Row(6);
        legend.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        // A small filled chip marked with a square, drawn rather than typed so it needs no font glyph.
        var mark = new CenterContainer { CustomMinimumSize = new Vector2(16, 12) };
        mark.AddChild(new ColorRect { Color = FooterColor, CustomMinimumSize = new Vector2(6, 6) });
        var filled = Panel(mark, Surface(OwnedChipColor, 0, 3), 0, 0);
        filled.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        legend.AddChild(filled);
        legend.AddChild(Text("IN LIBRARY", 12, QuietColor));
        filters.AddChild(legend);
        _bestTable.AddChild(Panel(BestColumns(Text("#", 12, QuietColor), Text("GAME", 12, QuietColor),
            Text("YEAR", 12, QuietColor), Text("PLAYERS", 12, QuietColor), Text("SYSTEMS", 12, QuietColor)),
            BestRowStyle(Colors.Transparent), 16, 8));
        _bestRows = new Control { MouseFilter = MouseFilterEnum.Ignore };
        _bestTable.AddChild(_bestRows);

        var footer = Row(24);
        footer.AddChild(FooterHint("MENU", Text("SETTINGS", 12), OpenSettings));
        footer.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        _bestFilterHint = Text(string.Empty, 12);
        _bestFilterAction = FooterHint("X", _bestFilterHint, ToggleBestFilter);
        footer.AddChild(_bestFilterAction);
        _bestOpenHint = FooterHint("A", Text("OPEN GAME", 12));
        footer.AddChild(_bestOpenHint);
        _bestFooter = Bar(footer, footer: true, verticalPadding: 8);
        _library.AddChild(_bestFooter);
        _best.Hide();
        _bestFooter.Hide();
    }

    private void ToggleBestFilter()
    {
        if (_core.CatalogConsent is not true)
            return;
        _bestOwnedOnly = !_bestOwnedOnly;
        BuildBestRows();
        FocusBestTab();
    }

    private void HandleBestTrigger(InputEventJoypadMotion trigger)
    {
        var held = (trigger.Device, trigger.Axis);
        if (trigger.AxisValue >= 0.5f && _heldBestTriggers.Add(held))
        {
            if (_bestSystems.Length == 1)
                return;
            int step = trigger.Axis == JoyAxis.TriggerLeft ? -1 : 1;
            int index = Array.IndexOf(_bestSystems, _bestSystem);
            SelectBestSystem(_bestSystems[(index + step + _bestSystems.Length) % _bestSystems.Length]);
        }
        else if (trigger.AxisValue <= 0.25f)
            _heldBestTriggers.Remove(held);
    }

    // A trigger already held when the tab opens doesn't switch systems until it is pressed again.
    private void ResetBestTriggers()
    {
        _heldBestTriggers.Clear();
        foreach (int device in Input.GetConnectedJoypads())
            foreach (var axis in new[] { JoyAxis.TriggerLeft, JoyAxis.TriggerRight })
                if (Input.GetJoyAxis(device, axis) >= 0.5f)
                    _heldBestTriggers.Add((device, axis));
    }

    private void HandleBestMenuInput(InputEvent input)
    {
        if (input is not InputEventJoypadButton { Pressed: true, ButtonIndex: JoyButton.A or JoyButton.B } button)
            return;
        var popup = _bestSystemPicker.GetPopup();
        int index = popup.GetFocusedItem();
        popup.SetInputAsHandled();
        popup.Hide();
        if (button.ButtonIndex == JoyButton.A && index >= 0)
            SelectBestSystem(_bestSystems[index]);
    }

    private void SelectBestSystem(string? system)
    {
        if (_core.CatalogConsent is not true)
            return;
        _bestSystem = system;
        BuildBestRows();
        FocusBestTab();
    }

    private void RefreshBestSystems()
    {
        var installed = Enum.GetValues<GameSystem>()
            .Where(system => File.Exists(NativeLibraryPath.ForSystem(system)))
            .Select(system => system.Key()).ToHashSet(StringComparer.Ordinal);
        string?[] systems = [null, .. AllTimeBest.Systems.Where(installed.Contains)];
        if (!_bestSystems.SequenceEqual(systems) || _bestSystemPicker.ItemCount == 0)
        {
            _bestSystems = systems;
            _bestSystemPicker.Clear();
            foreach (var system in systems)
                _bestSystemPicker.AddItem(system is null ? "All systems" : AllTimeBest.Label(system));
        }
        int index = Array.IndexOf(_bestSystems, _bestSystem);
        if (index < 0)
            _bestSystem = null;
        _bestSystemPicker.Select(Math.Max(0, index));
    }

    private void BuildBestRows()
    {
        foreach (var row in _bestButtons.Values)
            RecycleBestRow(row);
        _bestButtons.Clear();
        _bestWindow = (-1, -1);
        _displayedRanks = [];
        _bestOpenHint.Hide();
        if (_core.CatalogConsent is not true)
        {
            _rankedOwned.Clear();
            _bestRows.CustomMinimumSize = Vector2.Zero;
            _bestPages.Clear();
            _bestChecked.Clear();
            _bestCount.Hide();
            _bestProgress.Hide();
            _bestFilter.Hide();
            _bestFilterAction.Hide();
            _bestTable.Hide();
            SetBestStatus("Turn on catalog lookup in Settings to see the rankings.");
            return;
        }

        _bestCount.Show();
        _bestProgress.Show();
        _bestFilter.Show();
        _bestFilterAction.Show();
        _bestTable.Show();
        RefreshBestSystems();
        _rankedOwned = _listedGames.Where(game => game.GameId is not null).ToDictionary(game => game.GameId!, StringComparer.Ordinal);
        var view = AllTimeBest.Build(BestRanks, AllTimeBest.OwnedSystems(_listedGames), _bestSystem, _bestOwnedOnly);
        _bestCount.Text = view.Counter;
        _bestProgress.MaxValue = Math.Max(1, view.Total);
        _bestProgress.Value = view.Owned;
        _bestFilterLabel.Text = $"In library only: {(_bestOwnedOnly ? "ON" : "off")}";
        _bestFilterLabel.AddThemeColorOverride("font_color", _bestOwnedOnly ? InkColor : QuietColor);
        _bestFilterHint.Text = _bestOwnedOnly ? "SHOW ALL" : "IN LIBRARY";

        _displayedRanks = view.Rows;
        _bestRows.CustomMinimumSize = new Vector2(0, _displayedRanks.Count * BestRowHeight);
        UpdateBestWindow();
        UpdateBestStatus();
    }

    // The full-height control supplies the scroll range. Only the viewport and a small
    // margin need buttons. Keep a focused offscreen row alive if the mouse scrolls away.
    private void UpdateBestWindow()
    {
        if (_displayedRanks.Count == 0 || !_bestRows.IsVisibleInTree())
            return;
        float offset = _bestScroll.GlobalPosition.Y - _bestRows.GlobalPosition.Y;
        int start = Math.Clamp((int)Math.Floor(offset / BestRowHeight) - BestOverscan, 0, _displayedRanks.Count);
        int end = Math.Clamp((int)Math.Ceiling((offset + _bestScroll.Size.Y) / BestRowHeight) + BestOverscan,
            start, _displayedRanks.Count);
        if (_bestWindow == (start, end))
            return;

        _bestWindow = (start, end);
        foreach (var (index, row) in _bestButtons.ToArray())
        {
            if ((index < start || index >= end) && !row.Button.HasFocus())
            {
                _bestButtons.Remove(index);
                RecycleBestRow(row);
            }
        }
        for (int index = start; index < end; index++)
            BestRowAt(index);
        var buttons = _bestButtons.OrderBy(pair => pair.Key).Select(pair => pair.Value.Button).ToArray();
        for (int i = 0; i < buttons.Length; i++)
            if (buttons[i].GetIndex() != i)
                _bestRows.MoveChild(buttons[i], i);
        SetVerticalFocus(buttons);
        StartBestRefresh();
    }

    private void RecycleBestRow(BestRow row)
    {
        row.Button.Hide();
        row.Button.Name = $"Spare{row.Button.GetInstanceId()}";
        _spareBestRows.Push(row);
    }

    private BestRow BestRowAt(int index)
    {
        if (_bestButtons.TryGetValue(index, out var row))
            return row;
        if (!_spareBestRows.TryPop(out row))
            row = CreateBestRow();
        var listed = _displayedRanks[index];
        var rank = listed.Entry;
        row.Index = index;
        row.Owned = _rankedOwned.GetValueOrDefault(rank.Game);
        var button = row.Button;
        button.OffsetTop = index * BestRowHeight;
        button.OffsetBottom = (index + 1) * BestRowHeight;
        button.Name = $"Rank{rank.Rank}";
        row.Rank.Text = $"#{rank.Rank}";
        row.Title.Text = button.AccessibilityName = rank.Title;
        foreach (var label in new[] { row.Rank, row.Title, row.Year, row.Players })
            label.AddThemeColorOverride("font_color", listed.Owned ? InkColor : QuietColor);
        foreach (var label in new[] { row.Rank, row.Title })
            if (listed.Owned)
                label.AddThemeFontOverride("font", BoldFont);
            else
                label.RemoveThemeFontOverride("font");
        row.Listed = listed;
        SetBestChips(row);
        var systems = listed.Chips.Select(chip => AllTimeBest.Label(chip.System) + (chip.Owned ? " (in library)" : ""));
        var state = listed.Owned ? "In your library." : "Not in your library.";
        button.AccessibilityDescription = $"Rank {rank.Rank}. {state} Systems: {string.Join(", ", systems)}.";
        SetBestRow(row, _bestPages.GetValueOrDefault(rank.Game));
        _bestButtons.Add(index, row);
        button.Show();
        return row;
    }

    private BestRow CreateBestRow()
    {
        var chips = new Control { Name = "Systems" };
        var rank = Text("", 15);
        var title = Text("", 15);
        var year = Text("", 14);
        var players = Text("", 14);
        var content = BestColumns(rank, title, year, players, chips);
        content.MouseBehaviorRecursive = MouseBehaviorRecursiveEnum.Disabled;
        var button = ListButton(content, BestRowHeight, null);
        var row = new BestRow(button, rank, title, year, players, chips);
        chips.Resized += () => SetBestChips(row);
        button.AddThemeStyleboxOverride("normal", BestRowStyle(Colors.Transparent));
        button.AddThemeStyleboxOverride("hover", BestRowStyle(ButtonColor));
        button.AddThemeStyleboxOverride("pressed", BestRowStyle(ButtonColor));
        button.Pressed += () =>
        {
            if (row.Owned?.Default.LocalGame is { } file)
            {
                _bestFocus = _displayedRanks[row.Index].Entry.Rank;
                OpenGamePage(file);
            }
        };
        button.FocusEntered += () =>
        {
            _bestFocus = _displayedRanks[row.Index].Entry.Rank;
            _bestOpenHint.Visible = row.Owned is not null;
            if (row.Index == 0)
                RevealScrollStart(_bestScroll);
        };
        button.FocusExited += () => _bestOpenHint.Hide();
        _bestRows.AddChild(button);
        button.SetAnchor(Side.Right, 1, keepOffset: true);
        button.OffsetRight = 0;
        return row;
    }

    private static HBoxContainer BestColumns(Label rank, Label title, Label year, Label players, Control systems)
    {
        var row = Row(12);
        rank.CustomMinimumSize = new Vector2(76, 0);
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        title.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        year.CustomMinimumSize = new Vector2(75, 0);
        players.CustomMinimumSize = new Vector2(82, 0);
        foreach (var label in new[] { rank, title, year, players })
        {
            label.VerticalAlignment = VerticalAlignment.Center;
            label.SizeFlagsVertical = SizeFlags.Fill;
            row.AddChild(label);
        }
        systems.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        systems.SizeFlagsStretchRatio = 0.35f;
        systems.CustomMinimumSize = new Vector2(70, ChipHeight);
        systems.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        row.AddChild(systems);
        return row;
    }

    private const int ChipFontSize = 14;
    private const int ChipHeight = 22;
    private const int ChipGap = 4;
    private static readonly StyleBoxFlat OwnedChipStyle = Surface(OwnedChipColor, 0, 3);
    private static readonly StyleBoxFlat ReleasedChipStyle = Surface(Colors.Transparent, 1, 3);
    private readonly Dictionary<string, int> _chipWidths = [];

    private int ChipWidth(string label)
    {
        if (!_chipWidths.TryGetValue(label, out int width))
            _chipWidths[label] = width =
                (int)Math.Ceiling(ThemeDB.FallbackFont.GetStringSize(label, fontSize: ChipFontSize).X) + 10;
        return width;
    }

    private void SetBestChips(BestRow row)
    {
        if (row.Listed is not { } listed)
            return;
        var column = row.Chips;
        var preferred = listed.PreferredChips(_bestSystem).Take(3).ToList();
        int used = preferred.Sum(chip => ChipWidth(AllTimeBest.ChipLabel(chip.System)));
        int omitted = listed.Chips.Count - preferred.Count;
        while (preferred.Count > 0)
        {
            int required = used + ChipGap * (preferred.Count - 1);
            if (omitted > 0)
                required += ChipGap + ChipWidth($"+{omitted}");
            if (required <= column.Size.X)
                break;
            used -= ChipWidth(AllTimeBest.ChipLabel(preferred[^1].System));
            preferred.RemoveAt(preferred.Count - 1);
            omitted++;
        }

        int index = 0, x = 0;
        foreach (var chip in listed.Chips.Where(preferred.Contains))
            Place(AllTimeBest.ChipLabel(chip.System), chip.Owned);
        if (omitted > 0 && ChipWidth($"+{omitted}") <= column.Size.X)
            Place($"+{omitted}", false);
        while (column.GetChildCount() > index)
        {
            var extra = column.GetChild(-1);
            column.RemoveChild(extra);
            extra.QueueFree();
        }

        void Place(string text, bool owned)
        {
            Label label;
            if (index < column.GetChildCount())
                label = column.GetChild<Label>(index);
            else
            {
                label = Text("", ChipFontSize);
                label.AddThemeFontOverride("font", ThemeDB.FallbackFont);
                label.HorizontalAlignment = HorizontalAlignment.Center;
                label.VerticalAlignment = VerticalAlignment.Center;
                column.AddChild(label);
            }
            int width = ChipWidth(text);
            label.Text = text;
            label.AddThemeStyleboxOverride("normal", owned ? OwnedChipStyle : ReleasedChipStyle);
            label.AddThemeColorOverride("font_color", owned ? FooterColor : InkColor);
            label.Position = new Vector2(x, 0);
            label.Size = new Vector2(width, ChipHeight);
            x += width + ChipGap;
            index++;
        }
    }

    private static StyleBoxFlat BestRowStyle(Color fill) => new()
    {
        BgColor = fill,
        BorderColor = LineColor,
        BorderWidthBottom = 1,
    };

    private static void SetBestRow(BestRow row, NesGamePage? page)
    {
        page ??= row.Owned?.Catalog;
        row.Year.Text = page?.Year?.ToString() ?? "—";
        row.Players.Text = page?.Players switch { > 1 => $"1–{page.Players}", 1 => "1", _ => "—" };
    }

    private void FocusBestTab()
    {
        if (_displayedRanks.Count == 0)
        {
            if (_bestSystemPicker.IsVisibleInTree())
                _bestSystemPicker.GrabFocus();
            return;
        }
        int index = 0;
        if (_bestFocus is { } previous)
        {
            while (index < _displayedRanks.Count && _displayedRanks[index].Entry.Rank != previous)
                index++;
        }
        BestRowAt(index < _displayedRanks.Count ? index : 0).Button.GrabFocus();
    }

    private bool MoveBestFocus(int step, bool allowExit = false)
    {
        if (!BestSelected || GetViewport().GuiGetFocusOwner() is not Button button || button.GetParent() != _bestRows)
            return false;
        int index = _bestButtons.Values.First(row => row.Button == button).Index;
        int next = Math.Clamp(index + step, 0, _displayedRanks.Count - 1);
        if (index == 0 && step < 0)
        {
            _bestSystemPicker.GrabFocus();
            return true;
        }
        if (next == index && allowExit)
            return false;
        BestRowAt(next).Button.GrabFocus();
        return true;
    }

    private void OnLibraryVisibilityChanged()
    {
        _heldLibraryDirection = null;
        ResetBestTriggers();
        if (!_library.IsVisibleInTree())
            StopBestRefresh();
    }

    private void StartBestRefresh()
    {
        if (!BestSelected || _libraryUnavailable || _bestRefresh is not null ||
            _displayedRanks.Count == 0 || _core.CatalogConsent is not true || !_library.IsVisibleInTree())
            return;
        _bestRefresh = new CancellationTokenSource();
        _ = RefreshBestPagesAsync(_bestRefresh);
    }

    private void StopBestRefresh()
    {
        _bestRefresh?.Cancel();
        _bestRefresh = null;
    }

    private IEnumerable<RankedGame> VisibleBestRanks()
    {
        for (int index = Math.Max(0, _bestWindow.Start); index < _bestWindow.End; index++)
            yield return _displayedRanks[index].Entry;
    }

    private async Task RefreshBestPagesAsync(CancellationTokenSource request)
    {
        var attempted = new HashSet<string>(StringComparer.Ordinal);
        try
        {
            while (!request.IsCancellationRequested)
            {
                var batch = VisibleBestRanks().Where(entry => !_bestChecked.Contains(entry.Game))
                    .Select(entry => entry.Game).Where(attempted.Add).Take(4).ToArray();
                if (batch.Length == 0)
                    break;
                await Task.WhenAll(batch.Select(RefreshOneAsync));
            }
        }
        finally
        {
            if (_bestRefresh == request)
            {
                _bestRefresh = null;
                if (VisibleBestRanks().Any(entry => attempted.Contains(entry.Game) && !_bestPages.ContainsKey(entry.Game)))
                    SetBestStatus("Some game details are unavailable.");
                else
                    UpdateBestStatus();
            }
            request.Dispose();
        }

        async Task RefreshOneAsync(string id)
        {
            try
            {
                if (!_bestPages.ContainsKey(id) && _core.GetCachedRankedGame(id) is { } cached)
                    ShowPage(id, cached);
                var page = await _core.LookupRankedGameAsync(id, request.Token);
                if (request.IsCancellationRequested)
                    return;
                if (page is not null)
                {
                    _bestChecked.Add(id);
                    ShowPage(id, page);
                }
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { }
            catch (Exception error) when (error is IOException or HttpRequestException or
                UnauthorizedAccessException or InvalidDataException or JsonException) { }
        }

        void ShowPage(string id, NesGamePage page)
        {
            _bestPages[id] = page;
            foreach (var row in _bestButtons.Values)
                if (_displayedRanks[row.Index].Entry.Game == id)
                    SetBestRow(row, page);
        }
    }

    private void UpdateBestStatus()
    {
        string system = _bestSystem is null ? "" : AllTimeBest.Label(_bestSystem) + " ";
        SetBestStatus(_displayedRanks.Count > 0 ? null
            : _bestOwnedOnly && _libraryCatalogRefresh is not null ? "Matching games in your library…"
            : _bestOwnedOnly ? $"No ranked {system}games in your library yet."
            : $"No ranked {system}games.");
    }

    private void SetBestStatus(string? status)
    {
        _bestStatus.Text = status ?? string.Empty;
        _bestStatus.Visible = status is not null;
    }
}
