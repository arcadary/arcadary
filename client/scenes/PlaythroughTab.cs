using Arcadary.Core;
using Godot;
using System.Diagnostics.CodeAnalysis;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

internal sealed partial class PlaythroughTab : MarginContainer
{
    private const string Unavailable = "Chapter unavailable";
    private const string Loading = "Loading chapter…";

    private readonly NesCore _core;
    private readonly NesPlaythrough _playthrough;
    private readonly TextureRect _video = new()
    {
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.Scale,
        MouseFilter = MouseFilterEnum.Ignore,
        TextureFilter = TextureFilterEnum.Nearest,
        Visible = false,
    };
    private readonly ShaderMaterial _conversion = new()
    {
        Shader = GD.Load<Shader>("res://scenes/PlaythroughYuv.gdshader"),
    };
    private readonly AudioStreamPlayer _speaker = new()
    {
        Stream = new AudioStreamGenerator
        {
            MixRateMode = AudioStreamGenerator.AudioStreamGeneratorMixRate.Custom,
            MixRate = PlaythroughPlayer.SampleRate,
            BufferLength = 0.05f,
        },
    };
    private readonly short[] _samples = new short[2 * PlaythroughPlayer.SampleRate / 10];
    private readonly Label _status = Text("", 17, SurfaceColor);
    private readonly List<(Button Button, string Caption)> _chapters = [];
    private PlaythroughPlayer? _player;
    private AudioStreamGeneratorPlayback? _audio;
    private ImageTexture? _y, _u, _v;
    private bool _bt709, _fullRange;
    private long _sequence;
    private int? _playing;
    private Exception? _loggedError;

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
        _video.Material = _conversion;
        frame.AddChild(_video);
        _status.HorizontalAlignment = HorizontalAlignment.Center;
        _status.VerticalAlignment = VerticalAlignment.Center;
        frame.AddChild(_status);
        AddChild(_speaker);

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
            button.Pressed += () => PlayChapter(index);
            list.AddChild(button);
            _chapters.Add((button, caption));
        }
    }

    internal void Start()
    {
        _chapters[0].Button.GrabFocus();
        PlayChapter(0);
    }

    internal void Stop()
    {
        StopAudio();
        _player?.Dispose();
        _player = null;
        _loggedError = null;
        _sequence = 0;
        _video.Hide();
        MarkPlaying(null);
        ShowStatus(null);
    }

    public override void _ExitTree() => Stop();

    internal bool HandleInput(InputEvent input)
    {
        bool toggle = IsShortcut(input, JoyButton.X, Key.X);
        bool left = !toggle && input.IsActionPressed("ui_left");
        if (!toggle && !left && !input.IsActionPressed("ui_right"))
            return false;
        if (!toggle && !Input.IsActionJustPressedByEvent(left ? "ui_left" : "ui_right", input))
            return true;

        if (_player is not { } player)
            return true;

        var state = player.State;
        if (state.Error is not null || state.IsEnded)
            return true;

        if (toggle)
        {
            if (state.IsPlaying)
                player.Pause();
            else
                player.Play();
            _speaker.StreamPaused = state.IsPlaying;
        }
        else
        {
            StopAudio();
            player.SeekBy(left ? -10 : 10);
        }
        return true;
    }

    private void PlayChapter(int index)
    {
        StopAudio();
        _player ??= OpenPlayer();
        if (_player is null)
            return;
        _loggedError = null;
        _player.SeekToChapter(index);
        _player.Play();
    }

    private PlaythroughPlayer? OpenPlayer()
    {
        string? path = OS.GetName() switch
        {
            "Linux" => NativeLibraryPath.BesideExecutable("libdav1d.so.7"),
            "macOS" => System.Environment.GetEnvironmentVariable("ARCADARY_DAV1D"),
            _ => null,
        };
        if (!File.Exists(path))
            GD.PushWarning(path is null ? "No dav1d library path configured." : $"Missing dav1d library at {path}.");
        else
        {
            try { return _core.OpenPlaythrough(path, _playthrough); }
            catch (ArgumentException error) { GD.PushWarning(error.ToString()); }
        }
        ShowStatus(Unavailable);
        return null;
    }

    public override void _Process(double delta)
    {
        if (_player is not { } player)
            return;

        var state = player.State;
        if (state.ErrorDetail is { } error && !ReferenceEquals(error, _loggedError))
            GD.PushWarning(error.ToString());
        _loggedError = state.ErrorDetail;

        var frame = state.Frame;
        if (frame is not null && frame.Sequence != _sequence)
            Upload(frame);
        _video.Visible = frame is not null;

        ShowStatus(state.Error ?? (state.IsBuffering ? Loading : null));
        MarkPlaying(frame is not null && state.Error is null && !state.IsEnded ? state.ChapterIndex : null);
        if (state.IsPlaying)
            PlayAudio(player);
    }

    private void Upload(PlaythroughFrame frame)
    {
        int chromaWidth = (frame.Width + 1) / 2, chromaHeight = (frame.Height + 1) / 2;
        bool recreatedY = UploadPlane(ref _y, frame.Width, frame.Height, frame.Y.Span);
        bool recreatedU = UploadPlane(ref _u, chromaWidth, chromaHeight, frame.U.Span);
        bool recreatedV = UploadPlane(ref _v, chromaWidth, chromaHeight, frame.V.Span);
        if (recreatedY)
            _video.Texture = _y;
        if (recreatedU)
            _conversion.SetShaderParameter("plane_u", _u);
        if (recreatedV)
            _conversion.SetShaderParameter("plane_v", _v);

        bool recreated = recreatedY || recreatedU || recreatedV;
        if (recreated || _bt709 != frame.Bt709)
            _conversion.SetShaderParameter("bt709", _bt709 = frame.Bt709);
        if (recreated || _fullRange != frame.FullRange)
            _conversion.SetShaderParameter("full_range", _fullRange = frame.FullRange);
        _sequence = frame.Sequence;
    }

    private static bool UploadPlane([NotNull] ref ImageTexture? texture, int width, int height, ReadOnlySpan<byte> data)
    {
        using var image = Image.CreateFromData(width, height, false, Image.Format.R8, data);
        if (texture is null || texture.GetWidth() != width || texture.GetHeight() != height)
        {
            texture = ImageTexture.CreateFromImage(image);
            return true;
        }
        texture.Update(image);
        return false;
    }

    private void PlayAudio(PlaythroughPlayer player)
    {
        if (_audio is null)
        {
            _speaker.Play();
            _speaker.StreamPaused = false;
            _audio = _speaker.GetStreamPlayback() as AudioStreamGeneratorPlayback;
        }
        if (_audio is not { } audio)
            return;

        int available = Math.Min(audio.GetFramesAvailable(), _samples.Length / 2);
        int frames = player.ReadAudio(_samples.AsSpan(0, 2 * available));
        StereoAudio.PushFrames(audio, _samples.AsSpan(0, 2 * frames));
    }

    private void StopAudio()
    {
        _speaker.Stop();
        _audio = null;
    }

    private void MarkPlaying(int? index)
    {
        if (_playing == index)
            return;
        if (_playing is { } prior)
            _chapters[prior].Button.Text = "   " + _chapters[prior].Caption;
        _playing = index;
        if (index is { } current)
            _chapters[current].Button.Text = "▶  " + _chapters[current].Caption;
    }

    private void ShowStatus(string? message)
    {
        string text = message ?? "";
        if (_status.Text != text)
            _status.Text = text;
        _status.Visible = message is not null;
    }
}
