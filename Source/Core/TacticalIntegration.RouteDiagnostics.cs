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
// Optional route diagnostics and bounded observation samples.
public static partial class TacticalIntegration
{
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
            if (bot == null || state == null || bot.IsDead || bot.BotState != EBotState.Active
                || !States.TryGetValue(bot.Id, out var current) || !ReferenceEquals(current, state)
                || bot.ProfileId != state.ProfileId)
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
}
