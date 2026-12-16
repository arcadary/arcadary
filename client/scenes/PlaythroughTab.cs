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
    private readonly NesPlaythroughs _systems;
    private readonly Action<NesLibraryGame, NesSavepoint?> _play;
    private readonly TextureRect _video = new()
    {
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        // The parent sets the display aspect. NES encodes use non-square pixels.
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
    private readonly Label? _systemLabel;
    private readonly ScrollContainer _chapterScroll = Scroll();
    private readonly VBoxContainer _chapterList = Stack(3);
    private readonly Label _chapterHeading = Text("Chapters", 21, bold: true);
    private readonly Label _chapterCount = Text("", 21, LauncherHeader.Muted, bold: true);
    private readonly List<(Button Button, Label Marker, Label Title, Label Time)> _chapters = [];
    private readonly TriggerPresses _videoTriggers = new();
    private readonly PanelContainer _savepoint = new() { Name = "SavepointPanel", Visible = false };
    private readonly ProgressBar _savepointBar = new()
    {
        MaxValue = 1,
        ShowPercentage = false,
        CustomMinimumSize = new Vector2(0, 8),
        MouseFilter = MouseFilterEnum.Ignore,
    };
    private readonly Label _savepointSystem = Text("", 18, QuietColor);
    private readonly Label _savepointStatus = Paragraph("", 18);
    private readonly Label _savepointNote = Paragraph(
        "Arcadary plays the game in the background with the button presses from the video to create your savepoint.",
        16, QuietColor);
    private string? _savepointLeft;
    private readonly Control _savepointBarGap = Spacer(30), _savepointNoteGap = Spacer(40);
    private readonly HBoxContainer _columns = Row(32);
    private readonly string _title;
    private Control? _focusBeforeSavepoint;
    private PlaythroughPlayer? _player;
    private AudioStreamGeneratorPlayback? _audio;
    private ImageTexture? _y, _u, _v;
    private bool _bt709, _fullRange;
    private long _sequence;
    private int? _playing;
    private Exception? _loggedError;
    private int _systemIndex, _scanJoypad, _scan;
    private bool _playAfterScan, _playAfterSettings;
    private double? _scanTarget, _displayedTime;
    private string _hintText = "";
    private const int VideoInset = 17;
    private const int VideoCornerRadius = 7;
    private CancellationTokenSource? _savepointWork;
    // The video time of the picture on screen, while the game can be continued from it.
    private double? _shownSeconds, _shownFramesPerSecond;

    private NesPlaythroughSystem CurrentSystem => _systems.Systems[_systemIndex];

    internal event Action? PresentationChanged;
    internal string Hint => _hintText;
    internal string TabTitle => (Visible ? CurrentSystem : _systems.Systems[_systems.StartIndex]).Video.IsSample
        ? "Sample play" : "Playthrough";
    private bool CanSwitchVideo => _systems.Systems.Count > 1;
    internal bool OffersContinue { get; private set; }
    internal bool Muted { get; private set; }
    internal bool PairingPromptOpen { get; set; }
    internal bool SavepointOpen => _savepoint.Visible;

    internal PlaythroughTab(NesCore core, NesPlaythroughs systems, string gameTitle, Action<NesLibraryGame, NesSavepoint?> play)
    {
        _core = core;
        _title = gameTitle;
        _systems = systems;
        _play = play;
        SizeFlagsVertical = SizeFlags.ExpandFill;
        SetInsets(this, PageSideInset, VideoInset);

        var columns = _columns;
        AddChild(columns);
        AddChild(SavepointPanel());
        var frame = new AspectRatioContainer
        {
            Ratio = 4f / 3f,
            AlignmentHorizontal = AspectRatioContainer.AlignmentMode.Begin,
            AlignmentVertical = AspectRatioContainer.AlignmentMode.Begin,
        };
        columns.AddChild(frame);
        // A 4:3 frame uses the available height on TV. On the taller Deck display,
        // cap its width so long chapter names still fit beside it.
        columns.Resized += () => frame.CustomMinimumSize = new Vector2(
            Math.Min(columns.Size.Y * 4f / 3f, columns.Size.X * 0.67f), 0);
        var backing = new Panel { MouseFilter = MouseFilterEnum.Ignore };
        backing.AddThemeStyleboxOverride("panel", Surface(new Color("#050508"), 0, VideoCornerRadius));
        frame.AddChild(backing);
        _conversion.SetShaderParameter("corner_radius", (float)VideoCornerRadius);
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
        var ring = FocusRing(4, glow: false);
        ring.BorderColor = LauncherHeader.Accent;
        _videoFocus.AddThemeStyleboxOverride("focus", ring);
        _videoFocus.Pressed += TogglePause;
        _videoFocus.FocusEntered += UpdateHint;
        _videoFocus.FocusExited += UpdateHint;
        AddChild(_speaker);

        var sidebar = Stack(9);
        sidebar.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        columns.AddChild(sidebar);
        var heading = Row(5);
        heading.CustomMinimumSize = new Vector2(0, 33);
        heading.AddChild(_chapterHeading);
        heading.AddChild(_chapterCount);
        if (CanSwitchVideo)
        {
            heading.AddChild(new Control { SizeFlagsHorizontal = SizeFlags.ExpandFill });
            heading.AddChild(LauncherHeader.ShoulderGlyph("LT"));
            _systemLabel = Text("", 16, LauncherHeader.Accent, bold: true);
            _systemLabel.Name = "PlaythroughSystem";
            _systemLabel.HorizontalAlignment = HorizontalAlignment.Center;
            _systemLabel.VerticalAlignment = VerticalAlignment.Center;
            _systemLabel.CustomMinimumSize = new Vector2(90, 0);
            heading.AddChild(_systemLabel);
            heading.AddChild(LauncherHeader.ShoulderGlyph("RT"));
        }
        var titleInset = Inset(9, 0);
        titleInset.AddChild(heading);
        sidebar.AddChild(titleInset);

        _chapterScroll.VerticalScrollMode = ScrollContainer.ScrollMode.ShowNever;
        _chapterScroll.FollowFocus = true;
        sidebar.AddChild(_chapterScroll);
        _chapterList.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        _chapterScroll.AddChild(_chapterList);
        ShowSystem(systems.StartIndex);
    }

    private void ShowSystem(int index)
    {
        _systemIndex = index;
        if (_systemLabel is not null)
        {
            var choices = _systems.Systems;
            int count = choices.Count(choice => choice.Key == CurrentSystem.Key);
            int first = choices.TakeWhile(choice => choice.Key != CurrentSystem.Key).Count();
            string label = AllTimeBest.ChipLabel(CurrentSystem.Key);
            _systemLabel.Text = count > 1 ? $"{label} {index - first + 1}/{count}" : label;
            _systemLabel.TooltipText = CurrentSystem.Label;
        }
        Clear(_chapterList);
        _chapters.Clear();
        BuildChapters();
        bool showChapters = !CurrentSystem.Video.IsSample || _chapters.Count > 1;
        _chapterHeading.Visible = _chapterCount.Visible = _chapterScroll.Visible = showChapters;
        var rightFocus = showChapters ? _chapters[0].Button : _videoFocus;
        _videoFocus.FocusNeighborRight = _videoFocus.GetPathTo(rightFocus);
        PresentationChanged?.Invoke();
    }

    private static string Timestamp(long seconds) => seconds >= 3600
        ? $"{seconds / 3600}:{seconds / 60 % 60:00}:{seconds % 60:00}"
        : $"{seconds / 60}:{seconds % 60:00}";

    private void BuildChapters()
    {
        var video = CurrentSystem.Video;
        _chapterCount.Text = $"({video.Chapters.Count})";
        var normal = Surface(new Color("#1c1c25"), 0, 5);
        var highlight = Surface(new Color("#392e27"), 0, 5);
        foreach (var chapter in video.Chapters)
        {
            int index = _chapters.Count;
            string title = string.IsNullOrWhiteSpace(chapter.Title) ? $"Chapter {index + 1}" : chapter.Title;
            var row = Row(11);
            var marker = Text($"{index + 1:00}", 14, LauncherHeader.Muted);
            marker.CustomMinimumSize = new Vector2(21, 0);
            var name = Text(title, 16, bold: true);
            name.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            name.AutowrapMode = TextServer.AutowrapMode.WordSmart;
            name.MaxLinesVisible = 2;
            name.TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis;
            var times = Stack(0);
            times.Alignment = BoxContainer.AlignmentMode.Center;
            var start = Text(Timestamp((long)chapter.Start), 14, LauncherHeader.Muted);
            start.HorizontalAlignment = HorizontalAlignment.Right;
            times.AddChild(start);
            double? end = index + 1 < video.Chapters.Count ? video.Chapters[index + 1].Start : video.Duration;
            string description = $"Chapter {index + 1}, {start.Text}";
            if (end - chapter.Start is > 0 and var length)
            {
                var duration = Text(Timestamp(Math.Max(1, (long)Math.Round(length))), 12, new Color("#9393a4"));
                duration.HorizontalAlignment = HorizontalAlignment.Right;
                times.AddChild(duration);
                description += $", duration {duration.Text}";
            }
            marker.VerticalAlignment = name.VerticalAlignment = VerticalAlignment.Center;
            row.AddChild(marker);
            row.AddChild(name);
            row.AddChild(times);
            var button = ListButton(row, 50, () => PlayChapter(index), sideInset: 11);
            name.MinimumSizeChanged += () =>
                button.CustomMinimumSize = new Vector2(0, Math.Max(50, name.GetCombinedMinimumSize().Y + 16));
            button.AccessibilityName = title;
            button.AccessibilityDescription = description;
            foreach (string state in new[] { "normal", "hover", "pressed" })
                button.AddThemeStyleboxOverride(state, normal);
            button.AddThemeStyleboxOverride("focus", highlight);
            button.FocusEntered += () =>
            {
                if (index == 0)
                    RevealScrollStart(_chapterScroll);
                _videoFocus.FocusNeighborRight = _videoFocus.GetPathTo(button);
                UpdateChapterColors(index);
            };
            button.FocusExited += () => UpdateChapterColors(index);
            _chapterList.AddChild(button);
            button.FocusNeighborLeft = button.GetPathTo(_videoFocus);
            _chapters.Add((button, marker, name, start));
        }
        SetVerticalFocus(_chapters.Select(row => row.Button).ToArray());
    }

    private void UpdateChapterColors(int index)
    {
        var (button, marker, title, time) = _chapters[index];
        bool focused = button.HasFocus();
        marker.AddThemeColorOverride("font_color", focused || _playing == index ? LauncherHeader.Accent : LauncherHeader.Muted);
        title.AddThemeColorOverride("font_color", focused ? LauncherHeader.Accent : InkColor);
        time.AddThemeColorOverride("font_color", focused ? LauncherHeader.Accent : LauncherHeader.Muted);
    }

    public override void _Ready()
    {
        var self = _videoFocus.GetPathTo(_videoFocus);
        _videoFocus.FocusNeighborLeft = _videoFocus.FocusNeighborTop = _videoFocus.FocusNeighborBottom = self;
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
        column.AddChild(_savepointSystem);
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
        SetInsets(this, visible ? 0 : PageSideInset, visible ? 0 : VideoInset);
        if (!visible && _focusBeforeSavepoint is { } focus && IsInstanceValid(focus) && focus.IsVisibleInTree())
            focus.GrabFocus();
        if (!visible)
            _focusBeforeSavepoint = null;
    }

    internal void Start()
    {
        _videoTriggers.Sync();
        foreach (int device in Input.GetConnectedJoypads())
        {
            if (NesPlaythrough.WindSpeed(Input.GetJoyAxis(device, JoyAxis.RightX)) != 0)
                _scanJoypad = device;
        }
        if (_systemIndex != _systems.StartIndex)
            ShowSystem(_systems.StartIndex);
        StartFirstChapter();
    }

    private void StartFirstChapter()
    {
        var initialFocus = _chapterScroll.Visible ? _chapters[0].Button : _videoFocus;
        initialFocus.GrabFocus();
        PlayChapter(0);
    }

    internal void Stop()
    {
        _savepointWork?.Cancel();
        _shownSeconds = null;
        CloseSavepoint();
        StopAudio();
        _player?.Dispose();
        _player = null;
        _loggedError = null;
        _scan = 0;
        _scanOverlay.Hide();
        _pausedIcon.Hide();
        _sequence = 0;
        _displayedTime = null;
        _video.Hide();
        MarkPlaying(null);
        ShowStatus(null);
    }

    public override void _ExitTree() => Stop();

    internal void SuspendVideo()
    {
        if (_player is not { } player)
            return;
        // The hidden tab exits scanning at the last displayed frame before pausing.
        Scan(player, player.State, 0);
        _playAfterSettings = player.State.IsPlaying;
        player.Pause();
        _speaker.StreamPaused = true;
    }

    internal void ResumeVideo()
    {
        if (_playAfterSettings)
            _player?.Play();
        _speaker.StreamPaused = !_playAfterSettings;
    }

    internal bool HandleInput(InputEvent input)
    {
        // Consume trigger and right stick motion before it reaches focus navigation.
        if (input is InputEventJoypadMotion { Axis: JoyAxis.TriggerLeft or JoyAxis.TriggerRight } motion)
        {
            int step = _videoTriggers.Step(motion);
            if (step != 0 && CanSwitchVideo && !SavepointOpen)
            {
                int count = _systems.Systems.Count;
                Stop();
                ShowSystem((_systemIndex + step + count) % count);
                StartFirstChapter();
            }
            return true;
        }
        if (input is InputEventJoypadMotion { Axis: JoyAxis.RightX or JoyAxis.RightY } stick)
        {
            if (stick.Axis == JoyAxis.RightX && NesPlaythrough.WindSpeed(stick.AxisValue) != 0)
                _scanJoypad = stick.Device;
            return true;
        }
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
        if (IsShortcut(input, JoyButton.Y, Key.Y))
        {
            // Keep consuming audio because it drives the playback clock.
            Muted = !Muted;
            _speaker.VolumeLinear = Muted ? 0 : 1;
            PresentationChanged?.Invoke();
            return true;
        }
        if (OffersContinue && IsShortcut(input, JoyButton.X, Key.X))
        {
            _ = ContinueFromHereAsync();
            return true;
        }
        return false;
    }

    private async Task ContinueFromHereAsync()
    {
        if (CurrentSystem is not { RecordingGame: { } game, RecordingId: { } recording } ||
            _shownSeconds is not { } seconds)
            return;

        _player?.Pause();
        _speaker.StreamPaused = true;
        _core.RecordLaunchAttempt(game, _title, fromPlaythrough: true);
        var work = _savepointWork = new CancellationTokenSource();
        _savepointBar.Value = 0;
        _savepointBar.Show();
        _savepointSystem.Text = game.System.Label();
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
            using var savepoint = await _core.CreateSavepointAsync(NativeLibraryPath.ForSystem(game.System), game.FileSha1, recording, seconds,
                progress, work.Token, _shownFramesPerSecond);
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

    private int ScanSpeed()
    {
        bool rewind = Input.IsKeyPressed(Key.Comma), forward = Input.IsKeyPressed(Key.Period);
        if (rewind || forward)
            return rewind == forward ? 0 : forward ? 4 : -4;
        return NesPlaythrough.WindSpeed(Input.GetJoyAxis(_scanJoypad, JoyAxis.RightX));
    }

    private void Scan(PlaythroughPlayer player, PlaythroughPlayer.PlaybackState state, double delta)
    {
        int speed = state.Error is null && IsVisibleInTree() && !SavepointOpen && !PairingPromptOpen ? ScanSpeed() : 0;
        if (Math.Sign(speed) != Math.Sign(_scan))
        {
            if (_scan == 0)
            {
                _playAfterScan = state.IsPlaying;
                StopAudio();
            }
            // The decoder may already have caught up since the last upload. Release
            // fast-forward at the picture the player actually saw, even when paused.
            if (_scan > 0 && speed == 0 && state.Error is null && !state.IsEnded &&
                _displayedTime is { } shown && shown < state.Position)
                player.SeekTo(shown);
            _scanTarget = null;
            if (speed > 0 || speed == 0 && _playAfterScan && state.Error is null)
                player.Play();
            else
                player.Pause();
            _speaker.StreamPaused = false;
        }
        _scan = speed;
        if (_scan > 0)
            player.ScanForward(_scan * delta);
        else if (_scan < 0 && (_scanTarget.HasValue || !state.IsBuffering))
        {
            // Start at the last upload, not at a newer frame decoded between renders.
            // A newly selected chapter has no upload yet, so wait for its seek to finish.
            bool first = _scanTarget is null;
            double from = _scanTarget ?? _displayedTime ?? state.Frame?.Timestamp ?? state.Position;
            double target = Math.Max(0, from + _scan * delta);
            _scanTarget = target;
            if (!state.IsBuffering && target < state.Position && (first || target == 0 || state.Position - target >= 0.25))
                player.SeekTo(target);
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
        _displayedTime = null;
        _player.SeekToChapter(index);
        _player.Play();
    }

    private PlaythroughPlayer? OpenPlayer()
    {
        string? path = OS.GetName() switch
        {
            "Linux" => NativeLibraryPath.BesideExecutable("libdav1d.so.7"),
            "Windows" => NativeLibraryPath.BesideExecutable("libdav1d-7.dll"),
            "macOS" => System.Environment.GetEnvironmentVariable("ARCADARY_DAV1D"),
            _ => null,
        };
        if (!File.Exists(path))
            GD.PushWarning(path is null ? "No dav1d library path configured." : $"Missing dav1d library at {path}.");
        else
        {
            try { return _core.OpenPlaythrough(path, CurrentSystem.Video); }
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
        // Keep the uploaded picture while a scan seek or resume catches up.
        bool holdingFrame = frame is null && state.IsBuffering && _displayedTime.HasValue;
        _video.Visible = frame is not null || holdingFrame;

        ShowStatus(state.Error ?? (state.IsBuffering && !holdingFrame && _scan == 0 ? Loading : null));
        MarkPlaying(_video.Visible && state.Error is null && !state.IsEnded ? state.ChapterIndex : null);
        _pausedIcon.Visible = _scan == 0 && frame is not null && !state.IsPlaying && !state.IsBuffering &&
            state.Error is null && !state.IsEnded;
        _scanOverlay.Visible = _scan != 0;
        if (_scan != 0)
        {
            long seconds = (long)(_displayedTime ?? state.Position);
            var chapter = player.Chapters[state.ChapterIndex];
            string title = string.IsNullOrWhiteSpace(chapter.Title) ? $"Chapter {state.ChapterIndex + 1}" : chapter.Title;
            _scanLabel.Text = $"{title}  ·  {Timestamp(seconds)}  ·  {Math.Abs(_scan)}× {(_scan > 0 ? "▶▶" : "◀◀")}  ·  muted";
        }
        else if (state.IsPlaying)
            PlayAudio(player);
        _shownFramesPerSecond = frame?.FramesPerSecond;
        _shownSeconds = CurrentSystem is { RecordingGame: { } game, RecordingId: not null } && frame is not null &&
            game.System.CanReplayAtVideoRate(frame.FramesPerSecond) && state.Error is null && _scan == 0
            ? CurrentSystem.Video.Chapters[0].Start + frame.Timestamp : null;
        UpdateHint();
    }

    private void UpdateHint()
    {
        bool paused = _player is { } player && !player.IsPlaying;
        string hint = SavepointOpen ? (_savepointWork is null ? "Back" : "Cancel")
            : _videoFocus.HasFocus() ? (paused ? "Play" : "Pause") : "Watch chapter";
        bool offersContinue = !SavepointOpen && _shownSeconds is not null;
        if (hint == _hintText && offersContinue == OffersContinue)
            return;
        _hintText = hint;
        OffersContinue = offersContinue;
        PresentationChanged?.Invoke();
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
        _displayedTime = frame.Timestamp;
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
        var previous = _playing;
        _playing = index;
        if (previous is { } prior)
            SetPlayingMark(prior, false);
        if (index is { } current)
            SetPlayingMark(current, true);
    }

    private void SetPlayingMark(int index, bool playing)
    {
        var row = _chapters[index];
        row.Marker.Text = playing ? "▶" : $"{index + 1:00}";
        row.Button.SetMeta("playing", playing);
        UpdateChapterColors(index);
    }

    private void ShowStatus(string? message)
    {
        string text = message ?? "";
        if (_status.Text != text)
            _status.Text = text;
        _status.Visible = message is not null;
    }
}
