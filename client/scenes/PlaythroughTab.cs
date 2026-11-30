using Arcadary.Core;
using Godot;
using System.Diagnostics.CodeAnalysis;
using static Arcadary.Client.LauncherLayout;

namespace Arcadary.Client;

internal sealed partial class PlaythroughTab : MarginContainer
{
    private const string Unavailable = "Chapter unavailable";
    private const string Loading = "Loading chapter…";
    private const double ScanSpeed = 4;
    private const string ScanHint = "L2 / R2   Hold: rewind / fast 4×     Ⓑ   Back     ";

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
    // A transparent button over the video takes focus, so A pauses and the theme draws the focus ring.
    private readonly Button _videoFocus = new() { Name = "PlaythroughVideo", MouseFilter = MouseFilterEnum.Ignore };
    private readonly CenterContainer _pausedIcon = new() { Name = "PausedIcon", Visible = false, MouseFilter = MouseFilterEnum.Ignore };
    private readonly Label _scanLabel = Text("", 18, new Color("#151515"));
    private readonly MarginContainer _scanOverlay = new() { Name = "ScanOverlay", Visible = false, MouseFilter = MouseFilterEnum.Ignore };
    private readonly short[] _scanSamples = new short[2 * PlaythroughPlayer.SampleRate];
    private readonly List<(Button Button, string Caption)> _chapters = [];
    private PlaythroughPlayer? _player;
    private AudioStreamGeneratorPlayback? _audio;
    private ImageTexture? _y, _u, _v;
    private bool _bt709, _fullRange;
    private long _sequence;
    private int? _playing;
    private Exception? _loggedError;
    private int _scan, _lastChapter;
    private bool _playAfterScan;
    private double? _scanTarget;
    private string _hintText = "";

    internal event Action<string>? HintChanged;
    internal string Hint => _hintText;

    internal PlaythroughTab(NesCore core, NesPlaythrough playthrough)
    {
        _core = core;
        _playthrough = playthrough;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        SetInsets(this, PageSideInset, PageVerticalInset);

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
        frame.AddChild(PausedIcon());
        frame.AddChild(ScanOverlay());
        frame.AddChild(_videoFocus);
        foreach (var state in new[] { "normal", "hover", "pressed", "disabled" })
            _videoFocus.AddThemeStyleboxOverride(state, new StyleBoxEmpty());
        _videoFocus.Pressed += TogglePause;
        _videoFocus.FocusEntered += () =>
        {
            _videoFocus.FocusNeighborRight = _videoFocus.GetPathTo(_chapters[_lastChapter].Button);
            UpdateHint();
        };
        _videoFocus.FocusExited += UpdateHint;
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
            if (index == 0)
                button.FocusEntered += () => RevealScrollStart(scroll);
            button.FocusEntered += () => _lastChapter = index;
            list.AddChild(button);
            _chapters.Add((button, caption));
        }
    }

    public override void _Ready()
    {
        var self = _videoFocus.GetPathTo(_videoFocus);
        _videoFocus.FocusNeighborLeft = _videoFocus.FocusNeighborTop = _videoFocus.FocusNeighborBottom = self;
        foreach (var (button, _) in _chapters)
            button.FocusNeighborLeft = button.GetPathTo(_videoFocus);
        UpdateHint();
    }

    private CenterContainer PausedIcon()
    {
        var circle = new StyleBoxFlat { BgColor = new Color("#f0f0f0e6"), BorderColor = QuietColor };
        circle.SetBorderWidthAll(2);
        circle.SetCornerRadiusAll(52);
        var bars = Row(12);
        bars.AddChild(new ColorRect { Color = QuietColor, CustomMinimumSize = new Vector2(12, 40) });
        bars.AddChild(new ColorRect { Color = QuietColor, CustomMinimumSize = new Vector2(12, 40) });
        bars.Alignment = BoxContainer.AlignmentMode.Center;
        var icon = Panel(bars, circle, 0, 0);
        icon.CustomMinimumSize = new Vector2(104, 104);
        bars.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        _pausedIcon.AddChild(icon);
        return _pausedIcon;
    }

    private MarginContainer ScanOverlay()
    {
        foreach (var side in new[] { "margin_left", "margin_bottom" })
            _scanOverlay.AddThemeConstantOverride(side, 20);
        var box = new StyleBoxFlat { BgColor = new Color("#f0f0f0e6"), BorderColor = QuietColor };
        box.SetBorderWidthAll(1);
        box.SetContentMarginAll(8);
        box.ContentMarginLeft = box.ContentMarginRight = 16;
        _scanLabel.AddThemeStyleboxOverride("normal", box);
        _scanLabel.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
        _scanLabel.SizeFlagsVertical = SizeFlags.ShrinkEnd;
        _scanOverlay.AddChild(_scanLabel);
        return _scanOverlay;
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
        _scan = 0;
        _scanOverlay.Hide();
        _pausedIcon.Hide();
        _sequence = 0;
        _video.Hide();
        MarkPlaying(null);
        ShowStatus(null);
    }

    public override void _ExitTree() => Stop();

    // Holding a trigger scans; the trigger axes must not reach focus navigation.
    internal static bool HandleInput(InputEvent input) =>
        input is InputEventJoypadMotion { Axis: JoyAxis.TriggerLeft or JoyAxis.TriggerRight };

    private void TogglePause()
    {
        if (_player is not { } player || _scan != 0)
            return;
        var state = player.State;
        if (state.Error is not null || state.IsEnded)
            return;
        if (state.IsPlaying)
            player.Pause();
        else
            player.Play();
        _speaker.StreamPaused = state.IsPlaying;
    }

    private static int ScanDirection()
    {
        bool rewind = Input.IsKeyPressed(Key.Comma), forward = Input.IsKeyPressed(Key.Period);
        foreach (int device in Input.GetConnectedJoypads())
        {
            rewind |= Input.GetJoyAxis(device, JoyAxis.TriggerLeft) > 0.5f;
            forward |= Input.GetJoyAxis(device, JoyAxis.TriggerRight) > 0.5f;
        }
        return rewind == forward ? 0 : forward ? 1 : -1;
    }

    private void Scan(PlaythroughPlayer player, PlaythroughPlayer.PlaybackState state, double delta)
    {
        int direction = state.Error is null && IsVisibleInTree() ? ScanDirection() : 0;
        if (direction != _scan)
        {
            if (_scan == 0)
            {
                _playAfterScan = state.IsPlaying;
                StopAudio();
            }
            _scanTarget = null;
            _scan = direction;
            if (direction > 0)
                player.Play();
            else if (direction < 0 || !_playAfterScan || state.Error is not null)
                player.Pause();
            else
                player.Play();
            _speaker.StreamPaused = false;
        }
        if (_scan > 0)
        {
            // The audio clock drives playback, so reading and dropping four times the audio plays at 4× without sound.
            int frames = Math.Min((int)(ScanSpeed * delta * PlaythroughPlayer.SampleRate), _scanSamples.Length / 2);
            player.ReadAudio(_scanSamples.AsSpan(0, 2 * frames));
        }
        else if (_scan < 0 && (_scanTarget.HasValue || !state.IsBuffering))
        {
            // The position belongs to the selected chapter once its first frame is ready.
            double target = Math.Max(0, (_scanTarget ?? state.Position) - ScanSpeed * delta);
            _scanTarget = target;
            if (!state.IsBuffering && state.Position - target >= 0.25)
                player.SeekBy(target - state.Position);
        }
    }

    private void PlayChapter(int index)
    {
        StopAudio();
        _player ??= OpenPlayer();
        if (_player is null)
            return;
        _loggedError = null;
        _scan = 0;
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

        Scan(player, state, delta);
        state = player.State;
        var frame = state.Frame;
        if (frame is not null && frame.Sequence != _sequence)
            Upload(frame);
        // While rewinding, keep the last frame up between seeks.
        _video.Visible = frame is not null || _scan < 0 && _sequence != 0;

        ShowStatus(state.Error ?? (state.IsBuffering && _scan == 0 ? Loading : null));
        MarkPlaying(_video.Visible && state.Error is null && !state.IsEnded ? state.ChapterIndex : null);
        _pausedIcon.Visible = _scan == 0 && frame is not null && !state.IsPlaying && !state.IsBuffering &&
            state.Error is null && !state.IsEnded;
        _scanOverlay.Visible = _scan != 0;
        if (_scan != 0)
        {
            long seconds = (long)(_scan < 0 ? _scanTarget ?? state.Position : state.Position);
            var chapter = player.Chapters[state.ChapterIndex];
            string title = string.IsNullOrWhiteSpace(chapter.Title) ? $"Chapter {state.ChapterIndex + 1}" : chapter.Title;
            _scanLabel.Text = $"{title}  ·  {seconds / 60}:{seconds % 60:00}  ·  4× {(_scan > 0 ? "▶▶" : "◀◀")}  ·  muted";
        }
        else if (state.IsPlaying)
            PlayAudio(player);
        UpdateHint();
    }

    private void UpdateHint()
    {
        bool paused = _player is { } player && !player.IsPlaying;
        string hint = ScanHint + (_videoFocus.HasFocus() ? paused ? "Ⓐ   Play" : "Ⓐ   Pause" : "Ⓐ   Go to chapter");
        if (hint == _hintText)
            return;
        _hintText = hint;
        HintChanged?.Invoke(hint);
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
