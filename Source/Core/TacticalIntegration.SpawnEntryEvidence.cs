#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using EFT;
using UnityEngine;

namespace LivingTarkov.Core;

// Record an explicitly supplied native birth position, profile and zone at
// the original game's activation boundary. Never guess from a later NPC
// position or assign an entry label to a game profile.
public static partial class TacticalIntegration
{
    private static readonly Dictionary<string, string> CapturedSpawnEntries = new(StringComparer.Ordinal);
    private readonly record struct BirthEvidence(Vector3 Position, int Core);
    private static readonly Dictionary<string, BirthEvidence> Births = new(StringComparer.Ordinal);
    private static bool _spawnEvidenceFault;
    private static int _birthCoreHits, _birthExactGeometryHits, _birthBlankLabels, _birthNoCore, _birthNoGeometry, _birthMixedLabels;
    private static int _birthCalls, _birthCaptured, _preActivateCalls, _preActivateMatched, _preActivateConflict, _preActivateMissing;
    private static int _spawnCaptureCalls, _spawnCaptureMatched, _spawnCaptureMissing,
        _spawnCaptureConflict, _spawnCaptureBudget, _spawnCaptureOffThread;

    internal static void CaptureBotSpawnEntry(Profile profile, PositionNote born, BotZone zone)
    {
        if (!ReleaseFeatures.ExperimentalExitDiagnostics || _world == null || !Adaptive || !IntegratedJourneyTest || _spawnEvidenceFault) return;
        if (Environment.CurrentManagedThreadId != _populationThread)
        { System.Threading.Interlocked.Increment(ref _spawnCaptureOffThread); return; }
        _spawnCaptureCalls++;
        long started = Stopwatch.GetTimestamp();
        try
        {
            if (profile == null || born == null || zone == null || profile.Info == null ||
                string.IsNullOrEmpty(profile.ProfileId) || profile.ProfileId.Length > 128 ||
                !Finite(born.position) || born.CorePointId < 0)
            { _spawnCaptureMissing++; return; }
            MatchAuthoredSpawn(profile.ProfileId, born.position, born.CorePointId, zone, started);
        }
        catch (Exception ex)
        {
            _spawnEvidenceFault = true;
            Warn("Optional spawn entry observation disabled: " + ex.GetType().Name);
        }
    }

    private static bool SpawnEvidenceContext => ReleaseFeatures.ExperimentalExitDiagnostics && _world != null && Adaptive && IntegratedJourneyTest && !_spawnEvidenceFault;

    internal static void CaptureBotBirth(Profile profile, PositionNote born, bool localGame)
    {
        if (!localGame || !SpawnEvidenceContext) return;
        if (Environment.CurrentManagedThreadId != _populationThread)
        { System.Threading.Interlocked.Increment(ref _spawnCaptureOffThread); return; }
        _birthCalls++;
        try
        {
            if (profile == null || born == null || string.IsNullOrEmpty(profile.ProfileId) || profile.ProfileId.Length > 128 ||
                !Finite(born.position) || born.CorePointId < 0 || Births.Count >= MaxStates) return;
            Births[profile.ProfileId] = new BirthEvidence(born.position, born.CorePointId);
            _birthCaptured++;
        }
        catch (Exception ex) { _spawnEvidenceFault = true; Warn("Optional native birth evidence disabled: " + ex.GetType().Name); }
    }

    internal static void ObserveBotPreActivate(BotOwner bot, BotZone zone)
    {
        if (!SpawnEvidenceContext) return;
        if (Environment.CurrentManagedThreadId != _populationThread)
        { System.Threading.Interlocked.Increment(ref _spawnCaptureOffThread); return; }
        _preActivateCalls++;
        long started = Stopwatch.GetTimestamp();
        try
        {
            if (bot == null || zone == null || string.IsNullOrEmpty(bot.ProfileId) || bot.ProfileId.Length > 128 ||
                bot.GetPlayer?.ProfileId != bot.ProfileId || bot.Profile?.ProfileId != bot.ProfileId || !Finite(bot.Position))
            { _preActivateMissing++; return; }
            var nativeCore = bot.StartCorePoint;
            Vector3 position = bot.Position;
            int core = nativeCore?.Id ?? -1;
            if (Births.Remove(bot.ProfileId, out var birth))
            {
                // A stale or inconsistent identity/position is not evidence.
                if ((core >= 0 && core != birth.Core) || (position - birth.Position).sqrMagnitude > 4f)
                { _preActivateConflict++; return; }
                position = birth.Position; core = birth.Core;
            }
            if (core < 0) { _preActivateMissing++; return; }
            int before = _spawnCaptureMatched;
            MatchAuthoredSpawn(bot.ProfileId, position, core, zone, started);
            if (_spawnCaptureMatched != before) _preActivateMatched++;
        }
        catch (Exception ex) { _spawnEvidenceFault = true; Warn("Optional preactivation evidence disabled: " + ex.GetType().Name); }
    }

    private static void MatchAuthoredSpawn(string profileId, Vector3 position, int core, BotZone zone, long started)
    {
            var points = zone.SpawnPoints;
            if (points == null || points.Length == 0) { _spawnCaptureMissing++; return; }
            if (points.Length > 128 || CapturedSpawnEntries.Count >= MaxStates)
            { _spawnCaptureBudget++; return; }
            string? label = null;
            bool seenCore = false, seenGeometry = false, seenBlank = false;
            foreach (var point in points)
            {
                if (Stopwatch.GetElapsedTime(started).TotalMilliseconds > .8)
                { _spawnCaptureBudget++; return; }
                if (point == null || !Finite(point.Position) || point.CorePointId != core) continue;
                seenCore = true;
                if (!MapExitPolicy.ExactSpawnGeometry(core, point.CorePointId, (position - point.Position).sqrMagnitude)) continue;
                seenGeometry = true;
                if (!MapExitPolicy.ExactSpawnCandidate(core, point.CorePointId, (position - point.Position).sqrMagnitude, point.Infiltration))
                { seenBlank = true; continue; }
                string current = point.Infiltration;
                if (label != null && label != current)
                {
                    CapturedSpawnEntries[profileId] = "";
                    _spawnCaptureConflict++;
                    return;
                }
                label = current;
            }
            if (seenCore) _birthCoreHits++; else _birthNoCore++;
            if (seenGeometry) _birthExactGeometryHits++; else _birthNoGeometry++;
            if (seenBlank) _birthBlankLabels++;
            if (label != null && seenBlank)
            { CapturedSpawnEntries[profileId] = ""; _birthMixedLabels++; _spawnCaptureConflict++; return; }
            if (label == null) { _spawnCaptureMissing++; return; }
            if (CapturedSpawnEntries.TryGetValue(profileId, out var previous) && previous != label)
            { CapturedSpawnEntries[profileId] = ""; _spawnCaptureConflict++; return; }
            CapturedSpawnEntries[profileId] = label;
            _spawnCaptureMatched++;
    }

    private static void ResetSpawnEvidence()
    {
        CapturedSpawnEntries.Clear(); Births.Clear();
        _birthCalls = _birthCaptured = _preActivateCalls = _preActivateMatched = _preActivateConflict = _preActivateMissing = 0;
        _birthCoreHits = _birthExactGeometryHits = _birthBlankLabels = _birthNoCore = _birthNoGeometry = _birthMixedLabels = 0;
        _spawnEvidenceFault = false;
        _spawnCaptureCalls = _spawnCaptureMatched = _spawnCaptureMissing = _spawnCaptureConflict =
            _spawnCaptureBudget = _spawnCaptureOffThread = 0;
    }

    private static void ReportSpawnEvidence()
    {
        Info($"[BirthDetail260P5] matching core samples={_birthCoreHits}; exact spatial matches={_birthExactGeometryHits}; blank labels={_birthBlankLabels}; missing core={_birthNoCore}; missing exact position={_birthNoGeometry}; mixed labelled/unlabelled matches={_birthMixedLabels}");
        Info($"[BirthEntry260P4] creation calls={_birthCalls}; births captured={_birthCaptured}; preactivate calls={_preActivateCalls}; exact authored matches={_preActivateMatched}; conflict={_preActivateConflict}; missing={_preActivateMissing}");
        Info($"[SpawnEntry260P3] activation calls={_spawnCaptureCalls}; exact authored matches={_spawnCaptureMatched}; missing={_spawnCaptureMissing}; conflicting={_spawnCaptureConflict}; budget={_spawnCaptureBudget}; off thread={_spawnCaptureOffThread}; fault={_spawnEvidenceFault}");
    }
}
