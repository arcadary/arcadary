using Godot;

namespace Arcadary.Client;

public partial class LibraryScreen
{
    private const ulong CompressionIdleMilliseconds = 1500;
    private ulong _compressionAfter;
    private bool _compressionPending;
    private CancellationTokenSource? _compressionPass;

    private void ReadAutoCompressionPreference()
    {
        try
        {
            var progress = _core.GetGameCompressionStatus();
            SetAutoCompressionPending(_core.CanCompressGameFiles && progress.Enabled && !progress.Complete);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            GD.PushWarning(error.Message);
        }
    }

    private void SetAutoCompressionPending(bool enabled)
    {
        _compressionPending = enabled;
        PauseAutoCompression();
    }

    private void ObserveCompressionInput(InputEvent input)
    {
        if (!_compressionPending)
            return;
        if (input is InputEventKey { Pressed: true } or InputEventJoypadButton { Pressed: true } or
            InputEventMouseButton { Pressed: true } or InputEventJoypadMotion { AxisValue: > 0.45f or < -0.45f } ||
            input is InputEventMouseMotion motion && motion.Relative.LengthSquared() > 4)
            PauseAutoCompression();
    }

    private void PauseAutoCompression()
    {
        _compressionAfter = Time.GetTicksMsec() + CompressionIdleMilliseconds;
        _compressionPass?.Cancel();
    }

    private void UpdateAutoCompression()
    {
        if (!_compressionPending)
            return;
        if (_libraryUnavailable || _playback.Visible || _gamePage.Visible || _add.Visible || _catalogPrompt.Visible || _pairingPrompt.Visible)
        {
            PauseAutoCompression();
            return;
        }
        if (_compressionPass is null && Time.GetTicksMsec() >= _compressionAfter)
            _ = RunAutoCompressionAsync();
    }

    private async Task RunAutoCompressionAsync()
    {
        using var pass = new CancellationTokenSource();
        _compressionPass = pass;
        try
        {
            bool complete = await Task.Run(() => _core.ContinueGameCompression(pass.Token));
            if (!pass.IsCancellationRequested)
                _compressionPending = !complete;
        }
        catch (OperationCanceledException) when (pass.IsCancellationRequested) { }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            if (!pass.IsCancellationRequested)
            {
                GD.PushWarning(error.Message);
                _compressionPending = false;
                _settings.CompressionPassFailed();
            }
        }
        finally
        {
            _compressionPass = null;
            _compressionAfter = Time.GetTicksMsec() + CompressionIdleMilliseconds;
        }
    }
}
