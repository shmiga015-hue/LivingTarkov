#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using EFT;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace LivingTarkov.Core;

// Native search preference is a separate adapter, not an idle movement task.
// The original search runs once with its own reservation, path and pickup rules.
public static partial class TacticalIntegration
{
    private readonly record struct SearchOwner(BotOwner Bot, BotState State);
    private static readonly Dictionary<IntPtr, SearchOwner> SearchOwners = new();
    private static bool _supplementalSearch, _nativeSearchFault;
    private static double _nextNativePreference;
    private static int _preferredSkipped, _preferredNoCache, _preferredDifferentCache;
    private static int _preferredLaterCache, _preferredArrivals, _preferredExpired, _preferredSuperseded;
    private static int _searchGroupLeader, _searchGroupBlocked, _searchGroupReady, _searchGroupRedirected;
    private static int _searchAssignedQueries, _searchAssignedPreferences, _searchCompletedReservations;
    private static int _searchAtPoint, _searchCached, _searchClusterActive, _searchClusterUnfinished;
    private static int _searchExplicit, _searchGroup, _searchNotLocal, _searchActiveLoot,
        _searchActiveExit, _searchUnavailable, _searchReady;
    private static int _nativeSimpleCalls, _nativePositionCalls, _nativeUnknownOwner,
        _nativeBusySearch, _nativeSearchBudget, _nativeNoPreference, _nativeRedirected,
        _nativePreferredPointObserved, _nativeWantsExitSamples, _journeyExitQualified;

    private static void RememberNativeSearchOwner(BotOwner bot, BotState state, PatrolLootPointsData loot)
    {
        if (SearchOwners.Count >= 512 && !SearchOwners.ContainsKey(loot.Pointer))
            return;
        if (state.NativeLootPointer != loot.Pointer)
            ForgetNativeSearchOwner(state);
        state.NativeLootPointer = loot.Pointer;
        SearchOwners[loot.Pointer] = new SearchOwner(bot, state);
    }

    private static void ForgetNativeSearchOwner(BotState state)
    {
        if (state.NativeLootPointer != IntPtr.Zero &&
            SearchOwners.TryGetValue(state.NativeLootPointer, out var owner) &&
            ReferenceEquals(owner.State, state))
            SearchOwners.Remove(state.NativeLootPointer);
        state.NativeLootPointer = IntPtr.Zero;
        if (state.PreferredPointKey >= 0) _preferredSuperseded++;
        state.PreferredPointKey = -1;
    }

    internal static void ObserveSimpleNativeSearch()
    {
        if (JourneysEnabled && LegacyLootPreferenceEnabled && !_supplementalSearch &&
            Environment.CurrentManagedThreadId == _populationThread)
            _nativeSimpleCalls++;
    }

    internal static int PreferNativeSearch(PatrolLootPointsData loot, ref Vector3 origin, ref float maxFarSDist)
    {
        if (!JourneysEnabled || !LegacyLootPreferenceEnabled || _nativeSearchFault || _supplementalSearch || _world == null ||
            Environment.CurrentManagedThreadId != _populationThread)
            return -1;

        _nativePositionCalls++;
        double now = Now;
        if (now < _nextNativePreference)
        {
            _nativeSearchBudget++;
            return -1;
        }

        try
        {
            if (!SearchOwners.TryGetValue(loot.Pointer, out var owner) ||
                now - owner.State.LastSeen > 30 ||
                !States.TryGetValue(owner.Bot.Id, out var current) || !ReferenceEquals(current, owner.State) ||
                owner.Bot.IsDead || owner.Bot.ProfileId != current.ProfileId)
            {
                _nativeUnknownOwner++;
                return -1;
            }

            var bot = owner.Bot;
            var state = owner.State;
            if (now < state.NextNativeLootPreference)
            {
                _nativeSearchBudget++;
                return -1;
            }

            // Cheap early throttling also applies to declined opportunities.
            state.NextNativeLootPreference = now + 3;
            _nextNativePreference = now + .15;

            // Only bias an ordinary native search originating at this NPC.
            // Never hijack a cached location, active group task or
            // an explicit distant search point. The original always continues.
            if (!CanPreferNativeSearch(bot, state, loot, origin, now, out var groupState, out int assignedCluster))
            {
                _nativeBusySearch++;
                return -1;
            }

            _searchReady++;
            state.NextNativeLootPreference = now + 22;
            _nextNativePreference = now + (LowImpact ? 4 : 2);
            if (!float.IsFinite(maxFarSDist) || maxFarSDist < 16 ||
                !TrySelectLivePoi(bot, state, origin, Math.Min(8, MathF.Sqrt(maxFarSDist) * .5f),
                    out var preferred, out int pointKey, assignedCluster) ||
                !JourneyPolicy.TryNarrowSearch(maxFarSDist, (preferred - origin).magnitude, out float narrowed))
            {
                _nativeNoPreference++;
                return -1;
            }

            // Keep the new radius inside the caller's original search sphere.
            // Defer only after the native result confirms the call was not skipped.
            if (state.PreferredPointKey >= 0) _preferredSuperseded++;
            state.PreferredPointKey = pointKey;
            state.PreferredPointExpires = now + 45;
            state.PreferredCacheObserved = false;
            origin = preferred;
            maxFarSDist = narrowed;
            _nativeRedirected++;
            if (assignedCluster >= 0) _searchAssignedPreferences++;
            if (groupState != null)
            {
                groupState.NextJourneyPreference = now + 22;
                _searchGroupRedirected++;
            }
            return pointKey;
        }
        catch (Exception ex)
        {
            _nativeSearchFault = true;
            Warn("Native loot preference disabled this raid: " + ex.GetType().Name);
            return -1;
        }
    }

    private static bool CanPreferNativeSearch(BotOwner bot, BotState state, PatrolLootPointsData loot,
        Vector3 origin, double now, out GroupState? groupState, out int assignedCluster)
    {
        groupState = null;
        assignedCluster = -1;
        if (!Finite(origin) || !Finite(bot.Position) || (origin - bot.Position).sqrMagnitude > 4)
        {
            _searchExplicit++;
            return false;
        }
        var group = bot.BotsGroup;
        if (group == null || group.MembersCount < 1 || group.MembersCount > MaxNativeGroupMembers ||
            state.AlliedGroupId >= 0)
        {
            _searchGroup++;
            return false;
        }
        if (!OrdinaryRole(bot.Role) || bot.BotsController?.BotGame?.TryCast<LocalGame>() == null)
        {
            _searchNotLocal++;
            return false;
        }

        if (group.MembersCount > 1 && !TryJourneyGroupLeader(bot, group, now, out groupState))
        {
            _searchGroup++;
            return false;
        }
        if (loot.IsAtLootPoint) { _searchAtPoint++; _searchActiveLoot++; return false; }
        if (loot.CachedLootPoint != null) { _searchCached++; _searchActiveLoot++; return false; }
        var cluster = loot.TargetLootCluster;
        bool activeCluster = loot.ClusterLootingNow();
        if (activeCluster || cluster != null)
        {
            if (HasCompletedReservation(bot, loot, state, now))
                _searchCompletedReservations++;
            else if (cluster != null && !cluster.Looted && cluster.ClusterId >= 0 &&
                cluster.ReservedForGroup != null && cluster.ReservedForGroup.Id == group.Id &&
                group.MembersCount == 1 && CanPreferNextAssignedPoint(bot))
            {
                // This is already a native search for a point. Do not start a
                // new assignment or cancel the native cluster.
                assignedCluster = cluster.ClusterId;
                _searchAssignedQueries++;
            }
            else
            {
                if (activeCluster) _searchClusterActive++;
                else _searchClusterUnfinished++;
                _searchActiveLoot++;
                return false;
            }
        }
        if (bot.PatrollingData?.ExfiltrationData?.CachedExfiltrationPoint != null)
        {
            _searchActiveExit++;
            return false;
        }
        var memory = bot.Memory;
        if (memory == null || memory.GoalEnemy != null || memory.IsUnderFire || memory.IsHit(10f) ||
            bot.Medecine == null || bot.Medecine.Using || state.Wounded || state.TrackingOwnMove)
        {
            _searchUnavailable++;
            return false;
        }
        if (groupState != null)
        {
            if (!GroupCanStartNewLoot(group, bot))
            {
                _searchGroupBlocked++;
                _searchGroup++;
                return false;
            }
            _searchGroupReady++;
        }
        return true;
    }

    private static bool HasCompletedReservation(BotOwner bot, PatrolLootPointsData loot, BotState state, double now)
    {
        var cluster = loot.TargetLootCluster;
        if (cluster == null || cluster.ClusterId != state.ClusterId ||
            !JourneyPolicy.CompletedReservation(true, cluster.Looted, loot.CachedLootPoint != null,
                loot.IsAtLootPoint, state.ClusterEligible && state.ClusterCompletedSnapshot,
                now - state.ClusterQuietSince, now - state.ClusterQuietLast))
            return false;

        // The periodic proof must still describe the live situation.
        // A new path, new cluster epoch or changed position invalidates it.
        var mover = bot.Mover;
        var requests = bot.BotRequestController;
        return mover != null && requests != null && !mover.IsMoving &&
            !mover.HasPathAndNoComplete && !mover.Blocked && !mover.Pause &&
            mover.CurrentState == global::EBotMoverState.Default &&
            requests.CurRequest == null && !requests.HaveActivatedRequests() &&
            TryNativeDecision(bot, out var decision) && PeaceDecision(decision) &&
            Math.Abs(mover.LastPathSetTime - state.ClusterQuietStamp) <= .001 &&
            Math.Abs(loot.BeginLootClusterTime - state.ClusterBegin) <= .001 &&
            Finite(bot.Position) && (bot.Position - state.ClusterQuietPosition).sqrMagnitude <= .25f;
    }

    private static bool CanPreferNextAssignedPoint(BotOwner bot)
    {
        // Existing assignment only, not during an active inventory action,
        // movement, queued task or an unrecognized brain decision.
        var mover = bot.Mover;
        var request = bot.BotRequestController;
        return mover != null && !mover.IsMoving && !mover.HasPathAndNoComplete &&
            !mover.Blocked && !mover.Pause && request != null &&
            request.CurRequest == null && !request.HaveActivatedRequests() &&
            (bot.DeadBodyWork == null || !bot.DeadBodyWork.ShallUse) &&
            TryNativeDecision(bot, out var decision) &&
            (PeaceDecision(decision) || decision == BotLogicDecision.goToLootPointNode);
    }

    private static bool TryJourneyGroupLeader(BotOwner bot, BotsGroup group, double now, out GroupState? roster)
    {
        roster = null;
        if (!GroupLeadership || _groupSensorFailed || !Groups.TryGetValue(group.Id, out var current) ||
            !current.RosterValid || now - current.LastRoster > 20 || current.RosterCount != group.MembersCount ||
            now < current.NextJourneyPreference)
            return false;

        var nativeLeader = group.BossGroup?.Boss;
        bool nativeKnown = nativeLeader != null;
        bool nativeMatches = nativeKnown && nativeLeader!.Id == bot.Id && !nativeLeader.IsDead &&
            nativeLeader.ProfileId == bot.ProfileId;
        bool advisoryMatches = current.LeaderId == bot.Id && current.LeaderProfile == bot.ProfileId;
        if (!JourneyPolicy.CanLeadJourney(group.MembersCount, bot.IsFollower(), nativeKnown,
                nativeMatches, current.RosterValid, advisoryMatches))
            return false;

        _searchGroupLeader++;
        roster = current;
        return true;
    }

    private static bool GroupCanStartNewLoot(BotsGroup group, BotOwner leader)
    {
        // Do not divert a team whose members are already assigned a loot/exit
        // task. Read at most the existing capped roster; no new assignments.
        long start = Stopwatch.GetTimestamp();
        int count = group.MembersCount;
        if (count < 2 || count > MaxNativeGroupMembers || group.AnyBodyShootImmediately)
            return false;
        for (int i = 0; i < count; i++)
        {
            if (i > 0 && Stopwatch.GetElapsedTime(start).TotalMilliseconds > .9)
                return false;
            var member = group.Member(i);
            if (member == null || member.IsDead || !OrdinaryRole(member.Role))
                return false;
            if (member.Id == leader.Id) continue;
            var memory = member.Memory;
            var loot = member.PatrollingData?.LootData;
            if (memory == null || memory.GoalEnemy != null || memory.IsUnderFire || loot == null ||
                loot.IsAtLootPoint || loot.CachedLootPoint != null || loot.ClusterLootingNow() ||
                (loot.TargetLootCluster != null && !loot.TargetLootCluster.Looted) ||
                member.PatrollingData?.ExfiltrationData?.CachedExfiltrationPoint != null)
                return false;
        }
        return true;
    }

    internal static void ObservePreferredSearchResult(PatrolLootPointsData loot, int pointKey)
    {
        if (pointKey < 0 || _nativeSearchFault)
            return;
        try
        {
            if (!SearchOwners.TryGetValue(loot.Pointer, out var owner) ||
                owner.State.PreferredPointKey != pointKey)
                return;
            var state = owner.State;
            var cached = loot.CachedLootPoint;
            int actual = cached != null && JourneyPolicy.TryPointKey(cached.Id, out int key) ? key : -1;
            switch (SearchEvidence.Classify(loot.LastLootSearchSkipped, pointKey, actual))
            {
                case NativeLootOutcome.Skipped:
                    _preferredSkipped++;
                    // A native throttled call should not consume a full
                    // preference retry. Keep all global budget limits intact.
                    state.NextNativeLootPreference = Now + 3;
                    state.PreferredPointKey = -1;
                    return;
                case NativeLootOutcome.NoCache:
                    _preferredNoCache++;
                    break;
                case NativeLootOutcome.DifferentCache:
                    _preferredDifferentCache++;
                    break;
                case NativeLootOutcome.PreferredCache:
                    _nativePreferredPointObserved++;
                    _liveCachedMatches++;
                    state.PreferredCacheObserved = true;
                    break;
            }
            state.Journey.DeferPreference(pointKey, Now);
        }
        catch { _nativeSearchFault = true; }
    }

    private static void ObservePreferredPointProgress(PatrolLootPointsData loot, BotState state, double now)
    {
        if (state.PreferredPointKey < 0 || _nativeSearchFault || now < state.NextPreferredPointSample)
            return;
        state.NextPreferredPointSample = now + 1;
        if (!SearchEvidence.WithinWindow(now, state.PreferredPointExpires))
        {
            _preferredExpired++;
            state.PreferredPointKey = -1;
            return;
        }
        try
        {
            var cached = loot.CachedLootPoint;
            if (cached == null || !JourneyPolicy.TryPointKey(cached.Id, out int key) ||
                key != state.PreferredPointKey)
                return;
            if (!state.PreferredCacheObserved)
            {
                _preferredLaterCache++;
                state.PreferredCacheObserved = true;
            }
            if (loot.IsAtLootPoint)
            {
                _preferredArrivals++;
                state.PreferredPointKey = -1;
            }
        }
        catch { _nativeSearchFault = true; }
    }

    private static void ReportNativeSearches()
    {
        Info($"[NativeLoot250P17] simple calls={_nativeSimpleCalls}; positioned calls={_nativePositionCalls}; owner unavailable={_nativeUnknownOwner}; busy or explicit search={_nativeBusySearch}; budget skips={_nativeSearchBudget}; no preference={_nativeNoPreference}; adjusted queries={_nativeRedirected}; preferred point observed={_nativePreferredPointObserved}; native wants exit samples={_nativeWantsExitSamples}; optional exit qualified={_journeyExitQualified}; fault={_nativeSearchFault}");
        Info($"[NativeLootGates250P17] explicit origin={_searchExplicit}; group={_searchGroup}; unsupported role or context={_searchNotLocal}; active loot={_searchActiveLoot}; active exit={_searchActiveExit}; unavailable={_searchUnavailable}; ready={_searchReady}");
        Info($"[GroupLoot250P17] leader admissions={_searchGroupLeader}; other member busy or unknown={_searchGroupBlocked}; group searches ready={_searchGroupReady}; group adjusted queries={_searchGroupRedirected}");
        Info($"[LootBusy250P17] at point={_searchAtPoint}; cached point={_searchCached}; active cluster={_searchClusterActive}; unfinished cluster={_searchClusterUnfinished}");
        Info($"[LootPhases250P17] completed reservations={_searchCompletedReservations}; next assigned point searches={_searchAssignedQueries}; assigned preferences={_searchAssignedPreferences}");
        Info($"[LootOutcome250P17] skipped adjusted calls={_preferredSkipped}; no immediate cache={_preferredNoCache}; different immediate cache={_preferredDifferentCache}; later preferred cache observations={_preferredLaterCache}; preferred arrivals={_preferredArrivals}; expired observations={_preferredExpired}; superseded={_preferredSuperseded}");
        ReportLiveLootGrid();
    }

    private static void ResetNativeSearches()
    {
        SearchOwners.Clear();
        ResetLiveLootGrid();
        _nativeSearchFault = _supplementalSearch = false;
        _nextNativePreference = 0;
        _preferredSkipped = _preferredNoCache = _preferredDifferentCache = 0;
        _preferredLaterCache = _preferredArrivals = _preferredExpired = _preferredSuperseded = 0;
        _searchGroupLeader = _searchGroupBlocked = _searchGroupReady = _searchGroupRedirected = 0;
        _searchAssignedQueries = _searchAssignedPreferences = _searchCompletedReservations = 0;
        _searchAtPoint = _searchCached = _searchClusterActive = _searchClusterUnfinished = 0;
        _searchExplicit = _searchGroup = _searchNotLocal = _searchActiveLoot =
            _searchActiveExit = _searchUnavailable = _searchReady = 0;
        _nativeSimpleCalls = _nativePositionCalls = _nativeUnknownOwner =
            _nativeBusySearch = _nativeSearchBudget = _nativeNoPreference = _nativeRedirected =
            _nativePreferredPointObserved = _nativeWantsExitSamples = _journeyExitQualified = 0;
    }
}
