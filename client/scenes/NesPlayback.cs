using Arcadary.Core;
using Godot;

namespace Arcadary.Client;

public sealed partial class NesPlayback : Control
{
    private readonly AspectRatioContainer _picture = new() { Ratio = 4f / 3 };
    private readonly TextureRect _video = new()
    {
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.Scale,
        TextureFilter = TextureFilterEnum.Nearest,
    };
    private readonly AudioStreamPlayer _speaker = new();
    private ImageTexture? _texture;
    private AudioStreamGeneratorPlayback? _audio;
    private NesSession? _game;
    private string _fileSha1 = string.Empty;
    private double _pendingTime;

    public event Action<string, string?>? Closed;

    public override void _Ready()
    {
        var background = new ColorRect { Color = Colors.Black };
        AddChild(background);
        background.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(_picture);
        _picture.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        _picture.AddChild(_video);
        AddChild(_speaker);

        var hint = new Label { Text = "SELECT + START   BACK TO LIBRARY" };
        AddChild(hint);
        hint.SetAnchorsAndOffsetsPreset(LayoutPreset.BottomWide);
        hint.HorizontalAlignment = HorizontalAlignment.Center;
    }

    public void Open(NesSession game, string fileSha1)
    {
        _game = game;
        _fileSha1 = fileSha1;
        _pendingTime = 0;
        _speaker.Stream = new AudioStreamGenerator
        {
            MixRateMode = AudioStreamGenerator.AudioStreamGeneratorMixRate.Custom,
            MixRate = (float)game.SampleRate,
            BufferLength = 0.12f,
        };
        _speaker.Play();
        _audio = _speaker.GetStreamPlayback() as AudioStreamGeneratorPlayback;
        Show();
    }

    public override void _Process(double delta)
    {
        if (_game is not { } game)
            return;

        double frameTime = 1 / game.FramesPerSecond;
        _pendingTime = Math.Min(_pendingTime + delta, frameTime * 4);
        var controllers = Input.GetConnectedJoypads();
        var player1 = ReadButtons(controllers.Count > 0 ? controllers[0] : -1, keyboard: true);
        var player2 = controllers.Count > 1 ? ReadButtons(controllers[1], keyboard: false) : NesButtons.None;
        try
        {
            NesFrame frame = default;
            while (_pendingTime >= frameTime)
            {
                _pendingTime -= frameTime;
                frame = game.Step(player1, player2);
                PlayAudio(frame.StereoPcm.Span);
                if (game.ShutdownRequested)
                {
                    Close();
                    return;
                }
            }
            if (!frame.Rgba.IsEmpty)
            {
                _picture.Ratio = game.AspectRatio > 0 ? game.AspectRatio : (float)frame.Width / frame.Height;
                using var image = Image.CreateFromData(frame.Width, frame.Height, false, Image.Format.Rgba8, frame.Rgba.ToArray());
                if (_texture is null || _texture.GetWidth() != frame.Width || _texture.GetHeight() != frame.Height)
                {
                    _texture = ImageTexture.CreateFromImage(image);
                    _video.Texture = _texture;
                }
                else
                    _texture.Update(image);
            }
        }
        catch (Exception error) when (error is IOException or InvalidDataException or
            UnauthorizedAccessException or InvalidOperationException)
        {
            GD.PushWarning(error.ToString());
            Close("Playback stopped.");
        }
    }

    private void PlayAudio(ReadOnlySpan<short> samples)
    {
        if (_audio is not { } audio)
            return;
        int frames = Math.Min(samples.Length / 2, audio.GetFramesAvailable());
        for (int index = 0; index < frames; index++)
            audio.PushFrame(new Vector2(samples[index * 2] / 32768f, samples[index * 2 + 1] / 32768f));
    }

    private static NesButtons ReadButtons(int controller, bool keyboard)
    {
        bool Pressed(JoyButton button, Key key) =>
            controller >= 0 && Input.IsJoyButtonPressed(controller, button) || keyboard && Input.IsPhysicalKeyPressed(key);

        float x = controller >= 0 ? Input.GetJoyAxis(controller, JoyAxis.LeftX) : 0;
        float y = controller >= 0 ? Input.GetJoyAxis(controller, JoyAxis.LeftY) : 0;
        NesButtons buttons = NesButtons.None;
        if (Pressed(JoyButton.A, Key.X)) buttons |= NesButtons.A;
        if (Pressed(JoyButton.X, Key.Z) || Pressed(JoyButton.B, Key.Z)) buttons |= NesButtons.B;
        if (Pressed(JoyButton.Start, Key.Enter)) buttons |= NesButtons.Start;
        if (Pressed(JoyButton.Back, Key.Shift)) buttons |= NesButtons.Select;
        if (Pressed(JoyButton.DpadUp, Key.Up) || y < -0.5f) buttons |= NesButtons.Up;
        if (Pressed(JoyButton.DpadDown, Key.Down) || y > 0.5f) buttons |= NesButtons.Down;
        if (Pressed(JoyButton.DpadLeft, Key.Left) || x < -0.5f) buttons |= NesButtons.Left;
        if (Pressed(JoyButton.DpadRight, Key.Right) || x > 0.5f) buttons |= NesButtons.Right;
        return buttons;
    }

    public void Close(string? error = null)
    {
        if (!Stop())
            error = "Could not write the game's battery save.";
        Hide();
        Closed?.Invoke(_fileSha1, error);
    }

    private bool Stop()
    {
        var game = _game;
        _game = null;
        _speaker.Stop();
        _audio = null;
        _video.Texture = null;
        _texture = null;
        try
        {
            game?.Dispose();
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            GD.PushWarning(error.ToString());
            return false;
        }
    }

    public override void _ExitTree() => Stop();
}
