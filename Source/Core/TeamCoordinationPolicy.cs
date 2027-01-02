using System;

namespace LivingTarkov.Core;

// Fictional role-playing teamwork: communication, shared ordinary goals,
// and recovery after group disruption. Not an operational combat model.
public static class TeamCoordinationPolicy
{
    public static bool DeferOptionalGroupGoal(bool rosterVerified, bool stateKnown, bool recentChange,
        float trust, float fatigue, float stress) => rosterVerified && stateKnown &&
        float.IsFinite(trust) && float.IsFinite(fatigue) && float.IsFinite(stress) &&
        (recentChange || fatigue >= .85f || (trust <= .25f && stress >= .55f));

    public static bool MayReply(bool quiet, bool known, float trust, float fatigue, float stress, int roll)
    {
        if (!quiet || !known || !float.IsFinite(trust) || !float.IsFinite(fatigue) || !float.IsFinite(stress) ||
            fatigue >= .85f || stress >= .8f || roll < 0 || roll >= 100) return false;
        int chance = (int)Math.Clamp(65 + 25 * Math.Clamp(trust, 0, 1) -
            15 * Math.Clamp(fatigue, 0, 1) - 15 * Math.Clamp(stress, 0, 1), 35, 90);
        return roll < chance;
    }
}
