using IW4.Desktop.Audio;

namespace IW4.Radiant.Desktop.Audio;

/// <summary>One selected alias within a cue, including its phase while outside the voice budget.</summary>
internal sealed class SoundPreviewPart(PreparedSelection selection, double elapsed)
{
    internal PreparedSelection Selection => selection;
    internal double ReadyAt { get; } = elapsed + Math.Max(0, selection.Variant.Alias.StartDelay) / 1000.0;
    internal bool WaitingForDelay = selection.Variant.Alias.StartDelay > 0;
    internal PreviewVoice? Player;
    internal float Gain;
    internal bool RangeChecked;
    internal bool Completed;
    internal double? StartedAt;

    internal int StartFrame(double now)
    {
        if (StartedAt is not { } start) return selection.StartFrame;
        int length = selection.Variant.Sound.FrameCount;
        long advanced = (long)((now - start) * PreparedSound.SampleRate * selection.Profile.Pitch);
        return (int)((selection.StartFrame + advanced) % length);
    }
}
