#nullable enable
using System;
using System.Diagnostics;
using EFT;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace LivingTarkov.Core;

// A separate optional *approach* objective. The native request controller
// owns the route. Arrival at a POI is not proof of taking an item.
public static partial class TacticalIntegration
{
    private static double _nextPoiApproach;
    private static int _approachWindows, _approachRejected, _approachNoPoint;
    private static int _approachRequests, _approachAccepted, _approachArrivals;
    private static int _approachInterrupted, _approachStalled, _approachNativePoint;
    private static int _approachGroupBlocked, _approachReservationBlocked;
    private static int _approachEvaluations, _approachDisabled, _approachSensorBlocked;
    private static int _approachCooldown, _approachBusy, _approachRouteBudget;
    private static int _approachFutureProof, _approachInsufficientProof;
    private static bool _approachFault;
    private static double _maxApproachQueryMs;

    // Returns true whenever the optional scheduling slot was consumed. Even
    // a refused route must never be followed by a second request in one slot.
    private static bool TryIndependentPoiRoute(BotOwner bot, BotState state, double now)
    {
        _approachEvaluations++;
        if (!ReleaseFeatures.ExperimentalIndependentPoi || !JourneysEnabled || !HumanGoals)
        {
            _approachDisabled++;
            return false;
        }
        if (_approachFault || _gridSampleFault || _requestSensorFailed || _routeSensorFailed)
        {
            _approachSensorBlocked++;
            return false;
        }
        if (now < _nextPoiApproach || now < state.NextPoiApproach || now < state.LocalRetryAfter)
        {
            _approachCooldown++;
            return false;
        }
        if (SoundAware(state, now) || state.TrackingOwnMove || state.AiPendingObjective != NativeObjective.None)
        {
            _approachBusy++;
            return false;
        }
        if (!GoalSchedule.RouteReady(now, _nextAmbientGoal, _nextCoverQuery, _lastCombatCover, LowImpact))
        {
            _approachRouteBudget++;
            return false;
        }

        double quiet = state.ClusterEligible ? state.ClusterQuietSince : state.PeaceQuietSince;
        double sample = state.ClusterEligible ? state.ClusterQuietLast : state.PeaceQuietLast;
        if (!SearchEvidence.HasQuietApproachWindow(quiet, sample, now))
        {
            if (sample > now) _approachFutureProof++;
            else _approachInsufficientProof++;
            return false;
        }

        // Group veto does not spend the shared search budget; this preserves
        // opportunities for solitary NPCs. Never detach a group member.
        state.NextPoiApproach = now + 90;
        _approachWindows++;
        long started = Stopwatch.GetTimestamp();
        try
        {
            var group = bot.BotsGroup;
            GroupState? roster = null;
            if (group == null || group.MembersCount < 1 || state.AlliedGroupId >= 0 ||
                (group.MembersCount > 1 && !TryApproachGroupLeader(bot, group, now, out roster)))
            {
                _approachGroupBlocked++;
                return false;
            }
            ObserveHealth(bot, state, now);
            if (!OrdinaryRole(bot.Role) || bot.BotsController?.BotGame?.TryCast<LocalGame>() == null ||
                !TryNativeDecision(bot, out var decision) || !QuietDecision(decision) ||
                decision == BotLogicDecision.followerPatrol || !state.HealthKnown || state.Wounded ||
                state.JourneyFullness >= .90f || bot.BotRequestController == null ||
                bot.Exfiltration == null || bot.Exfiltration.WannaLeave())
            {
                _approachRejected++;
                return true;
            }
            var patrol = bot.PatrollingData;
            var loot = patrol?.LootData;
            var mover = bot.Mover;
            if (patrol == null || loot == null || mover == null ||
                patrol.CurPatrolPoint?.ActionData != null || patrol.CurPatrolPoint?.TargetPoint?.ActionData != null ||
                patrol.Status == global::PatrolStatus.pause || mover.IsImpostorWorks ||
                loot.IsAtLootPoint || loot.CachedLootPoint != null ||
                patrol.ExfiltrationData == null || patrol.ExfiltrationData.CachedExfiltrationPoint != null)
            {
                _approachRejected++;
                return true;
            }

            // In an unfinished but independently proven quiet reservation,
            // only approach a point belonging to that same native cluster.
            // Never abandon, claim, or rewrite the reservation.
            var assigned = loot.TargetLootCluster;
            int assignedId = assigned?.ClusterId ?? -1;
            if (!SearchEvidence.CanApproachReservation(assigned != null, assignedId,
                loot.ClusterLootingNow(), state.ClusterEligible) ||
                (assigned?.ReservedForGroup != null && assigned.ReservedForGroup.Pointer != group.Pointer))
            {
                _approachReservationBlocked++;
                return true;
            }
            // A genuinely completed reservation can coexist with a new
            // approach to an unreserved point. Do not clear the old assignment.
            int searchCluster = assigned != null && assigned.Looted &&
                HasCompletedReservation(bot, loot, state, now) ? -1 : assignedId;
            _nextPoiApproach = now + (LowImpact ? 25 : 15);
            var origin = bot.Position;
            if (!TrySelectApproachPoi(bot, state, origin, searchCluster, assigned, roster != null, out var destination, out int key))
            {
                _approachNoPoint++;
                return false;
            }
            if (roster != null && !ApproachGroupIsFree(bot, group, searchCluster, destination, Now))
            {
                _approachGroupMemberBusy++;
                return false;
            }
            if (Stopwatch.GetElapsedTime(started).TotalMilliseconds > 2.5)
            {
                _approachRejected++;
                return true;
            }

            // Existing global movement budget and native request arbiter.
            // Do not call native loot-search or write a cached target.
            _nextAmbientGoal = now + (LowImpact ? 15 : AmbientGlobalInterval);
            _nextCoverQuery = now + (LowImpact ? 4 : CoverQueryInterval);
            state.NextGoal = Math.Max(state.NextGoal, now + 25);
            state.AiNextObjective = Math.Max(state.AiNextObjective, now + 25);
            state.Journey.DeferPreference(key, now);
            _approachRequests++;
            if (!StartMove(bot, mover, origin, destination, state, now, MoveKind.Explore, poiJourney: true))
            {
                _approachRejected++;
                return true;
            }

            state.PoiApproachKey = key;
            _approachAccepted++;
            if (roster != null)
            {
                state.GroupLocal = true;
                roster.LocalMoverId = bot.Id;
                roster.NextLocalMove = now + 45;
                roster.NextJourneyPreference = now + 45;
                _approachGroupAccepted++;
            }
            FirstAction("Independent POI approach accepted (arrival and pickup not yet verified)");
            return true;
        }
        catch (Exception ex)
        {
            _approachFault = true;
            Warn("Optional POI approach disabled this raid: " + ex.GetType().Name);
            return true;
        }
        finally
        {
            _maxApproachQueryMs = Math.Max(_maxApproachQueryMs, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }

    private static void RecordPoiApproachArrival(BotState state, double now)
    {
        if (state.PoiApproachKey < 0) return;
        _approachArrivals++;
        // Separate from actual native loot memory; proximity is not pickup.
        state.PoiAwaitNativeKey = state.PoiApproachKey;
        state.PoiAwaitNativeUntil = now + 45;
        state.PoiApproachKey = -1;
    }

    private static void EndPoiApproach(BotState state, bool stalled = false)
    {
        if (state.PoiApproachKey < 0) return;
        if (stalled) _approachStalled++;
        else _approachInterrupted++;
        state.PoiApproachKey = -1;
    }

    private static void ObservePoiApproachNative(BotState state, int nativeKey, double now)
    {
        if (state.PoiAwaitNativeKey < 0) return;
        if (!SearchEvidence.WithinWindow(now, state.PoiAwaitNativeUntil))
        {
            state.PoiAwaitNativeKey = -1;
            return;
        }
        if (nativeKey == state.PoiAwaitNativeKey)
        {
            _approachNativePoint++;
            state.PoiAwaitNativeKey = -1;
        }
    }

    private static void ResetPoiApproaches()
    {
        ResetPoiNeighborhood();
        _nextPoiApproach = _maxApproachQueryMs = 0;
        _approachWindows = _approachRejected = _approachNoPoint = 0;
        _approachRequests = _approachAccepted = _approachArrivals = 0;
        _approachInterrupted = _approachStalled = _approachNativePoint = 0;
        _approachGroupBlocked = _approachReservationBlocked = 0;
        _approachEvaluations = _approachDisabled = _approachSensorBlocked = 0;
        _approachCooldown = _approachBusy = _approachRouteBudget = 0;
        _approachFutureProof = _approachInsufficientProof = 0;
        _approachFault = false;
    }

    private static void ReportPoiApproaches()
    {
        ReportPoiNeighborhood();
        Info($"[IndependentPoiGate250P17] evaluations={_approachEvaluations}; disabled={_approachDisabled}; sensor blocked={_approachSensorBlocked}; cooldown={_approachCooldown}; own task busy={_approachBusy}; global route budget={_approachRouteBudget}; future proof={_approachFutureProof}; incomplete or stale proof={_approachInsufficientProof}");
        Info($"[IndependentPoi250P17] quiet slots={_approachWindows}; blocked group={_approachGroupBlocked}; blocked reservation={_approachReservationBlocked}; no candidate={_approachNoPoint}; rejected or unavailable={_approachRejected}; native route requests={_approachRequests}; accepted={_approachAccepted}; confirmed arrivals={_approachArrivals}; interrupted={_approachInterrupted}; stalled={_approachStalled}; later matching native loot-point observations={_approachNativePoint}; max slot ms={_maxApproachQueryMs:F3}; fault={_approachFault}");
    }
}
