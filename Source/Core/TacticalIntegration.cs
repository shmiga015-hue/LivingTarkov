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
// Shared bounded raid state, feature flags, and plugin entry points. Field initialization order is retained for compatibility.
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

    private static int _leadersElected;
    private static int _leaderReplacements;
    private static int _leaderDeaths;
    private static int _groupChecks;
    private static int _groupSkipped;
    private static int _alliedOffers;
    private static int _alliedJoined;
    private static int _alliedLeft;
    private static int _alliedSolo;
    private static int _alliedFollowGoals;
    private static int _alliedFollowArrived;
    private static int _guardedLeaders;
    private static int _balancedLeaders;
    private static int _mobileLeaders;
    private static int _commandWindows;
    private static int _leaderMoves;
    private static int _subordinateMoves;
    private static int _cachedLootIdle;
    private static int _nativeDecisionFallback;
    private static int _nativeBusyMoves;
    private static int _nativeOverrides;
    private static int _nativeRouteConfirmed;
    private static int _dormantPaths;
    private static double _nextAllianceSearch;
    private static bool _requestSensorFailed;
    private static bool DirectNavigation => false;

    private static bool _directSensorFailed;
    private static bool _corePointSensorFailed;
    private static bool _subPointSensorFailed;
    private static int _directCalls;
    private static int _directAccepted;
    private static int _directPartial;
    private static int _directInvalid;
    private static int _directStarted;
    private static int _directArrived;
    private static int _directInterrupted;
    private static int _directStalled;
    private static int _directFaults;
    private static int _directDeferred;
    private static int _localStarted;
    private static int _localWatchSamples;
    private static int _localWatchFaults;
    private static int _subPointSamples;
    private static int _subPointSelected;
    private static int _coreQueries;
    private static int _coreCandidates;
    private static int _coreSelected;
    private static int _coreAccepted;
    private static int _coreArrived;
    private static int _allyStale;
    private static int _allyRoster;
    private static int _allySide;
    private static int _allyRange;
    private static int _allyHostile;
    private static int _allyUnconfirmed;
    private static int _allyLeaderBusy;
    private const int MaxLocalWatches = 4;
    private static readonly List<(BotOwner Bot, BotState State)> LocalWatches = new(MaxLocalWatches);
    private static int _localWatchCursor;
    private static double _nextLocalWatch;

    private static readonly int[] ArbitrationVetoes = new int[11];
    private static int _passiveReservations;
    private static int _holdReservations;
    private static int _scriptedReservations;
    private static int _unchangedReservations;
    private static int _channelSwitches;
    private static int _queuePreferred;
    private static int _queueDeferred;
    private static int _pathLostObservations;
    private static int _coverWaitSamples;
    private static int _coverWaitAdded;
    private static int _coverWaitFull;
    private static int _coverWaitReady;
    private static int _coverWaitFaults;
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

    private static int _planHandoffCalls;
    private static int _planAssigned;
    private static int _planReplaced;
    private static int _planAccepted;
    private static int _planStarted;
    private static int _planArrived;
    private static int _planRefused;
    private static int _planPendingAdopted;
    private static int _planPendingLost;

    // Counters retain the distinction between requested, actual and completed motion.
    private static int _ownCoverSamples;
    private static int _ownCoverCalls;
    private static int _ownCoverAccepted;
    private static int _ownCoverArrived;
    private static int _impostorSamples;
    private static int _impostorStable;
    private static int _impostorCalls;
    private static int _impostorArrived;
    private static int _moverStateBusy;
    private static int _clusterFlagSamples;
    private static int _clusterQuietSamples;
    private static int _clusterEligibleSamples;
    private static int _clusterRequests;
    private static int _clusterArrivals;
    private const double ClusterQuietSeconds = 24;
    // Separate bounded search and quiet-task evidence, with no background workers.
    private static int _routeRetry;
    private static int _completedLootSamples;
    private static int _completedLootEligible;
    private static int _peaceSamples;
    private static int _peaceEligible;
    private static int _patrolCandidates;
    private static int _patrolQueries;
    private static int _patrolQueued;
    private static int _patrolArrived;
    private static int _patrolFaults;
    private static int _soloChecks;
    private static int _soloQuiet;
    private static int _allyProbes;
    private static int _allyRejected;
    private static int _groupLocalLeader;
    private static int _groupLocalMember;
    private static int _groupLocalRotation;
    private static int _groupLocalLeaderBusy;
    private static bool _patrolPointSensorFailed;
    private static int _reservationSamples;
    private static int _reservationDecision;
    private static int _reservationPoint;
    private static int _reservationRequest;
    private static int _reservationMoving;
    private static int _reservationMover;
    private static int _reservationPatrol;
    private static int _reservationShooting;
    private static int _reservationStabilizing;
    private static int _reservationReady;
    private static int _reservationNoFlag;
    private static int _ambientIdleWindows;
    private static int _ambientDwell;
    private static int _ambientInjuryRest;
    private static int _ambientPersonalityRest;
    private static int _ambientGroupWait;
    private static int _socialBusyProbes;
    private static int _socialDeferred;
    private static int _socialPendingCreated;
    private static int _socialPendingExpired;
    private static int _socialPendingJoined;
    private static int _socialBlocked;
    private static int _patrolNoWay;
    private static int _patrolPointAction;
    private static int _patrolPointOwner;
    private static int _patrolPointRange;
    private static int _patrolPointRepeat;
    private static int _patrolPointGroup;
    private static int _patrolPointSelected;
    private const int MaxCoverWatches = 8;
    private static readonly List<(BotOwner Bot, BotState State)> CoverWatches = new(MaxCoverWatches);
    private static int _watchCursor;
    private static double _nextWatch;
    private static int _coverDecisionSamples;
    private static int _coverNativeMoving;
    private static int _coverIdleWindows;
    private static int _coverBusy;
    private static int _coverIntent;
    private static int _coverCurrent;
    private static int _coverAssigned;
    private static int _coverTargetRejected;
    private static int _coverHandoffRefused;
    private static int _coverMoveCalls;
    private static int _coverComplete;
    private static int _coverPartial;
    private static int _coverInvalid;
    private static int _coverNativeInitiated;
    private static int _coverStarted;
    private static int _coverReached;
    private static int _coverMoveExceptions;
    private static int _coverInterrupted;
    private static int _watchSamples;
    private static int _watchLimit;
    private static int _coverWatchRemoved;
    private static int _preparedCover;
    private static int _preparedAdopted;
    private static int _preparedAbandoned;
    private static int _preparedExpired;
    private static int _coverMissingApi;
    private static int _coverRequestBusy;
    private static int _coverMedicineBusy;
    private static int _coverShootingBusy;
    private static int _coverMoverPaused;
    private static int _coverMoverBlocked;
    private static int _coverImpostor;
    private static int _coverInCover;
    private static int _coverGroupBusy;
    // Native delegate is created lazily, once, and contains no per-NPC reference.
    private static Il2CppSystem.Action? _requestNoop;
    private static readonly Action RequestNoop = () =>
    {
    };
    private static int _requestCalls;
    private static int _requestRefused;
    private static int _requestBusy;
    private static int _requestQueued;
    private static int _requestUnavailable;
    private static int _requestTimeBlocked;
    private static int _requestObserved;
    private static int _requestDisplaced;
    private static int _requestExceptions;
    private static int _realLootPoint;
    private static int _realLootDecision;
    private static int _realLootCluster;
    private static int _realDeadBody;
    private static int _cachedLootUncertain;
    private static int _unknownDecision;
    private static int _quietPatrol;
    private static int _groupLocal;
    private static int _groupLocalArrived;
    private static int _tacticsObserved;
    private static int _tacticsUnconfirmed;
    private static int _groupNoCandidate;
    private static int _stableQuietWithoutDecision;
    private static int _groupLocalBlocked;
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

    private static int _groupProbeCursor;
    private static bool _decisionSensorFailed;
    private static bool _groupSensorFailed;
    private static bool _routeSensorFailed;
    private static readonly RoleMetrics[] RoleCounters =
    {
        new(),
        new(),
        new()
    };
    // Fixed-size histograms, no allocation in the frame callback.
    private static readonly int[] FrameHistogram = new int[201];
    private static readonly int[] TickHistogram = new int[101]; // 0.1 ms bins
    private static int _lastFrame = -1, _frameSamples, _badFrames, _slowFrames, _verySlowFrames, _slowTicks;
    private static double _frameSeconds;
    private static double _frameMaxMs;
    private static double _maxCoverMs;
    private static double _maxMoveMs;
    private static bool _frameSensorFailed;
    private static readonly string[] RoleNames =
    {
        "Scav",
        "USEC",
        "BEAR"
    };
    private const int CoverShortlistSize = 5;
    private const double AmbientGlobalInterval = 10;

    private static ConfigEntry<ProcessingBudget>? _processingBudget;
    private static ConfigEntry<int>? _targetFps;
    private static ConfigEntry<bool>? _performanceDiagnostics, _priorityScheduling;
    private static bool PerformanceDiagnostics => _performanceDiagnostics?.Value ?? false;
    private static bool PriorityScheduling => _priorityScheduling?.Value ?? true;

    private static readonly BoundedRoster<(BotOwner Bot, BotState State)> PriorityRoster = new(64);
    private static readonly Queue<int> BotGc = new(MaxStates), GroupGc = new(MaxStates);
    private static double _nextGc;
    private static int _sweepVisits;
    private static int _priorityVisits;
    private static int _priorityOverflow;
    private static int _priorityFaults;
    private static int _statesPruned;
    private static int _groupsPruned;
    private static int _stateRecords;
    private static int _peakStates;
    private static bool _diagnosticsSampled;
    private static int _npcContactSamples;
    private static int _playerContactSamples;
    private static int _unknownContactSamples;
    private static string _diagnosticPlayerProfile = "";

    private static double ActivityPaceFactor => 1.0;

    private static readonly int[] ActivitySamples = new int[11];
    private static bool _activitySensorFailed;
    private static int _ambientBusyPatrol;
    private static int _ambientBusyLoot;
    private static int _ambientBusyExtract;
    private static int _ambientBusyMedicine;
    private static int _ambientUnknown;
    private static int _ambientNoDestination;
    private static int _ambientPathRejected;
    private static int _combatInterrupted;
    private static bool IdleGoals => HumanGoals || HumanObjectives;
    private static bool LowImpact => _processingBudget?.Value == ProcessingBudget.LowImpact || (AiGovernor && Adaptive && _aiThrottled);

    private static double _nextAmbientGoal;
    private static double _lastCombatCover;
    private static int _ambientAttempts;
    private static int _ambientAccepted;
    private static int _ambientArrived;
    private static int _ambientStalled;
    private static int _ambientInterrupted;
    private static int _ambientRest;
    private static int _ambientBusy;
    private static int _ambientExplore;
    private static int _ambientObserve;
    private static bool _localGoalFailed;
    private static int _localNoObservedStart;
    private static int _localStopped;
    private static int _localExpired;
    private static int _localNativeResumed;
    private static int _localBackoffs;
    private static int _localLongPauses;
    private static int _combatNoObservedStart;
    private static int _combatStopped;
    private static int _combatExpired;
    private static int _positionUnavailable;
    private static int _budgetYields;
    private static int _ticks;
    private static int _timedTicks;
    private static double _maxTickMs;
    private static double _totalTickMs;
    private static readonly CoverCandidate[] CoverShortlist = new CoverCandidate[CoverShortlistSize];
    private static readonly Traits[] TemperamentTraits =
    {
        new(10, 18, 42, 5), // cautious
        new(8, 14, 32, 9), // pragmatic
        new(7, 12, 28, 11), // short-tempered
        new(6, 10, 26, 13) // confident
    };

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

    private static readonly List<MiRoute> MiRoutes = new(MiMaxRoutes);
    private static int _miSkipped;
    private static int _miFaults;
    private static int _miSamples;
    private static int _miDeferred;
    private static bool _miEverEnabled;

    // Spawn Inspector 1.0: optional population census, not a spawn controller.
    // One bounded incremental sweep on the existing Unity tick, after movement diagnostics.
    private static bool SiEnabled => false;

    private const int SiMaxSamples = 144, SiMaxAttempts = 180, SiMaxPlayers = 128, SiMaxProfiles = 512;
    private const double SiInterval = 10, SiTimeout = 15;
    private static readonly List<SiSample> SiSamples = new(SiMaxSamples);
    private static readonly HashSet<int> SiIds = new();
    private static readonly HashSet<string> SiCurrent = new(StringComparer.Ordinal);
    private static readonly HashSet<string> SiPrevious = new(StringComparer.Ordinal);
    private static readonly HashSet<string> SiEver = new(StringComparer.Ordinal);
    private static bool _siRunning;
    private static bool _siEverEnabled;
    private static bool _siProfilesCapped;
    private static double _siNext;
    private static double _siStarted;
    private static double _siTotalMs;
    private static double _siMaxMs;
    private static int _siIndex;
    private static int _siCount;
    private static int _siAttempts;
    private static int _siDiscarded;
    private static int _siFaults;
    private static int _siDeferred;
    private static int _siHumans;
    private static int _siNulls;
    private static int _siAi;
    private static int _siUnresolved;
    private static int _siDead;
    private static int _siInactive;
    private static int _siActive;
    private static int _siScav;
    private static int _siUsec;
    private static int _siBear;
    private static int _siOther;
    private static int _siMissingProfile;
    private static int _siPeakAi;
    private static int _siPeakActive;

    // Autonomous Intelligence: deterministic, raid-local policy. The native
    // AI still owns damage, targeting, weapons, loot, extraction and movement.
    private static ConfigEntry<bool>? _aiPersonaEnabled, _aiFairEnabled, _aiBudgetEnabled;
    private static bool AiPersona => _aiPersonaEnabled?.Value ?? true;
    private static bool AiFair => _aiFairEnabled?.Value ?? true;
    private static bool AiGovernor => _aiBudgetEnabled?.Value ?? true;
    private static bool AiQueueFirst => HumanGoals;
    private static bool AiNativeObjectives => ReleaseFeatures.SupplementalObjectives && HumanObjectives;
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
    private static bool _aiThrottled;
    private static bool _aiObjectiveFailed;
    private static double _aiWindowSeconds;
    private static double _aiThrottleSeconds;
    private static double _aiNextObjective;
    private static double _aiMaxObjectiveMs;
    private static int _aiWindowFrames;
    private static int _aiBadWindows;
    private static int _aiGoodWindows;
    private static int _aiDownshifts;
    private static int _aiUpshifts;
    private static int _aiBudgetWindows;
    private static int _aiPeaceSkips;
    private static int _aiQueueCalls;
    private static int _aiDirectTrials;
    private static int _aiQueueStalls;
    private static int _aiDirectFallbacks;
    private static int _aiFairDeferred;
    private static int _aiSurvivalProtect;
    private static int _aiRestHealth;
    private static int _aiRestVariety;
    private static int _aiLootSearch;
    private static int _aiLootCached;
    private static int _aiLootAdopted;
    private static int _aiExitSearch;
    private static int _aiExitCached;
    private static int _aiExitAdopted;
    private static int _aiObjectiveFaults;
    private static int _aiObjectiveExpired;

    // 2.1: only after the normal peaceful task, group, health and idle checks.
    private static bool _holdFault;
    private static bool HoldRecovery => false;

    private static int _holdEligible;
    private static int _holdPatrolCalls;
    private static int _holdPatrolPaths;
    private static int _holdPatrolStarts;
    private static int _holdPatrolArrivals;
    private static int _holdQueueCalls;
    private static int _holdReplans;
    private static int _holdChanged;
    private static int _holdNoStart;
    private static int _holdFaults;
    private static int _holdSkipped;
    private static int _holdNoTarget;
    private static int _holdQueueStarted;
    private static int _holdQueueArrived;

    private static bool Native22 => false;

    private static int _deferFollower;
    private static int _patrolChecked;
    private static int _patrolCooldown;
    private static int _patrolActivity;
    private static int _patrolGroup;
    private static int _patrolMissing;
    private static int _patrolScript;
    private static int _patrolOwner;
    private static int _patrolRange;
    private static int _patrolFloor;
    private static int _patrolRepeat;
    private static int _patrolConflict;
    private static int _patrolChosen;
    private static int _tooNear;
    private static int _tooFar;
    private static int _floorDiff;
    private static int _extraPoints;

    private static ConfigEntry<bool>? _adaptiveEnabled;
    private static bool Adaptive => _adaptiveEnabled?.Value ?? true;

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
    private static int _stalledMoves;
    private static int _arrivedMoves;
    private static int _healthDefenses;
    private static int _pressureDefenses;
    private static bool _healthSensorFailed;
    private static bool _pressureSensorFailed;
    private static double Now => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;

    public static void Initialize(ManualLogSource logger)
    {
        _log = logger;
        Info("Local raid AI active.");
        Info("Persistent NPC memory disabled; raid-local tactical state only.");
        Info("[AutonomousAI] Living Tarkov 2.6.0 Scope 1.3 Astra cleanup candidate (exit and action-audio experiments retired).");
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
            BeginJourneys();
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
}
