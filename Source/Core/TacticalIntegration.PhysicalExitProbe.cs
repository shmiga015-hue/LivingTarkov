#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using EFT;
using EFT.Interactive;
using UnityEngine;
using UnityEngine.AI;

namespace LivingTarkov.Core;

// Private preview: observe map-wide candidates for the NPC's own side and
// native eligibility evidence. Never assign an exit, alter profile/entry
// metadata, change a timer, claim an exit, or remove a character.
public static partial class TacticalIntegration
{
    private const int PhysicalProbeLimit = 24;
    private const int MaxExitCandidates = 32;
    private static double _nextPhysicalProbe;
    private static int _physicalProbeAttempts, _physicalProbeMissingProfile, _physicalProbeNoEligible;
    private static int _physicalProbeEligible, _physicalProbeBlocked, _physicalProbeNoCollider;
    private static int _physicalProbePathAttempts, _physicalProbeNoProjection;
    private static int _physicalProbeComplete, _physicalProbePartial, _physicalProbeInvalid;
    private static int _physicalProbePolicyReady, _physicalProbeBudgetSkips;
    private static int _profileEntry, _spawnEntry, _entryConflict, _scavRosterMissing;
    private static int _ownerEntry, _capturedEntry;
    private static int _scavSamples, _usecSamples, _bearSamples, _twoOrMore, _threeOrMore;
    private static int _scavAttempts, _usecAttempts, _bearAttempts;
    private static int _geometricCandidate, _linkedCandidate, _cacheMatches, _readyComplete;
    private static double _physicalProbeMaxMs;
    private static bool _physicalProbeFault, _physicalProbeSlow;

    private readonly record struct ExitCandidate(ExfiltrationPoint Exit, Collider Trigger,
        Vector3 Center, double Score);

    private static NpcExitSide ProfileExitSide(EPlayerSide side) => side switch
    {
        EPlayerSide.Savage => NpcExitSide.Scav,
        EPlayerSide.Usec => NpcExitSide.Usec,
        EPlayerSide.Bear => NpcExitSide.Bear,
        _ => NpcExitSide.Unsupported
    };

    private static NpcExitSide RoleExitSide(WildSpawnType role) => role switch
    {
        WildSpawnType.assault or WildSpawnType.assaultGroup => NpcExitSide.Scav,
        WildSpawnType.pmcUSEC => NpcExitSide.Usec,
        WildSpawnType.pmcBEAR => NpcExitSide.Bear,
        _ => NpcExitSide.Unsupported
    };

    private static void ProbePhysicalExit(BotOwner bot, BotState state, double now)
    {
        if (!PerformanceDiagnostics || _physicalProbeFault || _physicalProbeSlow ||
            !SearchEvidence.CanProbeExit(now, _nextPhysicalProbe, _physicalProbeAttempts, PhysicalProbeLimit))
            return;

        // Reserve part of the global budget for each ordinary role so
        // earlier NPCs cannot consume every observation before others spawn.
        NpcExitSide roleSide = RoleExitSide(bot.Role);
        if (!MapExitPolicy.RoleBudgetAvailable(roleSide, _scavAttempts, _usecAttempts, _bearAttempts))
            return;
        switch (roleSide)
        {
            case NpcExitSide.Scav: _scavAttempts++; break;
            case NpcExitSide.Usec: _usecAttempts++; break;
            case NpcExitSide.Bear: _bearAttempts++; break;
        }
        _nextPhysicalProbe = now + (LowImpact ? 50 : 30);
        _physicalProbeAttempts++;
        long started = Stopwatch.GetTimestamp();
        try
        {
            var profile = bot.Profile;
            var player = bot.GetPlayer;
            var controller = _world?.ExfiltrationController;
            if (profile?.Info == null || player == null ||
                string.IsNullOrEmpty(bot.ProfileId) || player.ProfileId != bot.ProfileId ||
                profile.ProfileId != bot.ProfileId)
            {
                _physicalProbeMissingProfile++;
                _contractProfileMismatch++;
                return;
            }

            NpcExitSide side = roleSide;
            if (!MapExitPolicy.SideMatches(side, ProfileExitSide(profile.Info.Side)))
            {
                _physicalProbeMissingProfile++;
                _contractRoleMismatch++;
                return;
            }

            ObserveNpcContract(bot);
            if (ExpiredProbe(started) || controller == null) return;
            var origin = bot.Position;
            if (!Finite(origin)) return;
            var traits = GetJourneyTraits(state);
            bool ready = MapExitPolicy.LootReady(state.Journey.Acquisitions,
                state.Journey.RewardingLocations, state.JourneyFullness, state.Journey.CollectedValue,
                traits.Greed, now - _started, RemainingRaidSeconds(bot));
            if (ready) _physicalProbePolicyReady++;
            var candidates = new List<ExitCandidate>(MaxExitCandidates);

            bool geometryOnly = false;
            if (side == NpcExitSide.Scav)
            {
                _scavSamples++;
                var scavExits = controller.ScavExfiltrationPoints;
                if (scavExits == null || scavExits.Length == 0)
                {
                    _scavRosterMissing++;
                    return;
                }
                if (scavExits.Length > MaxExitCandidates)
                { _physicalProbeBudgetSkips++; return; }
                foreach (var exit in scavExits)
                {
                    if (ExpiredProbe(started)) return;
                    var ids = exit?.EligibleIds;
                    if (ids == null) { _contractScavNullIds++; continue; }
                    if (ids.Count == 0) { _contractScavEmptyIds++; continue; }
                    if (ids.Count > 256) { _contractScavCap++; continue; }
                    if (!ids.Contains(bot.ProfileId)) { _contractScavUnmatched++; continue; }
                    _contractScavMembership++;
                    AddExitCandidate(exit, origin, bot.ProfileId, traits, candidates);
                }
                if (candidates.Count == 0)
                {
                    _physicalProbeNoEligible++;
                    geometryOnly = true;
                }
            }
            else
            {
                if (side == NpcExitSide.Usec) _usecSamples++;
                else _bearSamples++;
                string? profileEntry = profile.Info.EntryPoint;
                string? spawnEntry = player.SpawnPoint?.Infiltration;
                string? ownerEntry = bot.Infiltration;
                bool captured = CapturedSpawnEntries.TryGetValue(bot.ProfileId, out var captureEntry);
                if (string.IsNullOrWhiteSpace(profileEntry)) _contractEntryBlankProfile++;
                if (string.IsNullOrWhiteSpace(spawnEntry)) _contractEntryBlankSpawn++;
                if (string.IsNullOrWhiteSpace(ownerEntry)) _contractEntryBlankOwner++;
                if (string.IsNullOrWhiteSpace(captureEntry)) _contractEntryBlankCaptured++;
                var entryEvidence = MapExitPolicy.ResolveEntry(profileEntry, spawnEntry, ownerEntry, captureEntry, out var entry);
                if (captured && string.IsNullOrEmpty(captureEntry)) entryEvidence = ExitEntryEvidence.Conflict;
                if (entryEvidence == ExitEntryEvidence.Conflict)
                    _entryConflict++;
                else if (entryEvidence == ExitEntryEvidence.Missing)
                    _physicalProbeMissingProfile++;
                else
                {
                    // Read an existing native entry label; do not write it into
                    // the profile or make a native Scav assignment.
                    var eligible = entryEvidence == ExitEntryEvidence.Profile
                        ? controller.EligiblePoints(profile) : controller.EligiblePoints(entry!);
                    if (entryEvidence == ExitEntryEvidence.Profile) _profileEntry++;
                    else if (entryEvidence == ExitEntryEvidence.Spawn) _spawnEntry++;
                    else if (entryEvidence == ExitEntryEvidence.Owner) _ownerEntry++;
                    else if (entryEvidence == ExitEntryEvidence.CapturedSpawn) _capturedEntry++;
                    if (eligible != null && eligible.Length <= MaxExitCandidates)
                        foreach (var exit in eligible)
                        {
                            if (ExpiredProbe(started)) return;
                            AddExitCandidate(exit, origin, bot.ProfileId, traits, candidates);
                        }
                    else if (eligible != null) { _physicalProbeBudgetSkips++; return; }
                }
                if (candidates.Count == 0)
                {
                    if (entryEvidence != ExitEntryEvidence.Missing && entryEvidence != ExitEntryEvidence.Conflict)
                        _physicalProbeNoEligible++;
                    geometryOnly = true;
                }
            }
            if (geometryOnly)
            {
                QueueGeometryProbe(bot, state, side, ready, now);
                return; // separate incremental geometry, never permission.
            }
            if (candidates.Count == 0) return;
            if (candidates.Count >= 2) _twoOrMore++;
            if (candidates.Count >= 3) _threeOrMore++;
            // Stable personality ranking, not a search radius or closest-only
            // result. Rotate through the full ranked set on later samples so
            // an inaccessible candidate cannot hide the remaining choices.
            candidates.Sort((a, b) => b.Score.CompareTo(a.Score));
            int index = MapExitPolicy.RankedIndex(state.ExitProbeCursor, candidates.Count);
            if (index < 0 || ExpiredProbe(started)) return;
            var chosen = candidates[index];
            state.ExitProbeCursor = (index + 1) % candidates.Count;
            _geometricCandidate++;

            // Native link evidence and Unity path evidence are independent
            // from whether the engine lets this particular NPC extract.
            ObserveNativeLink(bot, chosen.Exit, started);
            if (ExpiredProbe(started)) return;
            if (!NavMesh.SamplePosition(origin, out var from, 1.5f, -1) ||
                !NavMesh.SamplePosition(chosen.Center, out var to, 3f, -1) ||
                !Finite(from.position) || !Finite(to.position) ||
                (chosen.Trigger.ClosestPoint(to.position) - to.position).sqrMagnitude > .01f)
            {
                _physicalProbeNoProjection++;
                return;
            }
            if (ExpiredProbe(started)) return;

            if (!GeometryTrigger(chosen.Exit, out var liveTrigger, out bool conditional) || conditional ||
                liveTrigger!.Pointer != chosen.Trigger.Pointer ||
                !ExitPathEvidencePolicy.IsInside((liveTrigger.ClosestPoint(to.position) - to.position).sqrMagnitude)) return;
            bool priority = GraphApproachPolicy.FreshIntent(now, state.ExitIntentUntil, state.LastCompleteInventory,
                JourneysEnabled && !_intentFault, state.JourneyEvidenceOverflow, RemainingRaidSeconds(bot)) &&
                IsExitIntentReady(bot, state, now);
            if (!GraphApproachPolicy.AllowDirectProbe((from.position - to.position).sqrMagnitude))
            {
                _physicalProbeBudgetSkips++;
                if (priority) QueueExactRosterGeometry(bot, state, side, chosen.Exit.Pointer, now);
                return;
            }
            if (!ReserveExitPathQuery(now, priority)) { _physicalProbeBudgetSkips++; return; }
            _physicalProbePathAttempts++;
            var path = new NavMeshPath();
            bool found = NavMesh.CalculatePath(from.position, to.position, -1, path);
            if (!found || path.status == NavMeshPathStatus.PathInvalid) _physicalProbeInvalid++;
            else if (path.status == NavMeshPathStatus.PathComplete)
            {
                _physicalProbeComplete++;
                if (ready) _readyComplete++;
                ObserveExitIntentNativePath(state, now);
                if (ready && state.ExitIntentUntil > now && state.GraphApproach == null)
                {
                    var map = GeometryMaps[side == NpcExitSide.Scav ? 0 : 1];
                    foreach (var locator in map.Points)
                        if (locator.HasValue && !locator.Value.Conditional && locator.Value.Identity == chosen.Exit.Pointer)
                        {
                            StoreGraphApproach(state, side == NpcExitSide.Scav, locator.Value,
                                new[] { from.position, to.position }, now);
                            break;
                        }
                }
            }
            else _physicalProbePartial++;
        }
        catch (Exception ex)
        {
            _physicalProbeFault = true;
            Warn("Map exit candidate probe disabled this raid: " + ex.GetType().Name);
        }
        finally
        {
            double elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            _physicalProbeMaxMs = Math.Max(_physicalProbeMaxMs, elapsed);
            if (elapsed > 4) _physicalProbeSlow = true;
        }
    }

    private static bool ExpiredProbe(long started)
    {
        if (Stopwatch.GetElapsedTime(started).TotalMilliseconds <= 2) return false;
        _physicalProbeBudgetSkips++;
        return true;
    }

    private static void AddExitCandidate(ExfiltrationPoint? exit, Vector3 origin,
        string profileId, JourneyTraits traits, List<ExitCandidate> candidates)
    {
        if (exit == null) return;
        _physicalProbeEligible++;
        // Requirements with unverified semantics are intentionally excluded,
        // even if the exit is in the map list.
        if (exit.Settings == null || exit.Status != EExfiltrationStatus.RegularMode || exit.HasRequirements)
        {
            _physicalProbeBlocked++;
            return;
        }
        var trigger = exit._collider;
        if (trigger == null || !trigger.enabled)
        {
            _physicalProbeNoCollider++;
            return;
        }
        var center = trigger.bounds.center;
        string? name = exit.Settings.Name;
        if (!Finite(center) || string.IsNullOrWhiteSpace(name) || name.Length > 128) return;
        if (candidates.Exists(c => c.Exit.Pointer == exit.Pointer)) return;
        double variation = ProfileRandom.Seed(profileId + "|" + name) / (double)uint.MaxValue;
        double score = MapExitPolicy.Score((center - origin).magnitude, traits, variation);
        if (double.IsFinite(score))
        {
            candidates.Add(new ExitCandidate(exit, trigger, center, score));
        }
    }

    private static void ObserveNativeLink(BotOwner bot, ExfiltrationPoint exit, long started)
    {
        var native = bot.BotsController?.CoversData?.Patrols?.ExfiltrationPoints;
        if (native != null && native.Count <= MaxExitCandidates)
        {
            for (int i = 0; i < native.Count; i++)
            {
                if (Stopwatch.GetElapsedTime(started).TotalMilliseconds > 1.6) break;
                var point = native[i];
                if (point?.CorePointInGame != null && point.ExfiltrationPoint?.Pointer == exit.Pointer)
                {
                    _linkedCandidate++;
                    break;
                }
            }
        }
        var cached = bot.PatrollingData?.ExfiltrationData?.CachedExfiltrationPoint;
        if (cached?.ExfiltrationPoint?.Pointer == exit.Pointer) _cacheMatches++;
    }

    private static void ResetPhysicalExitProbe()
    {
        _nextPhysicalProbe = _physicalProbeMaxMs = 0;
        _physicalProbeAttempts = _physicalProbeMissingProfile = _physicalProbeNoEligible = 0;
        _physicalProbeEligible = _physicalProbeBlocked = _physicalProbeNoCollider = 0;
        _physicalProbePathAttempts = _physicalProbeNoProjection = 0;
        _physicalProbeComplete = _physicalProbePartial = _physicalProbeInvalid = 0;
        _physicalProbePolicyReady = _physicalProbeBudgetSkips = 0;
        _profileEntry = _spawnEntry = _entryConflict = _scavRosterMissing = 0;
        _ownerEntry = _capturedEntry = 0;
        ResetExitIntent();
        ResetIncrementalGeometry();
        ResetSpawnEvidence();
        _scavSamples = _usecSamples = _bearSamples = _twoOrMore = _threeOrMore = 0;
        _scavAttempts = _usecAttempts = _bearAttempts = 0;
        _geometricCandidate = _linkedCandidate = _cacheMatches = _readyComplete = 0;
        _physicalProbeFault = _physicalProbeSlow = false;
    }

    private static void ReportPhysicalExitProbe()
    {
        ReportSpawnEvidence();
        ReportExitIntent();
        ReportIncrementalGeometry();
        Info($"[EntryEvidence260P4] owner entry={_ownerEntry}; captured entry={_capturedEntry}");
        Info($"[MapExitCandidates260P1] samples={_physicalProbeAttempts}; Scav attempted={_scavAttempts}; USEC attempted={_usecAttempts}; BEAR attempted={_bearAttempts}; Scav={_scavSamples}; USEC={_usecSamples}; BEAR={_bearSamples}; profile or entry unavailable={_physicalProbeMissingProfile}; profile entry={_profileEntry}; actual spawn entry={_spawnEntry}; entry conflict={_entryConflict}; Scav roster missing={_scavRosterMissing}; empty cases={_physicalProbeNoEligible}; eligible observations={_physicalProbeEligible}; status or requirements blocked={_physicalProbeBlocked}; no trigger={_physicalProbeNoCollider}; two or more candidates={_twoOrMore}; three or more candidates={_threeOrMore}; loot ready={_physicalProbePolicyReady}; ranked samples={_geometricCandidate}; native link={_linkedCandidate}; native cache matches={_cacheMatches}; projection unavailable={_physicalProbeNoProjection}; path queries={_physicalProbePathAttempts}; complete={_physicalProbeComplete}; partial={_physicalProbePartial}; invalid={_physicalProbeInvalid}; loot ready and complete={_readyComplete}; budget skips={_physicalProbeBudgetSkips}; max probe ms={_physicalProbeMaxMs:F3}; stopped slow={_physicalProbeSlow}; fault={_physicalProbeFault}");
    }
}
