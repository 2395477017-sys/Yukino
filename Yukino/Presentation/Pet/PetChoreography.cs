namespace Yukino.Presentation.Pet;

public enum PetAction
{
    Idle, Greet, HeadPat, Surprise, Annoyed, DragLeft, DragRight, Land, Observe,
    Happy, Sleepy, Think, Done, Stopped, Failed, WalkLeft, WalkRight, Wake, Mutter,
    ReadBook, TeaBreak, FocusDone,
    Sigh, HairTuck, LookAway, TurnPage, Pondering, Dozing
}

public enum PetAnimation
{
    Idle, Thinking, Reading, Resting,
    Greet, HeadPat, Happy, Walk
}

public readonly record struct PetPose(PetAnimation Animation, int FrameIndex, double OffsetX = 0,
    double OffsetY = 0, double Angle = 0, double ScaleX = 1, double ScaleY = 1);

public readonly record struct PetFrameBlend(int CurrentFrame, int NextFrame, double Mix);

/// <summary>Maps pet actions onto the HD 8-frame sprite sequences without rubbery squash-and-stretch.
/// Time is in milliseconds, offsets are in DIPs, and transforms pivot at the center of the feet.</summary>
public static class PetChoreography
{
    public const int FrameCount = 8;

    public static PetPose PoseAt(PetAction action, double elapsedMs, double durationMs,
        int gazeSector = -1, int seed = 0)
    {
        double t = double.IsFinite(elapsedMs) ? Math.Max(0, elapsedMs) : 0;
        bool finite = double.IsFinite(durationMs);
        double end = finite ? Math.Max(0, durationMs) : double.PositiveInfinity;
        switch (action)
        {
            case PetAction.WalkLeft:
                return new(PetAnimation.Walk, LoopFrame(t, 165), ScaleX: -1);
            case PetAction.WalkRight:
                return new(PetAnimation.Walk, LoopFrame(t, 165), ScaleX: 1);
            case PetAction.DragLeft:
                return new(PetAnimation.Idle, CycleWithHold(t, 220, 3200), ScaleX: -1);
            case PetAction.DragRight:
                return new(PetAnimation.Idle, CycleWithHold(t, 220, 3200), ScaleX: 1);
            case PetAction.Greet:
            case PetAction.Wake:
                return new(PetAnimation.Greet, PlayOnceOrLoop(t, end, 250));
            case PetAction.HeadPat:
                return new(PetAnimation.HeadPat, PlayOnceOrLoop(t, end, 270));
            case PetAction.Happy:
                return new(PetAnimation.Happy, PlayOnceOrLoop(t, end, 260));
            case PetAction.ReadBook:
            case PetAction.TurnPage:
                return new(PetAnimation.Reading, CycleWithHold(t, 270, 3800));
            case PetAction.TeaBreak:
            case PetAction.Sleepy:
                return new(PetAnimation.Resting, CycleWithHold(t, 280, 3600));
            case PetAction.Dozing:
                return new(t < 2450 ? PetAnimation.Resting : PetAnimation.Idle, CycleWithHold(t, 280, 3600));
            case PetAction.FocusDone:
                return new(t < 900 ? PetAnimation.Reading : PetAnimation.Greet, PlayOnceOrLoop(t, end, 250));
            case PetAction.Think:
            case PetAction.Failed:
            case PetAction.Mutter:
            case PetAction.Sigh:
                return new(PetAnimation.Thinking, CycleWithHold(t, 260, 3200));
            case PetAction.Pondering:
                return new(t < 1750 ? PetAnimation.Thinking : PetAnimation.Idle, CycleWithHold(t, 260, 3200));
            case PetAction.Done:
                return new(PetAnimation.Happy, PlayOnceOrLoop(t, end, 260));
            case PetAction.Observe:
            case PetAction.HairTuck:
            case PetAction.LookAway:
            case PetAction.Surprise:
            case PetAction.Annoyed:
            case PetAction.Land:
            case PetAction.Stopped:
            default:
                return Idle(t);
        }
    }

    public static PetFrameBlend FrameBlendAt(double elapsedMs, double intervalMs = 170)
    {
        double safeInterval = Math.Max(40, intervalMs);
        double position = Math.Max(0, elapsedMs) / safeInterval;
        int current = (int)Math.Floor(position) % FrameCount;
        int next = (current + 1) % FrameCount;
        double fraction = position - Math.Floor(position);
        return new(current, next, Ease(fraction));
    }

    public static double FrameIntervalFor(PetAction action, double elapsedMs) => action switch
    {
        PetAction.WalkLeft or PetAction.WalkRight => 165,
        PetAction.DragLeft or PetAction.DragRight => 220,
        PetAction.Greet or PetAction.Wake => 250,
        PetAction.HeadPat => 270,
        PetAction.Happy => 260,
        PetAction.ReadBook or PetAction.TurnPage => 270,
        PetAction.Sleepy or PetAction.TeaBreak => 280,
        PetAction.Dozing => 280,
        _ => 220
    };

    private static PetPose Idle(double t) =>
        new(PetAnimation.Idle, CycleWithHold(t, 220, 3200));

    private static int LoopFrame(double elapsedMs, double intervalMs) =>
        (int)(Math.Max(0, elapsedMs) / intervalMs) % FrameCount;

    /// <summary>Plays the 8-frame action smoothly once, then holds peacefully on frame 0 for holdMs before repeating.</summary>
    private static int CycleWithHold(double elapsedMs, double frameIntervalMs, double holdMs)
    {
        double activeMs = frameIntervalMs * FrameCount;
        double cycleMs = activeMs + Math.Max(0, holdMs);
        double pos = Math.Max(0, elapsedMs) % cycleMs;
        if (pos >= activeMs) return 0;
        return Math.Clamp((int)(pos / frameIntervalMs), 0, FrameCount - 1);
    }
    private static int PlayOnceOrLoop(double elapsedMs, double durationMs, double intervalMs)
    {
        if (double.IsFinite(durationMs) && durationMs > 0)
        {
            double scaled = Math.Clamp(elapsedMs / durationMs, 0, .9999) * FrameCount;
            return Math.Clamp((int)Math.Floor(scaled), 0, FrameCount - 1);
        }
        return LoopFrame(elapsedMs, intervalMs);
    }

    private static double Ease(double value)
    {
        double x = Math.Clamp(value, 0, 1);
        return x * x * (3 - 2 * x);
    }
}
