using Arcadary.Core;
using Godot;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

public partial class LibraryScreen
{
    private HashSet<NesGameDetails> _favoriteEntries = [];
    private MarginContainer _favorites = null!;
    private CenterContainer _emptyFavorites = null!;
    private ScrollContainer _favoritesScroll = null!;
    private GridContainer _favoritesGrid = null!;
    private SystemPicker _favoriteSystemPicker = null!;
    private Label _favoritesCount = null!, _favoriteMessage = null!, _favoriteHelp = null!;
    private int _filteredFavoriteCount;

    private void BuildFavoritesTab(Container viewport)
    {
        _favorites = Inset(0, 0);
        _favorites.SizeFlagsVertical = SizeFlags.ExpandFill;
        viewport.AddChild(_favorites);
        _favoritesScroll = Scroll();
        _favoritesScroll.VerticalScrollMode = ScrollContainer.ScrollMode.ShowNever;
        _favorites.AddChild(_favoritesScroll);
        var inset = Inset(PageSideInset, 12);
        inset.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _favoritesScroll.AddChild(inset);
        _favoritesGrid = GamesGrid("FavoriteGames");
        _favoriteSystemPicker = CreatePicker("FavoriteSystemPicker");
        inset.AddChild(GridSection("Favorites", _favoritesScroll, _favoritesGrid, _favoriteSystemPicker, out _favoritesCount));

        _emptyFavorites = new CenterContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        viewport.AddChild(_emptyFavorites);
        var empty = Stack(12);
        _emptyFavorites.AddChild(empty);
        _favoriteMessage = Text("", 31, bold: true);
        _favoriteMessage.HorizontalAlignment = HorizontalAlignment.Center;
        empty.AddChild(_favoriteMessage);
        _favoriteHelp = Text("", 17, QuietColor);
        _favoriteHelp.HorizontalAlignment = HorizontalAlignment.Center;
        empty.AddChild(_favoriteHelp);
    }

    private void BuildFavoriteGames()
    {
        var games = _listedGames.Where(game => _favoriteEntries.Contains(game) && MatchesSystem(game)).ToArray();
        _filteredFavoriteCount = games.Length;
        _favoritesCount.Text = $"({games.Length})";
        _emptyFavorites.Visible = games.Length == 0;
        _favorites.SizeFlagsVertical = games.Length == 0 ? SizeFlags.Fill : SizeFlags.ExpandFill;
        _favorites.CustomMinimumSize = new Vector2(0, games.Length == 0 ? GridHeadingHeight + 12 : 0);
        if (games.Length == 0)
        {
            Clear(_favoritesGrid);
            _favoriteMessage.Text = _favoriteEntries.Count == 0 ? "No favorites yet" : "No favorites for this system";
            _favoriteHelp.Text = _favoriteEntries.Count == 0
                ? "Press Y on a game in your library to mark it as a favorite."
                : "Use LT or RT to change systems.";
        }
        else
            BuildGameGrid(_favoritesGrid, games);
    }
}
