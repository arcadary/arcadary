using Arcadary.Core;
using Godot;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

internal sealed partial class GamePageScreen
{
    private const int GalleryPictureHeight = 164;
    private const int GalleryPictureBorder = 1;
    private readonly List<(Button Button, TextureRect Texture, Label Placeholder, string Url)> _galleryPictures = [];
    private readonly TriggerPresses _galleryTriggers = new();
    private (GameSystem System, NesCatalogPicture[] Pictures)[] _gallerySystems = [];
    private GameSystem? _selectedGallerySystem;
    private int _gallerySystemIndex;
    private ScrollContainer _galleryScroll = null!;
    private HBoxContainer _galleryStrip = null!, _viewerSystemPicker = null!;
    private Label? _gallerySystemLabel;
    private ColorRect _galleryViewer = null!;
    private TextureRect _viewerPicture = null!;
    private Label _viewerStatus = null!, _viewerPosition = null!, _viewerSystemLabel = null!;
    private Button _previousPicture = null!, _nextPicture = null!;
    private Button? _viewerReturnFocus;
    private int _currentPicture;
    private bool _viewerStickHeld;

    private bool IsGalleryOpen => _galleryViewer.Visible;

    private void AddGallery(VBoxContainer content)
    {
        if (_details.Catalog is not { } catalog)
            return;

        _gallerySystems = _details.Releases.Select(release => release.LocalGame?.System).OfType<GameSystem>()
            .Distinct()
            .Select(system => (System: system, Pictures: catalog.GalleryPicturesFor(system).ToArray()))
            .Where(entry => entry.Pictures.Length > 0).ToArray();
        if (_gallerySystems.Length == 0)
            return;

        var gallery = Stack(10);
        gallery.AddChild(new ColorRect { Color = new Color("#ffffff19"), CustomMinimumSize = new Vector2(0, 1) });
        var heading = Row(10);
        var title = Text("Screenshots", 24, Paper, bold: true);
        title.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        title.VerticalAlignment = VerticalAlignment.Center;
        heading.AddChild(title);
        _gallerySystemLabel = _gallerySystems.Length > 1 ? AddGallerySystemPicker(heading, "ScreenshotSystem") : null;
        gallery.AddChild(heading);
        _galleryScroll = new ScrollContainer
        {
            Name = "PictureStrip",
            HorizontalScrollMode = ScrollContainer.ScrollMode.Auto,
            VerticalScrollMode = ScrollContainer.ScrollMode.Disabled,
            FollowFocus = true,
        };
        var gutter = Inset(5, 5);
        _galleryStrip = Row(16);
        gutter.AddChild(_galleryStrip);
        _galleryScroll.AddChild(gutter);
        gallery.AddChild(_galleryScroll);
        content.AddChild(gallery);
        int preferred = Array.FindIndex(_gallerySystems, entry => entry.System == _selectedGallerySystem);
        int defaultSystem = Array.FindIndex(_gallerySystems, entry => entry.System == _details.System);
        ShowGallerySystem(preferred >= 0 ? preferred : Math.Max(0, defaultSystem));
    }

    private Label AddGallerySystemPicker(HBoxContainer controls, string name)
    {
        controls.AddChild(ViewerButton("LT", "Previous screenshot system", () => SwitchGallerySystem(-1)));
        var system = Text("", 16, LauncherHeader.Accent, bold: true);
        system.Name = name;
        system.HorizontalAlignment = HorizontalAlignment.Center;
        system.VerticalAlignment = VerticalAlignment.Center;
        system.CustomMinimumSize = new Vector2(90, 0);
        controls.AddChild(system);
        controls.AddChild(ViewerButton("RT", "Next screenshot system", () => SwitchGallerySystem(1)));
        return system;
    }

    private void ShowGallerySystem(int index)
    {
        if (_galleryPictures.Count > 0)
        {
            var oldTextures = _galleryPictures.Select(picture => picture.Texture).ToHashSet();
            _pictures.RemoveAll(picture => oldTextures.Contains(picture.Texture));
            _galleryPictures.Clear();
            Clear(_galleryStrip);
            _galleryScroll.SetDeferred(ScrollContainer.PropertyName.ScrollHorizontal, 0);
        }

        _gallerySystemIndex = index;
        var (system, pictures) = _gallerySystems[index];
        if (_gallerySystemLabel is { } label)
            label.Text = system.Label();
        foreach (var picture in pictures)
        {
            int pictureIndex = _galleryPictures.Count;
            var tile = Picture(picture.Url, "Picture unavailable", out var texture, out var placeholder);
            tile.CustomMinimumSize = GalleryPictureSize(picture.Width ?? 0, picture.Height ?? 0);
            var button = new Button
            {
                Name = $"Screenshot{pictureIndex + 1}",
                Flat = true,
                AccessibilityName = $"{(picture.Kind == "title" ? "Title screenshot" : "Screenshot")} {pictureIndex + 1} of {pictures.Length}",
                MouseDefaultCursorShape = CursorShape.PointingHand,
            };
            button.Pressed += () => OpenGallery(pictureIndex);
            tile.AddChild(button);
            _galleryStrip.AddChild(tile);
            _galleryPictures.Add((button, texture, placeholder, picture.Url!));
        }
    }

    private void SwitchGallerySystem(int step)
    {
        int count = _gallerySystems.Length;
        if (count < 2)
            return;

        bool restoreStripFocus = GetViewport().GuiGetFocusOwner() is { } focus && _galleryScroll.IsAncestorOf(focus);
        int index = (_gallerySystemIndex + step + count) % count;
        _selectedGallerySystem = _gallerySystems[index].System;
        ShowGallerySystem(index);
        if (IsGalleryOpen)
        {
            _currentPicture = 0;
            _viewerReturnFocus = _galleryPictures[0].Button;
            UpdateGalleryViewer();
        }
        else if (restoreStripFocus)
            _galleryPictures[0].Button.GrabFocus();

        if (_visit is { } visit)
            LoadPictures(visit.Token);
    }

    private bool HandleGallerySystemInput(InputEvent input)
    {
        if (input is not InputEventJoypadMotion { Axis: JoyAxis.TriggerLeft or JoyAxis.TriggerRight } motion)
            return false;

        int step = _galleryTriggers.Step(motion);
        if (step != 0)
            SwitchGallerySystem(step);
        return true;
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
        _galleryViewer = new ColorRect { Name = "ScreenshotViewer", Color = FooterColor };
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
        _viewerSystemPicker = Row(5);
        _viewerSystemLabel = AddGallerySystemPicker(_viewerSystemPicker, "ViewerScreenshotSystem");
        controls.AddChild(_viewerSystemPicker);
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
        _viewerSystemPicker.Visible = _gallerySystems.Length > 1;
        _viewerSystemLabel.Text = _gallerySystems[_gallerySystemIndex].System.Label();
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
        if (HandleGallerySystemInput(input))
            return true;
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
        if (down && focus is Button action && _actions.Contains(action))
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
