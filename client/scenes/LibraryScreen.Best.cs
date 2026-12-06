using System.Text.Json;
using Arcadary.Core;
using Godot;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

public partial class LibraryScreen
{
    private static readonly IReadOnlyList<RankedGame> BestRanks = AllTimeRanking.Entries;
    private readonly Dictionary<int, BestRow> _bestButtons = [];
    private RankedGame[] _displayedRanks = [];
    private readonly Dictionary<string, NesGamePage> _bestPages = new(StringComparer.Ordinal);
    private readonly HashSet<string> _bestChecked = new(StringComparer.Ordinal);
    private MarginContainer _best = null!;
    private Control _bestFooter = null!, _bestOpenHint = null!, _bestFilter = null!, _bestFilterAction = null!, _bestTable = null!;
    private Label _bestCount = null!, _bestStatus = null!, _bestFilterLabel = null!, _bestFilterHint = null!;
    private ProgressBar _bestProgress = null!;
    private VBoxContainer _bestRows = null!;
    private ScrollContainer _bestScroll = null!;
    private CancellationTokenSource? _bestRefresh;
    private int? _bestFocus;
    private bool _bestOwnedOnly;

    private sealed record BestRow(Button Button, Label Title, Label Year, Label Players, NesGameDetails? Owned);

    private void BuildBestTab(Container viewport, int focusGutter)
    {
        _best = Inset(PageSideInset - focusGutter, 0);
        _best.SizeFlagsVertical = SizeFlags.ExpandFill;
        viewport.AddChild(_best);
        _bestScroll = Scroll();
        _bestScroll.FollowFocus = true;
        _bestScroll.GetVScrollBar().ValueChanged += _ => Callable.From(StartBestRefresh).CallDeferred();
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
        description.AddChild(Text($"The {BestRanks.Count} all-time best games", 24, bold: true));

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

        _bestFilterLabel = Text(string.Empty, 14, QuietColor);
        _bestFilter = FooterHint("X", _bestFilterLabel, ToggleBestFilter);
        body.AddChild(_bestFilter);
        _bestStatus = Paragraph(string.Empty, 15, QuietColor);
        body.AddChild(_bestStatus);
        _bestTable = Stack(0);
        body.AddChild(_bestTable);
        _bestTable.AddChild(Panel(BestColumns(Text("#", 12, QuietColor), Text("GAME", 12, QuietColor),
            Text("YEAR", 12, QuietColor), Text("PLAYERS", 12, QuietColor), Text("YOUR LIBRARY", 12, QuietColor)),
            BestRowStyle(Colors.Transparent), 16, 8));
        _bestRows = Stack(0);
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

    private void BuildBestRows()
    {
        Clear(_bestRows);
        _bestButtons.Clear();
        _displayedRanks = [];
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
        int count = BestRanks.Count(entry => owned.ContainsKey(entry.Game));
        _bestCount.Text = $"You have {count} of {BestRanks.Count} ranked games";
        _bestProgress.Value = count;
        _bestFilterLabel.Text = $"In library only: {(_bestOwnedOnly ? "on" : "off")}";
        _bestFilterHint.Text = _bestOwnedOnly ? "SHOW ALL" : "IN LIBRARY";

        _displayedRanks = BestRanks.Where(entry => !_bestOwnedOnly || owned.ContainsKey(entry.Game)).ToArray();
        foreach (var rank in _displayedRanks)
        {
            var id = rank.Game;
            var game = owned.GetValueOrDefault(id);
            Color color = game is null ? QuietColor : InkColor;
            var title = Text(rank.Title, 15, color, bold: game is not null);
            var year = Text(string.Empty, 14, color);
            var players = Text(string.Empty, 14, color);
            var state = game is null ? "Not in your library" : game.ShowVerifiedChip ? "Verified" : "Unverified";
            var content = BestColumns(Text($"#{rank.Rank}", 15, color, bold: game is not null), title, year, players,
                Text(state, 13, QuietColor));
            content.MouseBehaviorRecursive = MouseBehaviorRecursiveEnum.Disabled;
            var button = ListButton(content, 46, () =>
            {
                if (game?.Default.LocalGame is { } file)
                    OpenGamePage(file);
            });
            button.Name = $"Rank{rank.Rank}";
            button.AccessibilityDescription = $"Rank {rank.Rank}. {state}.";
            button.AddThemeStyleboxOverride("normal", BestRowStyle(Colors.Transparent));
            button.AddThemeStyleboxOverride("hover", BestRowStyle(ButtonColor));
            button.AddThemeStyleboxOverride("pressed", BestRowStyle(ButtonColor));
            button.FocusEntered += () =>
            {
                _bestFocus = rank.Rank;
                _bestOpenHint.Visible = game is not null;
                if (button.GetIndex() == 0)
                    RevealScrollStart(_bestScroll);
            };
            button.FocusExited += () => _bestOpenHint.Hide();
            _bestRows.AddChild(button);
            var row = new BestRow(button, title, year, players, game);
            _bestButtons[rank.Rank] = row;
            SetBestRow(row, _bestPages.GetValueOrDefault(id));
            buttons.Add(button);
        }
        SetVerticalFocus(buttons);
        UpdateBestStatus();
        Callable.From(StartBestRefresh).CallDeferred();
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
        row.Year.Text = page?.Year?.ToString() ?? "—";
        row.Players.Text = page?.Players switch { > 1 => $"1–{page.Players}", 1 => "1", _ => "—" };
        row.Button.AccessibilityName = row.Title.Text;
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
        if (!BestSelected || _libraryUnavailable || _bestRefresh is not null ||
            _displayedRanks.Length == 0 || _core.CatalogConsent is not true || !_library.IsVisibleInTree())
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
        if (_displayedRanks.Length == 0 || !_bestButtons.TryGetValue(_displayedRanks[0].Rank, out var first))
            return [];
        float height = Math.Max(1f, first.Button.Size.Y);
        float offset = _bestScroll.GlobalPosition.Y - _bestRows.GlobalPosition.Y;
        int start = Math.Clamp((int)Math.Floor(offset / height) - 2, 0, _displayedRanks.Length);
        int end = Math.Clamp((int)Math.Ceiling((offset + _bestScroll.Size.Y) / height) + 2, start, _displayedRanks.Length);
        return _displayedRanks[start..end];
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
            foreach (var entry in _displayedRanks.Where(entry => entry.Game == id))
                if (_bestButtons.TryGetValue(entry.Rank, out var row))
                    SetBestRow(row, page);
        }
    }

    private void UpdateBestStatus()
    {
        SetBestStatus(_bestOwnedOnly && _bestButtons.Count == 0
            ? _libraryCatalogRefresh is not null ? "Matching games in your library…" : "No ranked games in your library yet."
            : null);
    }

    private void SetBestStatus(string? status)
    {
        _bestStatus.Text = status ?? string.Empty;
        _bestStatus.Visible = status is not null;
    }
}
