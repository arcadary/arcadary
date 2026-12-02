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
    private Label _favoritesCount = null!;

    private void BuildFavoritesTab(Container viewport, int focusGutter)
    {
        _favorites = Inset(PageSideInset - focusGutter, 0);
        _favorites.SizeFlagsVertical = SizeFlags.ExpandFill;
        viewport.AddChild(_favorites);
        _favoritesScroll = Scroll();
        _favoritesScroll.FollowFocus = true;
        _favoritesScroll.VerticalScrollMode = ScrollContainer.ScrollMode.ShowNever;
        _favorites.AddChild(_favoritesScroll);
        var inset = Inset(focusGutter, 16);
        inset.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _favoritesScroll.AddChild(inset);
        var content = Stack(10);
        inset.AddChild(content);
        _favoritesCount = Text(string.Empty, 13, QuietColor);
        content.AddChild(_favoritesCount);
        _favoritesGrid = GamesGrid("FavoriteGames");
        content.AddChild(_favoritesGrid);

        _emptyFavorites = new CenterContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        viewport.AddChild(_emptyFavorites);
        var empty = Stack(16);
        _emptyFavorites.AddChild(empty);
        var title = Text("No favorites yet", 37, bold: true);
        title.HorizontalAlignment = HorizontalAlignment.Center;
        empty.AddChild(title);
        var subtitle = Text("Open a game and choose Favorite on its page. It then shows up here.", 17, QuietColor);
        subtitle.HorizontalAlignment = HorizontalAlignment.Center;
        empty.AddChild(subtitle);
    }

    private static void AddFavoriteStar(Button tile)
    {
        var star = Text("★", 19);
        star.Name = "FavoriteStar";
        star.HorizontalAlignment = HorizontalAlignment.Center;
        star.MouseFilter = MouseFilterEnum.Ignore;
        star.AddThemeColorOverride("font_outline_color", FooterColor);
        star.AddThemeConstantOverride("outline_size", 3);
        tile.AddChild(star);
        star.SetAnchorsPreset(LayoutPreset.TopRight);
        star.OffsetLeft = -30;
        star.OffsetRight = -5;
        star.OffsetTop = 3;
    }
}
