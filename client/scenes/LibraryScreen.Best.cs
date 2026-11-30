using System.Text.Json;
using Arcadary.Core;
using Godot;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

public partial class LibraryScreen
{
    private static readonly KeyValuePair<string, AllTimeRank>[] BestRanks = AllTimeRanking.Entries
        .Where(entry => entry.Value.Systems.Contains("nes")).OrderBy(entry => entry.Value.Rank).ToArray();

    private readonly Dictionary<string, BestRow> _bestButtons = new(StringComparer.Ordinal);
    private readonly Dictionary<string, NesGamePage> _bestPages = new(StringComparer.Ordinal);
    private readonly HashSet<string> _bestChecked = new(StringComparer.Ordinal);
    private MarginContainer _best = null!;
    private Control _bestFooter = null!, _bestOpenHint = null!, _bestFilter = null!, _bestFilterAction = null!, _bestTable = null!;
    private ColorRect _libraryTabMark = null!, _bestTabMark = null!;
    private Label _bestCount = null!, _bestStatus = null!, _bestFilterLabel = null!, _bestFilterHint = null!;
    private ProgressBar _bestProgress = null!;
    private VBoxContainer _bestRows = null!;
    private ScrollContainer _bestScroll = null!;
    private CancellationTokenSource? _bestRefresh;
    private string? _bestFocus;
    private bool _bestSelected, _bestOwnedOnly;

    private sealed record BestRow(Button Button, Label Title, Label Year, Label Players, NesGameDetails? Owned);

    private Control BuildLibraryTabs()
    {
        var tabs = Row(26);
        tabs.AddChild(Text("L1", 12, _quiet));
        tabs.AddChild(LibraryTab("LIBRARY", false, out _libraryTabMark));
        tabs.AddChild(LibraryTab("ALL-TIME BEST", true, out _bestTabMark));
        tabs.AddChild(Text("R1", 12, _quiet));
        return Bar(tabs, footer: false, verticalPadding: 16);
    }

    private Control LibraryTab(string title, bool best, out ColorRect mark)
    {
        var tab = Stack(5);
        var button = Action(title, () => SelectBestTab(best), 13, 0, 18);
        button.Flat = true;
        button.FocusMode = FocusModeEnum.None;
        tab.AddChild(button);
        mark = new ColorRect { Color = _ink, CustomMinimumSize = new Vector2(0, 2),
            Modulate = best ? Colors.Transparent : Colors.White };
        tab.AddChild(mark);
        return tab;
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
        description.AddChild(Text($"The {BestRanks.Length} all-time best NES games", 24, bold: true));
        description.AddChild(Paragraph("Ranked by how often they appear on best-of lists.", 14, _quiet));
        var progress = Stack(6);
        progress.CustomMinimumSize = new Vector2(240, 0);
        progress.SizeFlagsVertical = SizeFlags.ShrinkEnd;
        summary.AddChild(progress);
        _bestCount = Text(string.Empty, 16, bold: true);
        _bestCount.HorizontalAlignment = HorizontalAlignment.Right;
        progress.AddChild(_bestCount);
        _bestProgress = new ProgressBar { MaxValue = BestRanks.Length, ShowPercentage = false,
            CustomMinimumSize = new Vector2(0, 8), MouseFilter = MouseFilterEnum.Ignore };
        _bestProgress.AddThemeStyleboxOverride("background", Surface(new Color("#f2f2f2")));
        _bestProgress.AddThemeStyleboxOverride("fill", Surface(_outline, 0));
        progress.AddChild(_bestProgress);

        _bestFilterLabel = Text(string.Empty, 14, _quiet);
        _bestFilter = FooterHint("X", _bestFilterLabel, round: true, ToggleBestFilter);
        body.AddChild(_bestFilter);
        _bestStatus = Paragraph(string.Empty, 15, _quiet);
        body.AddChild(_bestStatus);
        _bestTable = Stack(0);
        body.AddChild(_bestTable);
        _bestTable.AddChild(Panel(BestColumns(Text("#", 12, _quiet), Text("GAME", 12, _quiet),
            Text("YEAR", 12, _quiet), Text("PLAYERS", 12, _quiet), Text("YOUR LIBRARY", 12, _quiet)),
            BestRowStyle(SurfaceColor), 16, 8));
        _bestRows = Stack(0);
        _bestTable.AddChild(_bestRows);

        var footer = Row(24);
        footer.AddChild(FooterHint("MENU", Text("SETTINGS", 12), round: false, OpenSettings));
        footer.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        _bestFilterHint = Text(string.Empty, 12);
        _bestFilterAction = FooterHint("X", _bestFilterHint, round: true, ToggleBestFilter);
        footer.AddChild(_bestFilterAction);
        _bestOpenHint = FooterHint("A", Text("OPEN GAME", 12), round: true);
        footer.AddChild(_bestOpenHint);
        _bestFooter = Bar(footer, footer: true, verticalPadding: 8);
        _library.AddChild(_bestFooter);
        _best.Hide();
        _bestFooter.Hide();
    }

    private bool HandleBestTabInput(InputEvent input)
    {
        if (IsShortcut(input, JoyButton.RightShoulder, Key.E))
            SelectBestTab(true);
        else if (IsShortcut(input, JoyButton.LeftShoulder, Key.Q) ||
            (_bestSelected && IsShortcut(input, JoyButton.B, Key.Escape)))
            SelectBestTab(false);
        else if (_bestSelected && IsShortcut(input, JoyButton.X, Key.X))
            ToggleBestFilter();
        else
            return false;
        return true;
    }

    private void SelectBestTab(bool selected)
    {
        if (_bestSelected == selected)
            return;
        _heldLibraryDirection = null;
        _bestSelected = selected;
        if (!selected)
            StopBestRefresh();
        ShowLibraryTabContent();
        FocusLibrary();
    }

    private void ShowLibraryTabContent()
    {
        _libraryTabMark.Modulate = _bestSelected ? Colors.Transparent : Colors.White;
        _bestTabMark.Modulate = _bestSelected ? Colors.White : Colors.Transparent;
        _empty.Visible = !_bestSelected && !_libraryUnavailable && _listedGames.Count == 0;
        _owned.Visible = !_bestSelected && !_libraryUnavailable && _listedGames.Count != 0;
        _libraryFooter.Visible = !_bestSelected;
        _best.Visible = _bestSelected && !_libraryUnavailable;
        _bestFooter.Visible = _bestSelected;
        if (_bestSelected)
            BuildBestRows();
    }

    private void ToggleBestFilter()
    {
        if (_core.CatalogConsent is not true)
            return;
        _bestOwnedOnly = !_bestOwnedOnly;
        BuildBestRows();
        FocusBestTab();
    }

    private void BuildBestRows()
    {
        Clear(_bestRows);
        _bestButtons.Clear();
        _bestOpenHint.Hide();
        if (_core.CatalogConsent is not true)
        {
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
        var owned = _listedGames.Where(game => game.GameId is not null).ToDictionary(game => game.GameId!, StringComparer.Ordinal);
        var buttons = new List<Button>();
        int count = BestRanks.Count(entry => owned.ContainsKey(entry.Key));
        _bestCount.Text = $"You have {count} of {BestRanks.Length} NES games";
        _bestProgress.Value = count;
        _bestFilterLabel.Text = $"In library only: {(_bestOwnedOnly ? "on" : "off")}";
        _bestFilterHint.Text = _bestOwnedOnly ? "SHOW ALL" : "IN LIBRARY";

        foreach (var (id, rank) in BestRanks)
        {
            var game = owned.GetValueOrDefault(id);
            if (_bestOwnedOnly && game is null)
                continue;
            if (!_bestPages.ContainsKey(id) && _core.GetCachedRankedGame(id) is { } cached)
                _bestPages[id] = cached;

            Color color = game is null ? _quiet : _ink;
            var title = Text(string.Empty, 15, color, bold: game is not null);
            var year = Text(string.Empty, 14, color);
            var players = Text(string.Empty, 14, color);
            var state = game is null ? "Not in your library" : game.ShowVerifiedChip ? "Verified" : "Unverified";
            var content = BestColumns(Text($"#{rank.Rank}", 15, color, bold: game is not null), title, year, players,
                Text(state, 13, _quiet));
            content.MouseBehaviorRecursive = MouseBehaviorRecursiveEnum.Disabled;
            var button = ListButton(content, 46, () =>
            {
                if (game?.Default.LocalGame is { } file)
                    OpenGamePage(file);
            });
            button.Name = $"Rank{rank.Rank}";
            button.AccessibilityDescription = $"Rank {rank.Rank}. {state}.";
            button.AddThemeStyleboxOverride("normal", BestRowStyle(SurfaceColor));
            button.AddThemeStyleboxOverride("hover", BestRowStyle(new Color("#f0f0f0")));
            button.AddThemeStyleboxOverride("pressed", BestRowStyle(new Color("#f0f0f0")));
            var focus = Surface(Colors.Transparent, 2);
            focus.BorderColor = new Color("#2678ff");
            button.AddThemeStyleboxOverride("focus", focus);
            button.FocusEntered += () =>
            {
                _bestFocus = id;
                _bestOpenHint.Visible = game is not null;
                if (button.GetIndex() == 0)
                    RevealScrollStart(_bestScroll);
            };
            button.FocusExited += () => _bestOpenHint.Hide();
            _bestRows.AddChild(button);
            var row = new BestRow(button, title, year, players, game);
            _bestButtons[id] = row;
            SetBestRow(row, _bestPages.GetValueOrDefault(id));
            buttons.Add(button);
        }
        SetVerticalFocus(buttons);
        UpdateBestStatus();
    }

    private static HBoxContainer BestColumns(Label rank, Label title, Label year, Label players, Label state)
    {
        var row = Row(12);
        rank.CustomMinimumSize = new Vector2(76, 0);
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        title.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        year.CustomMinimumSize = new Vector2(75, 0);
        players.CustomMinimumSize = new Vector2(82, 0);
        state.CustomMinimumSize = new Vector2(155, 0);
        state.HorizontalAlignment = HorizontalAlignment.Right;
        foreach (var label in new[] { rank, title, year, players, state })
        {
            label.VerticalAlignment = VerticalAlignment.Center;
            label.SizeFlagsVertical = SizeFlags.Fill;
            row.AddChild(label);
        }
        return row;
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
        row.Title.Text = string.IsNullOrWhiteSpace(page?.Title) ? row.Owned?.Title ?? "—" : page.Title;
        row.Year.Text = page?.Year?.ToString() ?? "—";
        row.Players.Text = page?.Players switch { > 1 => $"1–{page.Players}", 1 => "1", _ => "—" };
        row.Button.AccessibilityName = row.Title.Text == "—" ? "Game details unavailable" : row.Title.Text;
    }

    private void FocusBestTab()
    {
        var row = (_bestFocus is { } previous ? _bestButtons.GetValueOrDefault(previous) : null) ??
            _bestButtons.Values.FirstOrDefault();
        row?.Button.GrabFocus();
    }

    private void OnLibraryVisibilityChanged()
    {
        _heldLibraryDirection = null;
        if (!_library.IsVisibleInTree())
            StopBestRefresh();
    }

    private void StartBestRefresh()
    {
        if (!_bestSelected || _libraryUnavailable || _bestRefresh is not null ||
            _bestChecked.Count == BestRanks.Length || _core.CatalogConsent is not true)
            return;
        _bestRefresh = new CancellationTokenSource();
        _ = RefreshBestPagesAsync(_bestRefresh);
    }

    private void StopBestRefresh()
    {
        _bestRefresh?.Cancel();
        _bestRefresh = null;
    }

    private async Task RefreshBestPagesAsync(CancellationTokenSource request)
    {
        UpdateBestStatus();
        try
        {
            await Task.WhenAll(Enumerable.Range(0, 4).Select(RefreshLaneAsync));
        }
        finally
        {
            if (_bestRefresh == request)
            {
                _bestRefresh = null;
                UpdateBestStatus();
            }
            request.Dispose();
        }

        async Task RefreshLaneAsync(int first)
        {
            for (int i = first; i < BestRanks.Length && !request.IsCancellationRequested; i += 4)
            {
                var id = BestRanks[i].Key;
                if (_bestChecked.Contains(id))
                    continue;
                try
                {
                    var page = await _core.LookupRankedGameAsync(id, request.Token);
                    if (request.IsCancellationRequested)
                        return;
                    if (page is null)
                        _bestPages.Remove(id);
                    else
                    {
                        _bestPages[id] = page;
                        _bestChecked.Add(id);
                    }
                    if (_bestButtons.TryGetValue(id, out var row))
                        SetBestRow(row, page);
                }
                catch (OperationCanceledException) when (request.IsCancellationRequested) { return; }
                catch (Exception error) when (error is IOException or HttpRequestException or
                    UnauthorizedAccessException or InvalidDataException or JsonException)
                {
                    // A single unavailable game must not prevent browsing the rest.
                }
            }
        }
    }

    private void UpdateBestStatus()
    {
        if (_bestOwnedOnly && _bestButtons.Count == 0)
            SetBestStatus(_libraryCatalogRefresh is not null ? "Matching games in your library…" : "No ranked games in your library yet.");
        else if (_bestRefresh is not null)
            SetBestStatus("Refreshing game details…");
        else if (_bestPages.Count < BestRanks.Length)
            SetBestStatus("Some game details are unavailable.");
        else
            SetBestStatus(null);
    }

    private void SetBestStatus(string? status)
    {
        _bestStatus.Text = status ?? string.Empty;
        _bestStatus.Visible = status is not null;
    }
}
