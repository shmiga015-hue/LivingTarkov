#nullable enable
using System;

namespace LivingTarkov.Core;

// Fictional SPT sound semantics; no real-world acoustic or combat model.
public enum GameSoundKind { None, Medical, Reload }
public enum SoundAttention { None, Curious, Cautious, Brief }
public enum SoundChoice { Observe, ResumeNative }


public static class GameSoundPolicy
{
    // Classify explicit audio event/clip names, never the player's hidden
    // hands-controller operation. Generic gear/footstep noise is not a match.
    public static GameSoundKind Classify(string? name)
    {
        if (string.IsNullOrEmpty(name) || name.Length > 128) return GameSoundKind.None;
        bool medical = Contains(name, "bandage") || Contains(name, "medkit") ||
            Contains(name, "healing") || Contains(name, "heal_") || Contains(name, "syringe") ||
            Contains(name, "med_use") || Contains(name, "meduse") || Contains(name, "firstaid") ||
            Contains(name, "first_aid") || Contains(name, "injector") || Contains(name, "morphine") ||
            Contains(name, "salewa") || Contains(name, "ifak") || Contains(name, "afak") ||
            Contains(name, "surgery") || Contains(name, "tourniquet") || Contains(name, "painkiller");
        bool reload = Contains(name, "reload") || Contains(name, "mag_in") ||
            Contains(name, "mag_out") || Contains(name, "magin") || Contains(name, "magout") ||
            Contains(name, "magazine_insert") || Contains(name, "magazine_remove") ||
            Contains(name, "magazinein") || Contains(name, "magazineout");
        return medical == reload ? GameSoundKind.None : medical ? GameSoundKind.Medical : GameSoundKind.Reload;
    }

    private static bool Contains(string value, string token) =>
        value.Contains(token, StringComparison.OrdinalIgnoreCase);

    public static bool Recent(double now, double at, double seconds) =>
        double.IsFinite(now) && double.IsFinite(at) && double.IsFinite(seconds) &&
        at > 0 && seconds > 0 && now >= at && now - at <= seconds;

    public static bool MatchesNativeReceipt(double playedAt, double heardAt, float squaredSeparation) =>
        double.IsFinite(playedAt) && double.IsFinite(heardAt) && playedAt > 0 && heardAt > 0 &&
        Math.Abs(playedAt - heardAt) <= .65 && float.IsFinite(squaredSeparation) &&
        squaredSeparation >= 0 && squaredSeparation <= 2.25f;

    // A receipt belongs to exactly one character in the simulated raid.
    public static bool SameSource(string? cue, bool cueNpc, string? receipt, bool receiptNpc, string? listener) =>
        !string.IsNullOrEmpty(cue) && !string.IsNullOrEmpty(receipt) &&
        !string.IsNullOrEmpty(listener) && cueNpc == receiptNpc &&
        string.Equals(cue, receipt, StringComparison.Ordinal) &&
        !string.Equals(cue, listener, StringComparison.Ordinal);

    public static bool IsKnownOpponent(string? source, string? currentEnemy) =>
        !string.IsNullOrEmpty(source) && string.Equals(source, currentEnemy, StringComparison.Ordinal);

    // Variable virtual NPC decisions, never a guaranteed response to a cue.
    // The adapter still owns all native busy/identity/safety checks.
    public static SoundChoice ChooseResponse(float curiosity, float caution, float fatigue, int roll)
    {
        if (!float.IsFinite(curiosity) || !float.IsFinite(caution) || !float.IsFinite(fatigue) ||
            roll < 0 || roll >= 100 || fatigue >= .8f || caution >= .75f)
            return SoundChoice.Observe;
        int chance = (int)Math.Clamp(20 + 40 * Math.Clamp(curiosity, 0, 1) -
            20 * Math.Clamp(caution, 0, 1) - 15 * Math.Clamp(fatigue, 0, 1), 10, 55);
        return roll < chance ? SoundChoice.ResumeNative : SoundChoice.Observe;
    }

    public static bool MayReleaseOwnHold(bool verifiedOpponent, bool confirmedOwnHold,
        bool isolatedNpc, bool stationaryAndFree, bool healthy, bool nativeReady, bool budgetAvailable) =>
        verifiedOpponent && confirmedOwnHold && isolatedNpc && stationaryAndFree && healthy && nativeReady && budgetAvailable;

    public static bool AcceptAlternativePlayback(bool verifiedSource, bool nativePlayingOrScheduled,
        bool exactClipIfRequired, float squaredDistance, float volume) =>
        verifiedSource && nativePlayingOrScheduled && exactClipIfRequired &&
        float.IsFinite(squaredDistance) && squaredDistance >= 0 && squaredDistance <= 4 &&
        float.IsFinite(volume) && volume > 0;

    // Supplemental native hearing query uses only a genuine spatial audio
    // request. This conservative game-unit cap is not a real-world model.
    public static float ProbeRadius(int rolloff, float volume, float spatialBlend) =>
        rolloff > 0 && float.IsFinite(volume) && volume > 0 &&
        float.IsFinite(spatialBlend) && spatialBlend >= .5f && spatialBlend <= 1f
        ? Math.Min(8, rolloff) * Math.Clamp(volume, 0f, 1f) : 0f;

    public static SoundAttention Attention(float curiosity, float caution, float fatigue)
    {
        if (!float.IsFinite(curiosity) || !float.IsFinite(caution) || !float.IsFinite(fatigue))
            return SoundAttention.None;
        if (fatigue >= .8f) return SoundAttention.Brief;
        if (caution >= .65f) return SoundAttention.Cautious;
        return curiosity >= .55f ? SoundAttention.Curious : SoundAttention.Brief;
    }

    public static double AttentionSeconds(SoundAttention attention) => attention switch
    {
        SoundAttention.Curious => 5,
        SoundAttention.Cautious => 7,
        SoundAttention.Brief => 2.5,
        _ => 0
    };

    // Existing ambient group chatter is varied, not compulsory, and uses
    // independent profile traits. Native talk still owns speech playback.
    public static double ReplyDelay(uint seed, float trust)
    {
        if (!float.IsFinite(trust)) return 3;
        return Math.Clamp(1.7 + (seed % 7) * .23 + (1 - Math.Clamp(trust, 0f, 1f)) * .8, 1.7, 4);
    }

    public static double PeerScore(float trust, float squaredDistance)
    {
        if (!float.IsFinite(trust) || !float.IsFinite(squaredDistance) ||
            squaredDistance < 0 || squaredDistance > 144) return double.NegativeInfinity;
        return Math.Clamp(trust, 0, 1) - squaredDistance / 288.0;
    }
}
