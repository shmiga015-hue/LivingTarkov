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
// Raid-local state records and existing game-adapter policy types.
public static partial class TacticalIntegration
{

    private enum SquadStyle
    {
        Guarded,
        Balanced,
        Mobile
    }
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
    private readonly record struct CoverAnchor(int Id, Vector3 Position);
    private enum CoverPlanResult
    {
        NoCandidate,
        Attempted,
        Accepted
    }
    private sealed class PersonalityMetrics
    {
        public int Seen;
        public int Rest;
        public int Explore;
        public int Observe;
        public int Regroup;
        public int Protect;
        public int Ambush;
        public int Reposition;
        public int Arrived;
        public int Adapted;
        public int RefusedGroup;
        public void Clear() => Seen = Rest = Explore = Observe = Regroup = Protect = Ambush = Reposition = Arrived = Adapted = RefusedGroup = 0;
    }
    private sealed class RoleMetrics
    {
        public int Seen;
        public int Attempts;
        public int Accepted;
        public int Arrived;
        public int Failed;
        public int Override;
        public int Defense;
        public int Local;
        public int LocalArrived;
        public int LocalFailed;
        public int Group;
        public void Clear() => Seen = Attempts = Accepted = Arrived = Failed = Override = Defense = Local = LocalArrived = LocalFailed = Group = 0;
    }
    public enum ProcessingBudget
    {
        Balanced,
        LowImpact
    }
    public enum LocalActivityPace
    {
        Relaxed,
        Normal,
        Active
    }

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
    private readonly record struct CoverCandidate(CustomNavigationPoint Point, Vector3 Position, float Score);
    private enum MoveKind
    {
        None,
        Combat,
        Explore,
        Observe
    }

    private readonly record struct Traits(double ThinkDelay, double IdleDelay, double RestDelay, float PreferredStep);
    private sealed class MiRoute
    {
        public int Id;
        public int Channel;
        public int Result;
        public int End;
        public int NextSample;
        public BotOwner? Bot;
        public BotState? State;
        public Vector3 Origin, Destination;
        public double Start, Issued, InitialStamp = double.NaN, ClusterBegin = double.NaN;
        public int ClusterId = -1;
        public bool ClusterFlag;
        public bool ClusterComplete;
        public bool ClusterKnown;
        public readonly List<string> Samples = new(9);
    }
    private readonly record struct SiSample(int Seconds, int DurationMs, int Slots, int Humans, int Nulls, int Ai, int Unresolved, int Dead, int Inactive, int Active, int Scav, int Usec, int Bear, int Other, int MissingProfile, int NewProfiles, int AbsentSincePrevious, int PresentAgain);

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
    private sealed class AiPersonaCounts
    {
        public int Seen;
        public int Rest;
        public int Explore;
        public int Observe;
        public int Regroup;
        public int Defend;
        public int Arrived;
        public int Solo;
        public void Clear() => Seen = Rest = Explore = Observe = Regroup = Defend = Arrived = Solo = 0;
    }

    private sealed class BotState
    {
        public HumanState Human;
        public double LastGameNoiseAt, SoundUntil;
        public VirtualReceipt[]? VirtualReceipts;
        public int VirtualReceiptCursor;
        public Vector3 LastGameNoisePosition;
        public SoundAttention SoundAttention;
        public int LastSoundProbe;
        public ConsumedCueWindow? RealCueHistory, VirtualCueHistory;
        public bool SoundCueVirtual;
        public bool SoundPending;
        public string LastNoiseSource = "", SoundSource = "", RequestedTacticEnemy = "";
        public bool LastNoiseFromNpc, SoundFromNpc, SoundChoicePending;
        public double SoundChoiceExpires, SoundOutcomeUntil, NextSoundChoice;
        public string SoundOutcomeSource = "";
        public bool SoundOutcomeAttack, SoundOutcomeMove, SoundOutcomeSprint;
        public uint SoundRandomState;
        public double NextActionSample, NextOwnedActionAudioSample;
        public bool ActionSampleKnown, LastOwnMedical, LastOwnReload;
        public double GroupDisruptionUntil;
        public uint TeamRandomState;
        public double PaceEpisodeAt, NextPaceRequest, PaceWatchUntil;
        public bool PaceAttempted;
        public int PaceGateMask;
        private JourneyMemory? _journey;
        public JourneyMemory Journey => _journey ??= new JourneyMemory();
        public HashSet<string>? JourneyInventory;
        private HashSet<string>? _journeySeenIds;
        public HashSet<string> JourneySeenIds => _journeySeenIds ??= new HashSet<string>(StringComparer.Ordinal);
        public double JourneyNextSample, JourneyLootSeenAt = double.NegativeInfinity;
        public float JourneyFullness;
        public int JourneyPoiCursor, ApproachVoxelCursor;
        public double ExitIntentUntil, NextIntentGeometry, LastCompleteInventory, LastFullness;
        public IntPtr NativeOwnerIdentity, LastNativeExitPoint, LastNativeLeaveNotificationIdentity, LastNativeLeaveNotificationOwner;
        public double LastNativeLeaveNotification;
        public bool JourneyEvidenceOverflow;
        public int MoveGeneration, ReachedMoveGeneration;
        public IntPtr ObservedMoveRequest;
        public int LastIntentExitIndex = -1;
        public double LastPhysicalApproachArrival;
        public GraphApproachPlan? GraphApproach;
        public int PoiApproachKey = -1, PoiAwaitNativeKey = -1;
        public double NextPoiApproach, PoiAwaitNativeUntil;
        public int JourneyIntervalLocation = -1;
        public bool JourneyIntervalAmbiguous;
        public double NextNativeLootPreference;
        public int PreferredPointKey = -1;
        public double PreferredPointExpires, NextPreferredPointSample;
        public bool PreferredCacheObserved;
        public double NextExitAvailabilitySample;
        public IntPtr NativeLootPointer;
        public double LastNativeExitArea = double.NegativeInfinity;
        public double NextExitAreaSample;
        public double NextHuman;
        public Archetype AiArchetype;
        public NativeObjective AiPendingObjective;
        public double AiNextObjective;
        public double AiObjectiveUntil;
        public double AiDirectTrialUntil;
        public double AiNextPeaceTick;
        public int AiRestStreak;
        public double NextHoldReview;
        public double NextHoldPatrol;
        public bool HoldRoute;
        public bool HoldPatrol;
        public bool HoldChanged;
        public string ProfileId = "";
        public string EnemyId = "";
        public double LastVisible = double.NegativeInfinity;
        public double NextDecision;
        public Vector3 RejectedDestination;
        public double RejectedUntil;
        public Vector3 PreviousRejectedDestination;
        public double PreviousRejectedUntil;
        public double NextActivity;
        public double LastSeen;
        public double QuietFallbackSince;
        public double QuietFallbackLast;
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
        public double TacticObserveAfter;
        public double TacticObserveUntil;
        public bool RequestObserved;
        public bool GroupLocal;
        public bool DirectAmbientMove;
        public bool LocalStarted;
        public bool CoreOwnMove;
        public int AllianceMisses;
        public double PreferQueueUntil;
        public double IssuedClusterBegin;
        public bool IssuedClusterFlag;
        public int IssuedClusterId = -1;
        public bool IssuedClusterCompleted;
        public double PathLostSince;
        public double CoverProbeUntil;
        public double NextCoverProbe;
        public bool NativeCoverMove;
        public bool CoverStarted;
        public double CoverIdleSince;
        public double CoverIdleLast;
        public double NextCoverRecovery;
        public double NextCoverIntent;
        public Vector3 CoverIdlePosition;
        public double CoverIdleStamp;
        public BotLogicDecision CoverIdleDecision;
        public bool CoverIdleImpostor;
        public bool OwnCoverMove;
        public bool ImpostorCoverMove;
        public double ClusterQuietSince;
        public double ClusterQuietLast;
        public double ClusterQuietStamp;
        public double ClusterBegin;
        public int ClusterId;
        public Vector3 ClusterQuietPosition;
        public BotLogicDecision ClusterQuietDecision;
        public bool ClusterEligible;
        public bool ClusterOwnMove;
        public bool PreparedCover;
        public bool PreparedIndependent;
        public bool PlannedCoverMove;
        public Vector3 LastCombatCover;
        public double LastCombatCoverUntil;
        public Vector3 PreparedDestination, PreparedOrigin;
        public double PreparedUntil;
        public int PreparedId;
        public float CoverInitialDistance;
        public int CoverTargetId;
        public int RoleIndex;
        public int ExitProbeCursor;
        public int AlliedGroupId = -1;
        public double NextAlliance;
        public double AllianceUntil;
        public double NextAllianceValidation;
        public int PendingAlliedGroupId = -1;
        public double PendingAllianceUntil;
        public double RouteStamp;
        public double RouteMismatchSince;
        public double MoveIssued;
        public bool RouteMatched;
        public double BestDistance;
        public double DormantSince;
        public double DormantStamp;
        public Vector3 DormantPosition;
        public bool DormantPath;
        public bool FollowGoal;
        public MoveKind MovePurpose;
        public double NextGoal;
        public double QuietProbeSampleAt;
        public bool QuietProbeSampled;
        public bool QuietProbeIdle;
        public double QuietSince;
        public int CoverCursor;
        public int CoverSearchTier;
        public int PatrolCursor;
        public double PeaceQuietSince;
        public double PeaceQuietLast;
        public double PeaceQuietStamp;
        public Vector3 PeaceQuietPosition;
        public BotLogicDecision PeaceQuietDecision;
        public bool ClusterCompletedSnapshot;
        public bool PatrolOwnMove;
        public bool ClusterMoveCompleted;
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
        public double NextRoster;
        public double LastRoster;
        public double LastSeen;
        public bool RosterValid;
        public int RosterCount, PreferredMoverId = -1;
        public bool CommandPending;
        public double CommandUntil;
        public string CommandEnemy = "";
        public double NextHumanSpeech;
        public double NextJourneyPreference;
        public double NextLocalMove;
        public int LocalMoverId = -1;
    }
}
