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
// Unity-thread raid lifecycle, scheduler, pruning, and state reset.
public static partial class TacticalIntegration
{

    private static void InspectBot(BotOwner bot, double now, bool lowImpact, bool priority)
    {
        if (bot == null || bot.IsDead || bot.BotState != EBotState.Active)
            return;
        int id = bot.Id;
        var role = bot.Role;
        bool ordinary = OrdinaryRole(role);
        string profileId = bot.ProfileId ?? "";
        if (!States.TryGetValue(id, out var state) || state.ProfileId != profileId || state.NativeOwnerIdentity != bot.Pointer)
        {
            bool fresh = state == null;
            if (States.Count >= MaxStates && fresh)
                return;
            if (state != null) { ClearPrunedReceiptState(state); DetachNativeLeaveWatch(id, state.ProfileId); }
            state = new BotState
            {
                ProfileId = profileId,
                NativeOwnerIdentity = bot.Pointer,
                Character = Temperament(profileId),
                RandomState = ProfileSeed(profileId),
                SoundRandomState = ProfileSeed(profileId) ^ 0x7C155A91u,
                TeamRandomState = ProfileSeed(profileId) ^ 0xB74C26F1u,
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
            if (ReleaseFeatures.ExperimentalExitDiagnostics || ReleaseFeatures.ExperimentalPopulation) ObservePopulation(bot, state, now);
            if (JourneysEnabled) SampleJourney(bot, state, now);
            bool pending = state.TrackingOwnMove || state.PreparedCover || state.TacticPending || state.AiPendingObjective != NativeObjective.None;
            var contact = memory.GoalEnemy;
            bool soundPriority = false;
            if (ReleaseFeatures.ExperimentalActionAudio)
            {
                CheckGameSound(bot, state, now);
                SampleOwnAudioActions(bot, state, now);
                soundPriority = ConsumeSoundPriority(state, now);
            }
            bool high = WorldBudget.IsPriority(contact != null, memory.IsUnderFire, pending) || soundPriority;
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
                if (!States.TryGetValue(id, out var state) || !ReferenceEquals(state, item.State) || item.Bot == null
                    || item.Bot.IsDead || item.Bot.BotState != EBotState.Active || item.Bot.ProfileId != state.ProfileId)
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
                ForgetNativeSearchOwner(state);
                ClearPrunedReceiptState(state);
                DetachNativeLeaveWatch(id, state.ProfileId);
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
            if (!_disabled && Adaptive && CoverRecovery && now >= _nextWatch
                && Stopwatch.GetElapsedTime(tickStart).TotalMilliseconds < (lowImpact ? 0.75 : 1.5))
            {
                _nextWatch = now + (lowImpact ? 0.7 : 0.25);
                WatchOneCoverMove(now);
            }

            if (!_disabled && Adaptive && now >= _nextLocalWatch && Stopwatch.GetElapsedTime(tickStart).TotalMilliseconds < (lowImpact ? 0.65 : 1.35))
            {
                _nextLocalWatch = now + (lowImpact ? 0.7 : 0.5);
                WatchOneLocalMove(now);
            }

            if (!_disabled && Adaptive && CoverRecovery && !_coverWaitFailed && now >= _nextCoverWait
                && Stopwatch.GetElapsedTime(tickStart).TotalMilliseconds < (lowImpact ? 0.65 : 1.35))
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
            if (ReleaseFeatures.ExperimentalPopulation && !_disabled && Stopwatch.GetElapsedTime(tickStart).TotalMilliseconds < (lowImpact ? 0.5 : 1.0))
                TickPopulation(now);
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
    private static void OnDisposed()
    {
        if (!_frameSubscribed)
            return;
        int inspected = States.Count;
        try
        {
        if (_reportedBots || _errors > 0)
            Info($"Raid tactics summary: NPCs inspected: {States.Count}; " + $"defensive requests: {_defensiveOrders}; support requests: {_supportOrders}; " + $"cover attempts: {_coverAttempts}; rejected cover: {_coverRejected}; rejected paths: {_pathRejected}; " + $"accepted paths: {_groupMoves + _soloMoves}; group paths: {_groupMoves}; solo paths: {_soloMoves}; errors: {_errors}");
        if (_diagnosticsSampled)
            Info(FormattableString.Invariant($"[Performance221] samples={_frameSamples}; mean fps={(_frameSeconds > 0 ? _frameSamples / _frameSeconds : 0):0.00}; frame p95 ms={Percentile(FrameHistogram, _frameSamples, 0.95, 1):0.0}; frame p99 ms={Percentile(FrameHistogram, _frameSamples, 0.99, 1):0.0}; max frame ms={_frameMaxMs:0.00}; timed ticks={_timedTicks}; mean tick ms={(_timedTicks > 0 ? _totalTickMs / _timedTicks : 0):0.000}; tick p99 ms={Percentile(TickHistogram, _timedTicks, 0.99, 0.1):0.0}; max tick ms={_maxTickMs:0.00}; slow ticks={_slowTicks}; budget yields={_budgetYields}; downshifts={_aiDownshifts}; upshifts={_aiUpshifts}; sweep={_sweepVisits}; priority={_priorityVisits}; priority full={_priorityOverflow}; priority faults={_priorityFaults}; quiet skips={_aiPeaceSkips}; state records={_stateRecords}; peak states={_peakStates}; pruned states={_statesPruned}; pruned groups={_groupsPruned}; npc contact samples={_npcContactSamples}; player contact samples={_playerContactSamples}; unknown contact samples={_unknownContactSamples}; tactics observed={_tacticsObserved}; tactics unconfirmed={_tacticsUnconfirmed}; cover arrivals={_coverReached}; leaders elected={_leadersElected}; leader replacements={_leaderReplacements}"));
        HumanReport();
        if (PerformanceDiagnostics)
        {
            Info($"[Scope13] exit diagnostics={ReleaseFeatures.ExperimentalExitDiagnostics}; population={ReleaseFeatures.ExperimentalPopulation}; action audio={ReleaseFeatures.ExperimentalActionAudio}; independent POI={ReleaseFeatures.ExperimentalIndependentPoi}; loot evidence opt-in={_journeysEnabled?.Value == true}; loot evidence active={JourneysEnabled}; loot evidence fault={_journeyFault}; individual peers enabled={IndividualPeerSelection}");
            ReportNativePace();
        }
        if (ReleaseFeatures.ExperimentalActionAudio) ReportGameSound();
        if (ReleaseFeatures.ExperimentalJourneys && _journeysEnabled?.Value == true) ReportJourneys();
        }
        catch (Exception ex) { Warn("Raid report interrupted: " + ex.GetType().Name); }
        finally { Reset(); }
        Info($"Raid closed: NPCs inspected: {inspected}; persistent memory disabled=True");
    }

    public static void Reset()
    {
        var old = _world;
        _world = null;
        _disabled = true;
        int leaveWatchesBefore = NativeLeaveWatches.Count;
        DetachAllNativeLeaveWatches();
        ReportNativeLeaveCleanup(leaveWatchesBefore);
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

        ResetJourneys();
        HumanReset();
        ResetNativePace();
        ResetGameSound();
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
        _ticks = _budgetYields = 0;
        _maxTickMs = _totalTickMs = 0;
        _nextAmbientGoal = 0;
        _lastCombatCover = double.NegativeInfinity;
        Array.Clear(CoverShortlist, 0, CoverShortlist.Length);
        _stalledMoves = _arrivedMoves = _healthDefenses = _pressureDefenses = 0;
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
        _planHandoffCalls = _planAssigned = _planReplaced = 0;
        _planAccepted = _planStarted = _planArrived = _planRefused = _planPendingAdopted = _planPendingLost = 0;
        _routeRetry = 0;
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
        _coverDecisionSamples = _coverNativeMoving = _coverIdleWindows = _coverBusy = _coverIntent = _coverCurrent = _coverAssigned = _coverTargetRejected = _coverHandoffRefused = _coverMoveCalls = _coverComplete = _coverPartial = _coverInvalid = _coverNativeInitiated = _coverStarted = _coverReached = _coverMoveExceptions = _coverInterrupted = _watchSamples = _watchLimit = _coverWatchRemoved = _preparedCover = _preparedAdopted = _preparedAbandoned = _preparedExpired = 0;
        _coverMissingApi = _coverRequestBusy = _coverMedicineBusy = _coverShootingBusy = _coverMoverPaused = _coverMoverBlocked = _coverImpostor = _coverInCover = _coverGroupBusy = 0;
        _requestCalls = _requestRefused = _requestBusy = _requestQueued = _requestObserved = _requestDisplaced = _requestExceptions = _requestUnavailable = _requestTimeBlocked = 0;
        _realLootPoint = _realLootDecision = _realLootCluster = _realDeadBody = _cachedLootUncertain = _unknownDecision = _quietPatrol = 0;
        _groupLocal = _groupLocalArrived = _tacticsObserved = _tacticsUnconfirmed = _groupNoCandidate = _stableQuietWithoutDecision = _groupLocalBlocked = 0;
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
}
