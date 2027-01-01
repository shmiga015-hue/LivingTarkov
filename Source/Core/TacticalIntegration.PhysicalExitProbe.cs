#nullable enable
using System;
using System.Diagnostics;
using EFT;
using EFT.Interactive;
using UnityEngine;
using UnityEngine.AI;

namespace LivingTarkov.Core;

// A physical player exit and an AI patrol exit are different entities.
// This private test measures feasibility, without assigning routes,
// altering eligibility, starting extraction or removing any NPC.
public static partial class TacticalIntegration
{
    private const int PhysicalProbeLimit = 24;
    private static double _nextPhysicalProbe;
    private static int _physicalProbeAttempts, _physicalProbeMissingProfile, _physicalProbeNoEligible;
    private static int _physicalProbeEligible, _physicalProbeBlocked, _physicalProbeNoCollider;
    private static int _physicalProbeTooFar, _physicalProbePathAttempts, _physicalProbeNoProjection;
    private static int _physicalProbeComplete, _physicalProbePartial, _physicalProbeInvalid;
    private static int _physicalProbePolicyReady, _physicalProbeBudgetSkips;
    private static double _physicalProbeMaxMs;
    private static bool _physicalProbeFault, _physicalProbeSlow;
    private static void ProbePhysicalExit(BotOwner bot, BotState state, double now)
    {
        if (!PerformanceDiagnostics || _physicalProbeFault || _physicalProbeSlow ||
            !SearchEvidence.CanProbeExit(now, _nextPhysicalProbe, _physicalProbeAttempts, PhysicalProbeLimit))
            return;

        _nextPhysicalProbe = now + (LowImpact ? 50 : 30);
        _physicalProbeAttempts++;
        long started = Stopwatch.GetTimestamp();
        try
        {
            var profile = bot.Profile;
            var controller = _world?.ExfiltrationController;
            if (profile == null || controller == null || string.IsNullOrEmpty(profile.Info?.EntryPoint))
            {
                _physicalProbeMissingProfile++;
                return;
            }

            // Ask the game's profile-based eligibility query; never invent
            // an entry point or claim a scav/secret exit on the bot's behalf.
            var eligible = controller.EligiblePoints(profile);
            if (eligible == null || eligible.Length == 0)
            {
                _physicalProbeNoEligible++;
                return;
            }
            if (eligible.Length > 32)
            {
                _physicalProbeBudgetSkips++;
                return;
            }

            _physicalProbeEligible += eligible.Length;
            if (SuggestJourneyExit(bot, state, now, true)) _physicalProbePolicyReady++;
            var origin = bot.Position;
            if (!Finite(origin)) return;

            Collider? collider = null;
            Vector3 center = default;
            float best = 250f * 250f;
            for (int i = 0; i < eligible.Length; i++)
            {
                if (Stopwatch.GetElapsedTime(started).TotalMilliseconds > 1)
                {
                    _physicalProbeBudgetSkips++;
                    return;
                }
                var exit = eligible[i];
                if (exit == null || exit.Settings == null ||
                    exit.Status != EExfiltrationStatus.RegularMode || exit.HasRequirements)
                {
                    _physicalProbeBlocked++;
                    continue;
                }

                // Restrict geometry to the genuine trigger, not a nearby
                // unrelated object. Never operate the trigger.
                var candidate = exit._collider;
                if (candidate == null || !candidate.enabled)
                {
                    _physicalProbeNoCollider++;
                    continue;
                }
                var position = candidate.bounds.center;
                if (!Finite(position)) continue;
                float distance = (position - origin).sqrMagnitude;
                if (distance >= best)
                {
                    _physicalProbeTooFar++;
                    continue;
                }
                collider = candidate;
                center = position;
                best = distance;
            }
            if (collider == null) return;
            if (Stopwatch.GetElapsedTime(started).TotalMilliseconds > 1)
            {
                _physicalProbeBudgetSkips++;
                return;
            }

            // One query per global period (24 maximum attempts per raid).
            // A projected target must remain in the physical trigger volume.
            // A complete Unity path is geometric evidence, not proof the
            // bot's native behavior or extraction authorization will use it.
            if (!NavMesh.SamplePosition(origin, out var from, 1.5f, -1) ||
                !NavMesh.SamplePosition(center, out var to, 3f, -1) ||
                !Finite(from.position) || !Finite(to.position) ||
                (collider.ClosestPoint(to.position) - to.position).sqrMagnitude > .01f)
            {
                _physicalProbeNoProjection++;
                return;
            }
            if (Stopwatch.GetElapsedTime(started).TotalMilliseconds > 2)
            {
                _physicalProbeBudgetSkips++;
                return;
            }

            _physicalProbePathAttempts++;
            var path = new NavMeshPath();
            bool found = NavMesh.CalculatePath(from.position, to.position, -1, path);
            if (!found || path.status == NavMeshPathStatus.PathInvalid) _physicalProbeInvalid++;
            else if (path.status == NavMeshPathStatus.PathComplete) _physicalProbeComplete++;
            else _physicalProbePartial++;
        }
        catch (Exception ex)
        {
            _physicalProbeFault = true;
            Warn("Physical exit probe disabled this raid: " + ex.GetType().Name);
        }
        finally
        {
            double elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            _physicalProbeMaxMs = Math.Max(_physicalProbeMaxMs, elapsed);
            // Unity calls are synchronous; never repeat an expensive probe.
            if (elapsed > 4) _physicalProbeSlow = true;
        }
    }

    private static void ResetPhysicalExitProbe()
    {
        _nextPhysicalProbe = _physicalProbeMaxMs = 0;
        _physicalProbeAttempts = _physicalProbeMissingProfile = _physicalProbeNoEligible = 0;
        _physicalProbeEligible = _physicalProbeBlocked = _physicalProbeNoCollider = 0;
        _physicalProbeTooFar = _physicalProbePathAttempts = _physicalProbeNoProjection = 0;
        _physicalProbeComplete = _physicalProbePartial = _physicalProbeInvalid = 0;
        _physicalProbePolicyReady = _physicalProbeBudgetSkips = 0;
        _physicalProbeFault = _physicalProbeSlow = false;
    }

    private static void ReportPhysicalExitProbe()
    {
        Info($"[PhysicalExitFeasibility250P17] samples={_physicalProbeAttempts}; profile or entry unavailable={_physicalProbeMissingProfile}; no eligible exits={_physicalProbeNoEligible}; eligible exit observations={_physicalProbeEligible}; status or requirements blocked={_physicalProbeBlocked}; no trigger={_physicalProbeNoCollider}; farther or not nearest={_physicalProbeTooFar}; policy ready with eligible exits={_physicalProbePolicyReady}; projection unavailable={_physicalProbeNoProjection}; path queries={_physicalProbePathAttempts}; complete={_physicalProbeComplete}; partial={_physicalProbePartial}; invalid={_physicalProbeInvalid}; budget skips={_physicalProbeBudgetSkips}; max probe ms={_physicalProbeMaxMs:F3}; stopped slow={_physicalProbeSlow}; fault={_physicalProbeFault}");
    }
}
