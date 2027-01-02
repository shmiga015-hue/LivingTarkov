#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using BepInEx.Logging;
using BepInEx.Configuration;
using EFT;
using UnityEngine;
using Il2CppInterop.Runtime;
using BotCurrentTactic = global::BotsGroup.BotCurrentTactic;

namespace LivingTarkov.Core;
// Read-only native NPC and activity observations.
public static partial class TacticalIntegration
{

    private static bool Ordinary(BotOwner bot) => OrdinaryRole(bot.Role);
    private static bool TryNativeDecision(BotOwner bot, out BotLogicDecision decision)
    {
        decision = default;
        if (_decisionSensorFailed)
            return false;
        try
        {
            var brain = bot.Brain;
            if (brain == null)
                return false;
            var last = brain.LastDecision;
            if (!last.HasValue)
                return false;
            decision = last.Value;
            return true;
        }
        catch
        {
            _decisionSensorFailed = true;
            _nativeDecisionFallback++;
            return false; // fail closed: keep native cached-task guard
        }
    }

    private static bool QuietDecision(BotLogicDecision decision) => decision == BotLogicDecision.peaceful || decision == BotLogicDecision.peaceLook || decision == BotLogicDecision.simplePatrol || decision == BotLogicDecision.alternativePatrol || decision == BotLogicDecision.followerPatrol || decision == BotLogicDecision.holdPosition;
    private static void ClearPeaceQuiet(BotState? state)
    {
        if (state == null)
            return;
        state.PeaceQuietSince = state.PeaceQuietLast = 0;
    }

    private static bool PeaceDecision(BotLogicDecision decision) => decision == BotLogicDecision.peaceful || decision == BotLogicDecision.peaceLook || decision == BotLogicDecision.simplePatrol || decision == BotLogicDecision.alternativePatrol || decision == BotLogicDecision.followerPatrol;
    // Inactive patrol is not itself proof of idleness. Require a known
    // peaceful decision and unchanged position/path during repeated samples.
    private static bool ObservePeaceQuiet(BotOwner bot, BotMover mover, BotState state, BotLogicDecision decision, double now, bool sample, bool inactive)
    {
        Vector3 position = bot.Position;
        double stamp = mover.LastPathSetTime;
        if (!Finite(position) || !double.IsFinite(stamp))
        {
            ClearPeaceQuiet(state);
            return false;
        }

        if (state.PeaceQuietSince == 0 || now - state.PeaceQuietLast > (LowImpact ? 25 : 18)
            || (state.PeaceQuietDecision != decision && !(PeaceDecision(state.PeaceQuietDecision) && PeaceDecision(decision)))
            || Math.Abs(stamp - state.PeaceQuietStamp) > 0.001 || (position - state.PeaceQuietPosition).sqrMagnitude > 0.25f)
        {
            state.PeaceQuietSince = now;
            state.PeaceQuietPosition = position;
            state.PeaceQuietStamp = stamp;
            state.PeaceQuietDecision = decision;
        }

        state.PeaceQuietLast = now;
        if (sample && inactive)
            _peaceSamples++;
        bool ready = now - state.PeaceQuietSince >= (decision == BotLogicDecision.holdPosition ? 30 : 18);
        if (ready && sample && inactive)
            _peaceEligible++;
        return ready;
    }

    private static void ClearClusterQuiet(BotState? state)
    {
        if (state == null)
            return;
        state.ClusterQuietSince = state.ClusterQuietLast = 0;
        state.ClusterEligible = false;
        state.ClusterCompletedSnapshot = false;
    }

    private static void ClearDormantPath(BotState state)
    {
        state.DormantSince = 0;
        state.DormantPath = false;
    }

    private static bool ObserveDormantPath(BotOwner bot, BotMover mover, BotState state, double now)
    {
        if (_routeSensorFailed)
            return false;
        try
        {
            var position = bot.Position;
            double stamp = mover.LastPathSetTime;
            if (!Finite(position) || !double.IsFinite(stamp))
            {
                ClearDormantPath(state);
                return false;
            }

            if (state.DormantSince == 0 || Math.Abs(stamp - state.DormantStamp) > 0.001 || (position - state.DormantPosition).sqrMagnitude > 0.25f)
            {
                state.DormantSince = now;
                state.DormantStamp = stamp;
                state.DormantPosition = position;
                state.DormantPath = false;
                return false;
            }

            if (now - state.DormantSince >= 15 && !state.DormantPath)
            {
                state.DormantPath = true;
                _dormantPaths++;
            }

            return state.DormantPath;
        }
        catch
        {
            _routeSensorFailed = true;
            ClearDormantPath(state);
            return false;
        }
    }

    private static void ObserveActivity(BotOwner bot, BotState state, double now)
    {
        if (_activitySensorFailed || now < state.NextActivity)
            return;
        state.NextActivity = now + (LowImpact ? 12 : 8);
        try
        {
            Activity activity = ReadNativeActivity(bot, state, false, true);
            if (activity != Activity.Idle)
                state.QuietSince = 0;
            if (activity != Activity.Idle && activity != Activity.Unknown)
                state.QuietFallbackSince = 0;
            if (activity != Activity.Idle && activity != Activity.Moving)
                ClearDormantPath(state);
            // Do not infer completion of a native task from a cached target.
            if (state.TrackingOwnMove && (activity == Activity.Moving || activity == Activity.Idle))
            {
                if (state.MovePurpose == MoveKind.Explore)
                    activity = Activity.Exploring;
                else if (state.MovePurpose == MoveKind.Observe)
                    activity = Activity.Observing;
            }

            if (activity == Activity.Idle && state.HealthKnown && state.Wounded)
                activity = Activity.Resting;
            ActivitySamples[(int)activity]++;
            if (PerformanceDiagnostics)
            {
                state.QuietProbeSampled = true;
                state.QuietProbeSampleAt = now;
                state.QuietProbeIdle = activity == Activity.Idle;
            }

            AiObserveObjective(bot, state, now);
            // ReadNativeActivity records its quiet proof using a fresh
            // monotonic clock. The earlier world-sweep time can precede
            // that proof by microseconds; assess the proof AFTER sampling.
            if (ReleaseFeatures.ExperimentalIndependentPoi || ReleaseFeatures.SupplementalObjectives)
                ObserveJourneyOpportunity(bot, state, activity, Now);
        }
        catch (Exception ex)
        {
            _activitySensorFailed = true;
            Warn("[DynamicWorld] Native activity observation unavailable: " + ex.GetType().Name);
        }
    }

    private static void ObserveTactic(BotOwner bot, BotState state, double now)
    {
        if (!state.TacticPending || now < state.TacticObserveAfter)
            return;
        if (bot.Tactic != null && bot.Tactic.Tactic == state.RequestedTactic)
        {
            state.TacticPending = false;
            _tacticsObserved++;
        }
        else if (now >= state.TacticObserveUntil)
        {
            state.TacticPending = false;
            _tacticsUnconfirmed++;
        }
    }

    private static void RequestTactic(BotOwner bot, BotState state, BotCurrentTactic tactic, double now, float duration)
    {
        bot.Tactic.SetTactic(tactic, true, duration);
        if (state.TacticPending)
            _tacticsUnconfirmed++;
        state.TacticPending = true;
        state.RequestedTactic = tactic;
        state.RequestedTacticEnemy = state.EnemyId;
        state.TacticObserveAfter = now + 0.25;
        state.TacticObserveUntil = now + duration;
        state.NextDecision = now + Math.Max(duration, TraitsFor(state).ThinkDelay);
        if (tactic == BotCurrentTactic.Protect)
        {
            Personality(state).Protect++;
            AC(state).Defend++;
        }
        else if (tactic == BotCurrentTactic.Ambush)
            Personality(state).Ambush++;
        if (tactic == BotCurrentTactic.Protect || tactic == BotCurrentTactic.Ambush)
        {
            _defensiveOrders++;
            Metrics(state).Defense++;
        }
    }

    private static void ObserveHealth(BotOwner bot, BotState state, double now)
    {
        if (_healthSensorFailed || now < state.NextHealth)
            return;
        state.NextHealth = now + 7;
        try
        {
            var hp = bot.HealthController;
            state.HealthKnown = false;
            if (hp == null || !hp.IsAlive)
                return;
            // Public IHealthController method; no mutation whatsoever.
            hp.GetBodyPartsInCriticalCondition(0.35f, out int all, out int vital);
            state.Wounded = vital > 0 || all >= 2;
            state.HealthKnown = true;
        }
        catch (Exception ex)
        {
            _healthSensorFailed = true;
            state.Wounded = false;
            state.HealthKnown = false;
            Warn("[AdvancedAI] Health sensor unavailable; using native hit status instead: " + ex.GetType().Name);
        }
    }

    private static bool OrdinaryRole(WildSpawnType role) => role == WildSpawnType.assault || role == WildSpawnType.assaultGroup || role == WildSpawnType.pmcBEAR || role == WildSpawnType.pmcUSEC;
}
