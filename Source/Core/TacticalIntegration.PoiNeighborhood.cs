#nullable enable
using System;
using System.Diagnostics;
using EFT;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace LivingTarkov.Core;

public static partial class TacticalIntegration
{
    private static readonly (int X, int Z)[] NeighborOffsets =
    {
        (-1, 0), (1, 0), (0, -1), (0, 1),
        (-1, -1), (1, -1), (-1, 1), (1, 1)
    };

    private static int _approachQueryCount, _approachVoxels, _approachNeighborVoxels, _approachPointsRead;
    private static int _approachBadPoint, _approachWrongCluster, _approachRange, _approachReservationUnknown;
    private static int _approachEmpty, _approachOccupied, _approachRepeat, _approachPolicyDeclined;
    private static int _approachCandidates, _approachSelected, _approachBudgetYield;
    private static int _assignedQueries, _assignedLists, _assignedListUnavailable, _assignedPointsRead;
    private static int _assignedInvalid, _assignedCompleted, _assignedUninitialized, _assignedMissing, _assignedCountMismatch;
    private static int _approachGroupLeader, _approachGroupMemberBusy, _approachGroupAccepted;

    // Read a verified local cluster only. The actual ID must match, even
    // when a list index happens to equal the ID. Never claim a reservation.
    private static bool IsApproachPointUnreserved(BotOwner bot, AILootPoint point)
    {
        if (point.ClusterId < 0) return true;
        var clusters = bot.BotsController?.CoversData?.Patrols?.LootPointClusters;
        if (clusters == null) return false;
        int id = point.ClusterId;
        var cluster = id < clusters.Count ? clusters[id] : null;
        if (cluster == null || cluster.ClusterId != id) return false;
        var reserved = cluster.ReservedForGroup;
        return !cluster.Looted && (reserved == null || reserved.Pointer == bot.BotsGroup?.Pointer);
    }

    private static bool TrySelectApproachPoi(BotOwner bot, BotState state, Vector3 origin,
        int assignedCluster, AILootPointsCluster? assigned, bool grouped, out Vector3 destination, out int key)
    {
        destination = default;
        key = -1;
        _approachQueryCount++;
        if (!Finite(origin)) return false;
        int pointBudget = LowImpact ? 16 : 24;
        var traits = GetJourneyTraits(state);
        long started = Stopwatch.GetTimestamp();
        double best = double.NegativeInfinity;

        // A live unfinished assignment already exposes its own authored
        // point collection. Search this list instead of unrelated cells.
        // Never mutate it or use a different assignment as a fallback.
        if (assignedCluster >= 0)
        {
            _assignedQueries++;
            if (assigned == null || assigned.ClusterId != assignedCluster)
            {
                _assignedInvalid++;
                return false;
            }
            if (assigned.Looted)
            {
                _assignedCompleted++;
                return false;
            }
            var points = assigned._lootPoints;
            bool initialized = assigned.Inited;
            int actual = points?.Count ?? 0;
            int declared = initialized && points != null ? assigned.PointsCount : 0;
            if (points != null && JourneyPolicy.CanReadAssignedPoints(
                assignedCluster, assigned.ClusterId, initialized, assigned.Looted, declared, actual))
            {
                _assignedLists++;
                int cursor = state.JourneyPoiCursor;
                int count = Math.Min(pointBudget, actual);
                for (int i = 0; i < count; i++)
                {
                    if (ApproachBudgetExpired(started))
                    {
                        _approachBudgetYield++;
                        break;
                    }
                    int indexInCluster = JourneyPolicy.RotatingPointIndex(cursor, i, actual);
                    state.JourneyPoiCursor++;
                    pointBudget--;
                    _assignedPointsRead++;
                    _approachPointsRead++;
                    ConsiderApproachPoint(bot, state, origin, assignedCluster, grouped, traits,
                        points[indexInCluster], ref best, ref destination, ref key);
                }
            }
            else
            {
                _assignedListUnavailable++;
                if (!initialized) _assignedUninitialized++;
                else if (points == null || actual == 0) _assignedMissing++;
                else _assignedCountMismatch++;
            }
            if (key < 0)
                ConsiderIndexedAssignedPoints(bot, state, origin, assignedCluster, grouped, traits,
                    started, ref pointBudget, ref best, ref destination, ref key);
            if (key < 0 && pointBudget > 0)
                ConsiderAssignedCenter(bot, state, origin, assigned, grouped, traits, started,
                    ref pointBudget, ref best, ref destination, ref key);
            if (key < 0) return false;
            _approachSelected++;
            return true;
        }

        var covers = bot.BotsController?.CoversData;
        if (covers == null) return false;
        // With no unfinished assignment, use bounded native neighbor cells.
        var index = covers.GetIndexes(origin);
        int startNeighbor = state.ApproachVoxelCursor;
        state.ApproachVoxelCursor = (startNeighbor + 4) % NeighborOffsets.Length;
        for (int slot = 0; slot < (LowImpact ? 3 : 5) && pointBudget > 0; slot++)
        {
            if (ApproachBudgetExpired(started))
            {
                _approachBudgetYield++;
                break;
            }
            var (dx, dz) = slot == 0 ? (0, 0) : NeighborOffsets[(startNeighbor + slot - 1) % NeighborOffsets.Length];
            // Use the advertised native safe lookup. Negative/boundary
            // indexes are not probed, even if an adjacent cell is absent.
            int x = index.x + dx, z = index.z + dz;
            if (slot != 0 && (x < 0 || index.y < 0 || z < 0 ||
                x >= covers.MaxX || index.y >= covers.MaxY || z >= covers.MaxZ))
                continue;
            var voxel = slot == 0 ? GetLiveLootVoxel(bot, origin) : covers.GetVoxelSafeByIndexes(x, index.y, z);
            if (voxel == null) continue;
            _approachVoxels++;
            if (slot != 0) _approachNeighborVoxels++;
            var points = voxel.LootPoints;
            if (points == null || points.Count <= 0) continue;
            int total = points.Count;
            int cursor = state.JourneyPoiCursor & int.MaxValue;
            int count = Math.Min(6, total);
            for (int i = 0; i < count && pointBudget > 0; i++)
            {
                if (ApproachBudgetExpired(started))
                {
                    _approachBudgetYield++;
                    pointBudget = 0;
                    break;
                }
                pointBudget--;
                _approachPointsRead++;
                state.JourneyPoiCursor++;
                ConsiderApproachPoint(bot, state, origin, assignedCluster, grouped, traits,
                    points[(cursor % total + (int)((long)i * total / count)) % total],
                    ref best, ref destination, ref key);
            }
        }
        if (key < 0) return false;
        _approachSelected++;
        return true;
    }

    private static bool ApproachBudgetExpired(long started) =>
        Stopwatch.GetElapsedTime(started).TotalMilliseconds > (LowImpact ? .65 : 1.15);

    private static void ConsiderApproachPoint(BotOwner bot, BotState state, Vector3 origin,
        int assignedCluster, bool grouped, JourneyTraits traits, AILootPoint? point,
        ref double best, ref Vector3 destination, ref int key)
    {
        if (point == null || !JourneyPolicy.TryPointKey(point.Id, out int candidateKey) || !Finite(point.Position))
        {
            _approachBadPoint++;
            return;
        }
        if (assignedCluster >= 0 && !JourneyPolicy.CanPreferAssignedPoint(assignedCluster, point.ClusterId))
        {
            _approachWrongCluster++;
            return;
        }
        var pos = point.Position;
        float distance = (pos - origin).magnitude;
        if (!JourneyPolicy.IsApproachPoint(distance, pos.y - origin.y, grouped))
        {
            _approachRange++;
            return;
        }
        if (assignedCluster < 0 && !IsApproachPointUnreserved(bot, point))
        {
            _approachReservationUnknown++;
            return;
        }
        var loose = point.SpawnedItem;
        if (loose == null && point.LootableContainer == null)
        {
            _approachEmpty++;
            return;
        }
        if (!point.IsFree(bot.Id))
        {
            _approachOccupied++;
            return;
        }
        if (RecentlyRejected(state, pos, Now) || state.Journey.IsDeferred(candidateKey, Now) ||
            (state.HasLastVisit && (pos - state.LastVisit).sqrMagnitude < 9f) ||
            (state.HasPreviousVisit && (pos - state.PreviousVisit).sqrMagnitude < 9f))
        {
            _approachRepeat++;
            return;
        }

        _approachCandidates++;
        float value = .4f;
        if (loose != null)
        {
            double price = BotLootingData.GetLootPrice(loose);
            if (double.IsFinite(price) && price >= 0)
                value = (float)(price / (price + 50000));
        }
        bool seen = state.Journey.PointObserved(candidateKey);
        bool familiar = point.ClusterId >= 0 && state.Journey.Visited(point.ClusterId);
        _poiConsidered++;
        switch (JourneyPolicy.ClassifyPoint(traits, value, distance, seen, familiar, assignedCluster >= 0))
        {
            case PoiChoice.Avoid: _poiAvoided++; _approachPolicyDeclined++; return;
            case PoiChoice.Bypass: _poiBypasses++; _approachPolicyDeclined++; return;
        }
        _poiVisits++;
        double score = JourneyPolicy.PointScore(traits, value, distance, seen, familiar, assignedCluster >= 0);
        if (score <= best) return;
        best = score;
        destination = pos;
        key = candidateKey;
    }

    private static bool TryApproachGroupLeader(BotOwner bot, BotsGroup group, double now, out GroupState? roster)
    {
        roster = null;
        if (!GroupLeadership || _groupSensorFailed || group.MembersCount < 2 ||
            group.MembersCount > MaxNativeGroupMembers || !Groups.TryGetValue(group.Id, out var current) ||
            !current.RosterValid || current.RosterCount != group.MembersCount ||
            now < current.LastRoster || now - current.LastRoster > 20 || now < current.NextLocalMove ||
            now < current.NextJourneyPreference || group.AnyBodyShootImmediately || group.CurrentEnemies == null ||
            group.CurrentEnemies.ActiveEnemies > 0)
            return false;
        if (current.LocalMoverId >= 0 && States.TryGetValue(current.LocalMoverId, out var moving) && moving.TrackingOwnMove)
            return false;
        var native = group.BossGroup?.Boss;
        bool nativeKnown = native != null;
        bool nativeMatches = nativeKnown && !native!.IsDead && native.Id == bot.Id && native.ProfileId == bot.ProfileId;
        bool advisory = current.LeaderId == bot.Id && current.LeaderProfile == bot.ProfileId;
        if (!JourneyPolicy.CanLeadJourney(group.MembersCount, bot.IsFollower(), nativeKnown, nativeMatches,
            current.RosterValid, advisory)) return false;

        _approachGroupLeader++;
        roster = current;
        return true;
    }

    // Only the leader receives a request; other members keep their native
    // formation and assignments. All live members must be close and free of
    // active tasks, with no different unfinished loot reservation.
    private static bool ApproachGroupIsFree(BotOwner leader, BotsGroup group, int assignedCluster,
        Vector3 target, double now)
    {
        int count = group.MembersCount;
        if (count < 2 || count > MaxNativeGroupMembers || group.AnyBodyShootImmediately ||
            !Finite(target)) return false;
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < count; i++)
        {
            if (Stopwatch.GetElapsedTime(start).TotalMilliseconds > .8) return false;
            var member = group.Member(i)?.TryCast<BotOwner>();
            if (member == null || member.IsDead || !OrdinaryRole(member.Role) ||
                member.BotState != EBotState.Active) return false;
            if (member.Id == leader.Id) continue;
            var mem = member.Memory;
            var patrol = member.PatrollingData;
            var loot = patrol?.LootData;
            var mover = member.Mover;
            var request = member.BotRequestController;
            if (!Finite(member.Position) || !JourneyPolicy.GroupApproachDistance(
                (member.Position - leader.Position).sqrMagnitude, (member.Position - target).sqrMagnitude) ||
                (States.TryGetValue(member.Id, out var tracked) && tracked.TrackingOwnMove) ||
                mem == null || mem.GoalEnemy != null || mem.IsUnderFire || mem.IsHit(10f) ||
                member.Medecine == null || member.Medecine.Using || member.ShootData == null || member.ShootData.Shooting ||
                mover == null || mover.IsMoving || mover.HasPathAndNoComplete || mover.Pause || mover.Blocked ||
                mover.CurrentState != global::EBotMoverState.Default ||
                request == null || request.CurRequest != null || request.HaveActivatedRequests() ||
                patrol == null || patrol.ExfiltrationData == null || patrol.ExfiltrationData.CachedExfiltrationPoint != null ||
                member.Exfiltration == null || member.Exfiltration.WannaLeave() ||
                patrol.CurPatrolPoint?.ActionData != null || patrol.CurPatrolPoint?.TargetPoint?.ActionData != null ||
                loot == null || loot.IsAtLootPoint || loot.CachedLootPoint != null ||
                (member.DeadBodyWork != null && member.DeadBodyWork.ShallUse) ||
                !TryNativeDecision(member, out var decision) || !QuietDecision(decision))
                return false;

            var cluster = loot.TargetLootCluster;
            bool reserved = loot.ClusterLootingNow() || (cluster != null && !cluster.Looted);
            if (reserved)
            {
                // A shared native assignment isn't a reason to interrupt
                // the member. Require the exact same cluster and recent proof
                // of inactivity for any unfinished shared reservation.
                if (cluster == null || cluster.ClusterId != assignedCluster || assignedCluster < 0 ||
                    !States.TryGetValue(member.Id, out var state) || state.ProfileId != member.ProfileId ||
                    state.TrackingOwnMove || !state.ClusterEligible ||
                    !SearchEvidence.HasQuietApproachWindow(state.ClusterQuietSince, state.ClusterQuietLast, now))
                    return false;
            }
        }
        return true;
    }

    private static void ResetPoiNeighborhood()
    {
        _approachQueryCount = _approachVoxels = _approachNeighborVoxels = _approachPointsRead = 0;
        _approachBadPoint = _approachWrongCluster = _approachRange = _approachReservationUnknown = 0;
        _approachEmpty = _approachOccupied = _approachRepeat = _approachPolicyDeclined = 0;
        _approachCandidates = _approachSelected = _approachBudgetYield = 0;
        _assignedQueries = _assignedLists = _assignedListUnavailable = _assignedPointsRead = 0;
        _assignedInvalid = _assignedCompleted = _assignedUninitialized = _assignedMissing = _assignedCountMismatch = 0;
        ResetAssignedPoiIndex();
        _approachGroupLeader = _approachGroupMemberBusy = _approachGroupAccepted = 0;
    }

    private static void ReportPoiNeighborhood()
    {
        ReportAssignedPoiIndex();
        Info($"[AssignedPoi250P17] queries={_assignedQueries}; verified lists={_assignedLists}; unavailable lists={_assignedListUnavailable}; invalid assignment={_assignedInvalid}; completed={_assignedCompleted}; uninitialized={_assignedUninitialized}; missing or empty={_assignedMissing}; count mismatch={_assignedCountMismatch}; assigned points read={_assignedPointsRead}");
        Info($"[PoiNeighborhood250P17] queries={_approachQueryCount}; voxels={_approachVoxels}; neighbor voxels={_approachNeighborVoxels}; points read={_approachPointsRead}; invalid point={_approachBadPoint}; different assignment={_approachWrongCluster}; range or floor={_approachRange}; reservation unknown or occupied={_approachReservationUnknown}; no available item or container={_approachEmpty}; point locked={_approachOccupied}; repeat or deferred={_approachRepeat}; eligible={_approachCandidates}; personality declined={_approachPolicyDeclined}; selected={_approachSelected}; budget yields={_approachBudgetYield}");
        Info($"[PoiGroup250P17] verified leaders={_approachGroupLeader}; other member busy or unknown={_approachGroupMemberBusy}; accepted leader routes={_approachGroupAccepted}");
    }
}
