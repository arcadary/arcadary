using System.Text.Json;
using Arcadary.Core;
using Godot;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

public partial class LibraryScreen
{
    private static readonly IReadOnlyList<RankedGame> BestRanks = AllTimeRanking.Entries;
    private string?[] _bestSystems = [null];
    private SystemPicker _bestSystemPicker = null!;
    private const int BestRowHeight = 52;
    private const int BestRowPitch = BestRowHeight + 2;
    private const int BestCellInset = 14;
    private const int BestOverscan = 2;
    private readonly Dictionary<int, BestRow> _bestButtons = [];
    private readonly Stack<BestRow> _spareBestRows = [];
    private IReadOnlyList<BestListRow> _displayedRanks = [];
    private Dictionary<string, NesGameDetails> _rankedOwned = [];
    private (int Start, int End) _bestWindow = (-1, -1);
    private readonly Dictionary<string, NesGamePage> _bestPages = new(StringComparer.Ordinal);
    private readonly HashSet<string> _bestChecked = new(StringComparer.Ordinal);
    private MarginContainer _best = null!;
    private Control _bestColumns = null!;
    private Label _bestCount = null!, _bestStatus = null!;
    private Control _bestRows = null!;
    private ScrollContainer _bestScroll = null!;
    private CancellationTokenSource? _bestRefresh;
    private int? _bestFocus;
    private bool _bestOwnedOnly;
    private string? _bestSystem;

    private static readonly Texture2D StarIcon = LoadIcon($"""
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0.48 20 19.04">
          <path fill="#{FocusColor.ToHtml(false)}" d="M10 .48l2.36 7.27H20l-6.18 4.49 2.36 7.28L10 15.02l-6.18 4.5 2.36-7.28L0 7.75h7.64z"/>
        </svg>
        """);

    private sealed record BestRow(Button Button, Label Rank, Control Star, Label Title, Label Genre, Label Year,
        Label Players, Control Chips)
    {
        public int Index;
        public BestListRow? Listed;
        public NesGameDetails? Owned;
    }

    private void BuildBestTab(Container viewport)
    {
        _best = Inset(PageSideInset, 0);
        _best.SizeFlagsVertical = SizeFlags.ExpandFill;
        viewport.AddChild(_best);
        var body = Stack(0);
        _best.AddChild(body);

        var summary = Row(8);
        summary.CustomMinimumSize = new Vector2(0, 60);
        body.AddChild(summary);
        var heading = Text("All-Time Best", 24, bold: true);
        heading.VerticalAlignment = VerticalAlignment.Center;
        summary.AddChild(heading);
        heading.CustomMaximumSize = new Vector2(heading.GetCombinedMinimumSize().X, -1);
        heading.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        heading.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _bestCount = Text("", 15, QuietColor);
        _bestCount.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _bestCount.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        _bestCount.VerticalAlignment = VerticalAlignment.Center;
        summary.AddChild(_bestCount);
        _bestSystemPicker = new SystemPicker("BestSystemPicker", index => SelectBestSystem(_bestSystems[index]));
        _bestSystemPicker.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
        foreach (var button in _bestSystemPicker.GetChildren().OfType<Button>())
        {
            button.FocusEntered += UpdateLibraryFooter;
            button.FocusExited += UpdateLibraryFooter;
        }
        summary.AddChild(_bestSystemPicker);

        // Only the virtualized rows scroll. Both headings stay aligned and on screen.
        static Label Column(string title) => Text(title, 13, QuietColor, bold: true);
        _bestColumns = Panel(BestColumns(Column("RANK"), Column("GAME"), Column("GENRE"), Column("YEAR"),
            Column("PLAYERS"), Column("SYSTEMS")), Surface(new Color("#1a1922"), 0, 0), BestCellInset, 0);
        _bestColumns.Name = "BestColumns";
        _bestColumns.CustomMinimumSize = new Vector2(0, 38);
        body.AddChild(_bestColumns);
        _bestStatus = Paragraph("", 15, QuietColor);
        body.AddChild(_bestStatus);
        _bestScroll = Scroll();
        _bestScroll.FollowFocus = true;
        _bestScroll.VerticalScrollMode = ScrollContainer.ScrollMode.ShowNever;
        body.AddChild(_bestScroll);
        _bestRows = new Control { MouseFilter = MouseFilterEnum.Ignore, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _bestScroll.AddChild(_bestRows);
        _best.Hide();
    }

    private void ToggleBestFilter()
    {
        if (_core.CatalogConsent is not true)
            return;
        _bestOwnedOnly = !_bestOwnedOnly;
        BuildBestRows();
        FocusBestTab();
    }

    private void SelectBestSystem(string? system)
    {
        if (_core.CatalogConsent is not true)
            return;
        ResetBestSystem(system);
        BuildBestRows();
        FocusBestTab();
    }

    private void ResetBestSystem(string? system)
    {
        _bestSystem = system;
        _bestFocus = null;
        _bestScroll.ScrollVertical = 0;
        _heldLibraryDirection = null;
    }

    private void RefreshBestSystems()
    {
        var installed = Enum.GetValues<GameSystem>()
            .Where(system => File.Exists(NativeLibraryPath.ForSystem(system)))
            .Select(system => system.LibraryGroup().Key()).ToHashSet(StringComparer.Ordinal);
        _bestSystems = [null, .. AllTimeBest.Systems.Where(installed.Contains)];
        if (!_bestSystems.Contains(_bestSystem))
            ResetBestSystem(null);
        _bestSystemPicker.SetChoices(_bestSystems.Select(key => key is null ? "All systems" : AllTimeBest.ChipLabel(key)).ToArray(),
            Array.IndexOf(_bestSystems, _bestSystem));
    }

    private void BuildBestRows()
    {
        foreach (var row in _bestButtons.Values)
            RecycleBestRow(row);
        _bestButtons.Clear();
        _bestWindow = (-1, -1);
        _displayedRanks = [];
        SetFocusedLibraryGame(null);
        if (_core.CatalogConsent is not true)
        {
            _rankedOwned.Clear();
            _bestRows.CustomMinimumSize = Vector2.Zero;
            _bestPages.Clear();
            _bestChecked.Clear();
            _bestCount.Text = "";
            _bestSystemPicker.Hide();
            _bestColumns.Hide();
            SetBestStatus("Turn on catalog lookup in Settings to see the rankings.");
            return;
        }

        _bestSystemPicker.Show();
        _bestColumns.Show();
        RefreshBestSystems();
        _rankedOwned = _listedGames.Where(game => game.GameId is not null).ToDictionary(game => game.GameId!, StringComparer.Ordinal);
        var view = AllTimeBest.Build(BestRanks, AllTimeBest.OwnedSystems(_listedGames), _bestSystem, _bestOwnedOnly);
        _bestCount.Text = view.Counter;
        _displayedRanks = view.Rows;
        _bestRows.CustomMinimumSize = new Vector2(0, _displayedRanks.Count * BestRowPitch);
        UpdateBestWindow();
        UpdateBestStatus();
    }

    // The full-height control supplies the scroll range. Only the viewport and a small
    // margin need buttons. Keep a focused offscreen row alive if the mouse scrolls away.
    private void UpdateBestWindow()
    {
        if (_displayedRanks.Count == 0 || !_bestRows.IsVisibleInTree())
            return;
        // Scroll changes take effect before the container repositions its children.
        float offset = _bestScroll.ScrollVertical;
        int start = Math.Clamp((int)Math.Floor(offset / BestRowPitch) - BestOverscan, 0, _displayedRanks.Count);
        int end = Math.Clamp((int)Math.Ceiling((offset + _bestScroll.Size.Y) / BestRowPitch) + BestOverscan,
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
        button.OffsetTop = index * BestRowPitch;
        button.OffsetBottom = index * BestRowPitch + BestRowHeight;
        button.Name = $"Rank{rank.Rank}";
        row.Rank.Text = $"#{rank.Rank}";
        row.Title.Text = button.AccessibilityName = rank.Title;
        row.Star.Visible = row.Owned is { } game && _favoriteEntries.Contains(game);
        row.Listed = listed;
        SetBestChips(row);
        SetBestRow(row, _bestPages.GetValueOrDefault(rank.Game));
        _bestButtons.Add(index, row);
        button.Show();
        return row;
    }

    private BestRow CreateBestRow()
    {
        var chips = new Control { Name = "Systems" };
        var rank = Text("", 18, QuietColor);
        // An icon stays centred on the title whichever font a device has for the star character.
        var star = Icon(StarIcon);
        star.Name = "FavoriteStar";
        rank.AddChild(star);
        star.SetAnchorsPreset(LayoutPreset.CenterRight);
        (star.OffsetLeft, star.OffsetRight, star.OffsetTop, star.OffsetBottom) = (-23, -6, -8.5f, 8.5f);
        var title = Text("", 18, InkColor, bold: true);
        var genre = Text("", 15, QuietColor);
        genre.Name = "Genre";
        var year = Text("", 18, QuietColor);
        var players = Text("", 18, QuietColor);
        var content = BestColumns(rank, title, genre, year, players, chips);
        content.MouseBehaviorRecursive = MouseBehaviorRecursiveEnum.Disabled;
        var button = ListButton(content, BestRowHeight, null, BestCellInset);
        var row = new BestRow(button, rank, star, title, genre, year, players, chips);
        chips.Resized += () => SetBestChips(row);
        var normal = Surface(new Color("#1c1c25"), 0);
        foreach (string state in new[] { "normal", "hover", "pressed" })
            button.AddThemeStyleboxOverride(state, normal);
        button.AddThemeStyleboxOverride("focus", Surface(new Color("#342c27"), 0));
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
            SetFocusedLibraryGame(row.Owned);
            SetBestHighlight(row, true);
            if (row.Index == 0)
                RevealScrollStart(_bestScroll);
        };
        button.FocusExited += () =>
        {
            SetFocusedLibraryGame(null);
            SetBestHighlight(row, false);
        };
        _bestRows.AddChild(button);
        button.SetAnchor(Side.Right, 1, keepOffset: true);
        button.OffsetRight = 0;
        return row;
    }

    private static void SetBestHighlight(BestRow row, bool focused)
    {
        row.Genre.AddThemeColorOverride("font_color", focused ? new Color("#f3dcc3") : QuietColor);
        foreach (var label in new[] { row.Rank, row.Year, row.Players })
            label.AddThemeColorOverride("font_color", focused ? InkColor : QuietColor);
    }

    private static HBoxContainer BestColumns(Label rank, Label title, Label genre, Label year,
        Label players, Control systems)
    {
        var row = Row(10);
        // Keep room for #1000 and a star without widening the rank on larger screens.
        var game = Row(0);
        rank.CustomMinimumSize = new Vector2(84, 0);
        foreach (var label in new[] { rank, title, genre, year, players })
        {
            label.VerticalAlignment = VerticalAlignment.Center;
            label.MaxLinesVisible = 1;
            label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        }
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        game.AddChild(rank);
        game.AddChild(title);
        year.CustomMinimumSize = new Vector2(58, 0);
        players.CustomMinimumSize = new Vector2(72, 0);
        systems.CustomMinimumSize = new Vector2(80, ChipHeight);
        Add(game, 46);
        Add(genre, 18);
        Add(year, 8);
        Add(players, 10);
        Add(systems, 18);
        return row;

        void Add(Control cell, int width)
        {
            cell.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            cell.SizeFlagsStretchRatio = width;
            cell.SizeFlagsVertical = SizeFlags.ShrinkCenter;
            row.AddChild(cell);
        }
    }

    private const int ChipFontSize = 13;
    private const int ChipHeight = 22;
    private const int ChipGap = 4;
    private static readonly StyleBoxFlat OwnedChipStyle = ChipStyle(new Color("#ffbc7422"), new Color("#ffbc7477"));
    private static readonly StyleBoxFlat ReleasedChipStyle = ChipStyle(Colors.Transparent, new Color("#ffffff36"));
    private static readonly StyleBoxEmpty MoreChipStyle = new();

    private static StyleBoxFlat ChipStyle(Color fill, Color border)
    {
        var style = Surface(fill, 1, 4);
        style.BorderColor = border;
        return style;
    }

    private readonly Dictionary<string, int> _chipWidths = [];

    private int ChipWidth(string label)
    {
        if (!_chipWidths.TryGetValue(label, out int width))
            _chipWidths[label] = width =
                (int)Math.Ceiling(BoldFont.GetStringSize(label, fontSize: ChipFontSize).X) + 12;
        return width;
    }

    private void SetBestChips(BestRow row)
    {
        if (row.Listed is not { } listed)
            return;
        var column = row.Chips;
        var preferred = listed.PreferredChips(_bestSystem, arcadeAvailable: _bestSystems.Contains(GameSystem.Arcade.Key())).Take(3).ToList();
        int used = preferred.Sum(chip => ChipWidth(AllTimeBest.ChipLabel(chip.System)));
        int omitted = listed.Chips.Count - preferred.Count;
        while (preferred.Count > 1)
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

        // Reserve the count even if the last remaining label needs an ellipsis.
        int index = 0, x = 0;
        int available = (int)column.Size.X - (omitted > 0 ? ChipGap + ChipWidth($"+{omitted}") : 0);
        foreach (var chip in preferred)
            Place(AllTimeBest.ChipLabel(chip.System), chip.Owned, Math.Max(0, available - x));
        if (omitted > 0)
            Place($"+{omitted}", false);
        while (column.GetChildCount() > index)
        {
            var extra = column.GetChild(-1);
            column.RemoveChild(extra);
            extra.QueueFree();
        }

        void Place(string text, bool owned, int maxWidth = int.MaxValue)
        {
            Label label;
            if (index < column.GetChildCount())
                label = column.GetChild<Label>(index);
            else
            {
                label = Text("", ChipFontSize, bold: true);
                label.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
                label.HorizontalAlignment = HorizontalAlignment.Center;
                label.VerticalAlignment = VerticalAlignment.Center;
                column.AddChild(label);
            }
            int width = Math.Min(ChipWidth(text), maxWidth);
            label.Text = text;
            StyleBox style = owned ? OwnedChipStyle : text.StartsWith('+') ? MoreChipStyle : ReleasedChipStyle;
            label.AddThemeStyleboxOverride("normal", style);
            label.AddThemeColorOverride("font_color", owned ? FocusColor : QuietColor);
            label.Position = new Vector2(x, 0);
            label.Size = new Vector2(width, ChipHeight);
            x += width + ChipGap;
            index++;
        }
    }

    private static void SetBestRow(BestRow row, NesGamePage? page)
    {
        page ??= row.Owned?.Catalog;
        var genre = page?.Genre?.Trim();
        row.Genre.Text = genre?.Split('/', 2)[0].Trim() switch
        {
            "Role-Playing" => "RPG",
            "First-Person Shooter" => "FPS",
            "Real-Time Strategy" => "RTS",
            "Third-Person Shooter" => "TPS",
            null or "" => "—",
            var primary => primary,
        };
        row.Year.Text = page?.Year?.ToString() ?? "—";
        row.Players.Text = page?.Players switch { > 1 => $"1–{page.Players}", 1 => "1", _ => "—" };

        var listed = row.Listed!;
        var systems = listed.Chips.Select(chip => AllTimeBest.Label(chip.System) + (chip.Owned ? " (in library)" : ""));
        var state = listed.Owned ? "In your library." : "Not in your library.";
        row.Button.AccessibilityDescription = $"Rank {listed.Entry.Rank}. {state}" +
            (row.Star.Visible ? " Favorite." : "") +
            (string.IsNullOrEmpty(genre) ? "" : $" Genre: {genre}.") +
            (page?.Year is null ? "" : $" Year: {row.Year.Text}.") +
            (page?.Players is > 0 ? $" Players: {row.Players.Text}." : "") +
            $" Systems: {string.Join(", ", systems)}.";
    }

    private void FocusBestTab()
    {
        if (_displayedRanks.Count == 0)
        {
            if (_bestSystemPicker.IsVisibleInTree())
                _bestSystemPicker.FocusSelection();
            return;
        }
        int index = 0;
        if (_bestFocus is { } previous)
        {
            while (index < _displayedRanks.Count && _displayedRanks[index].Entry.Rank < previous)
                index++;
        }
        BestRowAt(Math.Min(index, _displayedRanks.Count - 1)).Button.GrabFocus();
    }

    private bool MoveBestFocus(int step, bool allowExit = false)
    {
        if (!BestSelected)
            return false;
        if (_bestSystemPicker.PickerFocused)
        {
            if (step < 0 || _displayedRanks.Count == 0)
                return !allowExit;
            BestRowAt(0).Button.GrabFocus();
            return true;
        }
        if (GetViewport().GuiGetFocusOwner() is not Button button || button.GetParent() != _bestRows)
            return false;
        int index = _bestButtons.Values.First(row => row.Button == button).Index;
        int next = Math.Clamp(index + step, 0, _displayedRanks.Count - 1);
        if (index == 0 && step < 0)
        {
            _bestSystemPicker.FocusSelection();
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
