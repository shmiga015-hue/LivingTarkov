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
// SPTushonka 5 / IL2CPP. The GameWorld event runs on the Unity thread.
// This supplements the game's native AI instead of replacing its brain.
public static partial class TacticalIntegration
{
    private const double TickInterval = 0.25;
    private const int PlayersPerTick = 3;
    private const double DecisionInterval = 9.0;
    private const double RetryInterval = 3.5;
    private const double GroupInterval = 12.0;
    private const double RecentContact = 18.0;
    private const double CoverQueryInterval = 2.5;
    private const bool EnableGroupReposition = true;
    private const int MaxStates = 512;
    private const int MaxCoverCandidates = 48;
    private const int MaxNativeGroupMembers = 8;
    private const int MaxGroupCandidates = 8;
    private static ConfigEntry<bool>? _groupLeadership;
    private static bool GroupLeadership => _groupLeadership?.Value ?? true;
    private static bool AlliedCooperation => false;

    private enum SquadStyle
    {
        Guarded,
        Balanced,
        Mobile
    }

    private static int _leadersElected, _leaderReplacements, _leaderDeaths, _groupChecks, _groupSkipped, _alliedOffers, _alliedJoined, _alliedLeft, _alliedSolo, _alliedFollowGoals, _alliedFollowArrived, _guardedLeaders, _balancedLeaders, _mobileLeaders, _commandWindows, _leaderMoves, _subordinateMoves, _cachedLootIdle, _nativeDecisionFallback, _nativeBusyMoves, _nativeOverrides, _nativeRouteConfirmed, _dormantPaths;
    private static double _nextAllianceSearch;
    private static bool _requestSensorFailed;
    private static bool DirectNavigation => false;

    private static bool _directSensorFailed, _corePointSensorFailed, _subPointSensorFailed;
    private static int _directCalls, _directAccepted, _directPartial, _directInvalid, _directStarted, _directArrived, _directInterrupted, _directStalled, _directFaults, _directDeferred, _localStarted, _localWatchSamples, _localWatchFaults, _subPointSamples, _subPointSelected, _coreQueries, _coreCandidates, _coreSelected, _coreAccepted, _coreArrived, _allyStale, _allyRoster, _allySide, _allyRange, _allyHostile, _allyUnconfirmed, _allyLeaderBusy;
    private const int MaxLocalWatches = 4;
    private static readonly List<(BotOwner Bot, BotState State)> LocalWatches = new(MaxLocalWatches);
    private static int _localWatchCursor;
    private static double _nextLocalWatch;
    // Arbitration is observational: never clear a native request or force movement.
    private enum LocalVeto
    {
        None,
        Contact,
        Medicine,
        Shooting,
        Request,
        Loot,
        Extract,
        NewReservation,
        Decision,
        Unknown,
        PathReplaced
    }

    private static readonly int[] ArbitrationVetoes = new int[11];
    private static int _passiveReservations, _holdReservations, _scriptedReservations, _unchangedReservations, _channelSwitches, _queuePreferred, _queueDeferred, _pathLostObservations, _coverWaitSamples, _coverWaitAdded, _coverWaitFull, _coverWaitReady, _coverWaitFaults;
    private const int MaxCoverWaits = 4;
    private static readonly List<(BotOwner Bot, BotState State)> CoverWaits = new(MaxCoverWaits);
    private static int _coverWaitCursor;
    private static double _nextCoverWait;
    private static bool _coverWaitFailed;
    // Combat navigation is separate from the optional ambient destination queue.
    // A native cover decision/cover target must exist before a mover command.
    private static ConfigEntry<bool>? _coverRecoveryEnabled;
    private static bool CoverRecovery => _coverRecoveryEnabled?.Value ?? true;

    private static bool _coverMoveFailed;
    private static bool NewRouteSelection => false;

    private static int _planWindows, _planSearches, _planReplaceWindows, _planMissingWindows, _planOwnWindows, _planNoContact, _planSamePoint, _planRecentPoint, _planNoCandidate, _planHandoffCalls, _planAssigned, _planReplaced, _planAccepted, _planStarted, _planArrived, _planRefused, _planNativeFallback, _planPendingAdopted, _planPendingLost;
    private readonly record struct CoverAnchor(int Id, Vector3 Position);
    private enum CoverPlanResult
    {
        NoCandidate,
        Attempted,
        Accepted
    }

    // Counters retain the distinction between requested, actual and completed motion.
    private static int _ownCoverSamples, _ownCoverCalls, _ownCoverAccepted, _ownCoverArrived, _impostorSamples, _impostorStable, _impostorCalls, _impostorArrived, _moverStateBusy, _clusterFlagSamples, _clusterQuietSamples, _clusterEligibleSamples, _clusterRequests, _clusterArrivals;
    private const double ClusterQuietSeconds = 24;
    // Separate bounded search and quiet-task evidence, with no background workers.
    private static int _wideSearches, _extendedSearches, _nullCover, _spottedCover, _occupiedCover, _routeRetry, _completedLootSamples, _completedLootEligible, _peaceSamples, _peaceEligible, _patrolCandidates, _patrolQueries, _patrolQueued, _patrolArrived, _patrolFaults, _soloChecks, _soloQuiet, _allyProbes, _allyRejected, _groupLocalLeader, _groupLocalMember, _groupLocalRotation, _groupLocalLeaderBusy;
    private static bool _patrolPointSensorFailed;
    private static int _reservationSamples, _reservationDecision, _reservationPoint, _reservationRequest, _reservationMoving, _reservationMover, _reservationPatrol, _reservationShooting, _reservationStabilizing, _reservationReady, _reservationNoFlag, _ambientIdleWindows, _ambientDwell, _ambientInjuryRest, _ambientPersonalityRest, _ambientGroupWait, _socialBusyProbes, _socialDeferred, _socialPendingCreated, _socialPendingExpired, _socialPendingJoined, _socialBlocked, _patrolNoWay, _patrolPointAction, _patrolPointOwner, _patrolPointRange, _patrolPointRepeat, _patrolPointGroup, _patrolPointSelected;
    private const int MaxCoverWatches = 8;
    private static readonly List<(BotOwner Bot, BotState State)> CoverWatches = new(MaxCoverWatches);
    private static int _watchCursor;
    private static double _nextWatch;
    private static int _coverDecisionSamples, _coverNativeMoving, _coverIdleWindows, _coverBusy, _coverIntent, _coverCurrent, _coverAssigned, _coverTargetRejected, _coverHandoffRefused, _coverMoveCalls, _coverComplete, _coverPartial, _coverInvalid, _coverNativeInitiated, _coverStarted, _coverReached, _coverMoveExceptions, _coverInterrupted, _watchSamples, _watchLimit, _coverNoRecent, _coverWatchRemoved, _preparedCover, _preparedAdopted, _preparedAbandoned, _preparedExpired, _coverMissingApi, _coverRequestBusy, _coverMedicineBusy, _coverShootingBusy, _coverMoverPaused, _coverMoverBlocked, _coverImpostor, _coverInCover, _coverGroupBusy;
    // Native delegate is created lazily, once, and contains no per-NPC reference.
    private static Il2CppSystem.Action? _requestNoop;
    private static readonly Action RequestNoop = () =>
    {
    };
    private static int _requestCalls, _requestRefused, _requestBusy, _requestQueued, _requestUnavailable, _requestTimeBlocked, _requestObserved, _requestDisplaced, _requestExceptions, _pathMatchesAlternative, _realLootPoint, _realLootDecision, _realLootCluster, _realDeadBody, _cachedLootUncertain, _unknownDecision, _quietPatrol, _groupLocal, _groupLocalArrived, _tacticsObserved, _tacticsUnconfirmed, _groupNoCandidate, _stableQuietWithoutDecision, _rangeDeferred, _groupLocalBlocked;
    private static readonly PersonalityMetrics[] Personalities =
    {
        new(),
        new(),
        new(),
        new()
    };
    private static readonly string[] PersonalityNames =
    {
        "Cautious",
        "Pragmatic",
        "Impulsive",
        "Confident"
    };
    private sealed class PersonalityMetrics
    {
        public int Seen, Rest, Explore, Observe, Regroup, Protect, Ambush, Reposition, Arrived, Adapted, RefusedGroup;
        public void Clear() => Seen = Rest = Explore = Observe = Regroup = Protect = Ambush = Reposition = Arrived = Adapted = RefusedGroup = 0;
    }

    private static PersonalityMetrics Personality(BotState state) => Personalities[state.Character];
    // Local, deterministic state per profile; does not depend on other NPCs' updates.
    private static uint ProfileSeed(string profileId)
    {
        uint h = 2166136261;
        foreach (char ch in profileId)
            h = unchecked((h ^ ch) * 16777619);
        return h == 0 ? 1u : h;
    }

    private static int Roll(BotState state, int max)
    {
        uint x = state.RandomState == 0 ? 1u : state.RandomState;
        x ^= x << 13;
        x ^= x >> 17;
        x ^= x << 5;
        state.RandomState = x;
        return (int)(x % (uint)max);
    }

    private static int _groupProbeCursor;
    private static bool _decisionSensorFailed, _groupSensorFailed, _routeSensorFailed;
    private static readonly RoleMetrics[] RoleCounters =
    {
        new(),
        new(),
        new()
    };
    private sealed class RoleMetrics
    {
        public int Seen, Attempts, Accepted, Arrived, Failed, Override, Defense, Local, LocalArrived, LocalFailed, Group;
        public void Clear() => Seen = Attempts = Accepted = Arrived = Failed = Override = Defense = Local = LocalArrived = LocalFailed = Group = 0;
    }

    private static int RoleIndex(WildSpawnType r) => r == WildSpawnType.pmcUSEC ? 1 : r == WildSpawnType.pmcBEAR ? 2 : 0;
    private static RoleMetrics Metrics(BotState state) => RoleCounters[state.RoleIndex];
    // Fixed-size histograms, no allocation in the frame callback.
    private static readonly int[] FrameHistogram = new int[201];
    private static readonly int[] TickHistogram = new int[101]; // 0.1 ms bins
    private static int _lastFrame = -1, _frameSamples, _badFrames, _slowFrames, _verySlowFrames, _slowTicks;
    private static double _frameSeconds, _frameMaxMs, _maxCoverMs, _maxMoveMs;
    private static bool _frameSensorFailed;
    private static readonly string[] RoleNames =
    {
        "Scav",
        "USEC",
        "BEAR"
    };
    private const int CoverShortlistSize = 5;
    private const double AmbientGlobalInterval = 10;
    public enum ProcessingBudget
    {
        Balanced,
        LowImpact
    }

    private static ConfigEntry<ProcessingBudget>? _processingBudget;
    private static ConfigEntry<int>? _targetFps;
    private static ConfigEntry<bool>? _performanceDiagnostics, _priorityScheduling;
    private static bool PerformanceDiagnostics => _performanceDiagnostics?.Value ?? false;
    private static bool PriorityScheduling => _priorityScheduling?.Value ?? true;

    private static readonly BoundedRoster<(BotOwner Bot, BotState State)> PriorityRoster = new(64);
    private static readonly Queue<int> BotGc = new(MaxStates), GroupGc = new(MaxStates);
    private static double _nextGc;
    private static int _sweepVisits, _priorityVisits, _priorityOverflow, _priorityFaults, _statesPruned, _groupsPruned, _stateRecords, _peakStates;
    private static bool _diagnosticsSampled;
    private static int _npcContactSamples, _playerContactSamples, _unknownContactSamples;
    private static string _diagnosticPlayerProfile = "";
    public enum LocalActivityPace
    {
        Relaxed,
        Normal,
        Active
    }

    private static double ActivityPaceFactor => 1.0;

    private enum Activity
    {
        Unknown,
        Alert,
        Moving,
        Patrol,
        Idle,
        Loot,
        Extract,
        Healing,
        Resting,
        Exploring,
        Observing
    }

    private static readonly int[] ActivitySamples = new int[11];
    private static bool _activitySensorFailed;
    private static int _ambientBusyPatrol, _ambientBusyLoot, _ambientBusyExtract, _ambientBusyMedicine, _ambientUnknown, _ambientNoDestination, _ambientPathRejected, _combatInterrupted;
    private static int _coverQueries, _coverTooClose, _coverTooFar;
    private static bool IdleGoals => HumanGoals || HumanObjectives;
    private static bool LowImpact => _processingBudget?.Value == ProcessingBudget.LowImpact || (AiGovernor && Adaptive && _aiThrottled);

    private static double _nextAmbientGoal, _lastCombatCover;
    private static int _ambientAttempts, _ambientAccepted, _ambientArrived, _ambientStalled, _ambientInterrupted, _ambientRest, _ambientBusy, _ambientExplore, _ambientObserve;
    private static bool _localGoalFailed;
    private static int _localNoObservedStart, _localStopped, _localExpired, _localNativeResumed, _localBackoffs, _localLongPauses, _combatNoObservedStart, _combatStopped, _combatExpired, _positionUnavailable;
    private static int _coverRangeReject, _coverGeometryReject, _coverOccupiedReject, _coverUnsafeCandidates, _coverPointsChecked;
    private static int _budgetYields, _ticks, _timedTicks;
    private static double _maxTickMs, _totalTickMs;
    private static readonly CoverCandidate[] CoverShortlist = new CoverCandidate[CoverShortlistSize];
    private readonly record struct CoverCandidate(CustomNavigationPoint Point, Vector3 Position, float Score);
    private enum MoveKind
    {
        None,
        Combat,
        Explore,
        Observe
    }

    private readonly record struct Traits(double ThinkDelay, double IdleDelay, double RestDelay, float PreferredStep);
    private static readonly Traits[] TemperamentTraits =
    {
        new(10, 18, 42, 5), // cautious
        new(8, 14, 32, 9), // pragmatic
        new(7, 12, 28, 11), // short-tempered
        new(6, 10, 26, 13) // confident
    };
    private static Traits TraitsFor(BotState state)
    {
        var t = TemperamentTraits[state.Character];
        // Ordinary Scavs and PMCs use distinct pacing, independent of aim/damage.
        t = state.RoleIndex == 0 ? new Traits(t.ThinkDelay + 1.5, Math.Max(8, t.IdleDelay - 2), t.RestDelay + 4, Math.Max(4, t.PreferredStep - 1)) : new Traits(Math.Max(5, t.ThinkDelay - 0.5), t.IdleDelay + 2, t.RestDelay, Math.Min(14, t.PreferredStep + 1));
        if (!AiPersona)
            return t;
        var p = Policy(state);
        return new Traits(Math.Clamp(t.ThinkDelay * p.Think, 5, 18), Math.Clamp(t.IdleDelay * p.Idle, 8, 28), Math.Clamp(t.RestDelay * p.Rest, 15, 65), Math.Clamp(t.PreferredStep * p.Step, 4f, 14f));
    }

    private const int MaxErrors = 5;
    // Movement Inspector 1.0: opt-in, read-only, session-local diagnostics.
    // No additional navigation calls, requests, task changes or disk files.
    private static bool MiEnabled => false;

    private const int MiMaxRoutes = 24, MiMaxActive = 4;
    private static readonly double[] MiDelays =
    {
        0.1,
        0.5,
        1,
        2,
        5,
        12,
        24
    };
    private sealed class MiRoute
    {
        public int Id, Channel, Result, End, NextSample;
        public BotOwner? Bot;
        public BotState? State;
        public Vector3 Origin, Destination;
        public double Start, Issued, InitialStamp = double.NaN, ClusterBegin = double.NaN;
        public int ClusterId = -1;
        public bool ClusterFlag, ClusterComplete, ClusterKnown;
        public readonly List<string> Samples = new(9);
    }

    private static readonly List<MiRoute> MiRoutes = new(MiMaxRoutes);
    private static int _miSkipped, _miFaults, _miSamples, _miDeferred;
    private static bool _miEverEnabled;
    private static int MiFlag(bool value) => value ? 1 : 0;
    private static int MiDistance(Vector3 a, Vector3 b)
    {
        if (!Finite(a) || !Finite(b))
            return 999999;
        float d = (a - b).magnitude;
        return float.IsFinite(d) ? (int)Math.Min(999998, Math.Round(d * 100.0)) : 999999;
    }

    private static int MiMatch(Vector3 value, Vector3 destination) => Finite(value) ? MiFlag((value - destination).sqrMagnitude <= 2.25f) : 2;
    private static void MiEnd(MiRoute trace, int reason)
    {
        trace.End = reason;
        trace.Bot = null;
        trace.State = null;
    }

    private static MiRoute? MiBegin(BotOwner bot, BotMover mover, BotState state, Vector3 origin, Vector3 destination, double issued, int channel)
    {
        if (!MiEnabled)
            return null;
        try
        {
            _miEverEnabled = true;
            int active = 0;
            foreach (var prior in MiRoutes)
            {
                if (prior.End != 0)
                    continue;
                if (ReferenceEquals(prior.State, state))
                    MiEnd(prior, 3);
                else
                    active++;
            }

            if (MiRoutes.Count >= MiMaxRoutes || active >= MiMaxActive)
            {
                _miSkipped++;
                return null;
            }

            var trace = new MiRoute
            {
                Id = MiRoutes.Count + 1,
                Channel = channel,
                Bot = bot,
                State = state,
                Origin = origin,
                Destination = destination,
                Start = Now,
                Issued = issued
            };
            MiRoutes.Add(trace);
            MiCapture(trace, mover, 0, 0);
            return trace;
        }
        catch
        {
            _miFaults++;
            return null;
        }
    }

    // result: 1=accepted/complete, 2=partial, 3=invalid, 4=queue refused, 5=exception.
    private static void MiResult(MiRoute? trace, BotMover mover, int result)
    {
        if (trace == null || trace.Result != 0)
            return;
        try
        {
            trace.Result = result;
            MiCapture(trace, mover, 1, Math.Max(0, Now - trace.Start));
            if (result != 1)
                MiEnd(trace, 2);
        }
        catch
        {
            _miFaults++;
            MiEnd(trace, 5);
        }
    }

    // 0 unknown, 1 same bot, 2 another bot, 3 no executor, 4 ambiguous, 5 read failure.
    // 1=exact ticket reference, 2=matching requester and destination in a bounded group scan.
    private static void MiCapture(MiRoute trace, BotMover mover, int stage, double age)
    {
        if (trace.Samples.Count >= 9 || trace.Bot == null || trace.State == null)
            return;
        int ms = (int)Math.Min(999998, Math.Max(0, Math.Round(age * 1000)));
        string prefix = $"[MovementInspector] Sample: route={trace.Id}; stage={stage}; elapsed ms={ms}";
        try
        {
            var bot = trace.Bot;
            var state = trace.State;
            var brain = bot.Brain;
            string decisionName = "Unknown";
            if (brain != null)
            {
                var decision = brain.LastDecision;
                if (decision.HasValue)
                    decisionName = decision.Value.ToString();
            }

            var target = mover.TargetPoint;
            double stamp = mover.LastPathSetTime;
            if (stage == 0)
                trace.InitialStamp = stamp;
            int stampChanged = double.IsFinite(stamp) && double.IsFinite(trace.InitialStamp) ? MiFlag(Math.Abs(stamp - trace.InitialStamp) > 0.0001) : 2;
            var requests = bot.BotRequestController;
            var req = requests?.CurRequest;
            int requestMatch = req == null ? (requests == null ? 2 : 0) : MiFlag(SameRequest(req, trace.Destination));
            var patrol = bot.PatrollingData;
            var loot = patrol?.LootData;
            var cluster = loot?.TargetLootCluster;
            int clusterId = cluster == null ? -1 : cluster.ClusterId;
            bool clusterFlag = loot != null && loot.ClusterLootingNow();
            bool clusterComplete = cluster != null && cluster.Looted;
            double clusterBegin = loot == null ? double.NaN : loot.BeginLootClusterTime;
            if (stage == 0 && loot != null && double.IsFinite(clusterBegin))
            {
                trace.ClusterKnown = true;
                trace.ClusterId = clusterId;
                trace.ClusterBegin = clusterBegin;
                trace.ClusterFlag = clusterFlag;
                trace.ClusterComplete = clusterComplete;
            }

            int clusterChanged = trace.ClusterKnown && loot != null && double.IsFinite(clusterBegin) ? MiFlag(trace.ClusterId != clusterId || Math.Abs(trace.ClusterBegin - clusterBegin) > 0.001 || trace.ClusterFlag != clusterFlag || trace.ClusterComplete != clusterComplete) : 2;
            var mem = bot.Memory;
            var med = bot.Medecine;
            var shoot = bot.ShootData;
            Vector3 position = bot.Position;
            string line = prefix + $"; fault=0; decision={decisionName}; mover state={mover.CurrentState}; patrol state={(patrol == null ? "Unknown" : patrol.Status.ToString())}" + $"; moving={MiFlag(mover.IsMoving)}; path={MiFlag(mover.HasPathAndNoComplete)}; paused={MiFlag(mover.Pause)}; blocked={MiFlag(mover.Blocked)}; impostor={MiFlag(mover.IsImpostorWorks)}" + $"; target match={(target.HasValue ? MiMatch(target.Value, trace.Destination) : 2)}; real match={MiMatch(mover.RealDestPoint, trace.Destination)}; last match={MiMatch(mover.LastDestination(), trace.Destination)}; stamp changed={stampChanged}" + $"; displacement cm={MiDistance(position, trace.Origin)}; remaining cm={MiDistance(position, trace.Destination)}" + $"; request={(requests == null ? 2 : MiFlag(req != null))}; request match={requestMatch}; queued={(requests == null ? 2 : MiFlag(requests.HaveActivatedRequests()))}" + $"; patrol={(patrol == null ? 2 : MiFlag(patrol.IsActivated))}; loot point={(loot == null ? 2 : MiFlag(loot.IsAtLootPoint || loot.CachedLootPoint != null))}; cluster flag={(loot == null ? 2 : MiFlag(clusterFlag))}; cluster changed={clusterChanged}" + $"; extracting={(patrol?.ExfiltrationData == null ? 2 : MiFlag(patrol.ExfiltrationData.CachedExfiltrationPoint != null))}; enemy={(mem == null ? 2 : MiFlag(mem.GoalEnemy != null))}; under fire={(mem == null ? 2 : MiFlag(mem.IsUnderFire))}; healing={(med == null ? 2 : MiFlag(med.Using))}; shooting={(shoot == null ? 2 : MiFlag(shoot.Shooting))}; tracking={MiFlag(state.TrackingOwnMove)}";
            trace.Samples.Add(line);
        }
        catch
        {
            _miFaults++;
            trace.Samples.Add(prefix + "; fault=1");
        }

        _miSamples++;
    }

    // Called only on the existing budgeted Unity tick, after normal AI work.
    // At most one extra native snapshot per tick, never chase missed intervals.
    private static void MiTick(double now, long tickStart, bool lowImpact)
    {
        if (MiRoutes.Count == 0)
            return;
        MiRoute? due = null;
        try
        {
            if (!MiEnabled || !Adaptive)
            {
                foreach (var trace in MiRoutes)
                    if (trace.End == 0)
                        MiEnd(trace, 6);
                return;
            }

            double earliest = double.PositiveInfinity;
            foreach (var trace in MiRoutes)
            {
                if (trace.End != 0 || trace.Result != 1)
                    continue;
                if (now - trace.Start > 30)
                {
                    MiEnd(trace, 7);
                    continue;
                }

                double at = trace.Start + MiDelays[trace.NextSample];
                if (at <= now && at < earliest)
                {
                    earliest = at;
                    due = trace;
                }
            }

            if (due == null)
                return;
            if (Stopwatch.GetElapsedTime(tickStart).TotalMilliseconds >= (lowImpact ? 0.65 : 1.35))
            {
                _miDeferred++;
                return;
            }

            var bot = due.Bot;
            var state = due.State;
            if (bot == null || state == null || bot.IsDead || bot.BotState != EBotState.Active || !States.TryGetValue(bot.Id, out var current) || !ReferenceEquals(current, state) || bot.ProfileId != state.ProfileId)
            {
                MiEnd(due, 4);
                return;
            }

            if (state.MoveIssued != due.Issued)
            {
                MiEnd(due, 3);
                return;
            }

            var mover = bot.Mover;
            if (mover == null)
            {
                MiEnd(due, 5);
                return;
            }

            double age = Math.Max(0, Now - due.Start);
            MiCapture(due, mover, 2, age);
            do
            {
                due.NextSample++;
            }
            while (due.NextSample < MiDelays.Length && MiDelays[due.NextSample] <= age);
            if (due.NextSample >= MiDelays.Length)
                MiEnd(due, 1);
        }
        catch
        {
            _miFaults++;
            if (due != null)
                MiEnd(due, 5);
        // A failing diagnostic sensor must never disable or alter gameplay.
        }
    }

    private static void MiReport()
    {
        try
        {
            if (!MiEnabled && !_miEverEnabled && MiRoutes.Count == 0)
                return;
            Info($"[MovementInspector] Summary: enabled={MiEnabled}; routes={MiRoutes.Count}; samples={_miSamples}; limit skipped={_miSkipped}; faults={_miFaults}; budget deferred={_miDeferred}");
            foreach (var trace in MiRoutes)
            {
                if (trace.End == 0)
                    MiEnd(trace, 8);
                Info($"[MovementInspector] Route: route={trace.Id}; channel={trace.Channel}; result={trace.Result}; end={trace.End}; samples={trace.Samples.Count}");
                foreach (string line in trace.Samples)
                    Info(line);
            }
        }
        catch
        {
            _miFaults++;
        }
    }

    private static void MiReset()
    {
        MiRoutes.Clear();
        _miSkipped = _miFaults = _miSamples = _miDeferred = 0;
        _miEverEnabled = false;
    }

    // Spawn Inspector 1.0: optional population census, not a spawn controller.
    // One bounded incremental sweep on the existing Unity tick, after movement diagnostics.
    private static bool SiEnabled => false;

    private const int SiMaxSamples = 144, SiMaxAttempts = 180, SiMaxPlayers = 128, SiMaxProfiles = 512;
    private const double SiInterval = 10, SiTimeout = 15;
    private readonly record struct SiSample(int Seconds, int DurationMs, int Slots, int Humans, int Nulls, int Ai, int Unresolved, int Dead, int Inactive, int Active, int Scav, int Usec, int Bear, int Other, int MissingProfile, int NewProfiles, int AbsentSincePrevious, int PresentAgain);
    private static readonly List<SiSample> SiSamples = new(SiMaxSamples);
    private static readonly HashSet<int> SiIds = new();
    private static readonly HashSet<string> SiCurrent = new(StringComparer.Ordinal);
    private static readonly HashSet<string> SiPrevious = new(StringComparer.Ordinal);
    private static readonly HashSet<string> SiEver = new(StringComparer.Ordinal);
    private static bool _siRunning, _siEverEnabled, _siProfilesCapped;
    private static double _siNext, _siStarted, _siTotalMs, _siMaxMs;
    private static int _siIndex, _siCount, _siAttempts, _siDiscarded, _siFaults, _siDeferred, _siHumans, _siNulls, _siAi, _siUnresolved, _siDead, _siInactive, _siActive, _siScav, _siUsec, _siBear, _siOther, _siMissingProfile, _siPeakAi, _siPeakActive;
    private static void SiAbort(double now)
    {
        if (_siRunning)
            _siDiscarded++;
        _siRunning = false;
        _siNext = now + SiInterval;
        SiIds.Clear();
        SiCurrent.Clear();
    }

    private static void SiTick(double now, long tickStart, bool lowImpact)
    {
        // No census reads, formatting or writes when the option is off.
        if (!SiEnabled)
        {
            if (_siRunning)
                SiAbort(now);
            return;
        }

        _siEverEnabled = true;
        if (SiSamples.Count >= SiMaxSamples || _siAttempts >= SiMaxAttempts && !_siRunning)
            return;
        if (!_siRunning && now < _siNext)
            return;
        if (_siRunning && now - _siStarted > SiTimeout)
        {
            SiAbort(now);
            return;
        }

        double limit = lowImpact ? 0.65 : 1.35;
        if (Stopwatch.GetElapsedTime(tickStart).TotalMilliseconds >= limit)
        {
            _siDeferred++;
            return;
        }

        long ownStart = Stopwatch.GetTimestamp();
        try
        {
            var world = _world;
            if (world == null)
                return;
            var players = world.AllAlivePlayersList;
            if (players == null)
            {
                SiAbort(now);
                return;
            }

            int count = players.Count;
            if (!_siRunning)
            {
                _siAttempts++;
                if (count < 1 || count > SiMaxPlayers)
                {
                    _siDiscarded++;
                    SiAbort(now);
                    return;
                }

                _siRunning = true;
                _siStarted = now;
                _siCount = count;
                _siIndex = 0;
                _siHumans = _siNulls = _siAi = _siUnresolved = _siDead = _siInactive = _siActive = 0;
                _siScav = _siUsec = _siBear = _siOther = _siMissingProfile = 0;
                SiIds.Clear();
                SiCurrent.Clear();
            }

            if (count != _siCount)
            {
                SiAbort(now);
                return;
            }

            int entries = lowImpact ? 2 : 4;
            for (int i = 0; i < entries && _siIndex < _siCount; i++)
            {
                if (Stopwatch.GetElapsedTime(tickStart).TotalMilliseconds >= limit)
                {
                    _siDeferred++;
                    break;
                }

                if (players.Count != _siCount)
                {
                    SiAbort(now);
                    return;
                }

                var player = players[_siIndex++];
                if (player == null)
                {
                    _siNulls++;
                    continue;
                }

                if (!player.IsAI)
                {
                    _siHumans++;
                    continue;
                }

                _siAi++;
                var data = player.AIData;
                var bot = data == null ? null : data.BotOwner;
                if (bot == null)
                {
                    _siUnresolved++;
                    continue;
                }

                if (!SiIds.Add(bot.Id))
                {
                    SiAbort(now);
                    return;
                }

                if (bot.IsDead)
                {
                    _siDead++;
                    continue;
                }

                if (bot.BotState != EBotState.Active)
                    _siInactive++;
                else
                    _siActive++;
                var role = bot.Role;
                if (role == WildSpawnType.assault || role == WildSpawnType.assaultGroup)
                    _siScav++;
                else if (role == WildSpawnType.pmcUSEC)
                    _siUsec++;
                else if (role == WildSpawnType.pmcBEAR)
                    _siBear++;
                else
                    _siOther++;
                string profile = bot.ProfileId ?? "";
                if (profile.Length == 0)
                    _siMissingProfile++;
                else if (!SiCurrent.Add(profile))
                {
                    SiAbort(now);
                    return;
                }
            }

            if (_siIndex < _siCount)
                return;
            if (players.Count != _siCount)
            {
                SiAbort(now);
                return;
            }

            // Commit only a completed sweep. Profiles are used transiently for deduplication
            // and never serialized. A reappearance is not proof of spawning.
            int first = 0, absent = 0, again = 0;
            foreach (string profile in SiCurrent)
            {
                if (SiEver.Contains(profile))
                {
                    if (!SiPrevious.Contains(profile))
                        again++;
                }
                else if (SiEver.Count < SiMaxProfiles)
                {
                    SiEver.Add(profile);
                    first++;
                }
                else
                    _siProfilesCapped = true;
            }

            foreach (string profile in SiPrevious)
                if (!SiCurrent.Contains(profile))
                    absent++;
            SiPrevious.Clear();
            foreach (string profile in SiCurrent)
                SiPrevious.Add(profile);
            _siPeakAi = Math.Max(_siPeakAi, _siAi);
            _siPeakActive = Math.Max(_siPeakActive, _siActive);
            SiSamples.Add(new SiSample((int)Math.Max(0, now - _started), (int)Math.Max(0, (now - _siStarted) * 1000), _siCount, _siHumans, _siNulls, _siAi, _siUnresolved, _siDead, _siInactive, _siActive, _siScav, _siUsec, _siBear, _siOther, _siMissingProfile, first, absent, again));
            _siRunning = false;
            _siNext = Math.Max(now + 0.25, _siStarted + SiInterval);
            SiIds.Clear();
            SiCurrent.Clear();
        }
        catch
        {
            _siFaults++;
            SiAbort(now);
        // Do not call gameplay Fault() or modify any native state.
        }
        finally
        {
            double ms = Stopwatch.GetElapsedTime(ownStart).TotalMilliseconds;
            _siTotalMs += ms;
            _siMaxMs = Math.Max(_siMaxMs, ms);
        }
    }

    private static void SiReport()
    {
        try
        {
            if (!_siEverEnabled && !SiEnabled)
                return;
            Info(FormattableString.Invariant($"[SpawnInspector] Summary: enabled={SiEnabled}; samples={SiSamples.Count}; attempts={_siAttempts}; discarded={_siDiscarded}; unfinished={_siRunning}; faults={_siFaults}; budget deferred={_siDeferred}; peak observed ai={_siPeakAi}; peak active resolved={_siPeakActive}; unique observed profiles={SiEver.Count}; profiles capped={_siProfilesCapped}; sensor total ms={_siTotalMs:0.00}; sensor max ms={_siMaxMs:0.00}"));
            foreach (var s in SiSamples)
                Info($"[SpawnInspector] Sample: seconds={s.Seconds}; sweep ms={s.DurationMs}; slots={s.Slots}; humans={s.Humans}; null slots={s.Nulls}; ai={s.Ai}; unresolved={s.Unresolved}; dead={s.Dead}; inactive={s.Inactive}; active={s.Active}; scav={s.Scav}; usec={s.Usec}; bear={s.Bear}; other={s.Other}; missing profile={s.MissingProfile}; new profiles={s.NewProfiles}; absent since previous={s.AbsentSincePrevious}; present again={s.PresentAgain}");
        }
        catch
        {
        }
    }

    private static void SiReset()
    {
        SiSamples.Clear();
        SiIds.Clear();
        SiCurrent.Clear();
        SiPrevious.Clear();
        SiEver.Clear();
        _siRunning = _siEverEnabled = _siProfilesCapped = false;
        _siNext = _siStarted = _siTotalMs = _siMaxMs = 0;
        _siIndex = _siCount = _siAttempts = _siDiscarded = _siFaults = _siDeferred = 0;
        _siHumans = _siNulls = _siAi = _siUnresolved = _siDead = _siInactive = _siActive = 0;
        _siScav = _siUsec = _siBear = _siOther = _siMissingProfile = _siPeakAi = _siPeakActive = 0;
    }

    // Autonomous Intelligence: deterministic, raid-local policy. The native
    // AI still owns damage, targeting, weapons, loot, extraction and movement.
    private static ConfigEntry<bool>? _aiPersonaEnabled, _aiFairEnabled, _aiBudgetEnabled;
    private static bool AiPersona => _aiPersonaEnabled?.Value ?? true;
    private static bool AiFair => _aiFairEnabled?.Value ?? true;
    private static bool AiGovernor => _aiBudgetEnabled?.Value ?? true;
    private static bool AiQueueFirst => HumanGoals;
    private static bool AiNativeObjectives => HumanObjectives;

    private enum Archetype
    {
        Rookie,
        Veteran,
        Aggressor,
        Scavenger,
        Loner,
        Leader,
        Cautious
    }

    private enum NativeObjective
    {
        None,
        Loot,
        Extract
    }

    private readonly record struct PersonaPolicy(float Think, float Idle, float Rest, float Step, int RestChance, int ExploreChance, int AllyChance, int LeaderRank, int LootChance);
    private static readonly PersonaPolicy[] AiPolicies =
    {
        new(1.15f, 1.10f, 1.15f, 0.85f, 45, 38, 70, 2, 30), // Rookie
        new(0.90f, 0.95f, 1.00f, 1.00f, 22, 55, 50, 5, 45), // Veteran
        new(0.80f, 0.85f, 0.75f, 1.15f, 10, 78, 30, 3, 20), // Aggressor
        new(1.00f, 0.90f, 0.95f, 1.05f, 18, 65, 50, 3, 85), // Scavenger
        new(1.00f, 1.00f, 0.90f, 1.05f, 25, 68, 8, 2, 55), // Loner
        new(0.90f, 1.00f, 0.95f, 0.95f, 20, 48, 75, 7, 40), // Leader
        new(1.25f, 1.25f, 1.20f, 0.80f, 58, 25, 65, 4, 30) // Cautious
    };
    private sealed class AiPersonaCounts
    {
        public int Seen, Rest, Explore, Observe, Regroup, Defend, Arrived, Solo;
        public void Clear() => Seen = Rest = Explore = Observe = Regroup = Defend = Arrived = Solo = 0;
    }

    private static readonly AiPersonaCounts[] AiCounts =
    {
        new(),
        new(),
        new(),
        new(),
        new(),
        new(),
        new()
    };
    private static Archetype ArchetypeFor(string profile)
    {
        uint h = ProfileSeed(profile) ^ 0x9E3779B9u;
        h ^= h >> 16;
        h = unchecked(h * 0x7FEB352Du);
        h ^= h >> 15;
        h = unchecked(h * 0x846CA68Bu);
        h ^= h >> 16;
        return (Archetype)(h % (uint)AiPolicies.Length);
    }

    private static PersonaPolicy Policy(BotState state) => AiPolicies[(int)state.AiArchetype];
    private static AiPersonaCounts AC(BotState state) => AiCounts[(int)state.AiArchetype];
    private static bool _aiThrottled, _aiObjectiveFailed;
    private static double _aiWindowSeconds, _aiThrottleSeconds, _aiNextObjective, _aiMaxObjectiveMs;
    private static int _aiWindowFrames, _aiBadWindows, _aiGoodWindows, _aiDownshifts, _aiUpshifts, _aiBudgetWindows, _aiPeaceSkips, _aiQueueCalls, _aiDirectTrials, _aiQueueStalls, _aiDirectFallbacks, _aiFairDeferred, _aiSurvivalProtect, _aiRestHealth, _aiRestVariety, _aiLootSearch, _aiLootCached, _aiLootAdopted, _aiExitSearch, _aiExitCached, _aiExitAdopted, _aiObjectiveFaults, _aiObjectiveExpired;
    // Uses the already sampled frame duration; no extra per-frame game reads,
    // threads or callbacks. Hysteresis prevents rapid mode switching. This
    // is a soft load-shedding heuristic, not a CPU/GPU bottleneck classifier.
    private static void AiBudgetSample(float seconds)
    {
        if (!AiGovernor || !Adaptive || _processingBudget?.Value == ProcessingBudget.LowImpact)
        {
            _aiWindowSeconds = 0;
            _aiWindowFrames = _aiBadWindows = _aiGoodWindows = 0;
            _aiThrottled = false;
            return;
        }

        if (_aiThrottled)
            _aiThrottleSeconds += seconds;
        _aiWindowSeconds += seconds;
        _aiWindowFrames++;
        if (_aiWindowSeconds < 2.0)
            return;
        double meanMs = _aiWindowSeconds * 1000.0 / _aiWindowFrames;
        _aiBudgetWindows++;
        _aiWindowFrames = 0;
        _aiWindowSeconds = 0;
        if (meanMs >= WorldBudget.BadFrameMs(_targetFps?.Value ?? 60))
        {
            _aiBadWindows = Math.Min(2, _aiBadWindows + 1);
            _aiGoodWindows = 0;
        }
        else if (meanMs <= WorldBudget.GoodFrameMs(_targetFps?.Value ?? 60))
        {
            _aiGoodWindows = Math.Min(3, _aiGoodWindows + 1);
            _aiBadWindows = 0;
        }
        else
        {
            _aiBadWindows = _aiGoodWindows = 0;
        }

        if (!_aiThrottled && _aiBadWindows >= 2)
        {
            _aiThrottled = true;
            _aiDownshifts++;
            _aiBadWindows = _aiGoodWindows = 0;
        }
        else if (_aiThrottled && _aiGoodWindows >= 3)
        {
            _aiThrottled = false;
            _aiUpshifts++;
            _aiBadWindows = _aiGoodWindows = 0;
        }
    }

    // Only public APIs from the supplied Assembly-CSharp.dll are used.
    // These are native TARGET SEARCH calls, not forced pickup or extraction.
    // Native extraction eligibility stays with WannaLeave(); never change
    // timers, inventory, spawn, cache fields or the NPC's position.
    // Default OFF until the first opt-in integration test passes.
    private static bool AiTryObjective(BotOwner bot, BotState state, double now, bool inGroup)
    {
        if (state.AiPendingObjective != NativeObjective.None && (!AiNativeObjectives || now >= state.AiObjectiveUntil))
        {
            state.AiPendingObjective = NativeObjective.None;
            _aiObjectiveExpired++;
        }

        if (!AiNativeObjectives || _aiObjectiveFailed || _healthSensorFailed || inGroup || state.AlliedGroupId >= 0 || now < _aiNextObjective || now < state.AiNextObjective || state.AiPendingObjective != NativeObjective.None)
        {
            CountGoalGate(GoalGate.ObjectivePrecheck);
            return false;
        }

        long started = Stopwatch.GetTimestamp();
        bool invoked = false;
        try
        {
            var mem = bot.Memory;
            var mover = bot.Mover;
            var patrol = bot.PatrollingData;
            var loot = patrol?.LootData;
            var exits = patrol?.ExfiltrationData;
            var request = bot.BotRequestController;
            var group = bot.BotsGroup;
            if (group == null || group.MembersCount != 1 || mem == null || mover == null || patrol == null || loot == null || exits == null || request == null || !state.HealthKnown || state.TrackingOwnMove || !TryNativeDecision(bot, out var decision) || !PeaceDecision(decision) || mem.GoalEnemy != null || mem.IsUnderFire || mem.IsHit(10f) || mover.IsMoving || mover.HasPathAndNoComplete || mover.Pause || mover.Blocked || mover.CurrentState != global::EBotMoverState.Default || request.CurRequest != null || request.HaveActivatedRequests() || bot.ShootData == null || bot.ShootData.Shooting || bot.Medecine == null || bot.Medecine.Using || patrol.CurPatrolPoint?.TargetPoint?.ActionData != null || loot.IsAtLootPoint || loot.CachedLootPoint != null || loot.TargetLootCluster != null || loot.ClusterLootingNow() || exits.CachedExfiltrationPoint != null || (bot.DeadBodyWork != null && bot.DeadBodyWork.ShallUse))
            {
                CountGoalGate(GoalGate.ObjectiveNativeBusy);
                state.AiNextObjective = now + 25;
                return false;
            }

            // One lookup opportunity globally per 15s (25s low budget), and
            // at most one per NPC per 90s, even if the native policy declines.
            state.AiNextObjective = now + 90;
            _aiNextObjective = now + (LowImpact ? 25 : 15);
            // Do not assume LeaveTime uses Unity time or elapsed raid time.
            // Ask the native extraction policy, only for ordinary PMCs.
            bool wantsExit = state.RoleIndex != 0 && bot.Exfiltration != null && bot.Exfiltration.WannaLeave();
            if (wantsExit)
            {
                invoked = true;
                _aiExitSearch++;
                exits.UpdateFindNextExfiltrationPoint();
                if (exits.CachedExfiltrationPoint != null)
                {
                    _aiExitCached++;
                    state.AiPendingObjective = NativeObjective.Extract;
                }
            }
            else if (!state.Wounded && Roll(state, 100) < Math.Max(5, (AiPersona ? Policy(state).LootChance : 40) - (HumanPsychology && !_humanFault && state.Human.Initialized ? state.Human.LootPenalty : 0)))
            {
                invoked = true;
                _aiLootSearch++;
                // The verified overload parameters are maxFarSDist and
                // voxelsRadius. Use conservative inputs, not map-wide scans.
                loot.UpdateFindNextLootPoint(144f, 1);
                if (loot.CachedLootPoint != null || loot.TargetLootCluster != null)
                {
                    _aiLootCached++;
                    state.AiPendingObjective = NativeObjective.Loot;
                }
            }

            if (invoked)
            {
                state.AiObjectiveUntil = now + 60;
                state.NextGoal = Math.Max(state.NextGoal, now + 25);
                state.QuietSince = 0;
                ClearClusterQuiet(state);
                ClearPeaceQuiet(state);
            }

            if (!invoked)
                CountGoalGate(GoalGate.ObjectiveNoLookup);
            return invoked;
        }
        catch
        {
            _aiObjectiveFaults++;
            _aiObjectiveFailed = true;
            state.AiPendingObjective = NativeObjective.None;
            state.NextGoal = Math.Max(state.NextGoal, now + 30);
            // An exception may have occurred after partial native work.
            // Yield this slot instead of issuing a second command.
            return true;
        }
        finally
        {
            _aiMaxObjectiveMs = Math.Max(_aiMaxObjectiveMs, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }

    private static void AiObserveObjective(BotOwner bot, BotState state, double now)
    {
        if (state.AiPendingObjective == NativeObjective.None)
            return;
        if (!AiNativeObjectives || now >= state.AiObjectiveUntil)
        {
            state.AiPendingObjective = NativeObjective.None;
            _aiObjectiveExpired++;
            return;
        }

        if (!TryNativeDecision(bot, out var d))
            return;
        bool adopted = state.AiPendingObjective == NativeObjective.Loot ? d == BotLogicDecision.goToLootPointNode || d == BotLogicDecision.botTakeItem || d == BotLogicDecision.deadBody : d == BotLogicDecision.goToExfiltrationPointNode || d == BotLogicDecision.leaveMap;
        if (!adopted)
            return;
        if (state.AiPendingObjective == NativeObjective.Loot)
            _aiLootAdopted++;
        else
            _aiExitAdopted++;
        state.AiPendingObjective = NativeObjective.None;
    }

    // 2.1: only after the normal peaceful task, group, health and idle checks.
    private static bool _holdFault;
    private static bool HoldRecovery => false;

    private static int _holdEligible, _holdPatrolCalls, _holdPatrolPaths, _holdPatrolStarts, _holdPatrolArrivals, _holdQueueCalls, _holdReplans, _holdChanged, _holdNoStart, _holdFaults, _holdSkipped, _holdNoTarget, _holdQueueStarted, _holdQueueArrived;
    private static void HoldFault(Exception ex)
    {
        if (_holdFault)
            return;
        _holdFault = true;
        _holdFaults++;
        Warn("[AutonomousAI] Hold recovery disabled until raid close: " + ex.GetType().Name);
    }

    private static bool StableHold(BotState state, double now)
    {
        double since = state.ClusterEligible ? state.ClusterQuietSince : state.PeaceQuietSince;
        return since > 0 && now - since >= 30 && state.HealthKnown && !state.Wounded;
    }

    private static void ReconsiderHold(BotOwner bot, BotState state, double now)
    {
        if (!HoldRecovery || now < state.NextHoldReview)
            return;
        try
        {
            var brain = bot.Brain?.BaseBrain;
            var mem = bot.Memory;
            if (brain == null || bot.PatrollingData?.CurPatrolPoint?.ActionData != null || mem == null || mem.GoalEnemy != null || mem.IsUnderFire || mem.IsHit(10f) || !TryNativeDecision(bot, out var d) || d != BotLogicDecision.holdPosition)
                return;
            state.NextHoldReview = now + 45;
            brain.CalcActionNextFrame();
            _holdReplans++;
        }
        catch (Exception ex)
        {
            HoldFault(ex);
        }
    }

    private static bool Native22 => false;

    private static int _deferFollower, _patrolChecked, _patrolCooldown, _patrolActivity, _patrolGroup, _patrolMissing, _patrolScript, _patrolOwner, _patrolRange, _patrolFloor, _patrolRepeat, _patrolConflict, _patrolChosen, _tooNear, _tooFar, _floorDiff, _extraPoints;
    private static bool TryPatrolResumeTarget(BotOwner bot, BotState state, double now, Vector3 origin, out Vector3 destination)
    {
        destination = default;
        if (!HoldRecovery || !DirectNavigation || !TryNativeDecision(bot, out var d) || d != BotLogicDecision.holdPosition)
            return false;
        _patrolChecked++;
        if (now < state.NextHoldPatrol || !StableHold(state, now))
        {
            _patrolCooldown++;
            return false;
        }

        try
        {
            var patrol = bot.PatrollingData;
            var point = patrol?.CurPatrolPoint;
            var target = point?.TargetPoint;
            if (patrol == null || !patrol.IsActivated || patrol.Status != global::PatrolStatus.go)
            {
                _patrolActivity++;
                return false;
            }

            if (bot.BotsGroup != null && bot.BotsGroup.MembersCount > 1)
            {
                _patrolGroup++;
                return false;
            }

            if (patrol.PatrolPathControl == null || point == null || target == null || bot.Brain?.BaseBrain == null)
            {
                _patrolMissing++;
                return false;
            }

            if (point.ActionData != null || target.ActionData != null)
            {
                _patrolScript++;
                return false;
            }

            if (target.Owner != null && target.Owner.Id != bot.Id)
            {
                _patrolOwner++;
                return false;
            }

            var pos = point.Position;
            var delta = pos - origin;
            float radius = Native22 && !LowImpact ? 36f : 30f;
            if (!Finite(pos) || delta.sqrMagnitude < 9f || delta.sqrMagnitude > radius * radius)
            {
                _patrolRange++;
                return false;
            }

            if (Math.Abs(delta.y) > 1.8f)
            {
                _patrolFloor++;
                return false;
            }

            if (RecentlyRejected(state, pos, now))
            {
                _patrolRepeat++;
                return false;
            }

            foreach (var entry in LocalWatches)
                if (entry.State.TrackingOwnMove && (entry.State.RequestedDestination - pos).sqrMagnitude < 4f)
                {
                    _patrolConflict++;
                    return false;
                }

            _patrolChosen++;
            destination = pos;
            return true;
        }
        catch (Exception ex)
        {
            HoldFault(ex);
            return false;
        }
    }

    private static void AiReset()
    {
        foreach (var p in AiCounts)
            p.Clear();
        _deferFollower = 0;
        _patrolChecked = _patrolCooldown = _patrolActivity = _patrolGroup = _patrolMissing = _patrolScript = _patrolOwner = 0;
        _patrolRange = _patrolFloor = _patrolRepeat = _patrolConflict = _patrolChosen = _tooNear = _tooFar = _floorDiff = _extraPoints = 0;
        _holdFault = false;
        _holdEligible = _holdPatrolCalls = _holdPatrolPaths = _holdPatrolStarts = _holdPatrolArrivals = 0;
        _holdQueueCalls = _holdReplans = _holdChanged = _holdNoStart = _holdFaults = _holdSkipped = _holdNoTarget = _holdQueueStarted = _holdQueueArrived = 0;
        _aiThrottled = _aiObjectiveFailed = false;
        _aiWindowSeconds = _aiThrottleSeconds = _aiNextObjective = _aiMaxObjectiveMs = 0;
        _aiWindowFrames = _aiBadWindows = _aiGoodWindows = _aiDownshifts = _aiUpshifts = _aiBudgetWindows = _aiPeaceSkips = 0;
        _aiQueueCalls = _aiDirectTrials = _aiQueueStalls = _aiDirectFallbacks = _aiFairDeferred = 0;
        _aiSurvivalProtect = _aiRestHealth = _aiRestVariety = _aiLootSearch = _aiLootCached = _aiLootAdopted = 0;
        _aiExitSearch = _aiExitCached = _aiExitAdopted = _aiObjectiveFaults = _aiObjectiveExpired = 0;
    }

    private static ConfigEntry<bool>? _adaptiveEnabled;
    private static bool Adaptive => _adaptiveEnabled?.Value ?? true;

    internal static void Bind(ConfigFile config)
    {
        try
        {
            _adaptiveEnabled = config.Bind("Advanced AI", "Adaptive NPC behavior", true, "Bounded native cover, protection, group coordination and adaptive retries. Off restores original AI decisions.");
            _groupLeadership = config.Bind("Advanced AI", "Squad leadership", true, "Elect an advisory leader of existing ordinary NPC groups; preserve native membership and hostility.");
            _coverRecoveryEnabled = config.Bind("Advanced AI", "Tactical movement recovery", true, "Help stationary NPCs move to cover already selected by the game.");
            _aiPersonaEnabled = config.Bind("Advanced AI", "Autonomous personalities", true, "Use individual NPC archetypes for advisory squad leadership.");
            _aiFairEnabled = config.Bind("Advanced AI", "Personal contact guard", true, "Supplementary combat decisions require personal contact or native immediate pressure. Native perception and damage are unchanged.");
            _aiBudgetEnabled = config.Bind("Advanced AI", "Adaptive frame budget", true, "Balanced mode temporarily uses the existing LowImpact tick budget when sustained frame time is high. No bot sleeping.");
            _processingBudget = config.Bind("Advanced AI", "Processing budget", ProcessingBudget.Balanced, "Balanced: up to 3 NPCs per 0.25 sec. LowImpact: up to 2 per 0.35 sec, longer intervals for navigation and fewer hiding tests.");
            _targetFps = config.Bind("Performance", "Target FPS", 60, new ConfigDescription("Adaptive load shedding target; no change to the game's FPS cap.", new AcceptableValueRange<int>(30, 120)));
            _priorityScheduling = config.Bind("Performance", "World activity priority", true, "Prioritize NPCs with native activity anywhere on the map; preserve round-robin discovery. No distance-to-player culling.");
            BindHuman(config);
            _performanceDiagnostics = config.Bind("Performance", "Raid performance summary", false, "One aggregate timing summary at raid close. No extra files, no continuous logging.");
        }
        catch (Exception ex)
        {
            Warn("Advanced AI config skipped: " + ex.GetType().Name);
        }
    }

    private static readonly Action<float> FrameHandler = OnFrame;
    private static readonly Action DisposeHandler = OnDisposed;
    private static readonly Dictionary<int, BotState> States = new();
    private static readonly Dictionary<int, GroupState> Groups = new();
    private static ManualLogSource? _log;
    private static double _nextCoverQuery;
    private static int _coverAttempts;
    private static int _coverRejected;
    private static int _pathRejected;
    private static GameWorld? _world;
    private static bool _disposeSubscribed;
    private static bool _frameSubscribed;
    private static bool _disabled;
    private static double _nextTick;
    private static double _started;
    private static int _cursor;
    private static int _errors;
    private static int _defensiveOrders;
    private static int _groupMoves;
    private static int _soloMoves;
    private static int _supportOrders;
    private static bool _reportedBots;
    private static bool _reportedNoBots;
    private static bool _reportedAction;
    private static int _emptyCover, _filteredCover, _unsafeCover, _stalledMoves, _arrivedMoves, _healthDefenses, _pressureDefenses;
    private static bool _healthSensorFailed, _pressureSensorFailed;
    private static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    // Stable variation for a profile, with no background computation or RNG state.
    internal static int Temperament(string profileId)
    {
        uint hash = 2166136261;
        foreach (char ch in profileId)
            hash = unchecked((hash ^ ch) * 16777619);
        return (int)(hash % 4);
    }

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

        if (state.PeaceQuietSince == 0 || now - state.PeaceQuietLast > (LowImpact ? 25 : 18) || (state.PeaceQuietDecision != decision && !(PeaceDecision(state.PeaceQuietDecision) && PeaceDecision(decision))) || Math.Abs(stamp - state.PeaceQuietStamp) > 0.001 || (position - state.PeaceQuietPosition).sqrMagnitude > 0.25f)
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

    private static Activity ReadNativeActivity(BotOwner bot, BotState? state = null, bool countCached = false, bool sample = false)
    {
        double previousQuiet = state?.QuietFallbackSince ?? 0;
        double previousSample = state?.QuietFallbackLast ?? 0;
        if (state != null)
        {
            state.QuietFallbackSince = 0;
            state.QuietFallbackLast = 0;
            state.ClusterEligible = false;
        }

        // Every early return invalidates the quiet-cluster proof, except the
        // explicitly verified stationary cluster branch. Real tasks always win.
        Activity Other(Activity activity)
        {
            ClearClusterQuiet(state);
            ClearPeaceQuiet(state);
            return activity;
        }

        var mem = bot.Memory;
        var mover = bot.Mover;
        if (mem == null || mover == null)
            return Other(Activity.Unknown);
        if (mem.GoalEnemy != null || mem.IsUnderFire)
            return Other(Activity.Alert);
        var medicine = bot.Medecine;
        if (medicine == null)
            return Other(Activity.Unknown);
        if (medicine.Using)
            return Other(Activity.Healing);
        var patrol = bot.PatrollingData;
        if (patrol == null || patrol.LootData == null || patrol.ExfiltrationData == null)
            return Other(Activity.Unknown);
        var loot = patrol.LootData;
        bool known = TryNativeDecision(bot, out var decision);
        if (!known && sample)
            _unknownDecision++;
        bool quiet = known && QuietDecision(decision);
        if (known)
        {
            if (decision == BotLogicDecision.goToLootPointNode || decision == BotLogicDecision.deadBody || decision == BotLogicDecision.botTakeItem || decision == BotLogicDecision.botDropItem)
            {
                if (sample)
                    _realLootDecision++;
                return Other(Activity.Loot);
            }

            if (decision == BotLogicDecision.goToExfiltrationPointNode || decision == BotLogicDecision.leaveMap)
                return Other(Activity.Extract);
            if (decision == BotLogicDecision.heal || decision == BotLogicDecision.healStimulators || decision == BotLogicDecision.healAnotherTarget || decision == BotLogicDecision.eatDrink || decision == BotLogicDecision.repairMalfunction)
                return Other(Activity.Healing);
        }

        if (loot.IsAtLootPoint)
        {
            if (sample)
                _realLootPoint++;
            return Other(Activity.Loot);
        }

        bool clusterFlag;
        try
        {
            if (bot.DeadBodyWork != null && bot.DeadBodyWork.ShallUse)
            {
                if (sample)
                    _realDeadBody++;
                return Other(Activity.Loot);
            }

            clusterFlag = loot.ClusterLootingNow();
        }
        catch
        {
            return Other(Activity.Unknown);
        }

        if (clusterFlag && sample)
            _clusterFlagSamples++;
        var point = loot.CachedLootPoint;
        var cluster = loot.TargetLootCluster;
        bool cached = point != null || (cluster != null && !cluster.Looted);
        if (patrol.ExfiltrationData.CachedExfiltrationPoint != null)
            return Other(Activity.Extract);
        var requests = bot.BotRequestController;
        // A cluster reservation is distinct from an active loot node. Even
        // without the cluster flag, a cached cluster can outlive a native task.
        // Never reinterpret a cached individual point as empty.
        if (clusterFlag || cluster != null)
        {
            ClearPeaceQuiet(state);
            if (sample)
            {
                _reservationSamples++;
                if (!clusterFlag)
                    _reservationNoFlag++;
            }

            // A native completed cluster is a stronger signal than a long
            // lived reservation flag; it is not permission to stop a task.
            bool completed = cluster != null && cluster.Looted && point == null;
            bool patrolQuiet = patrol.IsActivated && (patrol.Status == global::PatrolStatus.stay || patrol.Status == global::PatrolStatus.pause);
            // An explicit peaceful brain decision can establish a quiet
            // reservation even when the patrol flag is inactive or still says
            // go. Require longer stable evidence if the cluster is unfinished.
            // A hold outside stopped patrol requires extended stable proof.
            bool knownPeace = known && PeaceDecision(decision);
            // Some peaceful hold nodes keep patrol status "go" even when
            // there is no individual loot point or active route. Require
            // stricter evidence than ordinary quiet patrol and exclude script anchors.
            bool extendedHold = known && decision == BotLogicDecision.holdPosition && !patrolQuiet;
            bool scripted = known && decision == BotLogicDecision.holdPosition && patrol.CurPatrolPoint?.TargetPoint?.ActionData != null;
            bool patrolEligible = quiet && !scripted && (patrolQuiet || knownPeace || extendedHold);
            if (sample && scripted)
                _scriptedReservations++;
            if (sample && completed)
                _completedLootSamples++;
            // A cluster flag is often long lived. Never discard an actual loot
            // node, active point, extraction, healing, movement or queued request.
            // Own movement is classified separately from passive reservations.
            if (state != null && state.TrackingOwnMove && state.MovePurpose != MoveKind.Combat && LocalTaskVeto(bot, state, false) == LocalVeto.None)
                return Other(Activity.Moving);
            // Prioritize one blocking reason per periodic sample. This avoids
            // guessing from an aggregate cluster flag which guard is dominant.
            bool candidate = false;
            if (state == null || !quiet)
            {
                if (sample)
                    _reservationDecision++;
            }
            else if (point != null)
            {
                if (sample)
                    _reservationPoint++;
            }
            else if (requests == null || requests.CurRequest != null || requests.HaveActivatedRequests())
            {
                if (sample)
                    _reservationRequest++;
            }
            else if (state.TrackingOwnMove || mover.IsMoving || mover.HasPathAndNoComplete)
            {
                if (sample)
                    _reservationMoving++;
            }
            else if (mover.Blocked || mover.Pause || mover.CurrentState != global::EBotMoverState.Default)
            {
                if (sample)
                    _reservationMover++;
            }
            else if (!patrolEligible)
            {
                if (sample)
                    _reservationPatrol++;
            }
            else if (bot.ShootData == null || bot.ShootData.Shooting || mem.IsHit(10f))
            {
                if (sample)
                    _reservationShooting++;
            }
            else
                candidate = true;
            if (candidate && state != null)
            {
                double now = Now, stamp = mover.LastPathSetTime, begin = loot.BeginLootClusterTime;
                var position = bot.Position;
                int id = cluster == null ? -1 : cluster.ClusterId;
                if (Finite(position) && double.IsFinite(stamp) && double.IsFinite(begin))
                {
                    if (state.ClusterQuietSince == 0 || now - state.ClusterQuietLast > (LowImpact ? 25 : 18) || state.ClusterId != id || (state.ClusterQuietDecision != decision && !(PeaceDecision(state.ClusterQuietDecision) && knownPeace)) || state.ClusterCompletedSnapshot != completed || Math.Abs(stamp - state.ClusterQuietStamp) > 0.001 || Math.Abs(begin - state.ClusterBegin) > 0.001 || (position - state.ClusterQuietPosition).sqrMagnitude > 0.25f)
                    {
                        state.ClusterQuietSince = now;
                        state.ClusterQuietPosition = position;
                        state.ClusterQuietStamp = stamp;
                        state.ClusterBegin = begin;
                        state.ClusterId = id;
                        state.ClusterQuietDecision = decision;
                        state.ClusterCompletedSnapshot = completed;
                    }

                    state.ClusterQuietLast = now;
                    if (sample)
                        _clusterQuietSamples++;
                    // Do not label an unevidenced hold as idle. Only a
                    // stable hold without an active point or scripted anchor qualifies.
                    double minimum = extendedHold ? 30 : (completed ? 12 : ClusterQuietSeconds);
                    if (now - state.ClusterQuietSince >= minimum)
                    {
                        state.ClusterEligible = true;
                        if (sample)
                        {
                            _clusterEligibleSamples++;
                            _reservationReady++;
                            if (completed)
                                _completedLootEligible++;
                            if (extendedHold)
                                _holdReservations++;
                        }

                        return Activity.Idle;
                    }

                    if (sample)
                    {
                        _passiveReservations++;
                        _reservationStabilizing++;
                    }

                    return Activity.Patrol; // pending proof, not proven active looting
                }
            }

            if (sample)
                _realLootCluster++;
            return Other(Activity.Loot);
        }

        ClearClusterQuiet(state);
        if (requests != null && requests.CurRequest != null)
        {
            if (state != null && state.TrackingOwnMove && SameRequest(requests.CurRequest, state.RequestedDestination))
            {
                ClearPeaceQuiet(state);
                return Activity.Moving;
            }

            ClearPeaceQuiet(state);
            return Activity.Patrol;
        }

        if (mover.IsMoving)
        {
            if (state != null)
                ClearDormantPath(state);
            ClearPeaceQuiet(state);
            return Activity.Moving;
        }

        bool stoppedPatrol = patrol.IsActivated && (patrol.Status == global::PatrolStatus.stay || patrol.Status == global::PatrolStatus.pause);
        if (mover.HasPathAndNoComplete)
        {
            ClearPeaceQuiet(state);
            if (state == null || state.TrackingOwnMove || !quiet || !stoppedPatrol)
            {
                if (state != null)
                    ClearDormantPath(state);
                return Activity.Moving;
            }

            if (!ObserveDormantPath(bot, mover, state, Now))
                return Activity.Moving;
        }
        else if (state != null)
            ClearDormantPath(state);
        // Never take a new local goal while an actual loot point or unfinished
        // cluster is cached outside the verified cluster-reservation branch.
        if (cached)
        {
            if (sample)
                _cachedLootUncertain++;
            ClearPeaceQuiet(state);
            return Activity.Loot;
        }

        if (state != null && known && (PeaceDecision(decision) || (decision == BotLogicDecision.holdPosition && patrol.CurPatrolPoint?.TargetPoint?.ActionData == null)) && !mover.HasPathAndNoComplete && !mover.Pause && !mover.Blocked && mover.CurrentState == global::EBotMoverState.Default && requests != null && requests.CurRequest == null && !requests.HaveActivatedRequests() && bot.ShootData != null && !bot.ShootData.Shooting && !state.TrackingOwnMove)
            return ObservePeaceQuiet(bot, mover, state, decision, Now, sample, !patrol.IsActivated) ? Activity.Idle : Activity.Patrol;
        ClearPeaceQuiet(state);
        if (!quiet)
        {
            if (known || _decisionSensorFailed || state == null || !patrol.IsActivated || patrol.Status != global::PatrolStatus.stay || cached || mover.HasPathAndNoComplete || requests == null || requests.CurRequest != null || requests.HaveActivatedRequests())
                return known ? Activity.Patrol : Activity.Unknown;
            double stamp = Now;
            state.QuietFallbackSince = previousQuiet > 0 && stamp - previousSample <= 25 ? previousQuiet : stamp;
            state.QuietFallbackLast = stamp;
            if (stamp - state.QuietFallbackSince < 20)
                return Activity.Unknown;
            if (sample)
                _stableQuietWithoutDecision++;
            return Activity.Idle;
        }

        if (!stoppedPatrol || (known && decision == BotLogicDecision.holdPosition && patrol.CurPatrolPoint?.TargetPoint?.ActionData != null))
            return Activity.Patrol;
        if (countCached && cached)
            _cachedLootIdle++;
        if (sample)
            _quietPatrol++;
        return Activity.Idle;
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
        }
        catch (Exception ex)
        {
            _activitySensorFailed = true;
            Warn("[DynamicWorld] Native activity observation unavailable: " + ex.GetType().Name);
        }
    }

    private sealed class BotState
    {
        public HumanState Human;
        public double NextHuman;
        public Archetype AiArchetype;
        public NativeObjective AiPendingObjective;
        public double AiNextObjective, AiObjectiveUntil, AiDirectTrialUntil, AiNextPeaceTick;
        public int AiRestStreak;
        public double NextHoldReview, NextHoldPatrol;
        public bool HoldRoute, HoldPatrol, HoldChanged;
        public string ProfileId = "";
        public string EnemyId = "";
        public double LastVisible = double.NegativeInfinity;
        public double NextDecision;
        public Vector3 RejectedDestination;
        public double RejectedUntil;
        public Vector3 PreviousRejectedDestination;
        public double PreviousRejectedUntil;
        public double NextActivity, LastSeen, QuietFallbackSince, QuietFallbackLast;
        public int FailStreak;
        public double IdleSince;
        public double NextHealth;
        public double NextSoloPressure;
        public bool SoloOutnumbered;
        public bool Wounded;
        public bool HealthKnown;
        public bool TrackingOwnMove;
        public Vector3 RequestedDestination;
        public Vector3 ProgressPosition;
        public double LastProgress;
        public double MoveExpires;
        public Vector3 MoveOrigin;
        public bool MoveObserved;
        public double NextMoveActivityCheck;
        public int LocalFailures;
        public double LocalRetryAfter;
        public int Character;
        public uint RandomState;
        public int Adaptation;
        public double NextAdaptationDecay;
        public bool TacticPending;
        public BotCurrentTactic RequestedTactic;
        public double TacticObserveAfter, TacticObserveUntil;
        public bool RequestObserved, GroupLocal;
        public bool DirectAmbientMove, LocalStarted, CoreOwnMove;
        public int AllianceMisses;
        public double PreferQueueUntil, IssuedClusterBegin;
        public bool IssuedClusterFlag;
        public int IssuedClusterId = -1;
        public bool IssuedClusterCompleted;
        public double PathLostSince, CoverProbeUntil, NextCoverProbe;
        public bool NativeCoverMove, CoverStarted;
        public double CoverIdleSince, CoverIdleLast, NextCoverRecovery, NextCoverIntent;
        public Vector3 CoverIdlePosition;
        public double CoverIdleStamp;
        public BotLogicDecision CoverIdleDecision;
        public bool CoverIdleImpostor, OwnCoverMove, ImpostorCoverMove;
        public double ClusterQuietSince, ClusterQuietLast, ClusterQuietStamp, ClusterBegin;
        public int ClusterId;
        public Vector3 ClusterQuietPosition;
        public BotLogicDecision ClusterQuietDecision;
        public bool ClusterEligible, ClusterOwnMove;
        public bool PreparedCover, PreparedIndependent, PlannedCoverMove;
        public Vector3 LastCombatCover;
        public double LastCombatCoverUntil;
        public Vector3 PreparedDestination, PreparedOrigin;
        public double PreparedUntil;
        public int PreparedId;
        public float CoverInitialDistance;
        public int CoverTargetId;
        public int RoleIndex;
        public int AlliedGroupId = -1;
        public double NextAlliance, AllianceUntil, NextAllianceValidation;
        public int PendingAlliedGroupId = -1;
        public double PendingAllianceUntil;
        public double RouteStamp, RouteMismatchSince, MoveIssued;
        public bool RouteMatched;
        public double BestDistance;
        public double DormantSince, DormantStamp;
        public Vector3 DormantPosition;
        public bool DormantPath, FollowGoal;
        public MoveKind MovePurpose;
        public double NextGoal;
        public double QuietProbeSampleAt;
        public bool QuietProbeSampled, QuietProbeIdle;
        public double QuietSince;
        public int CoverCursor, CoverSearchTier, PatrolCursor;
        public double PeaceQuietSince, PeaceQuietLast, PeaceQuietStamp;
        public Vector3 PeaceQuietPosition;
        public BotLogicDecision PeaceQuietDecision;
        public bool ClusterCompletedSnapshot, PatrolOwnMove, ClusterMoveCompleted;
        public int ClusterMoveId;
        public Vector3 LastVisit;
        public bool HasLastVisit;
        public Vector3 PreviousVisit;
        public bool HasPreviousVisit;
    }

    private sealed class GroupState
    {
        public double NextMove;
        public double NextPressure;
        public bool Outnumbered;
        public double SupportUntil;
        public int MovingBot;
        public string EnemyId = "";
        public int LeaderId = -1;
        public string LeaderProfile = "";
        public IBotOwner? Leader;
        public SquadStyle Style;
        public double NextRoster, LastRoster, LastSeen;
        public bool RosterValid;
        public int RosterCount, PreferredMoverId = -1;
        public bool CommandPending;
        public double CommandUntil;
        public string CommandEnemy = "";
        public double NextHumanSpeech;
        public double NextLocalMove;
        public int LocalMoverId = -1;
    }

    public static void Initialize(ManualLogSource logger)
    {
        _log = logger;
        Info("Local raid AI active.");
        Info("Persistent NPC memory disabled; raid-local tactical state only.");
        Info("[AutonomousAI] Living Tarkov 2.3.3 Psychophysiology CORE ONLY preview (fictional local mood and peaceful goals).");
    }

    public static void ProcessWorld(object world)
    {
        if (world is not GameWorld game || game == null)
            return;
        if (_world != null && _world == game && _frameSubscribed)
            return;
        Reset();
        try
        {
            // A base GameWorld wrapper may represent a native ClientLocalGameWorld.
            // Do not run the mod in a network raid.
            if (game.TryCast<ClientLocalGameWorld>() == null)
            {
                Info("Skipped: not ClientLocalGameWorld.");
                return;
            }

            // Narration/cutscene worlds also derive from ClientLocalGameWorld.
            // Do not attach raid events in those scenes.
            if (game.TryCast<global::NarrateGameWorld>() != null)
            {
                Info("Skipped: NarrateGameWorld (not a raid).");
                return;
            }

            _world = game;
            _started = Now;
            GameWorld.OnDispose += DisposeHandler;
            _disposeSubscribed = true;
            game.OnLateUpdate += FrameHandler;
            _frameSubscribed = true;
            Info("Native tactical event attached.");
        }
        catch (Exception ex)
        {
            Reset();
            Warn("Could not attach native event: " + ex.Message);
        }
    }

    // Retained for compatibility with old callers. All commands are issued from
    // OnLateUpdate, not from arbitrary worker threads or spawn callbacks.
    public static void ProcessBot(object botOwner)
    {
    }

    private static void InspectBot(BotOwner bot, double now, bool lowImpact, bool priority)
    {
        if (bot == null || bot.IsDead || bot.BotState != EBotState.Active)
            return;
        int id = bot.Id;
        var role = bot.Role;
        bool ordinary = OrdinaryRole(role);
        string profileId = bot.ProfileId ?? "";
        if (!States.TryGetValue(id, out var state) || state.ProfileId != profileId)
        {
            bool fresh = state == null;
            if (States.Count >= MaxStates && fresh)
                return;
            state = new BotState
            {
                ProfileId = profileId,
                Character = Temperament(profileId),
                RandomState = ProfileSeed(profileId),
                RoleIndex = RoleIndex(role),
                AiArchetype = ArchetypeFor(profileId),
                NextGoal = now + 15
            };
            States[id] = state;
            if (fresh)
                BotGc.Enqueue(id);
            _stateRecords++;
            _peakStates = Math.Max(_peakStates, States.Count);
            if (ordinary)
            {
                Metrics(state).Seen++;
                Personality(state).Seen++;
                AC(state).Seen++;
            }

            if (!_reportedBots)
            {
                _reportedBots = true;
                Info("First live BotOwner resolved. NPCs inspected: 1");
            }
        }

        state.LastSeen = now;
        if (priority)
            _priorityVisits++;
        else
            _sweepVisits++;
        var memory = ordinary ? bot.Memory : null;
        if (!ordinary || memory == null)
            return;
        if (Adaptive)
        {
            bool pending = state.TrackingOwnMove || state.PreparedCover || state.TacticPending || state.AiPendingObjective != NativeObjective.None;
            var contact = memory.GoalEnemy;
            bool high = WorldBudget.IsPriority(contact != null, memory.IsUnderFire, pending);
            if (PerformanceDiagnostics && contact != null)
            {
                if (string.IsNullOrEmpty(_diagnosticPlayerProfile))
                    _diagnosticPlayerProfile = _world?.MainPlayer?.ProfileId ?? "";
                string targetProfile = contact.ProfileId ?? "";
                if (string.IsNullOrEmpty(targetProfile) || string.IsNullOrEmpty(_diagnosticPlayerProfile))
                    _unknownContactSamples++;
                else if (targetProfile == _diagnosticPlayerProfile)
                    _playerContactSamples++;
                else
                    _npcContactSamples++;
            }

            // Quiet NPCs remain in the native game simulation, and are checked by the
            // rotating world sweep; only our extra reasoning can sleep between checks.
            if (AiGovernor && !high && now < state.AiNextPeaceTick)
            {
                _aiPeaceSkips++;
                return;
            }

            state.AiNextPeaceTick = now + WorldBudget.QuietInterval(lowImpact);
            // Activity sampling serves experimental idle/loot features or diagnostics.
            // Those are hard-disabled in this release; the combat path does not need
            // the extra diagnostic sensor on peaceful bots.
            if (high || IdleGoals || AiNativeObjectives || PerformanceDiagnostics)
                ObserveActivity(bot, state, now);
            ApplyNativeTactics(bot, state, now);
            if (PriorityScheduling && (high || state.TrackingOwnMove || state.TacticPending))
                if (!PriorityRoster.Offer(id, (bot, state)))
                    _priorityOverflow++;
        }
        else
        {
            state.QuietSince = 0;
            CancelAmbientTracking(state);
            LeaveAssociation(state);
            state.CoverIdleSince = state.CoverIdleLast = 0;
            ClearClusterQuiet(state);
            ClearPeaceQuiet(state);
            if (state.PreparedCover)
            {
                ClearPreparedCover(state, true);
                _preparedAbandoned++;
            }

            if (state.TrackingOwnMove && state.MovePurpose == MoveKind.Combat)
            {
                _combatInterrupted++;
                if (state.NativeCoverMove)
                    _coverInterrupted++;
            }

            state.TrackingOwnMove = false;
            state.MovePurpose = MoveKind.None;
        }
    }

    private static bool InspectPriority(double now, bool lowImpact)
    {
        if (!PriorityScheduling || !Adaptive)
            return false;
        int probes = Math.Min(4, PriorityRoster.Count);
        for (int p = 0; p < probes; p++)
        {
            if (!PriorityRoster.Take(out int id, out var item))
                break;
            try
            {
                if (!States.TryGetValue(id, out var state) || !ReferenceEquals(state, item.State) || item.Bot == null || item.Bot.IsDead || item.Bot.BotState != EBotState.Active || item.Bot.ProfileId != state.ProfileId)
                    continue;
                if (now - state.LastSeen < WorldBudget.PriorityInterval(lowImpact))
                {
                    PriorityRoster.Offer(id, item);
                    continue;
                }

                try
                {
                    InspectBot(item.Bot, now, lowImpact, true);
                }
                catch
                {
                    _priorityFaults++;
                }

                return true; // one priority processing slot consumed even if a native call fails
            }
            catch
            {
                // A stale native wrapper must not disable the entire AI.
                _priorityFaults++;
            }
        }

        return false;
    }

    private static void PruneWorldState(double now, int population)
    {
        // Incremental bounded cleanup; never scan collections to determine liveness.
        // TTL is much longer than the worst normal sweep for the current population.
        if (now < _nextGc)
            return;
        _nextGc = now + 2;
        double ttl = WorldBudget.StaleAfter(population);
        int n = Math.Min(4, BotGc.Count);
        for (int i = 0; i < n; i++)
        {
            int id = BotGc.Dequeue();
            if (!States.TryGetValue(id, out var state))
                continue;
            bool pending = (state.TrackingOwnMove && now < state.MoveExpires + 15) || (state.PreparedCover && now < state.PreparedUntil + 15) || (state.TacticPending && now < state.TacticObserveUntil + 15);
            if (now - state.LastSeen > ttl && !pending)
            {
                States.Remove(id);
                _statesPruned++;
                continue;
            }

            BotGc.Enqueue(id);
        }

        n = Math.Min(2, GroupGc.Count);
        for (int i = 0; i < n; i++)
        {
            int id = GroupGc.Dequeue();
            if (!Groups.TryGetValue(id, out var group))
                continue;
            bool moving = States.TryGetValue(group.MovingBot, out var m) && m.TrackingOwnMove && now < m.MoveExpires + 15;
            if (now - group.LastSeen > ttl && !moving)
            {
                Groups.Remove(id);
                _groupsPruned++;
                continue;
            }

            GroupGc.Enqueue(id);
        }
    }

    private static void OnFrame(float deltaTime)
    {
        if (_world == null || _disabled)
            return;
        if ((AiGovernor && Adaptive && _processingBudget?.Value != ProcessingBudget.LowImpact) || PerformanceDiagnostics)
            SampleFrame();
        else if (_aiThrottled || _aiWindowFrames > 0)
        {
            _aiThrottled = false;
            _aiWindowFrames = _aiBadWindows = _aiGoodWindows = 0;
            _aiWindowSeconds = 0;
        }

        double now = Now;
        if (now < _nextTick)
            return;
        bool lowImpact = LowImpact;
        _nextTick = now + WorldBudget.Tick(lowImpact);
        long tickStart = Stopwatch.GetTimestamp();
        _ticks++;
        try
        {
            var players = _world.AllAlivePlayersList;
            if (players == null || players.Count == 0)
                return;
            int count = players.Count;
            void InspectSweep()
            {
                if (_cursor >= count)
                    _cursor = 0;
                var player = players[_cursor++];
                if (player == null || !player.IsAI)
                    return;
                var data = player.AIData;
                if (data == null)
                    return;
                var bot = data.BotOwner;
                if (bot != null)
                    InspectBot(bot, now, lowImpact, false);
            }

            if ((!Adaptive || !PriorityScheduling) && PriorityRoster.Count > 0)
                PriorityRoster.Clear();
            int budget = Math.Min(count, WorldBudget.Slots(lowImpact));
            int sweep = PriorityScheduling && Adaptive ? Math.Min(budget, WorldBudget.SweepSlots(lowImpact)) : budget;
            double limit = lowImpact ? 0.75 : 1.5;
            // Keep at least one rotating discovery visit on every nonempty tick.
            int used = 0;
            for (; used < sweep && !_disabled; used++)
            {
                if (used > 0 && Stopwatch.GetElapsedTime(tickStart).TotalMilliseconds >= limit)
                {
                    _budgetYields++;
                    break;
                }

                try
                {
                    InspectSweep();
                }
                catch (Exception ex)
                {
                    Fault(ex);
                }
            }

            if (!_disabled && used == sweep && used < budget && Stopwatch.GetElapsedTime(tickStart).TotalMilliseconds < limit)
            {
                bool consumed = InspectPriority(now, lowImpact);
                if (!consumed && Stopwatch.GetElapsedTime(tickStart).TotalMilliseconds < limit)
                    try
                    {
                        InspectSweep();
                    }
                    catch (Exception ex)
                    {
                        Fault(ex);
                    }
            }

            if (!_disabled && Stopwatch.GetElapsedTime(tickStart).TotalMilliseconds < (lowImpact ? 0.5 : 1.0))
                PruneWorldState(now, count);
            // Observe at most one in-flight cover move, after the regular
            // rotating sample. No global per-frame AI scans or new worker.
            if (!_disabled && Adaptive && CoverRecovery && now >= _nextWatch && Stopwatch.GetElapsedTime(tickStart).TotalMilliseconds < (lowImpact ? 0.75 : 1.5))
            {
                _nextWatch = now + (lowImpact ? 0.7 : 0.25);
                WatchOneCoverMove(now);
            }

            if (!_disabled && Adaptive && now >= _nextLocalWatch && Stopwatch.GetElapsedTime(tickStart).TotalMilliseconds < (lowImpact ? 0.65 : 1.35))
            {
                _nextLocalWatch = now + (lowImpact ? 0.7 : 0.5);
                WatchOneLocalMove(now);
            }

            if (!_disabled && Adaptive && CoverRecovery && !_coverWaitFailed && now >= _nextCoverWait && Stopwatch.GetElapsedTime(tickStart).TotalMilliseconds < (lowImpact ? 0.65 : 1.35))
            {
                _nextCoverWait = now + (lowImpact ? 0.9 : 0.5);
                WatchOneCoverOpportunity(now);
            }

            if (!_disabled && Stopwatch.GetElapsedTime(tickStart).TotalMilliseconds < (lowImpact ? 0.65 : 1.35))
                TickHumanReply(now);
            if (!_disabled)
                MiTick(now, tickStart, lowImpact);
            if (!_disabled)
                SiTick(now, tickStart, lowImpact);
            if (!_reportedBots && !_reportedNoBots && now - _started > 20)
            {
                _reportedNoBots = true;
                Warn("No active BotOwner resolved yet. Retrying at limited rate.");
            }
        }
        catch (Exception ex)
        {
            Fault(ex);
        }
        finally
        {
            if (PerformanceDiagnostics)
            {
                _diagnosticsSampled = true;
                double ms = Stopwatch.GetElapsedTime(tickStart).TotalMilliseconds;
                _totalTickMs += ms;
                _maxTickMs = Math.Max(_maxTickMs, ms);
                TickHistogram[Math.Min(TickHistogram.Length - 1, (int)Math.Ceiling(ms * 10))]++;
                if (ms > 2)
                    _slowTicks++;
                _timedTicks++;
            }
        }
    }

    private static void SampleFrame()
    {
        if (_frameSensorFailed)
            return;
        try
        {
            int frame = UnityEngine.Time.frameCount;
            if (frame == _lastFrame)
                return;
            _lastFrame = frame;
            float seconds = UnityEngine.Time.unscaledDeltaTime;
            if (!float.IsFinite(seconds) || seconds <= 0 || seconds > 10)
            {
                _badFrames++;
                return;
            }

            AiBudgetSample(seconds);
            if (!PerformanceDiagnostics)
                return;
            _diagnosticsSampled = true;
            double ms = seconds * 1000.0;
            _frameSamples++;
            _frameSeconds += seconds;
            _frameMaxMs = Math.Max(_frameMaxMs, ms);
            FrameHistogram[Math.Min(FrameHistogram.Length - 1, (int)Math.Ceiling(ms))]++;
            if (ms > 33.333)
                _slowFrames++;
            if (ms > 50)
                _verySlowFrames++;
        }
        catch
        {
            _frameSensorFailed = true;
        }
    }

    private static double Percentile(int[] bins, int count, double fraction, double unit)
    {
        if (count <= 0)
            return 0;
        int target = (int)Math.Ceiling(count * fraction), total = 0;
        for (int i = 0; i < bins.Length; i++)
        {
            total += bins[i];
            if (total >= target)
                return i * unit;
        }

        return (bins.Length - 1) * unit;
    }

    private static void Adapt(BotState state, double now)
    {
        state.Adaptation = Math.Min(3, state.Adaptation + 1);
        state.NextAdaptationDecay = now + 90;
        Personality(state).Adapted++;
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
        _defensiveOrders++;
        Metrics(state).Defense++;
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
    private static SquadStyle StyleFor(string profile) => AiPersona ? ArchetypeFor(profile) switch
    {
        Archetype.Cautious or Archetype.Rookie => SquadStyle.Guarded,
        Archetype.Aggressor or Archetype.Veteran => SquadStyle.Mobile,
        _ => SquadStyle.Balanced
    } : Temperament(profile) switch
    {
        0 => SquadStyle.Guarded,
        3 => SquadStyle.Mobile,
        _ => SquadStyle.Balanced
    };
    // Leadership is advisory for our decisions only. Never change the native roster.
    private static GroupState? ObserveNativeGroup(BotOwner bot, double now)
    {
        if (!GroupLeadership || _groupSensorFailed)
            return null;
        try
        {
            var group = bot.BotsGroup;
            if (group == null || group.MembersCount > MaxNativeGroupMembers)
                return null;
            if (group.MembersCount < 2)
            {
                if (Groups.TryGetValue(group.Id, out var former))
                {
                    former.RosterValid = false;
                    former.CommandPending = false;
                    former.SupportUntil = 0;
                }

                return null;
            }

            int id = group.Id;
            if (!Groups.TryGetValue(id, out var g))
            {
                if (Groups.Count >= MaxStates)
                    return null;
                Groups[id] = g = new GroupState();
                GroupGc.Enqueue(id);
            }

            g.LastSeen = now;
            if (now < g.NextRoster)
                return g.RosterValid ? g : null;
            g.NextRoster = now + (LowImpact ? 12 : 8);
            _groupChecks++;
            int count = group.MembersCount, live = 0;
            IBotOwner? current = null, best = null, second = null;
            bool oldDead = false;
            // A removed IL2CPP wrapper may already be disposed. Do not disable
            // leadership simply because its death could not be observed.
            try
            {
                oldDead = g.Leader != null && g.Leader.IsDead;
            }
            catch
            {
            }

            int bestRank = int.MinValue, secondRank = int.MinValue;
            for (int i = 0; i < count && i < MaxNativeGroupMembers; i++)
            {
                var member = group.Member(i);
                if (member == null)
                    continue;
                if (!OrdinaryRole(member.Role))
                {
                    g.RosterValid = false;
                    _groupSkipped++;
                    return null;
                }

                string profile = member.GetPlayer?.ProfileId ?? "";
                bool same = member.Id == g.LeaderId && profile == g.LeaderProfile;
                if (member.IsDead)
                {
                    if (same)
                        oldDead = true;
                    continue;
                }

                live++;
                if (same && member.BotState == EBotState.Active)
                    current = member;
                if (member.BotState != EBotState.Active || string.IsNullOrEmpty(profile))
                    continue;
                int character = Temperament(profile);
                int rank = AiPersona ? AiPolicies[(int)ArchetypeFor(profile)].LeaderRank : character == 1 ? 4 : character == 3 ? 3 : character == 0 ? 2 : 1;
                if (best == null || rank > bestRank || (rank == bestRank && member.Id < best.Id))
                {
                    second = best;
                    secondRank = bestRank;
                    best = member;
                    bestRank = rank;
                }
                else if (second == null || rank > secondRank || (rank == secondRank && member.Id < second.Id))
                {
                    second = member;
                    secondRank = rank;
                }
            }

            if (live < 2 || (current == null && best == null))
            {
                g.RosterValid = false;
                return null;
            }

            var leader = current ?? best!;
            string leaderProfile = leader.GetPlayer?.ProfileId ?? "";
            if (string.IsNullOrEmpty(leaderProfile))
            {
                g.RosterValid = false;
                return null;
            }

            if (g.LeaderId != leader.Id || g.LeaderProfile != leaderProfile)
            {
                if (g.LeaderId < 0)
                    _leadersElected++;
                else
                {
                    _leaderReplacements++;
                    if (oldDead)
                        _leaderDeaths++;
                }

                g.LeaderId = leader.Id;
                g.LeaderProfile = leaderProfile;
                g.Style = StyleFor(leaderProfile);
                if (g.Style == SquadStyle.Guarded)
                    _guardedLeaders++;
                else if (g.Style == SquadStyle.Balanced)
                    _balancedLeaders++;
                else
                    _mobileLeaders++;
                g.NextMove = now + 3;
                g.SupportUntil = 0;
                g.MovingBot = -1;
                g.EnemyId = "";
                g.CommandPending = false;
                g.CommandUntil = 0;
                g.CommandEnemy = "";
            }

            // Prefer a subordinate for guarded/balanced leaders; mobile
            // commanders may take the next turn. This is only a short
            // preference window, never a hard block on native decisions.
            int subordinate = best != null && best.Id != leader.Id ? best.Id : second?.Id ?? leader.Id;
            int preferred = g.Style == SquadStyle.Mobile && leader.BotState == EBotState.Active ? leader.Id : subordinate;
            if (preferred == g.MovingBot && subordinate != preferred)
                preferred = subordinate;
            else if (preferred == g.MovingBot && g.Style != SquadStyle.Guarded && leader.Id != preferred && leader.BotState == EBotState.Active)
                preferred = leader.Id;
            g.PreferredMoverId = preferred;
            g.Leader = leader;
            g.LastRoster = now;
            g.RosterCount = live;
            g.RosterValid = true;
            return g;
        }
        catch
        {
            _groupSensorFailed = true;
            return null;
        }
    }

    private static bool MutualAlly(BotOwner bot, GroupState g, double now, bool count = false)
    {
        if (!g.RosterValid || now - g.LastRoster > 20 || g.Leader == null || g.Leader.IsDead || g.Leader.BotState != EBotState.Active || g.RosterCount < 2)
        {
            if (count)
                _allyStale++;
            return false;
        }

        var own = bot.BotsGroup;
        var theirs = g.Leader.BotsGroup;
        if (own == null || theirs == null || own.Id == theirs.Id || own.MembersCount != 1 || theirs.MembersCount < 2)
        {
            if (count)
                _allyRoster++;
            return false;
        }

        if (own.Side != theirs.Side)
        {
            if (count)
                _allySide++;
            return false;
        }

        var origin = bot.Position;
        var target = g.Leader.Position;
        if (!Finite(origin) || !Finite(target) || (origin - target).sqrMagnitude > 30f * 30f)
        {
            if (count)
                _allyRange++;
            return false;
        }

        var self = bot.GetPlayer;
        var peer = g.Leader.GetPlayer;
        if (self == null || peer == null)
        {
            if (count)
                _allyRoster++;
            return false;
        }

        if (own.IsEnemy(peer) || theirs.IsEnemy(self))
        {
            if (count)
                _allyHostile++;
            return false;
        }

        if (!own.IsAlly(peer) || !theirs.IsAlly(self))
        {
            if (count)
                _allyUnconfirmed++;
            return false;
        }

        return true;
    }

    private static void LeaveAssociation(BotState state)
    {
        if (state.AlliedGroupId >= 0)
            _alliedLeft++;
        state.AlliedGroupId = -1;
        state.AllianceUntil = 0;
        state.NextAllianceValidation = 0;
        state.PendingAlliedGroupId = -1;
        state.PendingAllianceUntil = 0;
    }

    private static GroupState? ObserveSquad(BotOwner bot, BotState state, double now)
    {
        var native = ObserveNativeGroup(bot, now);
        if (native != null)
        {
            LeaveAssociation(state);
            return native;
        }

        if (!GroupLeadership || !AlliedCooperation || _groupSensorFailed || bot.BotsGroup == null || bot.BotsGroup.MembersCount != 1)
        {
            LeaveAssociation(state);
            return null;
        }

        try
        {
            if (state.AlliedGroupId >= 0)
            {
                if (now >= state.AllianceUntil || !Groups.TryGetValue(state.AlliedGroupId, out var existing) || !existing.RosterValid || now - existing.LastRoster > 20)
                {
                    LeaveAssociation(state);
                    state.NextAlliance = now + 25;
                    return null;
                }

                if (now >= state.NextAllianceValidation)
                {
                    state.NextAllianceValidation = now + 5;
                    if (!MutualAlly(bot, existing, now))
                    {
                        LeaveAssociation(state);
                        state.NextAlliance = now + 25;
                        return null;
                    }
                }

                return existing;
            }

            if (now < state.NextAlliance)
                return null;
            // A pending offer is advisory only. Revalidate it periodically
            // without touching the native task or selecting a combat squad.
            state.NextAlliance = now + (LowImpact ? 15 : 10);
            if (bot.Memory == null || bot.Memory.GoalEnemy != null || bot.Memory.IsUnderFire || bot.Mover == null || bot.Medecine == null || bot.Medecine.Using || bot.ShootData == null || bot.ShootData.Shooting || bot.Memory.IsHit(10f))
            {
                if (state.PendingAlliedGroupId >= 0)
                {
                    _socialPendingExpired++;
                    LeaveAssociation(state);
                }

                _socialBlocked++;
                return null;
            }

            if (state.PendingAlliedGroupId >= 0 && now >= state.PendingAllianceUntil)
            {
                _socialPendingExpired++;
                LeaveAssociation(state);
                return null;
            }

            if (state.PendingAlliedGroupId < 0 && now < _nextAllianceSearch)
                return null;
            _soloChecks++;
            Activity activity = ReadNativeActivity(bot, state);
            bool idle = activity == Activity.Idle && !bot.Mover.IsMoving && !bot.Mover.HasPathAndNoComplete && !bot.Mover.Pause && !bot.Mover.Blocked && bot.Mover.CurrentState == global::EBotMoverState.Default && bot.BotRequestController != null && bot.BotRequestController.CurRequest == null && !bot.BotRequestController.HaveActivatedRequests() && !state.TrackingOwnMove;
            if (idle)
                _soloQuiet++;
            if (activity == Activity.Unknown || activity == Activity.Alert || activity == Activity.Healing || activity == Activity.Extract)
            {
                _socialBlocked++;
                return null;
            }

            if (state.PendingAlliedGroupId >= 0)
            {
                int pendingId = state.PendingAlliedGroupId;
                if (now >= state.PendingAllianceUntil || !Groups.TryGetValue(pendingId, out var pending) || !MutualAlly(bot, pending, now))
                {
                    _socialPendingExpired++;
                    LeaveAssociation(state);
                    return null;
                }

                if (!idle || pending.Leader?.Memory == null || pending.Leader.Memory.GoalEnemy != null || pending.Leader.Memory.IsUnderFire)
                {
                    _socialDeferred++;
                    return null;
                }

                state.PendingAlliedGroupId = -1;
                state.PendingAllianceUntil = 0;
                state.AlliedGroupId = pendingId;
                state.AllianceUntil = now + 90;
                state.NextAllianceValidation = now + 5;
                _alliedJoined++;
                _socialPendingJoined++;
                return pending;
            }

            // A busy NPC can consider a mutually allied group, but can neither
            // join our advisory squad nor follow until the quiet check passes.
            if (!idle)
                _socialBusyProbes++;
            _nextAllianceSearch = now + (LowImpact ? 10 : 6);
            state.NextAlliance = now + 35;
            GroupState? selected = null;
            int selectedId = -1, checkedCount = 0, index = 0, visited = 0;
            float best = 30f * 30f;
            int groupCount = Groups.Count;
            int first = groupCount > 0 ? _groupProbeCursor % groupCount : 0;
            long probeStart = Stopwatch.GetTimestamp();
            for (int pass = 0; pass < 2 && checkedCount < MaxGroupCandidates && visited < MaxGroupCandidates * 2; pass++)
            {
                index = 0;
                foreach (var pair in Groups)
                {
                    if (checkedCount >= MaxGroupCandidates || visited >= MaxGroupCandidates * 2 || (visited > 0 && Stopwatch.GetElapsedTime(probeStart).TotalMilliseconds >= 0.6))
                        break;
                    int at = index++;
                    if (pass == 0 && at < first)
                        continue;
                    if (pass == 1 && at >= first)
                        break;
                    visited++;
                    _allyProbes++;
                    if (!pair.Value.RosterValid || now - pair.Value.LastRoster > 20)
                    {
                        _allyStale++;
                        _allyRejected++;
                        continue;
                    }

                    checkedCount++;
                    if (!MutualAlly(bot, pair.Value, now, true))
                    {
                        _allyRejected++;
                        continue;
                    }

                    var leaderMemory = pair.Value.Leader?.Memory;
                    if (leaderMemory == null || leaderMemory.GoalEnemy != null || leaderMemory.IsUnderFire)
                    {
                        _allyLeaderBusy++;
                        continue;
                    }

                    float distance = (bot.Position - pair.Value.Leader!.Position).sqrMagnitude;
                    if (distance < best)
                    {
                        best = distance;
                        selected = pair.Value;
                        selectedId = pair.Key;
                    }
                }
            }

            _groupProbeCursor = groupCount > 0 ? (first + Math.Max(1, visited)) % groupCount : 0;
            if (selected == null)
            {
                _groupNoCandidate++;
                state.AllianceMisses = Math.Min(3, state.AllianceMisses + 1);
                state.NextAlliance = now + 25 + state.AllianceMisses * 20;
                return null;
            }

            state.AllianceMisses = 0;
            _alliedOffers++;
            int chance = AiPersona ? Policy(state).AllyChance : state.Character switch
            {
                0 => 70,
                1 => 55,
                2 => 25,
                _ => 35
            };
            if (state.RoleIndex == 0)
                chance = Math.Min(85, chance + 10);
            if (Roll(state, 100) >= chance)
            {
                _alliedSolo++;
                Personality(state).RefusedGroup++;
                AC(state).Solo++;
                return null;
            }

            if (!idle)
            {
                state.PendingAlliedGroupId = selectedId;
                state.PendingAllianceUntil = now + 120;
                state.NextAlliance = now + 10;
                _socialPendingCreated++;
                return null;
            }

            state.AlliedGroupId = selectedId;
            state.AllianceUntil = now + 90;
            state.NextAllianceValidation = now + 5;
            _alliedJoined++;
            return selected;
        }
        catch
        {
            _groupSensorFailed = true;
            LeaveAssociation(state);
            return null;
        }
    }

    private static bool SameRequest(BotRequest? request, Vector3 position)
    {
        if (request == null || request.BotRequestType != BotRequestType.goToPoint)
            return false;
        var go = request.TryCast<GoToPointRequest>();
        return go != null && Finite(go.Position) && (go.Position - position).sqrMagnitude <= 2.25f;
    }

    private static bool NativeCoverDecision(BotLogicDecision decision) => decision == BotLogicDecision.goToCoverPoint || decision == BotLogicDecision.goToCoverPointTactical || decision == BotLogicDecision.runToCover || decision == BotLogicDecision.runToCoverZigZag;
    private static void WatchOneCoverMove(double now)
    {
        if (CoverWatches.Count == 0)
            return;
        if (_watchCursor >= CoverWatches.Count)
            _watchCursor = 0;
        var item = CoverWatches[_watchCursor];
        var state = item.State;
        bool remove = !state.TrackingOwnMove || !state.NativeCoverMove;
        try
        {
            if (!remove)
            {
                var bot = item.Bot;
                if (bot == null || bot.IsDead || bot.BotState != EBotState.Active || !States.TryGetValue(bot.Id, out var current) || !ReferenceEquals(current, state) || bot.ProfileId != state.ProfileId)
                {
                    if (state.TrackingOwnMove)
                    {
                        _combatInterrupted++;
                        _coverInterrupted++;
                    }

                    state.TrackingOwnMove = false;
                    state.MovePurpose = MoveKind.None;
                    remove = true;
                }
                else
                {
                    _watchSamples++;
                    TrackOwnMove(bot, state, now);
                    remove = !state.TrackingOwnMove;
                }
            }
        }
        catch (Exception ex)
        {
            // Fail closed only for this feature, not the original AI or quiet goals.
            _coverMoveExceptions++;
            _coverMoveFailed = true;
            if (state.TrackingOwnMove)
            {
                _combatInterrupted++;
                _coverInterrupted++;
            }

            state.TrackingOwnMove = false;
            state.MovePurpose = MoveKind.None;
            remove = true;
            Warn("[AdvancedAI] Tactical cover recovery disabled: " + ex.GetType().Name);
        }

        if (remove)
        {
            CoverWatches.RemoveAt(_watchCursor);
            _coverWatchRemoved++;
        }
        else
            _watchCursor++;
    }

    // A slowly rotating bounded watcher observes ambient routes earlier than
    // the full bot rotation without issuing commands or running path searches.
    private static void WatchOneLocalMove(double now)
    {
        if (LocalWatches.Count == 0)
            return;
        if (_localWatchCursor >= LocalWatches.Count)
            _localWatchCursor = 0;
        var item = LocalWatches[_localWatchCursor];
        var state = item.State;
        bool remove = !state.TrackingOwnMove || state.MovePurpose == MoveKind.Combat;
        try
        {
            if (!remove)
            {
                var bot = item.Bot;
                if (bot == null || bot.IsDead || bot.BotState != EBotState.Active || !States.TryGetValue(bot.Id, out var current) || !ReferenceEquals(current, state) || bot.ProfileId != state.ProfileId || !IdleGoals)
                {
                    CancelAmbientTracking(state);
                    remove = true;
                }
                else
                {
                    _localWatchSamples++;
                    TrackOwnMove(bot, state, now);
                    remove = !state.TrackingOwnMove;
                }
            }
        }
        catch (Exception ex)
        {
            _localWatchFaults++;
            CancelAmbientTracking(state);
            remove = true;
            _directSensorFailed = true;
            if (_localWatchFaults == 1)
                Warn("[AdvancedAI] Local route watch skipped: " + ex.GetType().Name);
        }

        if (remove)
            LocalWatches.RemoveAt(_localWatchCursor);
        else
            _localWatchCursor++;
    }

    private static LocalVeto LocalTaskVeto(BotOwner bot, BotState state, bool count)
    {
        if (_localGoalFailed)
            return LocalVeto.Unknown;
        try
        {
            return ReadLocalTaskVeto(bot, state, count);
        }
        catch (Exception ex)
        {
            _localGoalFailed = true;
            Warn("[AdvancedAI] Local arbitration disabled for this raid: " + ex.GetType().Name);
            return LocalVeto.Unknown;
        }
    }

    private static LocalVeto ReadLocalTaskVeto(BotOwner bot, BotState state, bool count)
    {
        var mem = bot.Memory;
        if (mem == null || bot.Medecine == null || bot.ShootData == null)
            return LocalVeto.Unknown;
        if (mem.GoalEnemy != null || mem.IsUnderFire || mem.IsHit(10f))
            return LocalVeto.Contact;
        if (bot.Medecine.Using)
            return LocalVeto.Medicine;
        if (bot.ShootData.Shooting)
            return LocalVeto.Shooting;
        var controller = bot.BotRequestController;
        if (controller == null)
            return LocalVeto.Unknown;
        var request = controller.CurRequest;
        bool ownRequest = !state.HoldPatrol && !state.DirectAmbientMove && SameRequest(request, state.RequestedDestination);
        if (request != null && !ownRequest)
            return LocalVeto.Request;
        if ((state.HoldPatrol || state.DirectAmbientMove) && controller.HaveActivatedRequests())
            return LocalVeto.Request;
        if (!TryNativeDecision(bot, out var decision))
            return LocalVeto.Unknown;
        if (decision == BotLogicDecision.goToLootPointNode || decision == BotLogicDecision.deadBody || decision == BotLogicDecision.botTakeItem || decision == BotLogicDecision.botDropItem)
            return LocalVeto.Loot;
        if (decision == BotLogicDecision.goToExfiltrationPointNode || decision == BotLogicDecision.leaveMap)
            return LocalVeto.Extract;
        if (decision == BotLogicDecision.heal || decision == BotLogicDecision.healStimulators || decision == BotLogicDecision.healAnotherTarget || decision == BotLogicDecision.eatDrink || decision == BotLogicDecision.repairMalfunction)
            return LocalVeto.Medicine;
        var patrol = bot.PatrollingData;
        var loot = patrol?.LootData;
        if (loot == null || patrol?.ExfiltrationData == null)
            return LocalVeto.Unknown;
        if (patrol.ExfiltrationData.CachedExfiltrationPoint != null)
            return LocalVeto.Extract;
        if (loot.IsAtLootPoint || loot.CachedLootPoint != null || (bot.DeadBodyWork != null && bot.DeadBodyWork.ShallUse))
            return LocalVeto.Loot;
        var cluster = loot.TargetLootCluster;
        bool flag = loot.ClusterLootingNow();
        if (cluster != null || flag)
        {
            int id = cluster == null ? -1 : cluster.ClusterId;
            double begin = loot.BeginLootClusterTime;
            if (!double.IsFinite(begin))
                return LocalVeto.Unknown;
            // A disappearing or completed reservation is not new work.
            // A new identity/start, new flag, or regression to uncompleted is.
            if (id != state.IssuedClusterId || (flag && !state.IssuedClusterFlag && id < 0) || Math.Abs(begin - state.IssuedClusterBegin) > 0.001 || (state.IssuedClusterCompleted && cluster != null && !cluster.Looted))
                return LocalVeto.NewReservation;
            if (count)
                _unchangedReservations++;
        }

        // The native AI may adopt a generic goToPoint node. Accept this
        // only with our queued request or an actual matching/previously
        // started route, never simply because the decision name matches.
        bool ourGenericNode = decision == BotLogicDecision.goToPoint && (ownRequest || (state.RouteMatched && state.RouteMismatchSince == 0 && bot.Mover != null && (PathMatches(bot.Mover, state.RequestedDestination) || (!bot.Mover.HasPathAndNoComplete && !bot.Mover.IsMoving && (state.LocalStarted || state.PathLostSince > 0)))));
        if (!QuietDecision(decision) && !ourGenericNode)
            return LocalVeto.Decision;
        return LocalVeto.None;
    }

    private static void DeferLocalRoute(BotState state, double now, LocalVeto reason)
    {
        if (!state.TrackingOwnMove || state.MovePurpose == MoveKind.Combat)
            return;
        ArbitrationVetoes[(int)reason]++;
        _localNativeResumed++;
        if (reason == LocalVeto.PathReplaced && state.DirectAmbientMove && !state.LocalStarted)
        {
            state.PreferQueueUntil = now + 180;
            _channelSwitches++;
        }

        CancelAmbientTracking(state);
        ClearClusterQuiet(state);
        ClearPeaceQuiet(state);
        state.QuietSince = 0;
        state.NextGoal = Math.Max(state.NextGoal, now + 30);
    }

    private static void TrackOwnMove(BotOwner bot, BotState state, double now)
    {
        if (!state.TrackingOwnMove)
            return;
        if (state.MovePurpose != MoveKind.Combat && (!IdleGoals || ((state.DirectAmbientMove || state.HoldPatrol) && !DirectNavigation)))
        {
            CancelAmbientTracking(state);
            return;
        }

        Vector3 position = bot.Position;
        var metrics = Metrics(state);
        bool combat = state.MovePurpose == MoveKind.Combat;
        // Cheap early preemption for all local routes, before position/arrival.
        if (!combat)
        {
            var mem = bot.Memory;
            if (mem == null || bot.Medecine == null || bot.ShootData == null)
            {
                DeferLocalRoute(state, now, LocalVeto.Unknown);
                return;
            }

            if (mem.GoalEnemy != null || mem.IsUnderFire || mem.IsHit(10f))
            {
                DeferLocalRoute(state, now, LocalVeto.Contact);
                return;
            }

            if (bot.Medecine.Using)
            {
                DeferLocalRoute(state, now, LocalVeto.Medicine);
                return;
            }

            if (bot.ShootData.Shooting)
            {
                DeferLocalRoute(state, now, LocalVeto.Shooting);
                return;
            }
        }

        if (combat && state.NativeCoverMove && (!CoverRecovery || _coverMoveFailed))
        {
            state.TrackingOwnMove = false;
            state.MovePurpose = MoveKind.None;
            _combatInterrupted++;
            _coverInterrupted++;
            return;
        }

        if (!Finite(position))
        {
            _positionUnavailable++;
            state.TrackingOwnMove = false;
            if (combat)
            {
                _combatInterrupted++;
                if (state.NativeCoverMove)
                    _coverInterrupted++;
            }
            else
            {
                _ambientInterrupted++;
                if (state.DirectAmbientMove)
                    _directInterrupted++;
            }

            state.MovePurpose = MoveKind.None;
            return;
        }

        double remaining = (position - state.RequestedDestination).magnitude;
        if ((position - state.MoveOrigin).sqrMagnitude > 0.75f * 0.75f)
            state.MoveObserved = true;
        var mover = bot.Mover;
        if (!_routeSensorFailed && mover != null)
        {
            try
            {
                var activeRequest = bot.BotRequestController?.CurRequest;
                bool own = !state.HoldPatrol && !state.NativeCoverMove && !state.DirectAmbientMove && SameRequest(activeRequest, state.RequestedDestination);
                // A new native request takes precedence over our direct route,
                // even if its destination looks similar.
                if (!combat && activeRequest != null && !own)
                {
                    DeferLocalRoute(state, now, LocalVeto.Request);
                    return;
                }

                if (own && !state.RequestObserved)
                {
                    state.RequestObserved = true;
                    _requestObserved++;
                }

                bool active = mover.HasPathAndNoComplete || mover.IsMoving;
                bool same = PathMatches(mover, state.RequestedDestination);
                if (active && same)
                {
                    if (!state.RouteMatched)
                    {
                        state.RouteMatched = true;
                        _nativeRouteConfirmed++;
                    }

                    state.RouteMismatchSince = 0;
                    state.PathLostSince = 0;
                    if (state.NativeCoverMove && !state.CoverStarted && state.MoveObserved && remaining <= state.CoverInitialDistance - 0.60)
                    {
                        state.CoverStarted = true;
                        _coverStarted++;
                        if (state.PlannedCoverMove)
                            _planStarted++;
                    }
                }
                else if ((state.NativeCoverMove && (activeRequest != null || (active && !SameCover(bot.Memory?.CurCustomCoverPoint, state.RequestedDestination, state.CoverTargetId)))) || (activeRequest != null && !own && state.RequestObserved) || (active && !same && !own && (state.RouteMatched || now - state.MoveIssued >= (state.DirectAmbientMove ? 2 : 8))))
                {
                    if (state.RouteMismatchSince == 0)
                        state.RouteMismatchSince = now;
                    if (now - state.RouteMismatchSince >= 3)
                    {
                        _nativeOverrides++;
                        metrics.Override++;
                        if (!state.HoldPatrol && !state.NativeCoverMove && !state.DirectAmbientMove)
                            _requestDisplaced++;
                        if (combat)
                        {
                            _combatInterrupted++;
                            if (state.NativeCoverMove)
                                _coverInterrupted++;
                            state.NextDecision = Math.Max(state.NextDecision, now + 12);
                        }
                        else
                        {
                            DeferLocalRoute(state, now, LocalVeto.PathReplaced);
                            return;
                        }

                        state.TrackingOwnMove = false;
                        state.MovePurpose = MoveKind.None;
                        state.QuietSince = 0;
                        state.FollowGoal = false;
                        state.GroupLocal = false;
                        return;
                    }
                }
                else
                {
                    state.RouteMismatchSince = 0;
                    // A vanished or temporarily suspended path is not a new
                    // loot task. Observe its progress/grace period without a write.
                    if (!combat && state.RouteMatched && !active && state.PathLostSince == 0)
                    {
                        state.PathLostSince = now;
                        _pathLostObservations++;
                    }
                }
            }
            catch (Exception ex)
            {
                _routeSensorFailed = true;
                if (state.NativeCoverMove)
                {
                    _coverMoveFailed = true;
                    _coverMoveExceptions++;
                    Warn("[AdvancedAI] Tactical cover route verification disabled: " + ex.GetType().Name);
                }
            }
        }

        if (!combat && state.HoldRoute && !state.HoldChanged && now - state.MoveIssued >= 0.2 && TryNativeDecision(bot, out var updated) && updated != BotLogicDecision.holdPosition)
        {
            state.HoldChanged = true;
            _holdChanged++;
        }

        bool localEvidence = !state.HoldRoute || state.LocalStarted || state.PathLostSince == 0 || (now - state.PathLostSince <= 1.5 && remaining <= 1.5);
        if (!combat && localEvidence && !state.LocalStarted && !_routeSensorFailed && state.RouteMatched && state.RouteMismatchSince == 0 && state.MoveObserved && remaining <= (state.MoveOrigin - state.RequestedDestination).magnitude - 0.60)
        {
            state.LocalStarted = true;
            _localStarted++;
            if (state.HoldPatrol)
                _holdPatrolStarts++;
            else if (state.HoldRoute)
                _holdQueueStarted++;
            if (state.DirectAmbientMove)
                _directStarted++;
        }

        // For combat, a request or path status alone is not evidence.
        // Confirm matched route and actual movement toward its target. If the
        // engine completed between polls, immediate path capture still counts.
        bool validArrival = state.NativeCoverMove ? state.RouteMatched && !_routeSensorFailed && state.RouteMismatchSince == 0 && state.MoveObserved && remaining <= state.CoverInitialDistance - 0.60 : localEvidence && state.MoveObserved && state.RouteMatched && !_routeSensorFailed && state.RouteMismatchSince == 0 && remaining <= (state.MoveOrigin - state.RequestedDestination).magnitude - 0.60;
        if (!combat && (now >= state.NextMoveActivityCheck || (remaining <= 1.5 && validArrival)))
        {
            state.NextMoveActivityCheck = now + (LowImpact ? 6 : 3);
            var veto = LocalTaskVeto(bot, state, true);
            if (veto != LocalVeto.None)
            {
                DeferLocalRoute(state, now, veto);
                return;
            }
        }

        if (remaining <= 1.5 && validArrival)
        {
            state.TrackingOwnMove = false;
            Personality(state).Arrived++;
            AC(state).Arrived++;
            state.Adaptation = Math.Max(0, state.Adaptation - 1);
            if (combat)
            {
                if (state.NativeCoverMove)
                {
                    if (!state.CoverStarted)
                    {
                        state.CoverStarted = true;
                        _coverStarted++;
                        if (state.PlannedCoverMove)
                            _planStarted++;
                    }

                    _coverReached++;
                    if (state.PlannedCoverMove)
                        _planArrived++;
                    state.LastCombatCover = state.RequestedDestination;
                    state.LastCombatCoverUntil = now + 45;
                    if (state.OwnCoverMove)
                        _ownCoverArrived++;
                    if (state.ImpostorCoverMove)
                        _impostorArrived++;
                }

                state.FailStreak = 0;
                state.CoverSearchTier = 0;
                _arrivedMoves++;
                metrics.Arrived++;
            }
            else
            {
                if (state.DirectAmbientMove)
                    _directArrived++;
                if (state.CoreOwnMove)
                    _coreArrived++;
                _ambientArrived++;
                metrics.LocalArrived++;
                state.LocalFailures = 0;
                state.LocalRetryAfter = 0;
                HumanNote(state, HumanEvent.RouteArrived, now);
                if (state.ClusterOwnMove)
                    _clusterArrivals++;
                if (state.HoldPatrol)
                    _holdPatrolArrivals++;
                else if (state.HoldRoute)
                    _holdQueueArrived++;
                if (state.PatrolOwnMove)
                    _patrolArrived++;
                if (state.FollowGoal)
                    _alliedFollowArrived++;
                if (state.GroupLocal)
                    _groupLocalArrived++;
                state.PreferQueueUntil = 0;
                state.AiDirectTrialUntil = 0;
                state.AiRestStreak = 0;
                state.PreviousVisit = state.LastVisit;
                state.HasPreviousVisit = state.HasLastVisit;
                state.LastVisit = state.RequestedDestination;
                state.HasLastVisit = true;
            }

            state.FollowGoal = false;
            state.GroupLocal = false;
            state.MovePurpose = MoveKind.None;
            return;
        }

        if (remaining < state.BestDistance - 0.4)
        {
            state.BestDistance = remaining;
            state.LastProgress = now;
        }

        if ((position - state.ProgressPosition).sqrMagnitude > 0.75f * 0.75f)
        {
            state.ProgressPosition = position;
            if (mover != null && mover.IsMoving && remaining < state.BestDistance + 4)
                state.LastProgress = now;
        }

        // A recovered combat path has a shorter no-progress limit; quiet requests keep their grace period.
        double noProgress = state.NativeCoverMove ? (state.CoverStarted ? 10.0 : 7.0) : state.DirectAmbientMove ? (state.LocalStarted ? 12.0 : 9.0) : state.MoveObserved ? 12.0 : 18.0;
        if (now - state.LastProgress <= noProgress && now <= state.MoveExpires)
            return;
        state.TrackingOwnMove = false;
        RejectDestination(state, state.RequestedDestination, now + 35);
        Adapt(state, now);
        if (combat)
        {
            state.FailStreak = Math.Min(4, state.FailStreak + 1);
            // Only a genuinely expired/stalled tracked route changes the
            // next search tier. Never clear a live native path.
            if (state.NativeCoverMove)
            {
                state.CoverSearchTier = Math.Min(2, state.CoverSearchTier + 1);
                _routeRetry++;
            }

            state.NextDecision = Math.Max(state.NextDecision, now + Math.Min(30, 8 + state.FailStreak * 5));
            _stalledMoves++;
            metrics.Failed++;
            if (state.NativeCoverMove ? !state.CoverStarted : !state.MoveObserved)
                _combatNoObservedStart++;
            else if (now - state.LastProgress > noProgress)
                _combatStopped++;
            else
                _combatExpired++;
        }
        else
        {
            _ambientStalled++;
            metrics.LocalFailed++;
            HumanNote(state, HumanEvent.RouteFailed, now);
            if (state.DirectAmbientMove)
                _directStalled++;
            if (!state.MoveObserved)
            {
                _localNoObservedStart++;
                if (state.HoldRoute)
                    _holdNoStart++;
            }
            else if (now - state.LastProgress > noProgress)
                _localStopped++;
            else
                _localExpired++;
            BackOffLocal(state, now);
            if (state.DirectAmbientMove && !state.LocalStarted && !_requestSensorFailed)
            {
                // Yield completely, then let the next verified quiet goal
                // use the native scheduler rather than repeating the command.
                state.PreferQueueUntil = now + Math.Max(180, state.LocalRetryAfter - now + 120);
                _channelSwitches++;
                if (AiQueueFirst)
                {
                    _aiDirectFallbacks++;
                    state.AiDirectTrialUntil = 0;
                }
            }

            // A failed accepted queue is not retried immediately. Permit
            // one direct trial only on a later proven idle slot.
            if ((AiQueueFirst || state.HoldRoute) && !state.DirectAmbientMove && !state.MoveObserved && !state.HoldPatrol)
            {
                _aiQueueStalls++;
                if (!state.HoldRoute && DirectNavigation && !_directSensorFailed && !_routeSensorFailed)
                    state.AiDirectTrialUntil = state.LocalRetryAfter + 120;
            }

            RejectDestination(state, state.RequestedDestination, state.LocalRetryAfter + 20);
        }

        state.FollowGoal = false;
        state.GroupLocal = false;
        state.MovePurpose = MoveKind.None;
    }

    private static void ApplyNativeTactics(BotOwner bot, BotState state, double now)
    {
        var memory = bot.Memory;
        var tactic = bot.Tactic;
        if (memory == null || tactic == null)
            return;
        ObserveTactic(bot, state, now);
        if (state.Adaptation > 0 && now >= state.NextAdaptationDecay)
        {
            state.Adaptation--;
            state.NextAdaptationDecay = now + 90;
        }

        TrackOwnMove(bot, state, now);
        var enemy = memory.GoalEnemy;
        GroupState? squad = ObserveSquad(bot, state, now);
        HumanObserve(bot, state, squad, now);
        if (enemy == null)
        {
            state.EnemyId = "";
            state.LastVisible = double.NegativeInfinity;
            state.IdleSince = 0;
            state.CoverIdleSince = state.CoverIdleLast = 0;
            if (state.PreparedCover)
            {
                ClearPreparedCover(state, true);
                _preparedAbandoned++;
            }

            // Target disappearance alone is not proof of failure. Observe our
            // last destination first, and let the native route finish or expire.
            if (state.TrackingOwnMove)
                return;
            if (IdleGoals && !_localGoalFailed)
            {
                try
                {
                    TryLocalGoal(bot, state, now, squad);
                }
                catch (Exception ex)
                {
                    _localGoalFailed = true;
                    CancelAmbientTracking(state);
                    Warn("[AdvancedAI] Local goals disabled for this raid: " + ex.GetType().Name);
                }
            }
            else
            {
                state.QuietSince = 0;
                CancelAmbientTracking(state);
            }

            return;
        }

        // A live native combat target always supersedes our quiet objective.
        state.QuietSince = 0;
        state.QuietFallbackSince = 0;
        state.QuietFallbackLast = 0;
        ClearClusterQuiet(state);
        ClearPeaceQuiet(state);
        CancelAmbientTracking(state);
        string enemyId = enemy.ProfileId ?? "";
        if (string.IsNullOrEmpty(enemyId))
            return;
        if (state.EnemyId != enemyId)
        {
            state.EnemyId = enemyId;
            if (state.PreparedCover)
            {
                ClearPreparedCover(state, true);
                _preparedAbandoned++;
            }

            state.CoverIdleSince = state.CoverIdleLast = 0;
            state.RejectedUntil = state.PreviousRejectedUntil = 0;
            state.FailStreak = 0;
            state.CoverSearchTier = 0;
            state.IdleSince = 0;
            if (state.TrackingOwnMove && state.MovePurpose == MoveKind.Combat)
            {
                _combatInterrupted++;
                if (state.NativeCoverMove)
                    _coverInterrupted++;
            }

            state.TrackingOwnMove = false;
            state.MovePurpose = MoveKind.None;
            state.LastVisible = double.NegativeInfinity;
        }

        bool visible = enemy.IsVisible;
        if (visible && enemy.HaveSeenPersonal)
            state.LastVisible = now;
        ObserveHealth(bot, state, now);
        int temperament = state.Character;
        var traits = TraitsFor(state);
        bool wounded = !_healthSensorFailed && state.HealthKnown && state.Wounded;
        bool underFire = memory.IsUnderFire;
        bool recentHit = memory.IsHit(6f);
        state.AiRestStreak = 0;
        // Supplementary planning must not infer a visually known opponent
        // from the native roster. Native AI remains free to hear/react.
        if (AiFair && !enemy.HaveSeenPersonal && !underFire && !recentHit)
        {
            _aiFairDeferred++;
            state.CoverIdleSince = state.CoverIdleLast = 0;
            return;
        }

        var mover = bot.Mover;
        if (mover == null || mover.IsMoving)
            state.IdleSince = 0;
        else if (state.IdleSince == 0)
            state.IdleSince = now;
        ObservePreparedCover(bot, state, now, squad);
        // Native cover actions run regardless of the tactical Attack/Protect
        // flag. They may occur with a visible enemy: don't replace their path,
        // only recover a confirmed stopped action that has no active route.
        bool decisionKnown = TryNativeDecision(bot, out var nativeDecision);
        if (decisionKnown && NativeCoverDecision(nativeDecision))
        {
            TryRecoverCoverAction(bot, state, now, squad, enemy.PersonalLastPos, enemy.HaveSeenPersonal, visible, wounded, nativeDecision, false);
            return;
        }

        // Own decision: the engine does not have to select a cover node first.
        // On a confirmed stationary hold, choose a cover objective from the
        // mod and hand it to the native navigation API. Never interrupt shooting,
        // a visible contact, an active path or a native task.
        if (decisionKnown && OwnCoverDecision(nativeDecision) && AutonomousCoverEligible(bot, state, now))
        {
            TryRecoverCoverAction(bot, state, now, squad, enemy.PersonalLastPos, true, false, wounded, nativeDecision, true);
            if (state.TrackingOwnMove)
                return;
        }
        else
            state.CoverIdleSince = state.CoverIdleLast = 0;
        if (now < state.NextDecision || tactic.Tactic != BotCurrentTactic.Attack || state.TrackingOwnMove)
            return;
        // Do not change tactics during a native request or while healing.
        if (bot.BotRequestController?.CurRequest != null || bot.Medecine == null || bot.Medecine.Using)
            return;
        var group = bot.BotsGroup;
        // Native or voluntarily associated group. The existing native group
        // remains responsible for actual enemies, requests and movement.
        GroupState? groupState = squad;
        bool outnumbered = false;
        if (groupState != null && group != null && group.MembersCount > 1 && !_pressureSensorFailed)
        {
            if (now >= groupState.NextPressure)
            {
                groupState.NextPressure = now + 5;
                try
                {
                    // Native group-level active-enemy estimate, not the roster of
                    // all spawned characters and not hidden player coordinates.
                    var active = group.CurrentEnemies;
                    groupState.Outnumbered = active != null && active.ActiveEnemies > group.MembersCount;
                }
                catch (Exception ex)
                {
                    _pressureSensorFailed = true;
                    groupState.Outnumbered = false;
                    Warn("[AdvancedAI] Group pressure sensor skipped: " + ex.GetType().Name);
                }
            }

            outnumbered = !_pressureSensorFailed && groupState.Outnumbered;
        }
        else if (group != null && !_pressureSensorFailed)
        {
            if (now >= state.NextSoloPressure)
            {
                state.NextSoloPressure = now + 7;
                try
                {
                    var active = group.CurrentEnemies;
                    state.SoloOutnumbered = active != null && active.ActiveEnemies > Math.Max(1, group.MembersCount);
                }
                catch (Exception ex)
                {
                    _pressureSensorFailed = true;
                    state.SoloOutnumbered = false;
                    Warn("[AdvancedAI] Solo pressure sensor skipped: " + ex.GetType().Name);
                }
            }

            outnumbered = !_pressureSensorFailed && state.SoloOutnumbered;
        }

        // An optional additional survival preference; never interrupt
        // shooting, medicine, an active path or a request for this new action.
        bool survival = AiPersona && wounded && enemy.HaveSeenPersonal && (visible || now - state.LastVisible <= RecentContact) && !memory.IsInCover && mover != null && !mover.IsMoving && !mover.HasPathAndNoComplete && !mover.Pause && !mover.Blocked && mover.CurrentState == global::EBotMoverState.Default && bot.ShootData != null && !bot.ShootData.Shooting && bot.BotRequestController != null && !bot.BotRequestController.HaveActivatedRequests();
        if (survival && !underFire && !recentHit)
        {
            RequestTactic(bot, state, BotCurrentTactic.Protect, now, 8f);
            _healthDefenses++;
            _aiSurvivalProtect++;
            FirstAction("Survival protection requested");
            return;
        }

        // Native Protect is preferred when the NPC is pressured or wounded.
        // Personality changes prioritization, not damage, accuracy or perception.
        if (!memory.IsInCover && (underFire || ((wounded || temperament == 0 || outnumbered) && recentHit)))
        {
            RequestTactic(bot, state, BotCurrentTactic.Protect, now, wounded ? 8f : 6f);
            if (wounded)
                _healthDefenses++;
            if (outnumbered)
                _pressureDefenses++;
            FirstAction(wounded ? "Health-aware Protect requested" : "Protect requested");
            return;
        }

        bool recentContact = now - state.LastVisible <= RecentContact;
        if (!recentContact || visible || enemy.CanShoot)
            return;
        if (groupState != null && groupState.SupportUntil > now && groupState.EnemyId == enemyId && groupState.MovingBot != bot.Id && memory.IsInCover && States.TryGetValue(groupState.MovingBot, out var movingState) && movingState.TrackingOwnMove && movingState.MovePurpose == MoveKind.Combat && movingState.MoveObserved && movingState.RouteMatched)
        {
            RequestTactic(bot, state, BotCurrentTactic.Ambush, now, 5f);
            _supportOrders++;
            FirstAction("Ambush requested");
            return;
        }

        // Each profile chooses different bounded native behavior after loss of contact.
        // Health, previous unsuccessful requests and temperament affect the next choice.
        if (memory.IsInCover && !underFire && (wounded || temperament == 0 || state.Adaptation >= 2) && state.IdleSince != 0 && now - state.IdleSince >= 4 && enemy.HaveSeenPersonal)
        {
            int preferWait = wounded ? 90 : temperament == 0 ? 75 : 55;
            if (Roll(state, 100) < preferWait)
            {
                RequestTactic(bot, state, BotCurrentTactic.Ambush, now, wounded ? 7f : 5f);
                FirstAction("Personality native hold requested");
                return;
            }
        }

        // A non-cover combat node must not be forced into an unrelated path.
        // Request the game's existing protection tactic once, then wait for
        // its native cover action. Cover recovery below is the only direct
        // combat navigation entry point.
        if (!CoverRecovery || _coverMoveFailed || _routeSensorFailed || !EnableGroupReposition || underFire || !enemy.HaveSeenPersonal || memory.IsInCover || mover == null || mover.IsMoving || mover.HasPathAndNoComplete || mover.Pause || mover.Blocked || mover.CurrentState != global::EBotMoverState.Default || state.IdleSince == 0 || now - state.IdleSince < 3 || now < state.NextCoverIntent || bot.BotRequestController == null || bot.BotRequestController.CurRequest != null || bot.BotRequestController.HaveActivatedRequests() || bot.ShootData == null || bot.ShootData.Shooting)
            return;
        if (groupState != null)
        {
            if (groupState.NextMove > now)
                return;
            if (groupState.PreferredMoverId >= 0)
            {
                if (!groupState.CommandPending || groupState.CommandEnemy != enemyId)
                {
                    groupState.CommandPending = true;
                    groupState.CommandEnemy = enemyId;
                    groupState.CommandUntil = now + 3;
                    _commandWindows++;
                }

                if (now < groupState.CommandUntil && bot.Id != groupState.PreferredMoverId)
                    return;
            }
        }

        state.NextCoverIntent = now + Math.Max(15, traits.ThinkDelay);
        // Leave destination selection to the game.
        if (_coverMoveFailed)
            return;
        RequestTactic(bot, state, BotCurrentTactic.Protect, now, 8f);
        _coverIntent++;
        FirstAction("Native cover intent requested");
    }

    private static bool SameCover(CustomNavigationPoint? point, Vector3 position, int id) => point != null && point.Id == id && Finite(point.Position) && (point.Position - position).sqrMagnitude <= 0.25f;
    private static bool PrepareCoverPoint(BotOwner bot, BotMover mover, CustomNavigationPoint point, BotState state, double now)
    {
        if (_coverMoveFailed || state.PreparedCover || state.TrackingOwnMove || !TryNativeDecision(bot, out var decision) || (decision != BotLogicDecision.holdPosition && decision != BotLogicDecision.shootFromPlace))
            return false;
        var memory = bot.Memory;
        var request = bot.BotRequestController;
        Vector3 origin = bot.Position, destination = point.Position;
        if (memory == null || memory.IsInCover || memory.CurCustomCoverPoint != null || memory.IsUnderFire || memory.GoalEnemy == null || memory.GoalEnemy.IsVisible || memory.GoalEnemy.CanShoot || request == null || request.CurRequest != null || request.HaveActivatedRequests() || mover.IsMoving || mover.HasPathAndNoComplete || mover.Pause || mover.Blocked || mover.CurrentState != global::EBotMoverState.Default || bot.Medecine == null || bot.Medecine.Using || bot.ShootData == null || bot.ShootData.Shooting || !Finite(origin) || !Finite(destination) || (origin - destination).sqrMagnitude <= 2.25f || point.IsSpotted || !point.IsFreeById(bot.Id))
            return false;
        long started = Stopwatch.GetTimestamp();
        try
        {
            memory.SetCoverPoints(point, "LivingTarkov.Update18.prepare");
            if (!SameCover(memory.CurCustomCoverPoint, destination, point.Id))
            {
                _coverHandoffRefused++;
                return false;
            }

            _preparedCover++;
            _coverAssigned++;
            state.PreparedCover = true;
            state.PreparedIndependent = false;
            state.PreparedOrigin = origin;
            state.PreparedDestination = destination;
            state.PreparedId = point.Id;
            state.PreparedUntil = now + 16;
            return true;
        }
        finally
        {
            _maxMoveMs = Math.Max(_maxMoveMs, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }

    private static void ClearPreparedCover(BotState state, bool lost)
    {
        if (lost && state.PreparedCover && state.PreparedIndependent)
            _planPendingLost++;
        state.PreparedCover = false;
        state.PreparedIndependent = false;
    }

    private static void ObservePreparedCover(BotOwner bot, BotState state, double now, GroupState? squad)
    {
        if (!state.PreparedCover)
            return;
        try
        {
            if (!CoverRecovery || _coverMoveFailed || _routeSensorFailed || state.TrackingOwnMove || (state.PreparedIndependent && !NewRouteSelection) || !SameCover(bot.Memory?.CurCustomCoverPoint, state.PreparedDestination, state.PreparedId))
            {
                ClearPreparedCover(state, true);
                _preparedAbandoned++;
                return;
            }

            if (now > state.PreparedUntil)
            {
                ClearPreparedCover(state, true);
                _preparedExpired++;
                return;
            }

            var mover = bot.Mover;
            if (mover == null)
                return;
            if (bot.BotRequestController?.CurRequest != null || bot.Medecine == null || bot.Medecine.Using)
            {
                ClearPreparedCover(state, true);
                _preparedAbandoned++;
                return;
            }

            if (!PathMatches(mover, state.PreparedDestination))
            {
                if (mover.IsMoving || mover.HasPathAndNoComplete)
                {
                    ClearPreparedCover(state, true);
                    _preparedAbandoned++;
                }

                return;
            }

            for (int i = CoverWatches.Count - 1; i >= 0; i--)
                if (!CoverWatches[i].State.TrackingOwnMove || ReferenceEquals(CoverWatches[i].State, state))
                {
                    CoverWatches.RemoveAt(i);
                    _coverWatchRemoved++;
                }

            if (CoverWatches.Count >= MaxCoverWatches)
            {
                _watchLimit++;
                return;
            }

            Vector3 origin = state.PreparedOrigin, destination = state.PreparedDestination;
            BeginMoveTracking(state, origin, destination, now, MoveKind.Combat);
            state.NativeCoverMove = true;
            state.CoverTargetId = state.PreparedId;
            state.PlannedCoverMove = state.PreparedIndependent;
            if (state.PlannedCoverMove)
            {
                _planAccepted++;
                _planPendingAdopted++;
            }

            state.CoverInitialDistance = (destination - origin).magnitude;
            state.RouteMatched = true;
            _nativeRouteConfirmed++;
            ClearPreparedCover(state, false);
            _preparedAdopted++;
            _coverNativeInitiated++;
            CoverWatches.Add((bot, state));
            RegisterCoverMove(bot, state, now, squad);
            TrackOwnMove(bot, state, now);
        }
        catch (Exception ex)
        {
            ClearPreparedCover(state, true);
            _coverMoveExceptions++;
            _coverMoveFailed = true;
            Warn("[AdvancedAI] Tactical cover observation disabled for raid: " + ex.GetType().Name);
        }
    }

    private static void RegisterCoverMove(BotOwner bot, BotState state, double now, GroupState? groupState)
    {
        Metrics(state).Accepted++;
        Personality(state).Reposition++;
        if (groupState != null)
        {
            groupState.NextMove = now + (groupState.Style == SquadStyle.Guarded ? 17 : groupState.Style == SquadStyle.Mobile ? 9 : GroupInterval);
            groupState.MovingBot = bot.Id;
            groupState.CommandPending = false;
            groupState.EnemyId = state.EnemyId;
            groupState.SupportUntil = now + 12;
            if (bot.Id == groupState.LeaderId)
                _leaderMoves++;
            else
                _subordinateMoves++;
            _groupMoves++;
            Metrics(state).Group++;
        }
        else
            _soloMoves++;
        FirstAction("Native tactical cover path recovered");
    }

    private static bool AutonomousCoverEligible(BotOwner bot, BotState state, double now)
    {
        var mem = bot.Memory;
        var enemy = mem?.GoalEnemy;
        return mem != null && enemy != null && !mem.IsInCover && !mem.IsUnderFire && enemy.HaveSeenPersonal && !enemy.IsVisible && !enemy.CanShoot && now - state.LastVisible <= RecentContact && !state.TrackingOwnMove;
    }

    private static void QueueCoverOpportunity(BotOwner bot, BotState state, double now)
    {
        if (_coverWaitFailed || now < state.NextCoverProbe)
            return;
        foreach (var item in CoverWaits)
            if (ReferenceEquals(item.State, state))
                return;
        for (int i = CoverWaits.Count - 1; i >= 0; i--)
        {
            var item = CoverWaits[i];
            if (item.State.CoverProbeUntil <= now || item.State.TrackingOwnMove)
                CoverWaits.RemoveAt(i);
        }

        if (CoverWaits.Count >= MaxCoverWaits)
        {
            _coverWaitFull++;
            return;
        }

        state.CoverProbeUntil = now + 12;
        state.NextCoverProbe = now + 15;
        CoverWaits.Add((bot, state));
        _coverWaitAdded++;
    }

    // Only existing stationary candidates are sampled more frequently.
    // The usual recovery method still rechecks all task/path/cover gates.
    private static void WatchOneCoverOpportunity(double now)
    {
        if (CoverWaits.Count == 0 || _coverMoveFailed || _routeSensorFailed)
            return;
        if (_coverWaitCursor >= CoverWaits.Count)
            _coverWaitCursor = 0;
        var item = CoverWaits[_coverWaitCursor];
        var bot = item.Bot;
        var state = item.State;
        bool keep = false;
        try
        {
            if (bot != null && !bot.IsDead && bot.BotState == EBotState.Active && States.TryGetValue(bot.Id, out var current) && ReferenceEquals(current, state) && bot.ProfileId == state.ProfileId && now < state.CoverProbeUntil && !state.TrackingOwnMove && Ordinary(bot) && bot.Memory?.GoalEnemy != null && TryNativeDecision(bot, out var decision))
            {
                var enemy = bot.Memory.GoalEnemy;
                bool native = NativeCoverDecision(decision);
                bool autonomous = !native && OwnCoverDecision(decision) && AutonomousCoverEligible(bot, state, now);
                if ((native || autonomous) && enemy != null)
                {
                    _coverWaitSamples++;
                    bool visible = enemy.IsVisible;
                    if (visible && enemy.HaveSeenPersonal)
                        state.LastVisible = now;
                    if (state.EnemyId == enemy.ProfileId)
                    {
                        if (bot.Mover != null && StableCoverWindow(bot, bot.Mover, state, decision, now, false) && now >= state.NextCoverRecovery && now >= _nextCoverQuery)
                        {
                            _coverWaitReady++;
                            var squad = ObserveSquad(bot, state, now);
                            TryRecoverCoverAction(bot, state, now, squad, enemy.PersonalLastPos, enemy.HaveSeenPersonal, visible, state.HealthKnown && state.Wounded, decision, autonomous);
                        }
                        else if (bot.Mover != null && !bot.Mover.IsMoving && !bot.Mover.HasPathAndNoComplete)
                        {
                            // Refresh only the already verified stationary sample.
                            // No new path lookup is performed here.
                            if (!bot.Mover.Pause && !bot.Mover.Blocked && bot.Mover.CurrentState == global::EBotMoverState.Default && bot.BotRequestController != null && bot.BotRequestController.CurRequest == null && !bot.BotRequestController.HaveActivatedRequests() && bot.Medecine != null && !bot.Medecine.Using && bot.ShootData != null && !bot.ShootData.Shooting)
                                StableCoverWindow(bot, bot.Mover, state, decision, now, true);
                            else
                                state.CoverIdleSince = state.CoverIdleLast = 0;
                        }
                        else
                            state.CoverIdleSince = state.CoverIdleLast = 0;
                        // A moving native cover action may become stationary
                        // before the next full round. Observe, never interrupt it.
                        keep = !state.TrackingOwnMove && !bot.Memory.IsInCover && now < state.CoverProbeUntil && bot.Mover != null && (state.CoverIdleSince > 0 || bot.Mover.IsMoving || bot.Mover.HasPathAndNoComplete);
                    }
                }
            }
        }
        catch (Exception ex)
        {
            _coverWaitFaults++;
            _coverWaitFailed = true;
            Warn("[AdvancedAI] Extra cover observation disabled for raid: " + ex.GetType().Name);
        }

        if (!keep)
        {
            state.CoverIdleSince = state.CoverIdleLast = 0;
            CoverWaits.RemoveAt(_coverWaitCursor);
        }
        else
            _coverWaitCursor++;
    }

    private static bool StableCoverWindow(BotOwner bot, BotMover mover, BotState state, BotLogicDecision decision, double now, bool observe)
    {
        if (mover.CurrentState != global::EBotMoverState.Default || mover.IsMoving || mover.HasPathAndNoComplete || mover.Pause || mover.Blocked)
            return false;
        Vector3 position = bot.Position;
        double stamp = mover.LastPathSetTime;
        bool impostor = mover.IsImpostorWorks;
        if (!Finite(position) || !double.IsFinite(stamp))
        {
            if (observe)
                state.CoverIdleSince = state.CoverIdleLast = 0;
            return false;
        }

        bool same = state.CoverIdleSince > 0 && now - state.CoverIdleLast <= (LowImpact ? 25 : 15) && state.CoverIdleDecision == decision && state.CoverIdleImpostor == impostor && Math.Abs(stamp - state.CoverIdleStamp) <= 0.001 && (position - state.CoverIdlePosition).sqrMagnitude <= 0.16f;
        if (!same && observe)
        {
            state.CoverIdleSince = now;
            state.CoverIdlePosition = position;
            state.CoverIdleStamp = stamp;
            state.CoverIdleDecision = decision;
            state.CoverIdleImpostor = impostor;
        }

        if (observe)
            state.CoverIdleLast = now;
        // The impostor property alone is not proof of motion. A stationary
        // default-state mover needs a longer verified idle window. Never
        // change its impostor/LOD state or force the mover API.
        return same && now - state.CoverIdleSince >= (impostor ? 4.0 : 2.0);
    }

    private static bool OwnCoverDecision(BotLogicDecision decision) => decision == BotLogicDecision.holdPosition || decision == BotLogicDecision.shootFromPlace;
    private static bool CoverDecisionAllowed(BotOwner bot, BotState state, double now, BotLogicDecision decision, bool autonomous) => autonomous ? OwnCoverDecision(decision) && AutonomousCoverEligible(bot, state, now) : NativeCoverDecision(decision);
    private static void TryRecoverCoverAction(BotOwner bot, BotState state, double now, GroupState? groupState, Vector3 threat, bool personallySeen, bool visible, bool wounded, BotLogicDecision decision, bool autonomous)
    {
        if (autonomous)
            _ownCoverSamples++;
        else
            _coverDecisionSamples++;
        if (!CoverRecovery || _coverMoveFailed || _routeSensorFailed || state.TrackingOwnMove)
        {
            state.CoverIdleSince = state.CoverIdleLast = 0;
            return;
        }

        try
        {
            var mover = bot.Mover;
            var memory = bot.Memory;
            var request = bot.BotRequestController;
            if (AiFair && !personallySeen && memory != null && !memory.IsUnderFire && !memory.IsHit(6f))
            {
                _aiFairDeferred++;
                state.CoverIdleSince = state.CoverIdleLast = 0;
                return;
            }

            bool busy = true;
            if (mover == null || memory == null || request == null || bot.Medecine == null || bot.ShootData == null)
                _coverMissingApi++;
            else if (bot.Medecine.Using)
                _coverMedicineBusy++;
            else if (bot.ShootData.Shooting)
                _coverShootingBusy++;
            else if (request.CurRequest != null || request.HaveActivatedRequests())
                _coverRequestBusy++;
            else if (mover.Pause)
                _coverMoverPaused++;
            else if (mover.Blocked)
                _coverMoverBlocked++;
            else if (mover.CurrentState != global::EBotMoverState.Default)
                _moverStateBusy++;
            else
                busy = false;
            if (busy || mover == null || memory == null)
            {
                state.CoverIdleSince = state.CoverIdleLast = 0;
                _coverBusy++;
                return;
            }

            if (mover.IsMoving || mover.HasPathAndNoComplete)
            {
                state.CoverIdleSince = state.CoverIdleLast = 0;
                _coverNativeMoving++;
                if (!autonomous && !memory.IsInCover)
                    QueueCoverOpportunity(bot, state, now);
                return;
            }

            if (memory.IsInCover)
            {
                state.CoverIdleSince = state.CoverIdleLast = 0;
                _coverInCover++;
                return;
            }

            bool impostor = mover.IsImpostorWorks;
            if (impostor)
                _impostorSamples++;
            if (!StableCoverWindow(bot, mover, state, decision, now, true))
            {
                if (impostor)
                    _coverImpostor++;
                QueueCoverOpportunity(bot, state, now);
                return;
            }

            if (impostor)
                _impostorStable++;
            if (now < state.NextCoverRecovery || now < _nextCoverQuery)
                return;
            // A completed watch may await its slot; remove it before reuse.
            for (int i = CoverWatches.Count - 1; i >= 0; i--)
                if (!CoverWatches[i].State.TrackingOwnMove || ReferenceEquals(CoverWatches[i].State, state))
                {
                    CoverWatches.RemoveAt(i);
                    _coverWatchRemoved++;
                }

            if (CoverWatches.Count >= MaxCoverWatches)
            {
                _watchLimit++;
                return;
            }

            if (groupState != null && (groupState.NextMove > now || (groupState.MovingBot != bot.Id && States.TryGetValue(groupState.MovingBot, out var previous) && previous.TrackingOwnMove && previous.NativeCoverMove)))
            {
                _coverGroupBusy++;
                state.NextCoverRecovery = Math.Max(state.NextCoverRecovery, now + 3);
                return;
            }

            state.NextCoverRecovery = now + Math.Max(12, TraitsFor(state).ThinkDelay);
            _coverIdleWindows++;
            _nextCoverQuery = now + (LowImpact ? 4.0 : CoverQueryInterval);
            _lastCombatCover = now;
            var selected = memory.CurCustomCoverPoint;
            Vector3 priorPosition = selected == null ? default : selected.Position;
            bool pending = state.PreparedCover && SameCover(selected, state.PreparedDestination, state.PreparedId);
            float maxCurrent = pending && state.PreparedIndependent ? 28f : 22f;
            bool usable = false;
            if (selected != null && Finite(priorPosition))
            {
                float length = (priorPosition - bot.Position).magnitude;
                usable = length > 1.5f && length <= maxCurrent && Math.Abs(priorPosition.y - bot.Position.y) <= 3f && !selected.IsSpotted && selected.IsFreeById(bot.Id) && !RecentlyRejected(state, priorPosition, now);
                if (usable && autonomous)
                    usable = Finite(threat) && selected.CanIHideFromPos(16f, true, true, threat);
            }

            if (selected != null && !usable)
                _coverTargetRejected++;
            if (!usable || selected == null)
                return;
            _coverAttempts++;
            Metrics(state).Attempts++;
            _coverCurrent++;
            bool accepted = StartCoverMove(bot, mover, selected, state, now, false, autonomous);
            state.CoverIdleSince = state.CoverIdleLast = 0;
            if (!accepted)
                return;
            ClearPreparedCover(state, false);
            RegisterCoverMove(bot, state, now, groupState);
        }
        catch (Exception ex)
        {
            _coverMoveExceptions++;
            _coverMoveFailed = true;
            Warn("[AdvancedAI] Tactical cover recovery disabled for raid: " + ex.GetType().Name);
        }
    }

    private static bool PathMatches(BotMover mover, Vector3 destination)
    {
        if (!mover.HasPathAndNoComplete)
            return false;
        var target = mover.TargetPoint;
        Vector3 real = mover.RealDestPoint;
        bool haveTarget = target.HasValue && Finite(target.Value);
        bool haveReal = Finite(real);
        if (haveTarget)
            return (target.Value - destination).sqrMagnitude <= 2.25f;
        if (haveReal)
            return (real - destination).sqrMagnitude <= 2.25f;
        // LastDestination is historical; only consult it when neither live
        // destination is available, not when either points somewhere else.
        Vector3 last = mover.LastDestination();
        return Finite(last) && (last - destination).sqrMagnitude <= 2.25f;
    }

    private static bool StartCoverMove(BotOwner bot, BotMover mover, CustomNavigationPoint point, BotState state, double now, bool newTarget, bool autonomous = false, CoverAnchor? expectedPrior = null, bool independent = false)
    {
        if (_coverMoveFailed || _routeSensorFailed || CoverWatches.Count >= MaxCoverWatches || state.TrackingOwnMove || !TryNativeDecision(bot, out var decision) || !CoverDecisionAllowed(bot, state, now, decision, autonomous) || !StableCoverWindow(bot, mover, state, decision, now, false) || (independent && (!NewRouteSelection || !newTarget)))
            return false;
        var memory = bot.Memory;
        var controller = bot.BotRequestController;
        Vector3 origin = bot.Position, destination = point.Position;
        if (memory == null || memory.IsInCover || controller == null || controller.CurRequest != null || controller.HaveActivatedRequests() || mover.IsMoving || mover.HasPathAndNoComplete || mover.Pause || mover.Blocked || mover.CurrentState != global::EBotMoverState.Default || bot.Medecine == null || bot.Medecine.Using || bot.ShootData == null || bot.ShootData.Shooting || !Finite(origin) || !Finite(destination) || (origin - destination).sqrMagnitude <= 2.25f || point.IsSpotted || !point.IsFreeById(bot.Id))
            return false;
        bool wasImpostor = mover.IsImpostorWorks;
        long started = Stopwatch.GetTimestamp();
        MiRoute? coverTrace = null;
        try
        {
            // The chosen point is handed to the native memory API BEFORE
            // directing the mover. Unlike U13, the brain and mover target
            // are aligned. U14's general request queue is not used for combat.
            if (newTarget)
            {
                var old = memory.CurCustomCoverPoint;
                bool priorMatches = expectedPrior.HasValue ? independent && SameCover(old, expectedPrior.Value.Position, expectedPrior.Value.Id) : old == null;
                if (!priorMatches || (expectedPrior.HasValue && (expectedPrior.Value.Id == point.Id || (expectedPrior.Value.Position - destination).sqrMagnitude < 2.25f)))
                {
                    if (independent)
                        _planRefused++;
                    return false;
                }

                // Compare exact previous goal immediately before the public
                // native API. All previous busy/motion/ownership guards remain.
                if (independent)
                    _planHandoffCalls++;
                memory.SetCoverPoints(point, "LivingTarkov.Update18");
                if (!SameCover(memory.CurCustomCoverPoint, destination, point.Id))
                {
                    _coverHandoffRefused++;
                    if (independent)
                        _planRefused++;
                    return false;
                }

                _coverAssigned++;
                if (independent)
                {
                    _planAssigned++;
                    if (expectedPrior.HasValue)
                        _planReplaced++;
                    if (state.PreparedCover)
                    {
                        ClearPreparedCover(state, true);
                        _preparedAbandoned++;
                    }

                    state.PreparedCover = true;
                    state.PreparedIndependent = true;
                    state.PreparedOrigin = origin;
                    state.PreparedDestination = destination;
                    state.PreparedId = point.Id;
                    state.PreparedUntil = now + 18;
                    _preparedCover++;
                }
            }
            else if (!SameCover(memory.CurCustomCoverPoint, destination, point.Id))
                return false;
            bool planned = state.PreparedCover && state.PreparedIndependent && now <= state.PreparedUntil && SameCover(memory.CurCustomCoverPoint, state.PreparedDestination, state.PreparedId);
            if (mover.IsMoving || mover.HasPathAndNoComplete)
            {
                if (!PathMatches(mover, destination))
                {
                    _coverHandoffRefused++;
                    return false;
                }

                _coverNativeInitiated++;
            }
            else
            {
                // No force flag, no direct position or velocity modification.
                if (memory.IsInCover || !SameCover(memory.CurCustomCoverPoint, destination, point.Id) || point.IsSpotted || !point.IsFreeById(bot.Id) || controller.CurRequest != null || controller.HaveActivatedRequests() || mover.Pause || mover.Blocked || bot.Medecine.Using || bot.ShootData.Shooting || !TryNativeDecision(bot, out decision) || !CoverDecisionAllowed(bot, state, now, decision, autonomous) || !StableCoverWindow(bot, mover, state, decision, now, false))
                    return false;
                _coverMoveCalls++;
                if (autonomous)
                    _ownCoverCalls++;
                if (mover.IsImpostorWorks)
                    _impostorCalls++;
                coverTrace = MiBegin(bot, mover, state, origin, destination, now, 2);
                var result = mover.GoToPoint(point, true, true);
                MiResult(coverTrace, mover, result == UnityEngine.AI.NavMeshPathStatus.PathComplete ? 1 : result == UnityEngine.AI.NavMeshPathStatus.PathPartial ? 2 : 3);
                if (result != UnityEngine.AI.NavMeshPathStatus.PathComplete)
                {
                    if (result == UnityEngine.AI.NavMeshPathStatus.PathPartial)
                        _coverPartial++;
                    else
                        _coverInvalid++;
                    RejectDestination(state, destination, now + 35);
                    if (planned)
                    {
                        ClearPreparedCover(state, true);
                        _preparedAbandoned++;
                    }

                    return false;
                }

                _coverComplete++;
            }

            BeginMoveTracking(state, origin, destination, now, MoveKind.Combat);
            state.NativeCoverMove = true;
            state.CoverTargetId = point.Id;
            state.OwnCoverMove = autonomous;
            state.ImpostorCoverMove = wasImpostor;
            state.PlannedCoverMove = planned;
            if (planned)
                _planAccepted++;
            if (autonomous)
                _ownCoverAccepted++;
            state.CoverInitialDistance = (destination - origin).magnitude;
            CoverWatches.Add((bot, state));
            // Immediate observation is important: the regular rotation may
            // next visit the NPC several seconds after the engine sets a path.
            if (PathMatches(mover, destination))
            {
                state.RouteMatched = true;
                _nativeRouteConfirmed++;
            }

            return true;
        }
        finally
        {
            MiResult(coverTrace, mover, 5);
            _maxMoveMs = Math.Max(_maxMoveMs, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }

    private static void CancelAmbientTracking(BotState state)
    {
        if (state.MovePurpose != MoveKind.Explore && state.MovePurpose != MoveKind.Observe)
            return;
        if (state.TrackingOwnMove)
        {
            _ambientInterrupted++;
            if (state.DirectAmbientMove)
                _directInterrupted++;
        }

        state.TrackingOwnMove = false;
        state.MovePurpose = MoveKind.None;
        state.FollowGoal = false;
        state.GroupLocal = false;
    // Do not stop a native mover: only stop tracking our request.
    }

    private static void BackOffLocal(BotState state, double now)
    {
        state.LocalFailures = Math.Min(3, state.LocalFailures + 1);
        // Keep native activities running; only our extra requests are deferred.
        double delay = state.LocalFailures == 1 ? 60 : state.LocalFailures == 2 ? 120 : 240;
        state.LocalRetryAfter = now + delay;
        state.NextGoal = Math.Max(state.NextGoal, state.LocalRetryAfter);
        state.QuietSince = 0;
        _localBackoffs++;
        if (state.LocalFailures == 3)
            _localLongPauses++;
    }

    private static void TryLocalGoal(BotOwner bot, BotState state, double now, GroupState? squad)
    {
        CountGoalGate(GoalGate.Entered);
        var mem = bot.Memory;
        var group = bot.BotsGroup;
        var mover = bot.Mover;
        if (_requestSensorFailed || _routeSensorFailed || mem == null || mover == null || mem.GoalEnemy != null || mem.IsUnderFire || state.TrackingOwnMove)
        {
            CountGoalGate(GoalGate.SafetyUnavailable);
            state.QuietSince = 0;
            return;
        }

        bool inGroup = group != null && group.MembersCount > 1;
        bool nativeMoving = mover.IsMoving;
        if (nativeMoving || mover.HasPathAndNoComplete)
        {
            CountGoalGate(GoalGate.NativeMoving);
            if (PerformanceDiagnostics)
            {
                _quietProbe.Add(nativeMoving ? QuietProbeKind.NativeMoving : state.DormantPath ? QuietProbeKind.DocumentedDormantPath : QuietProbeKind.NativePathOnly);
            }

            state.QuietSince = 0;
            ClearClusterQuiet(state);
            ClearPeaceQuiet(state);
            return;
        }

        if (now < state.NextGoal || now < state.LocalRetryAfter)
        {
            CountGoalGate(GoalGate.LocalCooldown);
            if (PerformanceDiagnostics)
            {
                _quietProbe.Add(now < state.LocalRetryAfter ? QuietProbeKind.CooldownBackoff : QuietProbeKind.CooldownNextGoal);
                _quietProbe.Add(QuietProbeCounts.CooldownSample(now, state.QuietProbeSampleAt, state.QuietProbeSampled, state.QuietProbeIdle));
            }

            return;
        }

        // Observe the existing idle eligibility even while another NPC is
        // using the global route-search budget. Native loot/exit lookup has
        // its own throttle; no local route is searched until RouteReady.
        var controller = bot.BotRequestController;
        if (mover.Pause || mover.Blocked || mover.CurrentState != global::EBotMoverState.Default || controller == null || controller.CurRequest != null || controller.HaveActivatedRequests())
        {
            CountGoalGate(GoalGate.NativeRequestOrMover);
            state.QuietSince = 0;
            ClearClusterQuiet(state);
            ClearPeaceQuiet(state);
            state.NextGoal = now + 8;
            return;
        }

        if (mem.IsHit(10f) || bot.ShootData == null || bot.ShootData.Shooting)
        {
            CountGoalGate(GoalGate.RecentPressure);
            state.QuietSince = 0;
            state.NextGoal = now + 10;
            return;
        }

        Activity current = ReadNativeActivity(bot, state, true);
        if (current != Activity.Idle)
        {
            CountGoalGate(GoalGate.NativeActivity);
            if (PerformanceDiagnostics)
            {
                _quietProbe.Add(current switch
                {
                    Activity.Loot => QuietProbeKind.BusyLoot,
                    Activity.Patrol => QuietProbeKind.BusyPatrol,
                    Activity.Moving => QuietProbeKind.BusyMoving,
                    Activity.Alert => QuietProbeKind.BusyAlert,
                    Activity.Healing => QuietProbeKind.BusyHealing,
                    Activity.Extract => QuietProbeKind.BusyExtract,
                    _ => QuietProbeKind.BusyOther
                });
            }

            _ambientBusy++;
            switch (current)
            {
                case Activity.Loot:
                    _ambientBusyLoot++;
                    break;
                case Activity.Extract:
                    _ambientBusyExtract++;
                    break;
                case Activity.Healing:
                    _ambientBusyMedicine++;
                    break;
                case Activity.Unknown:
                    _ambientUnknown++;
                    break;
                default:
                    _ambientBusyPatrol++;
                    break;
            }

            state.QuietSince = 0;
            // If already observing a quiet candidate, check around the next
            // regular activity sample, not the full loot cooldown.
            bool observingQuiet = state.ClusterQuietSince > 0 || state.PeaceQuietSince > 0;
            state.NextGoal = now + (observingQuiet ? (LowImpact ? 12 : 8) : current == Activity.Loot || current == Activity.Extract ? (LowImpact ? 25 : 18) : (LowImpact ? 15 : 10));
            return;
        }

        if (HoldRecovery && TryNativeDecision(bot, out var quietState) && quietState == BotLogicDecision.holdPosition)
        {
            double since = state.ClusterEligible ? state.ClusterQuietSince : state.PeaceQuietSince;
            var p = bot.PatrollingData;
            if (since <= 0 || now - since < 30 || p == null || p.Status == global::PatrolStatus.pause || p.CurPatrolPoint?.TargetPoint?.ActionData != null || mover.IsImpostorWorks || now < state.NextHoldReview)
            {
                CountGoalGate(GoalGate.HoldReview);
                _holdSkipped++;
                state.NextGoal = now + 8;
                return;
            }
        }

        bool requirePeace = HumanGoals || HumanObjectives;
        BotLogicDecision groupDecision = default;
        bool decisionKnown = !requirePeace || TryNativeDecision(bot, out groupDecision);
        if (requirePeace && (!decisionKnown || !PeaceDecision(groupDecision) || groupDecision == BotLogicDecision.followerPatrol))
        {
            // The engine owns formation movement even if our advisory roster selected this bot as leader.
            CountGoalGate(GoalGate.FormationOrUnknownDecision);
            if (PerformanceDiagnostics)
            {
                _quietProbe.Add(!decisionKnown ? QuietProbeKind.DecisionUnknown : groupDecision == BotLogicDecision.followerPatrol ? QuietProbeKind.DecisionFollower : groupDecision == BotLogicDecision.holdPosition ? QuietProbeKind.DecisionHold : QuietProbeKind.DecisionOther);
            }

            _deferFollower++;
            state.NextGoal = now + (LowImpact ? 20 : 12);
            state.QuietSince = 0;
            ClearClusterQuiet(state);
            ClearPeaceQuiet(state);
            return;
        }

        _ambientIdleWindows++;
        var traits = TraitsFor(state);
        double proof = state.ClusterEligible ? state.ClusterQuietSince : state.PeaceQuietSince;
        if (state.QuietSince == 0)
            state.QuietSince = proof > 0 ? proof : now;
        else if (proof > state.QuietSince)
            state.QuietSince = proof;
        if (now - state.QuietSince < traits.IdleDelay * ActivityPaceFactor)
        {
            CountGoalGate(GoalGate.QuietDwell);
            _ambientDwell++;
            state.NextGoal = now + (LowImpact ? 6 : 4);
            return;
        }

        if (inGroup)
        {
            if (squad == null || !squad.RosterValid || squad.Leader == null || (squad.LocalMoverId >= 0 && States.TryGetValue(squad.LocalMoverId, out var previous) && previous.TrackingOwnMove && now - previous.LastSeen < 20) || now < squad.NextLocalMove)
            {
                CountGoalGate(GoalGate.GroupWait);
                _ambientGroupWait++;
                state.NextGoal = now + 8;
                return;
            }

            var leader = squad.Leader;
            if (leader == null || leader.IsDead || leader.BotState != EBotState.Active || leader.Memory == null || leader.Memory.GoalEnemy != null || leader.Memory.IsUnderFire || leader.Mover == null || leader.Mover.IsMoving || leader.Mover.HasPathAndNoComplete || leader.BotRequestController == null || leader.BotRequestController.CurRequest != null || leader.BotRequestController.HaveActivatedRequests() || group?.CurrentEnemies == null || group.CurrentEnemies.ActiveEnemies > 0)
            {
                CountGoalGate(GoalGate.GroupBusy);
                _groupLocalBlocked++;
                _groupLocalLeaderBusy++;
                state.NextGoal = now + 15;
                state.QuietSince = 0;
                return;
            }

            if (squad.LocalMoverId == bot.Id && now < squad.NextLocalMove + 6)
            {
                CountGoalGate(GoalGate.GroupRotation);
                _groupLocalRotation++;
                state.NextGoal = now + 6;
                return;
            }
        }

        state.NextGoal = now + traits.RestDelay * ActivityPaceFactor;
        ObserveHealth(bot, state, now);
        if (AiTryObjective(bot, state, now, inGroup))
        {
            CountGoalGate(GoalGate.ObjectiveInvoked);
            return;
        }

        if (!HumanGoals)
        {
            CountGoalGate(GoalGate.GoalsDisabled);
            return;
        }

        if (state.AiPendingObjective != NativeObjective.None && AiNativeObjectives && now < state.AiObjectiveUntil)
        {
            CountGoalGate(GoalGate.ObjectivePending);
            state.NextGoal = now + 12;
            return;
        }

        if (!GoalSchedule.RouteReady(now, _nextAmbientGoal, _nextCoverQuery, _lastCombatCover, LowImpact))
        {
            CountGoalGate(GoalGate.RouteBudget);
            state.NextGoal = now + GoalSchedule.RouteRetryDelay(LowImpact);
            return;
        }

        int restChance = AiPersona ? Policy(state).RestChance : state.Character switch
        {
            0 => 60,
            1 => 25,
            2 => 12,
            _ => 10
        };
        restChance = Math.Min(90, restChance + state.Adaptation * 15 + (HumanPsychology && !_humanFault && state.Human.Initialized ? state.Human.RestBias : 0) + (HumanMemory && state.Human.RecentRouteFailure(now) ? 10 : 0));
        if (!state.HealthKnown || state.Wounded)
        {
            _ambientInjuryRest++;
            _ambientRest++;
            Personality(state).Rest++;
            AC(state).Rest++;
            if (AiPersona)
            {
                _aiRestHealth++;
                state.NextGoal = now + Math.Max(12, traits.RestDelay * 0.65);
            }

            state.QuietSince = 0;
            return;
        }

        if (AiPersona && state.AiRestStreak >= 2)
        {
            restChance = Math.Max(8, restChance - 25);
            _aiRestVariety++;
        }

        if (Roll(state, 100) < restChance)
        {
            if (AiPersona)
                state.AiRestStreak = Math.Min(3, state.AiRestStreak + 1);
            _ambientPersonalityRest++;
            _ambientRest++;
            Personality(state).Rest++;
            AC(state).Rest++;
            state.QuietSince = 0;
            return;
        }

        _nextAmbientGoal = now + (LowImpact ? 15 : AmbientGlobalInterval);
        _nextCoverQuery = now + (LowImpact ? 4 : CoverQueryInterval);
        state.QuietSince = 0;
        int exploreChance = AiPersona ? Policy(state).ExploreChance : state.Character switch
        {
            0 => 20,
            1 => 42,
            2 => 70,
            _ => 82
        };
        exploreChance = Math.Clamp(exploreChance - state.Adaptation * 15 - (HumanPsychology && !_humanFault && state.Human.Initialized ? state.Human.ExplorePenalty : 0), 8, 95);
        var purpose = Roll(state, 100) < exploreChance ? MoveKind.Explore : MoveKind.Observe;
        float preferred = purpose == MoveKind.Explore ? traits.PreferredStep : Math.Min(6f, traits.PreferredStep);
        if (state.LocalFailures > 0 || state.Adaptation > 0)
            preferred = Math.Min(6f, preferred);
        Vector3? friendlyTarget = null, groupAnchor = null;
        if (inGroup && squad?.Leader != null)
        {
            if (squad.Leader.IsDead || !Finite(squad.Leader.Position))
                return;
            groupAnchor = squad.Leader.Position;
            if ((bot.Position - groupAnchor.Value).sqrMagnitude > 10f * 10f)
                friendlyTarget = groupAnchor;
            else
                preferred = Math.Min(preferred, 6f);
        }

        if (!inGroup && state.AlliedGroupId >= 0 && squad?.Leader != null)
        {
            try
            {
                bool allied = MutualAlly(bot, squad, now);
                if (!allied)
                    LeaveAssociation(state);
                else if (squad.Leader.Memory == null || squad.Leader.Memory.GoalEnemy != null || squad.Leader.Memory.IsUnderFire)
                {
                    LeaveAssociation(state);
                    return;
                }
                else
                {
                    groupAnchor = squad.Leader.Position;
                    if ((bot.Position - groupAnchor.Value).sqrMagnitude > 8f * 8f)
                        friendlyTarget = groupAnchor;
                    else
                        preferred = Math.Min(preferred, 6f);
                }
            }
            catch
            {
                _groupSensorFailed = true;
                LeaveAssociation(state);
            }
        }

        _ambientAttempts++;
        Metrics(state).Local++;
        if (friendlyTarget.HasValue)
        {
            Personality(state).Regroup++;
            AC(state).Regroup++;
        }
        else if (purpose == MoveKind.Explore)
        {
            Personality(state).Explore++;
            AC(state).Explore++;
        }
        else
        {
            Personality(state).Observe++;
            AC(state).Observe++;
        }

        int missingBefore = _ambientNoDestination;
        int busyBefore = _requestBusy + _requestTimeBlocked + _requestUnavailable;
        if (TryLocalDestination(bot, mover, state, now, purpose, preferred, friendlyTarget, groupAnchor))
        {
            _ambientAccepted++;
            state.AiRestStreak = 0;
            state.FollowGoal = !inGroup && friendlyTarget.HasValue;
            state.GroupLocal = inGroup;
            if (state.FollowGoal)
                _alliedFollowGoals++;
            if (inGroup && squad != null)
            {
                _groupLocal++;
                if (bot.Id == squad.LeaderId)
                    _groupLocalLeader++;
                else
                    _groupLocalMember++;
                squad.LocalMoverId = bot.Id;
                squad.NextLocalMove = now + 45;
            }

            if (purpose == MoveKind.Explore)
                _ambientExplore++;
            else
                _ambientObserve++;
            FirstAction("Native local goal accepted (arrival not yet verified)");
        }
        else
        {
            if (!inGroup && !friendlyTarget.HasValue && _ambientNoDestination != missingBefore && HoldRecovery && StableHold(state, now) && TryNativeDecision(bot, out var held) && held == BotLogicDecision.holdPosition && bot.PatrollingData != null && bot.PatrollingData.Status == global::PatrolStatus.go && bot.PatrollingData.CurPatrolPoint?.TargetPoint?.ActionData == null && !mover.IsImpostorWorks)
            {
                _holdNoTarget++;
                ReconsiderHold(bot, state, now);
            }

            if (_requestBusy + _requestTimeBlocked + _requestUnavailable != busyBefore || _requestSensorFailed)
                state.NextGoal = now + 25;
            else
            {
                Metrics(state).LocalFailed++;
                Adapt(state, now);
                HumanNote(state, HumanEvent.RouteFailed, now);
                BackOffLocal(state, now);
            }
        }
    }

    private static void InsertCandidate(ref int size, CustomNavigationPoint point, Vector3 position, float score)
    {
        int i = Math.Min(size, CoverShortlistSize - 1);
        if (size == CoverShortlistSize && score <= CoverShortlist[i].Score)
            return;
        if (size < CoverShortlistSize)
            size++;
        while (i > 0 && score > CoverShortlist[i - 1].Score)
        {
            CoverShortlist[i] = CoverShortlist[i - 1];
            i--;
        }

        CoverShortlist[i] = new(point, position, score);
    }

    private static void RejectDestination(BotState state, Vector3 position, double until)
    {
        if ((position - state.RejectedDestination).sqrMagnitude >= 0.25f || state.RejectedUntil == 0)
        {
            state.PreviousRejectedDestination = state.RejectedDestination;
            state.PreviousRejectedUntil = state.RejectedUntil;
        }

        state.RejectedDestination = position;
        state.RejectedUntil = until;
    }

    private static bool RecentlyRejected(BotState state, Vector3 position, double now) => (now < state.RejectedUntil && (position - state.RejectedDestination).sqrMagnitude < 4f) || (now < state.PreviousRejectedUntil && (position - state.PreviousRejectedDestination).sqrMagnitude < 4f);
    private static bool StartMove(BotOwner bot, BotMover mover, Vector3 origin, Vector3 destination, BotState state, double now, MoveKind kind, bool requireDirect = false, bool resumePatrol = false)
    {
        if (kind == MoveKind.Combat || _requestSensorFailed || _routeSensorFailed || !Finite(origin) || !Finite(destination) || (origin - destination).sqrMagnitude < 2.25f)
            return false;
        var controller = bot.BotRequestController;
        if (controller == null)
        {
            _requestUnavailable++;
            return false;
        }

        if (mover.IsMoving || controller.CurRequest != null || mover.HasPathAndNoComplete)
        {
            _nativeBusyMoves++;
            _requestBusy++;
            return false;
        }

        if (ReadNativeActivity(bot, state) != Activity.Idle || bot.Memory == null || bot.Memory.GoalEnemy != null || bot.Memory.IsUnderFire || bot.Memory.IsHit(10f) || mover.CurrentState != global::EBotMoverState.Default || mover.Blocked || mover.Pause || bot.ShootData == null || bot.ShootData.Shooting)
        {
            _requestBusy++;
            return false;
        }

        // Prune stale entries for this NPC (at most four); one watch per live move.
        for (int i = LocalWatches.Count - 1; i >= 0; i--)
            if (!LocalWatches[i].State.TrackingOwnMove || ReferenceEquals(LocalWatches[i].State, state))
                LocalWatches.RemoveAt(i);
        if (LocalWatches.Count >= MaxLocalWatches)
        {
            _directDeferred++;
            _requestBusy++;
            return false;
        }

        // The arbiter cannot safely own a route with an unknown decision.
        if (!TryNativeDecision(bot, out var finalDecision) || !QuietDecision(finalDecision))
        {
            _requestBusy++;
            return false;
        }

        if (HumanGoals && (!PeaceDecision(finalDecision) || finalDecision == BotLogicDecision.followerPatrol))
        {
            _deferFollower++;
            _requestBusy++;
            return false;
        }

        bool hold = HoldRecovery && finalDecision == BotLogicDecision.holdPosition;
        if (resumePatrol && !hold)
        {
            _requestBusy++;
            return false;
        }

        if (hold)
        {
            _holdEligible++;
            try
            {
                if (bot.PatrollingData?.CurPatrolPoint?.ActionData != null)
                {
                    _holdSkipped++;
                    _requestBusy++;
                    return false;
                }
            }
            catch (Exception ex)
            {
                HoldFault(ex);
                _requestBusy++;
                return false;
            }

            var patrolData = bot.PatrollingData;
            if (!StableHold(state, now) || patrolData == null || patrolData.Status == global::PatrolStatus.pause || patrolData.CurPatrolPoint?.TargetPoint?.ActionData != null || mover.IsImpostorWorks || controller.HaveActivatedRequests() || bot.Medecine == null || bot.Medecine.Using || now < state.NextHoldReview)
            {
                _holdSkipped++;
                _requestBusy++;
                return false;
            }
        }

        bool fromCluster = state.ClusterEligible;
        int clusterId = state.ClusterId;
        bool clusterCompleted = state.ClusterCompletedSnapshot;
        // Capture task identity before issuing anything. A new individual
        // point, cluster, extraction or request must still preempt our route.
        var loot = bot.PatrollingData?.LootData;
        if (loot == null)
        {
            _requestUnavailable++;
            return false;
        }

        var issuedCluster = loot.TargetLootCluster;
        int issuedClusterId = issuedCluster == null ? -1 : issuedCluster.ClusterId;
        bool issuedClusterCompleted = issuedCluster != null && issuedCluster.Looted;
        bool issuedClusterFlag = loot.ClusterLootingNow();
        double issuedClusterBegin = loot.BeginLootClusterTime;
        if (!double.IsFinite(issuedClusterBegin))
        {
            _requestBusy++;
            return false;
        }

        void Snapshot()
        {
            state.IssuedClusterId = issuedClusterId;
            state.IssuedClusterCompleted = issuedClusterCompleted;
            state.IssuedClusterFlag = issuedClusterFlag;
            state.IssuedClusterBegin = issuedClusterBegin;
        }

        if (resumePatrol)
        {
            // Resume only the native waypoint already owned by this patrol. Never replace its target.
            MiRoute? trace = null;
            long startedPatrol = Stopwatch.GetTimestamp();
            try
            {
                var patrol = bot.PatrollingData;
                var point = patrol?.CurPatrolPoint;
                var control = patrol?.PatrolPathControl;
                if (!DirectNavigation || point == null || control == null || patrol == null || !patrol.IsActivated || patrol.Status != global::PatrolStatus.go || point.ActionData != null || point.TargetPoint == null || point.TargetPoint.ActionData != null || !Finite(point.Position) || (point.Position - destination).sqrMagnitude > 0.01f || !TryNativeDecision(bot, out var last) || last != BotLogicDecision.holdPosition)
                {
                    _holdSkipped++;
                    _requestBusy++;
                    return false;
                }

                state.NextHoldPatrol = now + 120;
                trace = MiBegin(bot, mover, state, origin, destination, now, 3);
                _holdPatrolCalls++;
                var result = control.GoToPoint(point);
                bool complete = result == UnityEngine.AI.NavMeshPathStatus.PathComplete;
                MiResult(trace, mover, complete ? 1 : result == UnityEngine.AI.NavMeshPathStatus.PathPartial ? 2 : 3);
                if (!complete)
                {
                    RejectDestination(state, destination, now + 90);
                    return false;
                }

                _holdPatrolPaths++;
                BeginMoveTracking(state, origin, destination, now, kind);
                state.HoldRoute = state.HoldPatrol = true;
                state.ClusterOwnMove = fromCluster;
                Snapshot();
                state.ClusterMoveId = clusterId;
                state.ClusterMoveCompleted = clusterCompleted;
                if (fromCluster)
                    _clusterRequests++;
                state.AiDirectTrialUntil = 0;
                ClearClusterQuiet(state);
                ClearPeaceQuiet(state);
                LocalWatches.Add((bot, state));
                try
                {
                    if (PathMatches(mover, destination))
                    {
                        state.RouteMatched = true;
                        _nativeRouteConfirmed++;
                    }
                }
                catch (Exception ex)
                {
                    HoldFault(ex);
                }

                ReconsiderHold(bot, state, now);
                return true;
            }
            catch (Exception ex)
            {
                HoldFault(ex);
                _requestBusy++;
                return false;
            }
            finally
            {
                MiResult(trace, mover, 5);
                _maxMoveMs = Math.Max(_maxMoveMs, Stopwatch.GetElapsedTime(startedPatrol).TotalMilliseconds);
            }
        }

        if (!AiQueueFirst || hold)
            state.AiDirectTrialUntil = 0;
        bool directTrial = AiQueueFirst && DirectNavigation && now < state.AiDirectTrialUntil && !_directSensorFailed && !_routeSensorFailed && now >= state.PreferQueueUntil && (fromCluster || state.PeaceQuietSince > 0);
        bool preferQueue = now < state.PreferQueueUntil || (AiQueueFirst && !directTrial) || hold;
        // Direct movement is allowed only after the same stable quiet proof,
        // known decision, and all native activity vetoes. Otherwise keep the
        // legacy queued route. Never issue both methods in one scheduling slot.
        if (DirectNavigation && !preferQueue && !_directSensorFailed && !_routeSensorFailed && (fromCluster || state.PeaceQuietSince > 0) && TryNativeDecision(bot, out var quietDecision) && QuietDecision(quietDecision))
        {
            if (controller.HaveActivatedRequests() || mover.IsMoving || mover.HasPathAndNoComplete || controller.CurRequest != null || bot.Medecine == null || bot.Medecine.Using || mover.Pause || mover.Blocked || mover.CurrentState != global::EBotMoverState.Default)
            {
                _requestBusy++;
                return false;
            }

            long directStart = Stopwatch.GetTimestamp();
            MiRoute? directTrace = null;
            try
            {
                _directCalls++;
                if (directTrial)
                {
                    _aiDirectTrials++;
                    state.AiDirectTrialUntil = 0;
                }

                // Positional overload from the supplied Assembly-CSharp.
                // mustHaveWay=true, onlyShortTrie=true, force=false.
                directTrace = MiBegin(bot, mover, state, origin, destination, now, 0);
                var status = mover.GoToPoint(destination, true, 0.8f, true, true, true, false);
                MiResult(directTrace, mover, status == UnityEngine.AI.NavMeshPathStatus.PathComplete ? 1 : status == UnityEngine.AI.NavMeshPathStatus.PathPartial ? 2 : 3);
                if (status != UnityEngine.AI.NavMeshPathStatus.PathComplete)
                {
                    if (status == UnityEngine.AI.NavMeshPathStatus.PathPartial)
                        _directPartial++;
                    else
                        _directInvalid++;
                    RejectDestination(state, destination, now + 90);
                    return false;
                }

                _directAccepted++;
                BeginMoveTracking(state, origin, destination, now, kind);
                state.DirectAmbientMove = true;
                state.ClusterOwnMove = fromCluster;
                Snapshot();
                state.ClusterMoveId = clusterId;
                state.ClusterMoveCompleted = clusterCompleted;
                if (fromCluster)
                    _clusterRequests++;
                ClearClusterQuiet(state);
                ClearPeaceQuiet(state);
                // Add watcher before any optional route inspection so accepted
                // commands cannot disappear after a sensor exception.
                LocalWatches.Add((bot, state));
                try
                {
                    if (PathMatches(mover, destination))
                    {
                        state.RouteMatched = true;
                        _nativeRouteConfirmed++;
                    }
                }
                catch
                {
                    _routeSensorFailed = true;
                }

                return true;
            }
            catch (Exception ex)
            {
                _directFaults++;
                _directSensorFailed = true;
                Warn("[AdvancedAI] Direct local navigation disabled for this raid: " + ex.GetType().Name);
                return false;
            }
            finally
            {
                MiResult(directTrace, mover, 5);
                _maxMoveMs = Math.Max(_maxMoveMs, Stopwatch.GetElapsedTime(directStart).TotalMilliseconds);
            }
        }

        if (requireDirect && !hold)
        {
            _directDeferred++;
            _requestBusy++;
            return false;
        }

        if (preferQueue)
            _queuePreferred++;
        // Native request scheduling: no force, cancellation or manual request writes.
        long started = Stopwatch.GetTimestamp();
        bool accepted;
        MiRoute? queueTrace = null;
        try
        {
            if (mover.IsMoving || mover.HasPathAndNoComplete || controller.CurRequest != null || controller.HaveActivatedRequests() || !controller.CanActivateRequest())
            {
                _requestBusy++;
                if (preferQueue)
                {
                    _queueDeferred++;
                    state.PreferQueueUntil = 0;
                }

                return false;
            }

            if (!controller.IsAvailableByTime(BotRequestType.goToPoint))
            {
                _requestTimeBlocked++;
                if (preferQueue)
                {
                    _queueDeferred++;
                    state.PreferQueueUntil = 0;
                }

                return false;
            }

            _requestNoop ??= DelegateSupport.ConvertDelegate<Il2CppSystem.Action>(RequestNoop);
            if (_requestNoop == null)
            {
                _requestSensorFailed = true;
                return false;
            }

            _requestCalls++;
            if (AiQueueFirst || hold)
                _aiQueueCalls++;
            if (hold)
                _holdQueueCalls++;
            queueTrace = MiBegin(bot, mover, state, origin, destination, now, 1);
            accepted = controller.TryActivateGoToPointRequest(destination, _requestNoop, _requestNoop);
            MiResult(queueTrace, mover, accepted ? 1 : 4);
            if (!accepted)
            {
                _requestRefused++;
                if (preferQueue)
                {
                    _queueDeferred++;
                    state.PreferQueueUntil = 0;
                    _requestBusy++;
                }

                return false;
            }
        }
        catch (Exception ex)
        {
            _requestExceptions++;
            _requestSensorFailed = true;
            Warn("[AdvancedAI] Native destination requests disabled for this raid: " + ex.GetType().Name);
            return false;
        }
        finally
        {
            MiResult(queueTrace, mover, 5);
            _maxMoveMs = Math.Max(_maxMoveMs, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }

        _requestQueued++;
        BeginMoveTracking(state, origin, destination, now, kind);
        state.HoldRoute = hold;
        Snapshot();
        state.PreferQueueUntil = 0;
        state.ClusterOwnMove = fromCluster;
        state.ClusterMoveId = clusterId;
        state.ClusterMoveCompleted = clusterCompleted;
        if (fromCluster)
            _clusterRequests++;
        ClearClusterQuiet(state);
        ClearPeaceQuiet(state);
        LocalWatches.Add((bot, state));
        if (hold)
            ReconsiderHold(bot, state, now);
        // Capture immediate activation when visible; never infer arrival from the result.
        try
        {
            if (SameRequest(controller.CurRequest, destination))
            {
                state.RequestObserved = true;
                _requestObserved++;
            }

            if (PathMatches(mover, destination))
            {
                state.RouteMatched = true;
                _nativeRouteConfirmed++;
            }
        }
        catch
        {
            _routeSensorFailed = true;
        }

        return true;
    }

    private static void BeginMoveTracking(BotState state, Vector3 origin, Vector3 destination, double now, MoveKind kind)
    {
        ClearDormantPath(state);
        state.HoldRoute = state.HoldPatrol = state.HoldChanged = false;
        state.TrackingOwnMove = true;
        state.RequestObserved = false;
        state.NativeCoverMove = false;
        state.CoverStarted = false;
        state.DirectAmbientMove = state.LocalStarted = state.CoreOwnMove = false;
        state.OwnCoverMove = state.ImpostorCoverMove = state.ClusterOwnMove = state.PlannedCoverMove = state.PatrolOwnMove = false;
        state.FollowGoal = false;
        state.GroupLocal = false;
        state.MovePurpose = kind;
        state.RequestedDestination = destination;
        state.ProgressPosition = origin;
        state.LastProgress = now;
        state.MoveExpires = now + (kind == MoveKind.Combat ? 30 : 45);
        state.MoveOrigin = origin;
        state.BestDistance = (destination - origin).magnitude;
        state.RouteStamp = 0;
        state.RouteMatched = false;
        state.RouteMismatchSince = 0;
        state.MoveIssued = now;
        state.MoveObserved = false;
        state.NextMoveActivityCheck = now + 2;
        state.PathLostSince = 0;
    }

    // Scan a bounded rotating subset of the bot's current route and local
    // spawn-zone patrol ways. Only ordinary unoccupied points without scripted
    // reserve actions are allowed. The game still owns navigation and requests.
    private static bool TryFindPatrolDestination(BotOwner bot, BotState state, double now, Vector3 origin, float preferred, Vector3? friendlyTarget, Vector3? groupAnchor, out Vector3 destination)
    {
        destination = default;
        if (_patrolPointSensorFailed)
            return false;
        long started = Stopwatch.GetTimestamp();
        try
        {
            _patrolQueries++;
            var current = bot.PatrollingData?.Way;
            var ways = bot.SpawnBotZone?.PatrolWays;
            int waysCount = ways?.Length ?? 0;
            int wayBudget = Math.Min(waysCount, LowImpact ? 1 : 2);
            int pointBudget = LowImpact ? 12 : 24, subBudget = LowImpact ? 4 : 8;
            int cursor = state.PatrolCursor++ & int.MaxValue;
            float bestScore = float.NegativeInfinity;
            bool found = false, bestSub = false;
            Vector3 best = default;
            bool TimeLeft() => Stopwatch.GetElapsedTime(started).TotalMilliseconds < (LowImpact ? 0.6 : 1.0);
            void ExaminePoint(PatrolPoint? point, bool sub)
            {
                if (point == null || point.ActionData != null)
                {
                    _patrolPointAction++;
                    return;
                }

                var owner = point.Owner;
                if (owner != null && owner.Id != bot.Id)
                {
                    _patrolPointOwner++;
                    return;
                }

                if (sub && !point.IsFreeFor(bot))
                {
                    _patrolPointOwner++;
                    return;
                }

                var pos = point.Position;
                if (!LocalCandidate(state, now, origin, pos, preferred, friendlyTarget, groupAnchor, out float score))
                    return;
                if (score > bestScore)
                {
                    bestScore = score;
                    best = pos;
                    found = true;
                    bestSub = sub;
                }
            }

            void Examine(PatrolWay? way)
            {
                if (pointBudget <= 0)
                    return;
                if (way == null || !way.CanBeUsedByRole(bot.Role))
                {
                    _patrolNoWay++;
                    return;
                }

                var points = way.Points;
                if (points == null || points.Count == 0)
                {
                    _patrolNoWay++;
                    return;
                }

                int total = points.Count, count = Math.Min(total, Math.Min(pointBudget, LowImpact ? 8 : 12));
                for (int i = 0; i < count && pointBudget > 0; i++)
                {
                    if (i > 0 && !TimeLeft())
                        break;
                    pointBudget--;
                    _patrolCandidates++;
                    var point = points[(cursor % total + (int)((long)i * total / count)) % total];
                    ExaminePoint(point, false);
                    // Scripted parent is still forbidden. Only independently
                    // free actionless subpoints may be used, and never its
                    // exact anchor coordinate.
                    if (point == null || ((HumanGoals || Native22) && point.ActionData != null) || _subPointSensorFailed || subBudget <= 0 || !TimeLeft())
                        continue;
                    if (point.Owner != null && point.Owner.Id != bot.Id)
                        continue;
                    try
                    {
                        int n = point.SubPointsCount;
                        if (n <= 0)
                            continue;
                        var anchor = point.Position;
                        for (int j = 0; j < Math.Min(2, n) && subBudget > 0 && TimeLeft(); j++)
                        {
                            subBudget--;
                            _subPointSamples++;
                            var sub = point.GetSubPoint((cursor % n + j) % n);
                            if (sub == null || (sub.Position - anchor).sqrMagnitude < 4f)
                                continue;
                            ExaminePoint(sub, true);
                        }
                    }
                    catch
                    {
                        _subPointSensorFailed = true;
                    }
                }
            }

            Examine(current);
            if (ways != null)
                for (int i = 0; i < wayBudget && pointBudget > 0; i++)
                {
                    if (!TimeLeft())
                        break;
                    Examine(ways[(cursor % waysCount + i) % waysCount]);
                }

            if (found)
            {
                destination = best;
                _patrolPointSelected++;
                if (bestSub)
                    _subPointSelected++;
            }

            return found;
        }
        catch (Exception ex)
        {
            _patrolPointSensorFailed = true;
            _patrolFaults++;
            Warn("[AdvancedAI] Patrol point lookup disabled for raid: " + ex.GetType().Name);
            return false;
        }
        finally
        {
            _maxCoverMs = Math.Max(_maxCoverMs, Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        }
    }

    private static bool LocalCandidate(BotState state, double now, Vector3 origin, Vector3 pos, float preferred, Vector3? friendlyTarget, Vector3? groupAnchor, out float score)
    {
        score = float.NegativeInfinity;
        if (!Finite(pos) || RecentlyRejected(state, pos, now) || (state.HasLastVisit && (pos - state.LastVisit).sqrMagnitude < 9f) || (state.HasPreviousVisit && (pos - state.PreviousVisit).sqrMagnitude < 9f))
        {
            _patrolPointRepeat++;
            return false;
        }

        var delta = pos - origin;
        float length = delta.magnitude;
        float maxDistance = (LowImpact ? 16f : 20f) + Math.Min(2, state.LocalFailures) * 3f;
        if (Math.Abs(delta.y) > 1.8f)
        {
            _floorDiff++;
            _patrolPointRange++;
            return false;
        }

        if (length < 3f)
        {
            _tooNear++;
            _patrolPointRange++;
            return false;
        }

        float limit = Native22 && !groupAnchor.HasValue && !friendlyTarget.HasValue ? (LowImpact ? 24f : 32f) : maxDistance;
        if (length > limit)
        {
            _tooFar++;
            _patrolPointRange++;
            return false;
        }

        if (length > maxDistance)
            _extraPoints++;
        if (groupAnchor.HasValue && (pos - groupAnchor.Value).sqrMagnitude > 14f * 14f)
        {
            _patrolPointGroup++;
            return false;
        }

        score = -Math.Abs(length - preferred);
        if (friendlyTarget.HasValue)
        {
            float oldDistance = (origin - friendlyTarget.Value).magnitude;
            float newDistance = (pos - friendlyTarget.Value).magnitude;
            if (newDistance < 5f || newDistance >= oldDistance - 1f)
            {
                _patrolPointGroup++;
                return false;
            }

            score += (oldDistance - newDistance) * 0.8f;
        }

        return true;
    }

    // One hop of the authored navigation graph, not a map-wide search.
    // These are coordinates only: never invoke reserve/script actions or
    // change graph nodes. The same native path validation is mandatory.
    private static bool TryFindCoreDestination(BotOwner bot, BotState state, double now, Vector3 origin, float preferred, Vector3? friendlyTarget, Vector3? groupAnchor, out Vector3 destination)
    {
        destination = default;
        if (_corePointSensorFailed || _routeSensorFailed || !(state.ClusterEligible || state.PeaceQuietSince > 0) || (!AiQueueFirst && (!DirectNavigation || now < state.PreferQueueUntil || _directSensorFailed)))
            return false;
        long start = Stopwatch.GetTimestamp();
        try
        {
            _coreQueries++;
            var seed = bot.PatrollingData?.CurPatrolPoint?.TargetPoint?.CorePointInGame;
            if (seed == null || !Finite(seed.Position) || (seed.Position - origin).sqrMagnitude > 30f * 30f)
                seed = bot.StartCorePoint;
            if (seed == null || !Finite(seed.Position) || (seed.Position - origin).sqrMagnitude > 30f * 30f)
                return false;
            var links = seed.ConnectionsAtNet;
            if (links == null || links.Count == 0)
                return false;
            int total = links.Count, limit = Math.Min(total, LowImpact ? 4 : 8);
            int first = (state.PatrolCursor & int.MaxValue) % total;
            float best = float.NegativeInfinity;
            bool found = false;
            for (int i = 0; i < limit; i++)
            {
                if (i > 0 && Stopwatch.GetElapsedTime(start).TotalMilliseconds > (LowImpact ? 0.4 : 0.7))
                    break;
                var node = links[(first + (int)((long)i * total / limit)) % total];
                _coreCandidates++;
                if (node == null || node.Id == seed.Id)
                    continue;
                var pos = node.Position;
                if (!LocalCandidate(state, now, origin, pos, preferred, friendlyTarget, groupAnchor, out float score))
                    continue;
                bool taken = false;
                foreach (var active in LocalWatches)
                    if (active.State.TrackingOwnMove && (active.State.RequestedDestination - pos).sqrMagnitude < 4f)
                    {
                        taken = true;
                        break;
                    }

                if (taken)
                    continue;
                if (score > best)
                {
                    best = score;
                    destination = pos;
                    found = true;
                }
            }

            if (found)
                _coreSelected++;
            return found;
        }
        catch (Exception ex)
        {
            _corePointSensorFailed = true;
            Warn("[AdvancedAI] Navigation graph lookup disabled for raid: " + ex.GetType().Name);
            return false;
        }
        finally
        {
            _maxCoverMs = Math.Max(_maxCoverMs, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
    }

    private static bool TryLocalDestination(BotOwner bot, BotMover mover, BotState state, double now, MoveKind kind, float preferred, Vector3? friendlyTarget, Vector3? groupAnchor)
    {
        var origin = bot.Position;
        var covers = bot.Covers;
        if (!Finite(origin))
        {
            _ambientNoDestination++;
            return false;
        }

        if ((friendlyTarget.HasValue || groupAnchor.HasValue) && HoldRecovery && TryNativeDecision(bot, out var groupHold) && groupHold == BotLogicDecision.holdPosition)
        {
            _patrolChecked++;
            _patrolGroup++;
        }

        if (!friendlyTarget.HasValue && !groupAnchor.HasValue && TryPatrolResumeTarget(bot, state, now, origin, out var resumeTarget))
        {
            if (!StartMove(bot, mover, origin, resumeTarget, state, now, kind, resumePatrol: true))
            {
                _ambientPathRejected++;
                return false;
            }

            state.PatrolOwnMove = true;
            _patrolQueued++;
            return true;
        }

        // First prefer genuine authored patrol points for peaceful exploration.
        // Fall back to local core graph, then the native cover pool if no point
        // passed the search. Never perform two movement calls in one slot.
        if (!_patrolPointSensorFailed && TryFindPatrolDestination(bot, state, now, origin, preferred, friendlyTarget, groupAnchor, out var patrolDestination))
        {
            if (!StartMove(bot, mover, origin, patrolDestination, state, now, kind))
            {
                _ambientPathRejected++;
                return false;
            }

            state.PatrolOwnMove = true;
            _patrolQueued++;
            return true;
        }

        if (TryFindCoreDestination(bot, state, now, origin, preferred, friendlyTarget, groupAnchor, out var coreDestination))
        {
            if (!StartMove(bot, mover, origin, coreDestination, state, now, kind, !AiQueueFirst))
            {
                _ambientPathRejected++;
                return false;
            }

            state.CoreOwnMove = true;
            _coreAccepted++;
            return true;
        }

        if (covers == null)
        {
            _ambientNoDestination++;
            return false;
        }

        long coverStart = Stopwatch.GetTimestamp();
        var points = covers.GetClosePoints(origin, 15f + Math.Min(2, state.LocalFailures) * 2f);
        _maxCoverMs = Math.Max(_maxCoverMs, Stopwatch.GetElapsedTime(coverStart).TotalMilliseconds);
        if (points == null || points.Count == 0)
        {
            _ambientNoDestination++;
            return false;
        }

        int total = points.Count, count = Math.Min(total, LowImpact ? 24 : 32);
        CustomNavigationPoint? best = null;
        Vector3 destination = default;
        float bestScore = float.NegativeInfinity;
        int first = state.CoverCursor++ % total;
        for (int i = 0; i < count; i++)
        {
            var point = points[(first + (int)((long)i * total / count)) % total];
            if (point == null || point.IsSpotted || !point.IsFreeById(bot.Id))
                continue;
            var pos = point.Position;
            if (!Finite(pos) || (state.HasLastVisit && (pos - state.LastVisit).sqrMagnitude < 9f) || (state.HasPreviousVisit && (pos - state.PreviousVisit).sqrMagnitude < 9f) || RecentlyRejected(state, pos, now))
                continue;
            var offset = pos - origin;
            if (Math.Abs(offset.y) > 1.8f)
                continue;
            float length = offset.magnitude;
            if (length < 3 || length > 15f + Math.Min(2, state.LocalFailures) * 2f)
                continue;
            // Prefer a distinct nearby native point; never use a player's
            // position, a map-wide target, teleportation or generated coordinates.
            float score = -Math.Abs(length - preferred);
            if (groupAnchor.HasValue && (pos - groupAnchor.Value).sqrMagnitude > 14f * 14f)
                continue;
            if (friendlyTarget.HasValue)
            {
                float oldDistance = (origin - friendlyTarget.Value).magnitude;
                float newDistance = (pos - friendlyTarget.Value).magnitude;
                if (newDistance < 5f || newDistance >= oldDistance - 1f)
                    continue;
                score += (oldDistance - newDistance) * 0.8f;
            }

            if (score > bestScore)
            {
                best = point;
                destination = pos;
                bestScore = score;
            }
        }

        if (best == null)
        {
            _ambientNoDestination++;
            return false;
        }

        if (!StartMove(bot, mover, origin, destination, state, now, kind))
        {
            _ambientPathRejected++;
            return false;
        }

        return true;
    }

    private static bool Finite(Vector3 value) => float.IsFinite(value.x) && float.IsFinite(value.y) && float.IsFinite(value.z);
    private static void OnDisposed()
    {
        if (!_frameSubscribed)
            return;
        if (_reportedBots || _errors > 0)
            Info($"Raid tactics summary: NPCs inspected: {States.Count}; " + $"defensive requests: {_defensiveOrders}; support requests: {_supportOrders}; " + $"cover attempts: {_coverAttempts}; rejected cover: {_coverRejected}; rejected paths: {_pathRejected}; " + $"accepted paths: {_groupMoves + _soloMoves}; group paths: {_groupMoves}; solo paths: {_soloMoves}; errors: {_errors}");
        if (_diagnosticsSampled)
            Info(FormattableString.Invariant($"[Performance221] samples={_frameSamples}; mean fps={(_frameSeconds > 0 ? _frameSamples / _frameSeconds : 0):0.00}; frame p95 ms={Percentile(FrameHistogram, _frameSamples, 0.95, 1):0.0}; frame p99 ms={Percentile(FrameHistogram, _frameSamples, 0.99, 1):0.0}; max frame ms={_frameMaxMs:0.00}; timed ticks={_timedTicks}; mean tick ms={(_timedTicks > 0 ? _totalTickMs / _timedTicks : 0):0.000}; tick p99 ms={Percentile(TickHistogram, _timedTicks, 0.99, 0.1):0.0}; max tick ms={_maxTickMs:0.00}; slow ticks={_slowTicks}; budget yields={_budgetYields}; downshifts={_aiDownshifts}; upshifts={_aiUpshifts}; sweep={_sweepVisits}; priority={_priorityVisits}; priority full={_priorityOverflow}; priority faults={_priorityFaults}; quiet skips={_aiPeaceSkips}; state records={_stateRecords}; peak states={_peakStates}; pruned states={_statesPruned}; pruned groups={_groupsPruned}; npc contact samples={_npcContactSamples}; player contact samples={_playerContactSamples}; unknown contact samples={_unknownContactSamples}; tactics observed={_tacticsObserved}; tactics unconfirmed={_tacticsUnconfirmed}; cover arrivals={_coverReached}; leaders elected={_leadersElected}; leader replacements={_leaderReplacements}"));
        HumanReport();
        int inspected = States.Count;
        Reset();
        Info($"Raid closed: NPCs inspected: {inspected}; persistent memory disabled=True");
    }

    public static void Reset()
    {
        var old = _world;
        _world = null;
        _disabled = true;
        if (_frameSubscribed)
        {
            _frameSubscribed = false;
            try
            {
                if (old != null)
                    old.OnLateUpdate -= FrameHandler;
            }
            catch (Exception ex)
            {
                Warn("World event detach: " + ex.GetType().Name);
            }
        }

        if (_disposeSubscribed)
        {
            _disposeSubscribed = false;
            try
            {
                GameWorld.OnDispose -= DisposeHandler;
            }
            catch (Exception ex)
            {
                Warn("Dispose event detach: " + ex.GetType().Name);
            }
        }

        HumanReset();
        AiReset();
        MiReset();
        SiReset();
        States.Clear();
        PriorityRoster.Clear();
        BotGc.Clear();
        GroupGc.Clear();
        _nextGc = 0;
        _sweepVisits = _priorityVisits = _priorityOverflow = _priorityFaults = _statesPruned = _groupsPruned = _stateRecords = _peakStates = 0;
        _diagnosticsSampled = false;
        _timedTicks = 0;
        _npcContactSamples = _playerContactSamples = _unknownContactSamples = 0;
        _diagnosticPlayerProfile = "";
        _ambientAttempts = _ambientAccepted = _ambientArrived = _ambientStalled = _ambientInterrupted = _ambientRest = _ambientBusy = _ambientExplore = _ambientObserve = 0;
        _localGoalFailed = false;
        _localNoObservedStart = _localStopped = _localExpired = _localNativeResumed = 0;
        _localBackoffs = _localLongPauses = _combatNoObservedStart = _combatStopped = _combatExpired = _positionUnavailable = 0;
        _activitySensorFailed = false;
        Array.Clear(ActivitySamples, 0, ActivitySamples.Length);
        _ambientBusyPatrol = _ambientBusyLoot = _ambientBusyExtract = _ambientBusyMedicine = _ambientUnknown = 0;
        _ambientNoDestination = _ambientPathRejected = _combatInterrupted = 0;
        _coverQueries = _coverTooClose = _coverTooFar = 0;
        _coverRangeReject = _coverGeometryReject = _coverOccupiedReject = _coverUnsafeCandidates = _coverPointsChecked = 0;
        _ticks = _budgetYields = 0;
        _maxTickMs = _totalTickMs = 0;
        _nextAmbientGoal = 0;
        _lastCombatCover = double.NegativeInfinity;
        Array.Clear(CoverShortlist, 0, CoverShortlist.Length);
        _emptyCover = _filteredCover = _unsafeCover = _stalledMoves = _arrivedMoves = _healthDefenses = _pressureDefenses = 0;
        _healthSensorFailed = _pressureSensorFailed = false;
        Groups.Clear();
        _leadersElected = _leaderReplacements = _leaderDeaths = _groupChecks = _groupSkipped = 0;
        _alliedOffers = _alliedJoined = _alliedLeft = _alliedSolo = _alliedFollowGoals = _alliedFollowArrived = 0;
        _guardedLeaders = _balancedLeaders = _mobileLeaders = _commandWindows = _leaderMoves = _subordinateMoves = 0;
        _cachedLootIdle = _nativeDecisionFallback = _nativeBusyMoves = _nativeOverrides = _nativeRouteConfirmed = _dormantPaths = 0;
        _decisionSensorFailed = _groupSensorFailed = _routeSensorFailed = false;
        _nextAllianceSearch = 0;
        _groupProbeCursor = 0;
        foreach (var r in RoleCounters)
            r.Clear();
        foreach (var q in Personalities)
            q.Clear();
        _requestSensorFailed = false;
        _directSensorFailed = _corePointSensorFailed = _subPointSensorFailed = false;
        LocalWatches.Clear();
        _localWatchCursor = 0;
        _nextLocalWatch = 0;
        CoverWaits.Clear();
        _coverWaitCursor = 0;
        _nextCoverWait = 0;
        _coverWaitFailed = false;
        Array.Clear(ArbitrationVetoes, 0, ArbitrationVetoes.Length);
        _passiveReservations = _holdReservations = _scriptedReservations = _unchangedReservations = _channelSwitches = _queuePreferred = _queueDeferred = _pathLostObservations = _coverWaitSamples = _coverWaitAdded = _coverWaitFull = _coverWaitReady = _coverWaitFaults = 0;
        _directCalls = _directAccepted = _directPartial = _directInvalid = _directStarted = _directArrived = _directInterrupted = _directStalled = _directFaults = _directDeferred = _localStarted = _localWatchSamples = _localWatchFaults = _subPointSamples = _subPointSelected = _coreQueries = _coreCandidates = _coreSelected = _coreAccepted = _coreArrived = _allyStale = _allyRoster = _allySide = _allyRange = _allyHostile = _allyUnconfirmed = _allyLeaderBusy = 0;
        _planWindows = _planSearches = _planReplaceWindows = _planMissingWindows = _planOwnWindows = _planNoContact = 0;
        _planSamePoint = _planRecentPoint = _planNoCandidate = _planHandoffCalls = _planAssigned = _planReplaced = 0;
        _planAccepted = _planStarted = _planArrived = _planRefused = _planNativeFallback = _planPendingAdopted = _planPendingLost = 0;
        _wideSearches = _extendedSearches = _nullCover = _spottedCover = _occupiedCover = _routeRetry = 0;
        _completedLootSamples = _completedLootEligible = _peaceSamples = _peaceEligible = 0;
        _patrolCandidates = _patrolQueries = _patrolQueued = _patrolArrived = _patrolFaults = 0;
        _patrolPointSensorFailed = false;
        _soloChecks = _soloQuiet = _allyProbes = _allyRejected = _groupLocalLeader = _groupLocalMember = _groupLocalRotation = _groupLocalLeaderBusy = 0;
        _reservationSamples = _reservationDecision = _reservationPoint = _reservationRequest = _reservationMoving = _reservationMover = _reservationPatrol = _reservationShooting = _reservationStabilizing = _reservationReady = _reservationNoFlag = 0;
        _ambientIdleWindows = _ambientDwell = _ambientInjuryRest = _ambientPersonalityRest = _ambientGroupWait = 0;
        _socialBusyProbes = _socialDeferred = _socialPendingCreated = _socialPendingExpired = _socialPendingJoined = _socialBlocked = 0;
        _patrolNoWay = _patrolPointAction = _patrolPointOwner = _patrolPointRange = _patrolPointRepeat = _patrolPointGroup = _patrolPointSelected = 0;
        _ownCoverSamples = _ownCoverCalls = _ownCoverAccepted = _ownCoverArrived = 0;
        _impostorSamples = _impostorStable = _impostorCalls = _impostorArrived = _moverStateBusy = 0;
        _clusterFlagSamples = _clusterQuietSamples = _clusterEligibleSamples = _clusterRequests = _clusterArrivals = 0;
        _coverMoveFailed = false;
        CoverWatches.Clear();
        _watchCursor = 0;
        _nextWatch = 0;
        _coverDecisionSamples = _coverNativeMoving = _coverIdleWindows = _coverBusy = _coverIntent = _coverCurrent = _coverAssigned = _coverTargetRejected = _coverHandoffRefused = _coverMoveCalls = _coverComplete = _coverPartial = _coverInvalid = _coverNativeInitiated = _coverStarted = _coverReached = _coverMoveExceptions = _coverInterrupted = _watchSamples = _watchLimit = _coverNoRecent = _coverWatchRemoved = _preparedCover = _preparedAdopted = _preparedAbandoned = _preparedExpired = 0;
        _coverMissingApi = _coverRequestBusy = _coverMedicineBusy = _coverShootingBusy = _coverMoverPaused = _coverMoverBlocked = _coverImpostor = _coverInCover = _coverGroupBusy = 0;
        _requestCalls = _requestRefused = _requestBusy = _requestQueued = _requestObserved = _requestDisplaced = _requestExceptions = _pathMatchesAlternative = _requestUnavailable = _requestTimeBlocked = 0;
        _realLootPoint = _realLootDecision = _realLootCluster = _realDeadBody = _cachedLootUncertain = _unknownDecision = _quietPatrol = 0;
        _groupLocal = _groupLocalArrived = _tacticsObserved = _tacticsUnconfirmed = _groupNoCandidate = _stableQuietWithoutDecision = _rangeDeferred = _groupLocalBlocked = 0;
        Array.Clear(FrameHistogram, 0, FrameHistogram.Length);
        Array.Clear(TickHistogram, 0, TickHistogram.Length);
        _lastFrame = -1;
        _frameSamples = _badFrames = _slowFrames = _verySlowFrames = _slowTicks = 0;
        _frameSeconds = _frameMaxMs = _maxCoverMs = _maxMoveMs = 0;
        _frameSensorFailed = false;
        _cursor = _errors = _defensiveOrders = _groupMoves = _soloMoves = _supportOrders = 0;
        _coverAttempts = _coverRejected = _pathRejected = 0;
        _nextTick = _started = _nextCoverQuery = 0;
        _reportedBots = _reportedNoBots = _reportedAction = false;
        _disabled = false;
    }

    private static void FirstAction(string message)
    {
        if (_reportedAction)
            return;
        _reportedAction = true;
        Info("First native action: " + message);
    }

    private static void Fault(Exception ex)
    {
        if (++_errors <= 2)
            Warn("Skipped native call: " + ex.GetType().Name + ": " + ex.Message);
        if (_errors >= MaxErrors && !_disabled)
        {
            _disabled = true;
            Warn("Tactical integration paused for this raid; original AI remains enabled.");
        }
    }

    private static void Info(string message) => _log?.LogInfo("[TacticalIntegration] " + message);
    private static void Warn(string message) => _log?.LogWarning("[TacticalIntegration] " + message);
}
