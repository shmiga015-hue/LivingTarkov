using System;

namespace LivingTarkov.Core;

// Original fictional game perception cue, not real rendered audio. Source
// action alone cannot inform another NPC; actual positive native hearing of
// that same already-known game character is mandatory.
public static class VirtualCuePolicy
{
    public static bool MayEmit(bool sourceVerified, bool virtualized, bool newOwnAction, GameSoundKind kind) =>
        sourceVerified && virtualized && newOwnAction && kind != GameSoundKind.None;

    public static bool ReceiptMature(double now, double heardAt) =>
        double.IsFinite(now) && double.IsFinite(heardAt) && heardAt > 0 &&
        now - heardAt >= .7 && now - heardAt <= 2;

    public static bool MayMatch(bool knownOpponent, bool nativeHeard, string? cueSource, string? receiptSource,
        string? listener, double cueAt, double heardAt, float squaredDistance) => knownOpponent && nativeHeard &&
        GameSoundPolicy.SameSource(cueSource, true, receiptSource, true, listener) &&
        double.IsFinite(cueAt) && double.IsFinite(heardAt) && cueAt > 0 && heardAt > 0 &&
        Math.Abs(cueAt - heardAt) <= 1.2 && float.IsFinite(squaredDistance) && squaredDistance >= 0 && squaredDistance <= 4;
}
