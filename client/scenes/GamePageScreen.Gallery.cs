using Arcadary.Core;
using Godot;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

internal sealed partial class GamePageScreen
{
    private const int GalleryPictureHeight = 196;
    private const int GalleryPictureBorder = 1;
    private readonly List<(Button Button, TextureRect Texture, Label Placeholder, string Url)> _galleryPictures = [];
    private ScrollContainer _galleryScroll = null!;
    private ColorRect _galleryViewer = null!;
    private TextureRect _viewerPicture = null!;
    private Label _viewerStatus = null!, _viewerPosition = null!;
    private Button _previousPicture = null!, _nextPicture = null!;
    private Button? _viewerReturnFocus;
    private int _currentPicture;
    private bool _viewerStickHeld;

    private bool IsGalleryOpen => _galleryViewer.Visible;

    private void AddGallery(VBoxContainer content, IReadOnlyList<NesCatalogPicture>? pictures)
    {
        var ordered = pictures?.Where(picture => picture is not null && !string.IsNullOrWhiteSpace(picture.Url))
            .OrderBy(picture => picture.Kind != "title")
            .ThenBy(picture => picture.Position ?? int.MaxValue)
            .ToArray();
        if (ordered is not { Length: > 0 })
            return;

        var gallery = Stack(8);
        var heading = Row(16);
        heading.AddChild(Text("Pictures", 20, bold: true));
        var hint = Text("Ⓐ   View full screen", 14, Quiet);
        hint.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        hint.HorizontalAlignment = HorizontalAlignment.Right;
        heading.AddChild(hint);
        gallery.AddChild(heading);
        _galleryScroll = new ScrollContainer
        {
            Name = "PictureStrip",
            HorizontalScrollMode = ScrollContainer.ScrollMode.Auto,
            VerticalScrollMode = ScrollContainer.ScrollMode.Disabled,
            FollowFocus = true,
        };
        var gutter = Inset(5, 5);
        var strip = Row(12);
        gutter.AddChild(strip);
        _galleryScroll.AddChild(gutter);
        gallery.AddChild(_galleryScroll);
        foreach (var picture in ordered)
        {
            int index = _galleryPictures.Count;
            var tile = Picture(picture.Url, "Picture unavailable", out var texture, out var placeholder);
            tile.CustomMinimumSize = GalleryPictureSize(picture.Width ?? 0, picture.Height ?? 0);
            var button = new Button
            {
                Name = $"Screenshot{index + 1}",
                Flat = true,
                AccessibilityName = $"{(picture.Kind == "title" ? "Title screenshot" : "Screenshot")} {index + 1} of {ordered.Length}",
                MouseDefaultCursorShape = CursorShape.PointingHand,
            };
            button.Pressed += () => OpenGallery(index);
            tile.AddChild(button);
            strip.AddChild(tile);
            _galleryPictures.Add((button, texture, placeholder, picture.Url!));
        }
        content.AddChild(gallery);
    }

    private static Vector2 GalleryPictureSize(int width, int height)
    {
        float aspect = width > 0 && height > 0 ? (float)width / height : 4f / 3;
        // Keep unusually wide or narrow images usable while fitting their full contents.
        float fittedWidth = Mathf.Round(GalleryPictureHeight * Mathf.Clamp(aspect, 0.5f, 2.4f));
        return new Vector2(fittedWidth + 2 * GalleryPictureBorder, GalleryPictureHeight + 2 * GalleryPictureBorder);
    }

    private void SizeGalleryPictures(string url, Texture2D texture)
    {
        bool resized = false;
        var size = GalleryPictureSize(texture.GetWidth(), texture.GetHeight());
        foreach (var picture in _galleryPictures.Where(picture => picture.Url == url))
        {
            var tile = (Control)picture.Button.GetParent();
            if (tile.CustomMinimumSize == size)
                continue;
            tile.CustomMinimumSize = size;
            resized = true;
        }
        if (resized && GetViewport().GuiGetFocusOwner() is Button focus && _galleryScroll.IsAncestorOf(focus))
            _galleryScroll.CallDeferred(ScrollContainer.MethodName.EnsureControlVisible, focus);
    }

    private void BuildGalleryViewer()
    {
        var layer = new CanvasLayer();
        AddChild(layer);
        _galleryViewer = new ColorRect { Name = "ScreenshotViewer", Color = new Color("#151515") };
        layer.AddChild(_galleryViewer);
        _galleryViewer.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var margin = Inset(24, 14);
        _galleryViewer.AddChild(margin);
        margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var layout = Stack(12);
        margin.AddChild(layout);
        var stage = new Control { SizeFlagsVertical = SizeFlags.ExpandFill };
        layout.AddChild(stage);
        _viewerPicture = Artwork();
        _viewerPicture.Name = "ScreenshotImage";
        stage.AddChild(_viewerPicture);
        _viewerPicture.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _viewerStatus = Text("", 18, Colors.White);
        _viewerStatus.HorizontalAlignment = HorizontalAlignment.Center;
        _viewerStatus.VerticalAlignment = VerticalAlignment.Center;
        stage.AddChild(_viewerStatus);
        _viewerStatus.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);

        var controls = Row(14);
        controls.Alignment = BoxContainer.AlignmentMode.Center;
        layout.AddChild(controls);
        _previousPicture = ViewerButton("←", "Previous screenshot", () => MoveGallery(-1));
        controls.AddChild(_previousPicture);
        _viewerPosition = Text("", 16, Colors.White);
        _viewerPosition.Name = "ScreenshotPosition";
        controls.AddChild(_viewerPosition);
        _nextPicture = ViewerButton("→", "Next screenshot", () => MoveGallery(1));
        controls.AddChild(_nextPicture);
        controls.AddChild(ViewerButton("Ⓑ   Close", "Close screenshots", () => CloseGallery(restoreFocus: true)));
        _galleryViewer.Hide();
    }

    private static Button ViewerButton(string caption, string action, System.Action pressed)
    {
        var button = new Button
        {
            Text = caption,
            AccessibilityName = action,
            FocusMode = FocusModeEnum.None,
            CustomMinimumSize = new Vector2(46, 42),
        };
        button.Pressed += pressed;
        return button;
    }

    private void OpenGallery(int index)
    {
        StopGameInfoScroll();
        _currentPicture = index;
        _viewerReturnFocus = _galleryPictures[index].Button;
        GetViewport().GuiGetFocusOwner()?.ReleaseFocus();
        _viewerStickHeld = false;
        UpdateGalleryViewer();
        _galleryViewer.Show();
    }

    private void MoveGallery(int offset)
    {
        _currentPicture = Math.Clamp(_currentPicture + offset, 0, _galleryPictures.Count - 1);
        UpdateGalleryViewer();
    }

    private void UpdateGalleryViewer()
    {
        var picture = _galleryPictures[_currentPicture];
        _viewerPicture.Texture = picture.Texture.Texture;
        _viewerStatus.Text = picture.Placeholder.Text;
        _viewerStatus.Visible = _viewerPicture.Texture is null;
        _viewerPosition.Text = $"{_currentPicture + 1} / {_galleryPictures.Count}";
        _previousPicture.Disabled = _currentPicture == 0;
        _nextPicture.Disabled = _currentPicture == _galleryPictures.Count - 1;
    }

    private void CloseGallery(bool restoreFocus)
    {
        _galleryViewer.Hide();
        _viewerPicture.Texture = null;
        if (restoreFocus)
            _viewerReturnFocus?.GrabFocus();
        _viewerReturnFocus = null;
        if (restoreFocus)
            ApplyPendingDetails();
    }

    private bool HandleGalleryViewerInput(InputEvent input)
    {
        if (IsShortcut(input, JoyButton.B, Key.Escape))
            CloseGallery(restoreFocus: true);
        else if (input is InputEventJoypadMotion { Axis: JoyAxis.LeftX } motion)
        {
            if (Math.Abs(motion.AxisValue) < 0.35f)
                _viewerStickHeld = false;
            else if (!_viewerStickHeld && Math.Abs(motion.AxisValue) >= 0.65f)
            {
                _viewerStickHeld = true;
                MoveGallery(Math.Sign(motion.AxisValue));
            }
        }
        else if (input is not InputEventJoypadMotion)
        {
            if (input.IsActionPressed("ui_left", allowEcho: true))
                MoveGallery(-1);
            else if (input.IsActionPressed("ui_right", allowEcho: true))
                MoveGallery(1);
        }
        return input is not (InputEventMouse or InputEventScreenTouch or InputEventScreenDrag);
    }

    private bool HandleGalleryNavigation(InputEvent input)
    {
        if (_galleryPictures.Count == 0 || input is InputEventJoypadMotion)
            return false;
        bool up = input.IsActionPressed("ui_up", allowEcho: true);
        bool down = input.IsActionPressed("ui_down", allowEcho: true);
        bool left = input.IsActionPressed("ui_left", allowEcho: true);
        bool right = input.IsActionPressed("ui_right", allowEcho: true);
        if (!up && !down && !left && !right)
            return false;

        var focus = GetViewport().GuiGetFocusOwner();
        if (focus == _play && down)
        {
            _galleryPictures[0].Button.GrabFocus();
            return true;
        }
        int index = _galleryPictures.FindIndex(picture => picture.Button == focus);
        if (index < 0)
            return false;
        if (up)
        {
            FocusGameInfoStart();
            return true;
        }

        if (!left && !right)
            return false;
        int target = Math.Clamp(index + (right ? 1 : -1), 0, _galleryPictures.Count - 1);
        if (target != index)
            _galleryPictures[target].Button.GrabFocus();
        return true;
    }
}
