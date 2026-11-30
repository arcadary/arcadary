using Godot;

namespace Arcadary.Client;

internal static class StereoAudio
{
    internal static void PushFrames(AudioStreamGeneratorPlayback playback, ReadOnlySpan<short> samples)
    {
        int frames = samples.Length / 2;
        for (int index = 0; index < frames; index++)
            playback.PushFrame(new Vector2(samples[2 * index] / 32768f, samples[2 * index + 1] / 32768f));
    }
}
