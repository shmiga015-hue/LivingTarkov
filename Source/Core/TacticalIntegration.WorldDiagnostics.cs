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
// Optional world observation diagnostics and report generation.
public static partial class TacticalIntegration
{
    private static void SiAbort(double now)
    {
        if (_siRunning)
            _siDiscarded++;
        _siRunning = false;
        _siNext = now + SiInterval;
        SiIds.Clear();
        SiCurrent.Clear();
    }

    private static void SiTick(double now, long tickStart, bool lowImpact)
    {
        // No census reads, formatting or writes when the option is off.
        if (!SiEnabled)
        {
            if (_siRunning)
                SiAbort(now);
            return;
        }

        _siEverEnabled = true;
        if (SiSamples.Count >= SiMaxSamples || _siAttempts >= SiMaxAttempts && !_siRunning)
            return;
        if (!_siRunning && now < _siNext)
            return;
        if (_siRunning && now - _siStarted > SiTimeout)
        {
            SiAbort(now);
            return;
        }

        double limit = lowImpact ? 0.65 : 1.35;
        if (Stopwatch.GetElapsedTime(tickStart).TotalMilliseconds >= limit)
        {
            _siDeferred++;
            return;
        }

        long ownStart = Stopwatch.GetTimestamp();
        try
        {
            var world = _world;
            if (world == null)
                return;
            var players = world.AllAlivePlayersList;
            if (players == null)
            {
                SiAbort(now);
                return;
            }

            int count = players.Count;
            if (!_siRunning)
            {
                _siAttempts++;
                if (count < 1 || count > SiMaxPlayers)
                {
                    _siDiscarded++;
                    SiAbort(now);
                    return;
                }

                _siRunning = true;
                _siStarted = now;
                _siCount = count;
                _siIndex = 0;
                _siHumans = _siNulls = _siAi = _siUnresolved = _siDead = _siInactive = _siActive = 0;
                _siScav = _siUsec = _siBear = _siOther = _siMissingProfile = 0;
                SiIds.Clear();
                SiCurrent.Clear();
            }

            if (count != _siCount)
            {
                SiAbort(now);
                return;
            }

            int entries = lowImpact ? 2 : 4;
            for (int i = 0; i < entries && _siIndex < _siCount; i++)
            {
                if (Stopwatch.GetElapsedTime(tickStart).TotalMilliseconds >= limit)
                {
                    _siDeferred++;
                    break;
                }

                if (players.Count != _siCount)
                {
                    SiAbort(now);
                    return;
                }

                var player = players[_siIndex++];
                if (player == null)
                {
                    _siNulls++;
                    continue;
                }

                if (!player.IsAI)
                {
                    _siHumans++;
                    continue;
                }

                _siAi++;
                var data = player.AIData;
                var bot = data == null ? null : data.BotOwner;
                if (bot == null)
                {
                    _siUnresolved++;
                    continue;
                }

                if (!SiIds.Add(bot.Id))
                {
                    SiAbort(now);
                    return;
                }

                if (bot.IsDead)
                {
                    _siDead++;
                    continue;
                }

                if (bot.BotState != EBotState.Active)
                    _siInactive++;
                else
                    _siActive++;
                var role = bot.Role;
                if (role == WildSpawnType.assault || role == WildSpawnType.assaultGroup)
                    _siScav++;
                else if (role == WildSpawnType.pmcUSEC)
                    _siUsec++;
                else if (role == WildSpawnType.pmcBEAR)
                    _siBear++;
                else
                    _siOther++;
                string profile = bot.ProfileId ?? "";
                if (profile.Length == 0)
                    _siMissingProfile++;
                else if (!SiCurrent.Add(profile))
                {
                    SiAbort(now);
                    return;
                }
            }

            if (_siIndex < _siCount)
                return;
            if (players.Count != _siCount)
            {
                SiAbort(now);
                return;
            }

            // Commit only a completed sweep. Profiles are used transiently for deduplication
            // and never serialized. A reappearance is not proof of spawning.
            int first = 0, absent = 0, again = 0;
            foreach (string profile in SiCurrent)
            {
                if (SiEver.Contains(profile))
                {
                    if (!SiPrevious.Contains(profile))
                        again++;
                }
                else if (SiEver.Count < SiMaxProfiles)
                {
                    SiEver.Add(profile);
                    first++;
                }
                else
                    _siProfilesCapped = true;
            }

            foreach (string profile in SiPrevious)
                if (!SiCurrent.Contains(profile))
                    absent++;
            SiPrevious.Clear();
            foreach (string profile in SiCurrent)
                SiPrevious.Add(profile);
            _siPeakAi = Math.Max(_siPeakAi, _siAi);
            _siPeakActive = Math.Max(_siPeakActive, _siActive);
            SiSamples.Add(new SiSample((int)Math.Max(0, now - _started), (int)Math.Max(0, (now - _siStarted) * 1000), _siCount, _siHumans, _siNulls, _siAi, _siUnresolved, _siDead, _siInactive, _siActive, _siScav, _siUsec, _siBear, _siOther, _siMissingProfile, first, absent, again));
            _siRunning = false;
            _siNext = Math.Max(now + 0.25, _siStarted + SiInterval);
            SiIds.Clear();
            SiCurrent.Clear();
        }
        catch
        {
            _siFaults++;
            SiAbort(now);
        // Do not call gameplay Fault() or modify any native state.
        }
        finally
        {
            double ms = Stopwatch.GetElapsedTime(ownStart).TotalMilliseconds;
            _siTotalMs += ms;
            _siMaxMs = Math.Max(_siMaxMs, ms);
        }
    }

    private static void SiReport()
    {
        try
        {
            if (!_siEverEnabled && !SiEnabled)
                return;
            Info(FormattableString.Invariant($"[SpawnInspector] Summary: enabled={SiEnabled}; samples={SiSamples.Count}; attempts={_siAttempts}; discarded={_siDiscarded}; unfinished={_siRunning}; faults={_siFaults}; budget deferred={_siDeferred}; peak observed ai={_siPeakAi}; peak active resolved={_siPeakActive}; unique observed profiles={SiEver.Count}; profiles capped={_siProfilesCapped}; sensor total ms={_siTotalMs:0.00}; sensor max ms={_siMaxMs:0.00}"));
            foreach (var s in SiSamples)
                Info($"[SpawnInspector] Sample: seconds={s.Seconds}; sweep ms={s.DurationMs}; slots={s.Slots}; humans={s.Humans}; null slots={s.Nulls}; ai={s.Ai}; unresolved={s.Unresolved}; dead={s.Dead}; inactive={s.Inactive}; active={s.Active}; scav={s.Scav}; usec={s.Usec}; bear={s.Bear}; other={s.Other}; missing profile={s.MissingProfile}; new profiles={s.NewProfiles}; absent since previous={s.AbsentSincePrevious}; present again={s.PresentAgain}");
        }
        catch
        {
        }
    }

    private static void SiReset()
    {
        SiSamples.Clear();
        SiIds.Clear();
        SiCurrent.Clear();
        SiPrevious.Clear();
        SiEver.Clear();
        _siRunning = _siEverEnabled = _siProfilesCapped = false;
        _siNext = _siStarted = _siTotalMs = _siMaxMs = 0;
        _siIndex = _siCount = _siAttempts = _siDiscarded = _siFaults = _siDeferred = 0;
        _siHumans = _siNulls = _siAi = _siUnresolved = _siDead = _siInactive = _siActive = 0;
        _siScav = _siUsec = _siBear = _siOther = _siMissingProfile = _siPeakAi = _siPeakActive = 0;
    }
}
