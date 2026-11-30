namespace Arcadary.Core;

internal static class WebmTime
{
    internal const int SampleRate = 48000;
    private const long NanosecondsPerSecond = 1_000_000_000;

    internal static double SecondsFromFrames(long frames) => frames / (double)SampleRate;
    internal static double SecondsFromNanoseconds(double nanoseconds) => nanoseconds / NanosecondsPerSecond;

    internal static long FramesFromSeconds(double seconds)
    {
        if (double.IsNaN(seconds))
            throw new ArgumentOutOfRangeException(nameof(seconds));
        double frames = Math.Round(seconds * SampleRate);
        return frames >= long.MaxValue ? long.MaxValue : (long)Math.Max(0, frames);
    }

    internal static long FramesFromNanoseconds(long nanoseconds) =>
        (long)Math.Round(SecondsFromNanoseconds(nanoseconds) * SampleRate);

    internal static long NanosecondsFromFrames(long frames) =>
        frames >= FramesFromNanoseconds(long.MaxValue) ? long.MaxValue :
        frames / SampleRate * NanosecondsPerSecond + frames % SampleRate * NanosecondsPerSecond / SampleRate;
}
