using System;

namespace LivingTarkov.Core;

// Fictional role-playing state, not a medical or physiological simulation.
// Stored inside the existing, bounded, raid-local NPC record. It never writes
// game health, movement speed, weapon statistics or native decisions.
internal enum HumanEvent
{
    None,
    Concern,
    Uncertainty,
    Injury,
    Quiet,
    LeaderChanged,
    GroupChanged,
    RouteFailed,
    RouteArrived,
    GameNoise
}

internal struct HumanState
{
    public float Stress;
    public float Fatigue;
    public float Confidence;
    public float Trust;
    public float BaselineConfidence;
    public float Sensitivity;
    public float Adrenaline;
    public float Fear;
    public float PainShock;
    public float Morale;
    public float Curiosity;
    public float Habituation;
    public float BaselineCuriosity;
    public float Recovery;
    public float BaselineMorale;
    public bool Panic;
    public double LastSample;
    public double LastEventAt;
    public HumanEvent LastEvent;
    public int Leader;
    public int Group;
    public int GroupSize;
    public bool Initialized;
    public bool WasConcerned;
    public bool WasUncertain;
    public bool WasWounded;
    public int Samples;
    public int Events;

    public static float Clamp(float x) => Math.Clamp(x, 0f, 1f);

    private static float Toward(float value, float target, float step)
    {
        return value < target ? Math.Min(target, value + step) : Math.Max(target, value - step);
    }

    private static float Trait(uint seed, int shift)
    {
        return ((seed >> shift) & 255) / 255f;
    }

    public void Init(uint seed, double now)
    {
        this = default;
        if (!double.IsFinite(now))
            return;

        Initialized = true;
        LastSample = now;
        Leader = Group = -1;
        BaselineConfidence = Confidence = .35f + (seed % 41) * .01f;
        Sensitivity = .8f + ((seed >> 8) % 41) * .01f;
        // Independent, repeatable profile variation, without modifying existing
        // personality policies or consuming RNG from the navigation scheduler.
        uint temperamentSeed = unchecked(seed * 2654435761u + 2246822519u);
        BaselineCuriosity = .25f + Trait(temperamentSeed, 0) * .50f;
        BaselineMorale = .40f + Trait(temperamentSeed, 8) * .30f;
        Recovery = .80f + Trait(temperamentSeed, 16) * .40f;
        Curiosity = BaselineCuriosity;
        Morale = BaselineMorale;
        Trust = .45f;
        Stress = .12f;
        Fatigue = .08f;
        Fear = .05f;
    }

    public void Note(HumanEvent e, double now)
    {
        if (e == HumanEvent.None || !double.IsFinite(now) || now < LastSample)
            return;

        LastEvent = e;
        LastEventAt = now;
        Events++;
        if (e == HumanEvent.RouteArrived)
            Curiosity = Clamp(Curiosity - .12f);
        else if (e == HumanEvent.RouteFailed)
            Curiosity = Clamp(Curiosity - .08f);
    }

    // Only the existing coarse observation is consumed. Missing health is not
    // treated as a new wound or recovery; the injury edge waits for valid data.
    public bool Update(double now, bool concern, bool uncertain, bool wounded,
        bool moving, bool resting, int group, int leader, int size, bool healthKnown = true)
    {
        if (!Initialized || !double.IsFinite(now) || now < LastSample)
            return false;

        float dt = (float)Math.Min(18, now - LastSample);
        if (dt < .5f)
            return false;

        LastSample = now;
        Samples++;
        bool injured = healthKnown && wounded;
        bool injuryOnset = injured && !WasWounded;
        bool pressureOnset = concern && !WasConcerned;
        bool stressExposure = concern || uncertain || injured;
        bool safe = !concern && !uncertain && !injured && healthKnown;
        bool groupChange = Group >= 0 && group != Group;
        bool leaderChange = Group == group && Leader >= 0 && leader >= 0 && leader != Leader;
        bool memberChange = Group == group && GroupSize > 0 && size > 0 && size < GroupSize;
        bool groupDisruption = groupChange || leaderChange || memberChange;

        // A short-lived excitement pulse; a continuing signal never repeatedly
        // retriggers the pulse. No real movement or combat multiplier.
        Adrenaline = Toward(Adrenaline, 0f, dt * .026f * Recovery);
        if (pressureOnset)
            Adrenaline = Math.Max(Adrenaline, .60f * Sensitivity);
        if (injuryOnset)
            Adrenaline = Math.Max(Adrenaline, .82f);
        Adrenaline = Clamp(Adrenaline);

        // Habituation is limited, decays in quiet periods, and never erases fear
        // or injury. Treat only observations already known to the game as input.
        Habituation = Toward(Habituation,
            concern && !injured ? .65f : 0f,
            dt * (concern && !injured ? .0035f : .0018f));

        // A stylized shock state from a newly observed serious wound, not a
        // diagnosis or a measured pain signal. Repeated samples do not re-trigger.
        PainShock = Toward(PainShock, injured ? .30f : 0f,
            dt * (healthKnown ? .014f : .006f) * Recovery);
        if (injuryOnset)
            PainShock = Math.Max(PainShock, .85f);

        float sensitivity = Sensitivity * (1f - .35f * Habituation);
        Stress = Clamp(Stress + dt * (injured ? .021f * Sensitivity
            : concern ? .016f * sensitivity
            : uncertain ? .008f * sensitivity : -.009f * Recovery));
        Fatigue = Clamp(Fatigue + dt * (resting ? -.010f * Recovery
            : moving ? .004f + .002f * Adrenaline
            : stressExposure ? .003f : -.002f * Recovery));
        Confidence = Clamp(Confidence + dt * (injured ? -.009f
            : concern ? -.003f
            : (BaselineConfidence - Confidence) * .03f));

        if (groupDisruption)
        {
            Trust = Clamp(Trust - .22f);
            Stress = Clamp(Stress + .14f);
            Morale = Clamp(Morale - .24f);
            Note(leaderChange ? HumanEvent.LeaderChanged : HumanEvent.GroupChanged, now);
        }
        else if (group >= 0 && size > 1 && safe)
        {
            Trust = Clamp(Trust + dt * .005f);
        }

        // Morale responds to group events and individual state, rather than
        // assuming an unknown group member has died.
        float moraleTarget = Clamp(BaselineMorale + (Trust - .45f) * .35f
            - Stress * .26f - PainShock * .25f - Fatigue * .12f);
        Morale = Toward(Morale, moraleTarget, dt * (stressExposure ? .008f : .006f));

        float fearTarget = Clamp(.06f + (concern ? .50f * sensitivity : uncertain ? .24f * sensitivity : 0f)
            + Stress * .30f + PainShock * .32f - Morale * .14f);
        Fear = Toward(Fear, fearTarget, dt * (stressExposure ? .033f : .019f * Recovery));
        // Hysteresis prevents alternating panic/calm every sample. Panic only
        // affects extra peaceful preferences, never native AI actions.
        if (!Panic && Fear >= .78f && (Stress >= .68f || PainShock >= .65f))
            Panic = true;
        else if (Panic && Fear < .44f && PainShock < .45f)
            Panic = false;

        float curiosityTarget = Clamp(BaselineCuriosity + (safe && resting ? .23f : 0f)
            - Fear * .40f - Fatigue * .25f - PainShock * .25f + (Morale - .5f) * .15f);
        Curiosity = Toward(Curiosity, curiosityTarget, dt * (stressExposure ? .018f : .009f));

        if (injuryOnset)
            Note(HumanEvent.Injury, now);
        else if (pressureOnset)
            Note(HumanEvent.Concern, now);
        else if (uncertain && !WasUncertain)
            Note(HumanEvent.Uncertainty, now);
        else if (!concern && WasConcerned)
            Note(HumanEvent.Quiet, now);

        WasConcerned = concern;
        WasUncertain = uncertain;
        if (healthKnown)
            WasWounded = wounded;

        Group = group;
        Leader = leader;
        GroupSize = size;
        return true;
    }

    // Bounded weights applied only after the existing quiet/native-task guards.
    // Curiosity and the remaining excitement pulse can offset some ordinary
    // rest preference, but can never override injury or native activity.
    public int RestBias => (int)Math.Clamp(Stress * 12 + Fatigue * 20 + Fear * 9
        + PainShock * 12 + (Panic ? 10 : 0) + (1f - Morale) * 6
        + (1f - Confidence) * 4 - Curiosity * 10 - Adrenaline * 5, 0, 45);

    public int ExplorePenalty => (int)Math.Clamp(Stress * 12 + Fatigue * 10 + Fear * 10
        + PainShock * 12 + (Panic ? 10 : 0) - Curiosity * 20 - Morale * 5
        - Adrenaline * 4, -18, 38);

    public int LootPenalty => (int)Math.Clamp(Stress * 14 + Fatigue * 14 + Fear * 8
        + PainShock * 10 + (Panic ? 8 : 0), 0, 38);

    public bool CanChat => !Panic && Stress < .82f && Fear < .75f && PainShock < .65f;
    public bool SocialReady => Initialized && CanChat && Trust > .18f;

    public string Mood => Panic ? "panicked" : PainShock > .65f ? "shaken"
        : Fear > .65f ? "afraid" : Fatigue > .65f ? "tired"
        : Adrenaline > .50f ? "excited" : Stress > .38f ? "uneasy"
        : Curiosity > .65f ? "curious" : "calm";

    public bool RecentRouteFailure(double now) =>
        LastEvent == HumanEvent.RouteFailed && now >= LastEventAt && now - LastEventAt <= 90;

    public string Recent(double now) =>
        now >= LastEventAt && now - LastEventAt <= 90 ? LastEvent.ToString() : HumanEvent.None.ToString();
}

// Fixed-size aggregate, populated only if the existing raid summary is enabled.
// Counters are samples, not unique NPCs or verified observed animations.
internal struct PsychophysiologySummary
{
    public int Samples;
    public int AdrenalineHigh;
    public int FearHigh;
    public int PanicSamples;
    public int PanicStarts;
    public int PanicEnds;
    public int StressHigh;
    public int FatigueHigh;
    public int ShockHigh;
    public int LowMorale;
    public int HighCuriosity;
    public int Habituated;
    public int UnknownHealth;
    public float MinSensitivity;
    public float MaxSensitivity;
    public float MinCuriosityTrait;
    public float MaxCuriosityTrait;

    public void Add(in HumanState state, bool wasPanicked, bool healthKnown)
    {
        if (Samples == 0)
        {
            MinSensitivity = MaxSensitivity = state.Sensitivity;
            MinCuriosityTrait = MaxCuriosityTrait = state.BaselineCuriosity;
        }
        else
        {
            MinSensitivity = Math.Min(MinSensitivity, state.Sensitivity);
            MaxSensitivity = Math.Max(MaxSensitivity, state.Sensitivity);
            MinCuriosityTrait = Math.Min(MinCuriosityTrait, state.BaselineCuriosity);
            MaxCuriosityTrait = Math.Max(MaxCuriosityTrait, state.BaselineCuriosity);
        }

        Samples++;
        if (state.Adrenaline >= .50f)
            AdrenalineHigh++;
        if (state.Fear >= .65f)
            FearHigh++;
        if (state.Panic)
            PanicSamples++;
        if (!wasPanicked && state.Panic)
            PanicStarts++;
        if (wasPanicked && !state.Panic)
            PanicEnds++;
        if (state.Stress >= .70f)
            StressHigh++;
        if (state.Fatigue >= .65f)
            FatigueHigh++;
        if (state.PainShock >= .65f)
            ShockHigh++;
        if (state.Morale <= .30f)
            LowMorale++;
        if (state.Curiosity >= .65f)
            HighCuriosity++;
        if (state.Habituation >= .35f)
            Habituated++;
        if (!healthKnown)
            UnknownHealth++;
    }

    public string Summary() => FormattableString.Invariant(
        $"samples={Samples}; adrenaline>=0.50={AdrenalineHigh}; fear>=0.65={FearHigh}; panic={PanicSamples}; panic starts={PanicStarts}; panic ends={PanicEnds}; stress>=0.70={StressHigh}; fatigue>=0.65={FatigueHigh}; shock>=0.65={ShockHigh}; morale<=0.30={LowMorale}; curiosity>=0.65={HighCuriosity}; habituation>=0.35={Habituated}; unknown health={UnknownHealth}; temperament sensitivity={MinSensitivity:F2}..{MaxSensitivity:F2}; baseline curiosity={MinCuriosityTrait:F2}..{MaxCuriosityTrait:F2}");
}
