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

    private readonly NesCore _core;
    private readonly NesPlaythrough _playthrough;
    private readonly NesLibraryGame? _game;
    private readonly string? _recordingId;
    private readonly Action<NesLibraryGame, NesSavepoint?> _play;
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
    private readonly Label _status = Text("", 17, InkColor);
    // A transparent button over the video takes focus, so A pauses and the theme draws the focus ring.
    private readonly Button _videoFocus = new() { Name = "PlaythroughVideo", MouseFilter = MouseFilterEnum.Ignore };
    private readonly CenterContainer _pausedIcon = new() { Name = "PausedIcon", Visible = false, MouseFilter = MouseFilterEnum.Ignore };
    private readonly Label _scanLabel = Text("", 18, InkColor);
    private readonly MarginContainer _scanOverlay = new() { Name = "ScanOverlay", Visible = false, MouseFilter = MouseFilterEnum.Ignore };
    private readonly short[] _scanSamples = new short[2 * PlaythroughPlayer.SampleRate];
    private readonly List<(Button Button, Label Marker, Label Title)> _chapters = [];
    private readonly PanelContainer _savepoint = new() { Name = "SavepointPanel", Visible = false };
    private readonly ProgressBar _savepointBar = new()
    {
        MaxValue = 1,
        ShowPercentage = false,
        CustomMinimumSize = new Vector2(0, 8),
        MouseFilter = MouseFilterEnum.Ignore,
    };
    private readonly Label _savepointStatus = Paragraph("", 18);
    private readonly Label _savepointNote = Paragraph(
        "Arcadary plays the game in the background with the button presses from the video to create your savepoint.",
        16, QuietColor);
    private string? _savepointLeft;
    private readonly Control _savepointBarGap = Spacer(30), _savepointNoteGap = Spacer(40);
    private readonly HBoxContainer _columns = Row(30);
    private readonly string _title;
    private Control? _focusBeforeSavepoint;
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
    private const int MinChapterListWidth = 240;
    private CancellationTokenSource? _savepointWork;
    // The video time of the picture on screen, while the game can be continued from it.
    private double? _shownSeconds;

    internal event Action? HintChanged;
    internal string Hint => _hintText;
    internal bool OffersContinue { get; private set; }
    internal bool SavepointOpen => _savepoint.Visible;

    /// <summary>Continuing from the video needs an owned copy and a recording for its release.</summary>
    internal PlaythroughTab(NesCore core, NesPlaythrough playthrough, string gameTitle, NesLibraryGame? game,
        string? recordingId, Action<NesLibraryGame, NesSavepoint?> play)
    {
        _core = core;
        _title = gameTitle;
        _playthrough = playthrough;
        _game = game;
        _recordingId = recordingId;
        _play = play;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        SetInsets(this, PageSideInset, PageVerticalInset);

        var columns = _columns;
        columns.AddThemeConstantOverride("separation", 56);
        AddChild(columns);
        AddChild(SavepointPanel());
        var frame = new AspectRatioContainer
        {
            Ratio = 4f / 3f,
            AlignmentHorizontal = AspectRatioContainer.AlignmentMode.Begin,
            AlignmentVertical = AspectRatioContainer.AlignmentMode.Begin,
        };
        columns.AddChild(frame);
        // As in the reference, the 4:3 video takes the full height and the chapter list the remaining width.
        columns.Resized += () => frame.CustomMinimumSize = new Vector2(
            Math.Max(0, Math.Min(columns.Size.Y * 4f / 3f, columns.Size.X - columns.GetThemeConstant("separation") - MinChapterListWidth)), 0);
        frame.AddChild(new ColorRect { Color = FooterColor, MouseFilter = MouseFilterEnum.Ignore });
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
        var inset = Inset(6, 0);
        inset.AddThemeConstantOverride("margin_left", 0);
        inset.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        scroll.AddChild(inset);
        var list = Stack(7);
        inset.AddChild(list);

        foreach (var chapter in playthrough.Chapters)
        {
            int index = _chapters.Count;
            long seconds = (long)chapter.Start;
            string title = string.IsNullOrWhiteSpace(chapter.Title) ? $"Chapter {index + 1}" : chapter.Title;
            // Reference row: number, playing mark, title, start time on the right.
            var row = Row(0);
            var number = Text($"{index + 1}", 15, QuietColor);
            number.CustomMinimumSize = new Vector2(36, 0);
            var marker = Text("", 13);
            marker.CustomMinimumSize = new Vector2(30, 0);
            var name = Text(title, 16);
            name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            // Long titles wrap to a second line (the Deck's narrow list) before they shorten.
            name.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            name.MaxLinesVisible = 2;
            name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            var start = Text($"{seconds / 60}:{seconds % 60:00}", 15, QuietColor);
            foreach (var label in new[] { number, marker, name, start })
            {
                label.VerticalAlignment = VerticalAlignment.Center;
                label.SizeFlagsVertical = SizeFlags.Fill;
                row.AddChild(label);
            }
            var button = ListButton(row, 46, () => PlayChapter(index));
            name.MinimumSizeChanged += () =>
                button.CustomMinimumSize = new Vector2(0, Math.Max(46, name.GetCombinedMinimumSize().Y + 12));
            button.AccessibilityName = title;
            button.AddThemeStyleboxOverride("normal", Surface(SurfaceColor, 1, 2));
            button.AddThemeStyleboxOverride("hover", Surface(TileColor, 1, 2));
            button.AddThemeStyleboxOverride("pressed", Surface(SurfaceColor, 1, 2));
            button.AddThemeStyleboxOverride("focus", FocusRing(4));
            if (index == 0)
                button.FocusEntered += () => RevealScrollStart(scroll);
            button.FocusEntered += () => _lastChapter = index;
            list.AddChild(button);
            _chapters.Add((button, marker, name));
        }
    }

    public override void _Ready()
    {
        var self = _videoFocus.GetPathTo(_videoFocus);
        _videoFocus.FocusNeighborLeft = _videoFocus.FocusNeighborTop = _videoFocus.FocusNeighborBottom = self;
        foreach (var (button, _, _) in _chapters)
            button.FocusNeighborLeft = button.GetPathTo(_videoFocus);
        UpdateHint();
    }

    private CenterContainer PausedIcon()
    {
        var circle = Surface(SurfaceColor, 2, 36);
        var bars = Row(12);
        bars.AddChild(new ColorRect { Color = InkColor, CustomMinimumSize = new Vector2(9, 28) });
        bars.AddChild(new ColorRect { Color = InkColor, CustomMinimumSize = new Vector2(9, 28) });
        bars.Alignment = BoxContainer.AlignmentMode.Center;
        var icon = Panel(bars, circle, 0, 0);
        icon.CustomMinimumSize = new Vector2(72, 72);
        bars.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        _pausedIcon.AddChild(icon);
        return _pausedIcon;
    }

    private MarginContainer ScanOverlay()
    {
        foreach (var side in new[] { "margin_left", "margin_bottom" })
            _scanOverlay.AddThemeConstantOverride(side, 20);
        var box = Surface(SurfaceColor);
        box.SetContentMarginAll(8);
        box.ContentMarginLeft = box.ContentMarginRight = 16;
        _scanLabel.AddThemeStyleboxOverride("normal", box);
        _scanLabel.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
        _scanLabel.SizeFlagsVertical = SizeFlags.ShrinkEnd;
        _scanOverlay.AddChild(_scanLabel);
        return _scanOverlay;
    }

    // Laid out like the Continue / Start over screen (reference game-continue): a full page with the game title,
    // the system line and one sentence, here followed by the progress bar of the All-Time Best tab and the time left.
    private PanelContainer SavepointPanel()
    {
        _savepoint.AddThemeStyleboxOverride("panel", new StyleBoxFlat { BgColor = new Color("#121820") });
        var center = new CenterContainer();
        _savepoint.AddChild(center);
        var column = Stack(0);
        column.CustomMinimumSize = new Vector2(960, 0);
        center.AddChild(column);

        var title = Text(_title, 38, InkColor, bold: true);
        title.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
        column.AddChild(title);
        column.AddChild(Spacer(6));
        column.AddChild(Text("NES", 18, QuietColor));
        column.AddChild(Spacer(26));
        column.AddChild(Paragraph("Creating your savepoint", 18, InkColor));
        // Spacing follows the reference savepoint screen: the bar and fine print sit apart, a failure message close.
        column.AddChild(_savepointBarGap);
        _savepointBar.AddThemeStyleboxOverride("background", Surface(ButtonColor));
        _savepointBar.AddThemeStyleboxOverride("fill", Surface(FocusColor, 0));
        column.AddChild(_savepointBar);
        column.AddChild(Spacer(12));
        _savepointStatus.AddThemeColorOverride("font_color", QuietColor);
        column.AddChild(_savepointStatus);
        column.AddChild(_savepointNoteGap);
        column.AddChild(_savepointNote);
        return _savepoint;
    }

    private static Control Spacer(int height) => new() { CustomMinimumSize = new Vector2(0, height), MouseFilter = MouseFilterEnum.Ignore };

    // The page covers the whole tab, so the tab's insets and the video columns step aside while it shows.
    // Hiding the columns drops their focus, so the focused chapter or video gets it back on return.
    private void ShowSavepoint(bool visible)
    {
        if (visible == _savepoint.Visible)
            return;
        if (visible)
            _focusBeforeSavepoint = GetViewport()?.GuiGetFocusOwner();
        _savepoint.Visible = visible;
        _columns.Visible = !visible;
        SetInsets(this, visible ? 0 : PageSideInset, visible ? 0 : PageVerticalInset);
        if (!visible && _focusBeforeSavepoint is { } focus && IsInstanceValid(focus) && focus.IsVisibleInTree())
            focus.GrabFocus();
        if (!visible)
            _focusBeforeSavepoint = null;
    }

    internal void Start()
    {
        _chapters[0].Button.GrabFocus();
        PlayChapter(0);
    }

    internal void Stop()
    {
        _savepointWork?.Cancel();
        CloseSavepoint();
        _shownSeconds = null;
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

    internal bool HandleInput(InputEvent input)
    {
        if (SavepointOpen)
        {
            // B stops the replay, and the screen closes once its game has shut down. After a failure B closes it.
            if (IsShortcut(input, JoyButton.B, Key.Escape))
            {
                if (_savepointWork is { } work)
                    work.Cancel();
                else
                    CloseSavepoint();
            }
            return true;
        }
        if (OffersContinue && IsShortcut(input, JoyButton.X, Key.X))
        {
            _ = ContinueFromHereAsync();
            return true;
        }
        // Holding a trigger scans; the trigger axes must not reach focus navigation.
        return input is InputEventJoypadMotion { Axis: JoyAxis.TriggerLeft or JoyAxis.TriggerRight };
    }

    private async Task ContinueFromHereAsync()
    {
        if (_game is not { } game || _recordingId is not { } recording || _shownSeconds is not { } seconds)
            return;

        _player?.Pause();
        _speaker.StreamPaused = true;
        var work = _savepointWork = new CancellationTokenSource();
        _savepointBar.Value = 0;
        _savepointBar.Show();
        _savepointStatus.Text = "Getting ready…";
        _savepointStatus.AddThemeColorOverride("font_color", QuietColor);
        _savepointNote.Show();
        _savepointBarGap.CustomMinimumSize = new Vector2(0, 30);
        _savepointLeft = null;
        ShowSavepoint(true);
        UpdateHint();
        try
        {
            var progress = new Progress<NesSavepointProgress>(value =>
            {
                if (_savepointWork == work)
                    ShowSavepointProgress(value);
            });
            var savepoint = await _core.CreateSavepointAsync(NativeLibraryPath.Mesen, game.FileSha1, recording, seconds,
                progress, work.Token);
            if (_savepointWork == work)
            {
                CloseSavepoint();
                if (!work.IsCancellationRequested)
                    _play(game, savepoint);
            }
        }
        catch (OperationCanceledException)
        {
            if (_savepointWork == work)
                CloseSavepoint();
        }
        catch (NesSavepointException error)
        {
            GD.PushWarning(error.ToString());
            if (_savepointWork == work)
            {
                _savepointWork = null;
                // The message takes the bar's place, in the sentence's colour.
                _savepointBar.Hide();
                _savepointStatus.Text = error.Message;
                _savepointStatus.AddThemeColorOverride("font_color", InkColor);
                // The fine print describes a replay that has stopped, so it goes with the bar.
                _savepointNote.Hide();
                _savepointBarGap.CustomMinimumSize = new Vector2(0, 4);
                UpdateHint();
            }
        }
        finally { work.Dispose(); }
    }

    private void ShowSavepointProgress(NesSavepointProgress progress)
    {
        _savepointBar.Value = progress.Fraction;
        if (progress.SecondsLeft is not { } seconds)
        {
            _savepointStatus.Text = "Getting ready…";
            return;
        }
        // The estimate only counts down: a value a step above the one shown is noise around a rounding edge.
        string left = TimeLeft(seconds);
        if (_savepointLeft is not null && left != _savepointLeft && TimeLeft(Math.Max(0, seconds - 5)) == _savepointLeft)
            return;
        _savepointLeft = left;
        _savepointStatus.Text = left;
    }

    private static string TimeLeft(double seconds) => seconds < 5 ? "A few seconds left"
        : seconds < 90 ? $"About {Math.Ceiling(seconds / 5) * 5:0} seconds left"
        : $"About {Math.Round(seconds / 60):0} minutes left";

    private void CloseSavepoint()
    {
        _savepointWork = null;
        ShowSavepoint(false);
        UpdateHint();
    }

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
        int direction = state.Error is null && IsVisibleInTree() && !SavepointOpen ? ScanDirection() : 0;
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
        _shownSeconds = _game is not null && _recordingId is not null && frame is not null && state.Error is null && _scan == 0
            ? _playthrough.Chapters[0].Start + frame.Timestamp : null;
        UpdateHint();
    }

    private void UpdateHint()
    {
        bool paused = _player is { } player && !player.IsPlaying;
        string hint = SavepointOpen ? (_savepointWork is null ? "Back" : "Cancel")
            : _videoFocus.HasFocus() ? (paused ? "Play" : "Pause") : "Go to chapter";
        bool offersContinue = !SavepointOpen && _shownSeconds is not null;
        if (hint == _hintText && offersContinue == OffersContinue)
            return;
        _hintText = hint;
        OffersContinue = offersContinue;
        HintChanged?.Invoke();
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
            SetPlayingMark(prior, false);
        _playing = index;
        if (index is { } current)
            SetPlayingMark(current, true);
    }

    private void SetPlayingMark(int index, bool playing)
    {
        var (button, marker, title) = _chapters[index];
        marker.Text = playing ? "▶" : "";
        if (playing)
            title.AddThemeFontOverride("font", BoldFont);
        else
            title.RemoveThemeFontOverride("font");
        button.SetMeta("playing", playing);
    }

    private void ShowStatus(string? message)
    {
        string text = message ?? "";
        if (_status.Text != text)
            _status.Text = text;
        _status.Visible = message is not null;
    }
}
