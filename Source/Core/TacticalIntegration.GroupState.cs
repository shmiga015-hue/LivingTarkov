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
// Existing in-game group observation and association bookkeeping.
public static partial class TacticalIntegration
{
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
                g.NextJourneyPreference = now + 3;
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
                if (now >= state.AllianceUntil || !Groups.TryGetValue(state.AlliedGroupId, out var existing)
                    || !existing.RosterValid || now - existing.LastRoster > 20)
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
            if (bot.Memory == null || bot.Memory.GoalEnemy != null || bot.Memory.IsUnderFire || bot.Mover == null
                || bot.Medecine == null || bot.Medecine.Using || bot.ShootData == null || bot.ShootData.Shooting
                || bot.Memory.IsHit(10f))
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
                    if (checkedCount >= MaxGroupCandidates || visited >= MaxGroupCandidates * 2 || (visited > 0
                        && Stopwatch.GetElapsedTime(probeStart).TotalMilliseconds >= 0.6))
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
}
