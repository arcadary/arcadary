using Arcadary.Core;
using Godot;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

internal sealed partial class PlaythroughTab : MarginContainer
{
    private readonly NesCore _core;
    private readonly NesPlaythrough _playthrough;
    private readonly VideoStreamPlayer _player = new()
    {
        Expand = true,
        MouseFilter = MouseFilterEnum.Ignore,
        TextureFilter = TextureFilterEnum.Nearest,
    };
    private readonly Label _status = Text("", 17, SurfaceColor);
    private readonly List<(Button Button, string Caption)> _chapters = [];
    private int? _playing;
    private Download? _loading, _prefetch;

    internal PlaythroughTab(NesCore core, NesPlaythrough playthrough, int horizontalInset)
    {
        _core = core;
        _playthrough = playthrough;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        AddThemeConstantOverride("margin_left", horizontalInset);
        AddThemeConstantOverride("margin_right", horizontalInset);
        AddThemeConstantOverride("margin_top", 22);
        AddThemeConstantOverride("margin_bottom", 22);

        var columns = Row(30);
        AddChild(columns);
        var frame = new AspectRatioContainer
        {
            Ratio = 4f / 3f,
            AlignmentHorizontal = AspectRatioContainer.AlignmentMode.Begin,
            AlignmentVertical = AspectRatioContainer.AlignmentMode.Begin,
            SizeFlagsHorizontal = SizeFlags.ExpandFill,
            SizeFlagsStretchRatio = 1.1f,
        };
        columns.AddChild(frame);
        frame.AddChild(new ColorRect { Color = new Color("#151515"), MouseFilter = MouseFilterEnum.Ignore });
        frame.AddChild(_player);
        _status.HorizontalAlignment = HorizontalAlignment.Center;
        _status.VerticalAlignment = VerticalAlignment.Center;
        frame.AddChild(_status);
        _player.Finished += Advance;

        var scroll = Scroll();
        scroll.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.FollowFocus = true;
        columns.AddChild(scroll);
        var inset = Inset(6, 6);
        inset.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(inset);
        var list = Stack(10);
        inset.AddChild(list);

        foreach (var chapter in playthrough.Chapters)
        {
            int index = _chapters.Count;
            long seconds = (long)chapter.Start;
            string title = string.IsNullOrWhiteSpace(chapter.Title) ? $"Chapter {index + 1}" : chapter.Title;
            string caption = $"{title}  ·  {seconds / 60}:{seconds % 60:00}";
            var button = new Button
            {
                Text = "   " + caption,
                Alignment = HorizontalAlignment.Left,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
                CustomMinimumSize = new Vector2(0, 52),
            };
            button.AddThemeFontSizeOverride("font_size", 17);
            button.Pressed += () => _ = PlayChapterAsync(index);
            list.AddChild(button);
            _chapters.Add((button, caption));
        }
    }

    internal void Start()
    {
        _chapters[0].Button.GrabFocus();
        _ = PlayChapterAsync(0);
    }

    internal void Stop()
    {
        Cancel(ref _loading);
        Cancel(ref _prefetch);
        _player.Stream = null;
        MarkPlaying(null);
    }

    public override void _ExitTree() => Stop();

    internal bool HandleInput(InputEvent input)
    {
        if (IsShortcut(input, JoyButton.X, Key.X))
        {
            if (_player.IsPlaying())
                _player.Paused = !_player.Paused;
            return true;
        }

        bool left = input.IsActionPressed("ui_left");
        if (!left && !input.IsActionPressed("ui_right"))
            return false;

        if (_player.IsPlaying())
        {
            _player.StreamPosition = NesPlaythrough.SeekPosition(_player.StreamPosition, left ? -10 : 10,
                _player.GetStreamLength());
        }
        return true;
    }

    private async Task PlayChapterAsync(int index)
    {
        if (_loading?.Index == index)
            return;

        Cancel(ref _loading);
        _player.Stream = null;
        MarkPlaying(null);
        ShowStatus("Loading chapter…");

        // Advance or jump to the prefetched chapter without starting a second transfer.
        if (_prefetch?.Index == index)
        {
            _loading = _prefetch;
            _prefetch = null;
        }
        else
        {
            Cancel(ref _prefetch);
            _loading = DownloadChapter(index);
        }
        var loading = _loading;
        var (path, error) = await loading.File;
        if (_loading != loading)
            return;
        _loading = null;
        loading.Cancellation.Dispose();

        if (path is null)
        {
            ShowStatus(error);
            return;
        }

        using var stream = new VideoStreamTheora { File = path };
        _player.Stream = stream;
        if (_player.GetStreamLength() <= 0)
        {
            _player.Stream = null;
            ShowStatus("Chapter unavailable");
            return;
        }
        _player.Paused = false;
        _player.Play();
        MarkPlaying(index);
        ShowStatus(null);
        if (_playthrough.NextChapter(index) is { } next)
            _prefetch = DownloadChapter(next);
    }

    private void Advance()
    {
        if (_playing is { } index && _playthrough.NextChapter(index) is { } next)
            _ = PlayChapterAsync(next);
        else
            MarkPlaying(null);
    }

    private void MarkPlaying(int? index)
    {
        if (_playing is { } prior)
            _chapters[prior].Button.Text = "   " + _chapters[prior].Caption;
        _playing = index;
        if (index is { } current)
            _chapters[current].Button.Text = "▶  " + _chapters[current].Caption;
    }

    private void ShowStatus(string? message)
    {
        _status.Text = message ?? "";
        _status.Visible = message is not null;
    }

    private sealed record Download(int Index, CancellationTokenSource Cancellation, Task<(string? Path, string? Error)> File);

    private Download DownloadChapter(int index)
    {
        var cancellation = new CancellationTokenSource();
        var token = cancellation.Token;
        string url = _playthrough.Chapters[index].Url;
        return new Download(index, cancellation, Task.Run<(string?, string?)>(async () =>
        {
            try
            {
                var path = await _core.GetMediaPathAsync(url, token);
                return (path, path is null ? "Chapter unavailable" : null);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                return (null, null);
            }
            catch (Exception error) when (error is HttpRequestException { StatusCode: null } or OperationCanceledException)
            {
                return (null, "Not available offline");
            }
            catch (Exception error) when (error is HttpRequestException or IOException or UnauthorizedAccessException or InvalidDataException)
            {
                return (null, "Chapter unavailable");
            }
        }));
    }

    private static void Cancel(ref Download? download)
    {
        download?.Cancellation.Cancel();
        download?.Cancellation.Dispose();
        download = null;
    }
}
