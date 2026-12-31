namespace LivingTarkov.Core;
// Native objective searches have their own bounded cooldown. This budget
// controls only the optional local navigation search, never ordinary SPT AI.
internal static class GoalSchedule
{
    public static bool RouteReady(double now, double nextAmbient, double nextCover, double lastCover, bool lowImpact)
    {
        return now >= nextAmbient && now >= nextCover && now - lastCover >= (lowImpact ? 5 : 3);
    }

    public static double RouteRetryDelay(bool lowImpact) => lowImpact ? 12 : 8;
}

// Counts only the existing decision branches; no extra native calls or
// per-frame log events. Summary formatting occurs once at raid close.
internal enum GoalGate
{
    Entered,
    SafetyUnavailable,
    NativeMoving,
    LocalCooldown,
    NativeRequestOrMover,
    RecentPressure,
    NativeActivity,
    HoldReview,
    FormationOrUnknownDecision,
    QuietDwell,
    GroupWait,
    GroupBusy,
    GroupRotation,
    ObjectiveInvoked,
    GoalsDisabled,
    ObjectivePending,
    RouteBudget,
    ObjectivePrecheck,
    ObjectiveNativeBusy,
    ObjectiveNoLookup,
    Count
}

internal sealed class GoalGateCounts
{
    private readonly int[] _counts = new int[(int)GoalGate.Count];
    public void Add(GoalGate gate)
    {
        int index = (int)gate;
        if (_counts[index] < int.MaxValue)
            _counts[index]++;
    }

    public int this[GoalGate gate] => _counts[(int)gate];
    public void Clear() => System.Array.Clear(_counts);
    public string Summary()
    {
        var fields = new string[_counts.Length];
        for (int i = 0; i < _counts.Length; i++)
            fields[i] = $"{(GoalGate)i}={_counts[i]}";
        return string.Join("; ", fields);
    }
}

// Diagnostic classifications are orthogonal to GoalGate. They explain a
// rejected opportunity without changing the existing decision or retry time.
internal enum QuietProbeKind
{
    NativeMoving,
    NativePathOnly,
    DocumentedDormantPath,
    CooldownBackoff,
    CooldownNextGoal,
    CooldownFreshIdleSample,
    CooldownFreshNonIdleSample,
    CooldownNoFreshSample,
    BusyLoot,
    BusyPatrol,
    BusyMoving,
    BusyAlert,
    BusyHealing,
    BusyExtract,
    BusyOther,
    DecisionUnknown,
    DecisionFollower,
    DecisionHold,
    DecisionOther,
    Count
}

internal sealed class QuietProbeCounts
{
    private readonly int[] _counts = new int[(int)QuietProbeKind.Count];
    public void Add(QuietProbeKind kind)
    {
        int index = (int)kind;
        if (_counts[index] < int.MaxValue)
            _counts[index]++;
    }

    public int this[QuietProbeKind kind] => _counts[(int)kind];
    public void Clear() => System.Array.Clear(_counts);
    public static QuietProbeKind CooldownSample(double now, double sampledAt, bool sampled, bool idle)
    {
        double age = now - sampledAt;
        if (!sampled || !double.IsFinite(age) || age < 0 || age > 1)
            return QuietProbeKind.CooldownNoFreshSample;
        return idle ? QuietProbeKind.CooldownFreshIdleSample : QuietProbeKind.CooldownFreshNonIdleSample;
    }

    public string Summary()
    {
        var fields = new string[_counts.Length];
        for (int i = 0; i < fields.Length; i++)
            fields[i] = $"{(QuietProbeKind)i}={_counts[i]}";
        return string.Join("; ", fields);
    }
}
