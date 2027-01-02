using System;

namespace LivingTarkov.Core;

[Flags]
public enum ReceiptEvidence
{
    None = 0, MaturePoll = 1, KnownSource = 2, SameSourceCue = 4,
    TimeMatched = 8, PositionMatched = 16, OpponentMismatch = 32,
    MatureService = 64, DiagnosticMatch = 128
}

public enum ReceiptEndReason
{
    PlayerNoActualPlayback, NotSampledInWindow, OpponentUnavailable,
    NoSameSourceCue, TimeMismatch, PositionMismatch, OtherGate
}

// Farthest observed gate; no identification of specific audible action
// is inferred, and no eligibility threshold is changed.
public static class SoundReceiptEvidence
{
    // A native callback may have stored a receipt later than the scheduler's
    // tick snapshot. Do not turn a future-to-this-sample receipt into expiry.
    public static bool AwaitTimestamp(double now, double at) =>
        double.IsFinite(now) && double.IsFinite(at) && at > 0 && now < at;

    public static bool TerminalVirtualMatch(bool responsesEnabled) => responsesEnabled;

    public static bool MatureServiceWithoutVirtualPoll(ReceiptEvidence flags) =>
        (flags & ReceiptEvidence.MatureService) != 0 && (flags & ReceiptEvidence.MaturePoll) == 0;

    public static ReceiptEndReason Classify(bool npc, ReceiptEvidence flags)
    {
        if (!npc) return ReceiptEndReason.PlayerNoActualPlayback;
        if ((flags & ReceiptEvidence.MaturePoll) == 0) return ReceiptEndReason.NotSampledInWindow;
        if ((flags & ReceiptEvidence.KnownSource) == 0) return ReceiptEndReason.OpponentUnavailable;
        if ((flags & ReceiptEvidence.SameSourceCue) == 0) return ReceiptEndReason.NoSameSourceCue;
        if ((flags & ReceiptEvidence.TimeMatched) == 0) return ReceiptEndReason.TimeMismatch;
        if ((flags & ReceiptEvidence.PositionMatched) == 0) return ReceiptEndReason.PositionMismatch;
        return ReceiptEndReason.OtherGate;
    }
}
