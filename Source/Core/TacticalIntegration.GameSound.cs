#nullable enable
using System;
using System.Diagnostics;
using BepInEx.Configuration;
using EFT;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace LivingTarkov.Core;

// Observation-only audio integration for the local single-player game.
// No sound synthesis, fake sensory events, private actions or target injection.
public static partial class TacticalIntegration
{
    private static ConfigEntry<bool>? _gameSounds;
    internal static bool GameSoundHooksEnabled => _gameSounds?.Value ?? ReleaseFeatures.AudioAttentionDefault;
    private static bool SoundExperiment => Adaptive && HumanEnabled && GameSoundHooksEnabled && !_soundFault;
    private static bool _soundFault, _soundProbeFault;
    private static readonly HeardCue[] SoundRing = new HeardCue[4];
    private static int _soundCursor, _soundSequence;
    private static int _soundMedical, _soundReload, _soundUnclassified, _soundNativeReceipts;
    private static int _medicalRecognized, _reloadRecognized, _playbackUnavailable, _sourceUnavailable;
    private static int _soundProbeQueries, _soundProbeAccepted, _soundCorrelated, _soundAttentionCount;
    private static int _soundCurious, _soundCautious, _soundBrief, _soundPriorityOffers, _soundPriorityVisits;
    private static int _soundGroupQuiet, _soundPeerSelections, _soundProbeBudget;
    private static double _nextSoundProbe;
    private static int _probeSequence, _probesForCue;
    private static SoundScope _soundScope;

    public readonly record struct SoundScope(IntPtr Player, GameSoundKind Kind, double At);
    private readonly record struct HeardCue(int Sequence, GameSoundKind Kind, double At,
        Vector3 Position, float ProbeRadius);

    private static void BindGameSounds(ConfigFile config) =>
        _gameSounds = config.Bind("NPC sounds", "Native action audio attention", ReleaseFeatures.AudioAttentionDefault,
            "Correlate actual game playback with native hearing events; no forced enemy detection or attack. Restart required to install hooks.");

    private static bool SoundContext => SoundExperiment && _world != null && !_disabled &&
        Environment.CurrentManagedThreadId == _populationThread;

    internal static SoundScope OpenAudioScope(BaseSoundPlayer instance, BaseSoundPlayer.SoundElement element)
    {
        if (!SoundContext) return default;
        var previous = _soundScope;
        try
        {
            _soundScope = default;
            if (instance != null && element != null && LocalAudioSource(instance))
                _soundScope = new(instance.Pointer, GameSoundPolicy.Classify(element.EventName), Now);
        }
        catch { _soundFault = true; }
        return previous;
    }

    internal static void CloseAudioScope(SoundScope previous)
    {
        if (Environment.CurrentManagedThreadId == _populationThread) _soundScope = previous;
    }

    private static bool LocalAudioSource(BaseSoundPlayer instance)
    {
        var player = instance.playersBridge?.iPlayer;
        return player != null && player.IsYourPlayer && !player.IsAI &&
            player.ProfileId == _world?.MainPlayer?.ProfileId;
    }

    internal static void RecordGamePlayback(BaseSoundPlayer instance, AudioClip clip, int rolloff,
        float volume, float spatialBlend)
    {
        if (!SoundContext || instance == null || clip == null || !float.IsFinite(volume) || volume <= 0) return;
        try
        {
            if (!LocalAudioSource(instance)) return;
            double now = Now;
            var kind = GameSoundPolicy.Classify(clip.name);
            if (_soundScope.Player == instance.Pointer && GameSoundPolicy.Recent(now, _soundScope.At, .2))
            {
                if (kind != GameSoundKind.None && _soundScope.Kind != GameSoundKind.None && kind != _soundScope.Kind)
                    return;
                if (kind == GameSoundKind.None) kind = _soundScope.Kind;
            }
            if (kind == GameSoundKind.None) { _soundUnclassified++; return; }
            if (kind == GameSoundKind.Medical) _medicalRecognized++;
            else _reloadRecognized++;

            var source = instance._clipsSource;
            if (source == null || (source.PlayBackState != BetterSource.EPlayBackState.Playing &&
                source.PlayBackState != BetterSource.EPlayBackState.Scheduled)) { _playbackUnavailable++; return; }
            var main = _world?.MainPlayer;
            if (main == null || !Finite(main.Position)) { _sourceUnavailable++; return; }
            var pos = instance.WeaponPosition;
            if (!Finite(pos) || (pos - main.Position).sqrMagnitude > 4f) { _sourceUnavailable++; return; }

            var previous = SoundRing[(_soundCursor + SoundRing.Length - 1) % SoundRing.Length];
            if (previous.Kind == kind && GameSoundPolicy.Recent(now, previous.At, .2)) return;
            SoundRing[_soundCursor] = new(++_soundSequence, kind, now, pos,
                GameSoundPolicy.ProbeRadius(rolloff, volume, spatialBlend));
            _soundCursor = (_soundCursor + 1) % SoundRing.Length;
            if (kind == GameSoundKind.Medical) _soundMedical++;
            else _soundReload++;
        }
        catch (Exception ex)
        {
            _soundFault = true;
            Warn("Optional audio observation disabled: " + ex.GetType().Name);
        }
    }

    // Only the original game's successful hearing callback is a native
    // receipt. AISoundType has step/gun/silencedGun, not medical/reload.
    // Time + source position correlation is not proof of semantic hearing.
    internal static void RecordNativeHearing(BotHearingSensor sensor, IPlayer source,
        Vector3 position, bool heard, AISoundType type)
    {
        if (!heard || type != AISoundType.step || !SoundContext || source == null || !Finite(position)) return;
        try
        {
            if (!source.IsYourPlayer || source.IsAI || source.ProfileId != _world?.MainPlayer?.ProfileId) return;
            var bot = sensor?._botOwner;
            if (bot == null || !States.TryGetValue(bot.Id, out var state) || state.ProfileId != bot.ProfileId) return;
            double now = Now;
            state.LastGameNoiseAt = now;
            state.LastGameNoisePosition = position;
            _soundNativeReceipts++;
            TryCorrelateGameNoise(bot, state, now);
        }
        catch (Exception ex)
        {
            _soundFault = true;
            Warn("Optional hearing observation disabled: " + ex.GetType().Name);
        }
    }

    private static void TryCorrelateGameNoise(BotOwner bot, BotState state, double now)
    {
        if (!GameSoundPolicy.Recent(now, state.LastGameNoiseAt, 2)) return;
        foreach (var cue in SoundRing)
        {
            if (cue.Sequence <= state.LastSoundSequence ||
                !GameSoundPolicy.Recent(now, cue.At, 2) ||
                !GameSoundPolicy.MatchesNativeReceipt(cue.At, state.LastGameNoiseAt,
                    (cue.Position - state.LastGameNoisePosition).sqrMagnitude)) continue;
            _soundCorrelated++;
            SetSoundAttention(bot, state, cue, now);
            return;
        }
    }

    // If the game does not emit a semantic AI callback, a genuine spatial
    // playback can be checked by the existing native hearing query.
    // Never call SoundHeared, create an enemy, or alter the native result.
    private static void CheckGameSound(BotOwner bot, BotState state, double now)
    {
        if (!SoundContext) return;
        try { CheckGameSoundCore(bot, state, now); }
        catch (Exception ex)
        {
            _soundFault = true;
            Warn("Optional game sound processing disabled: " + ex.GetType().Name);
        }
    }

    private static void CheckGameSoundCore(BotOwner bot, BotState state, double now)
    {
        TryCorrelateGameNoise(bot, state, now);
        if (!ReleaseFeatures.SupplementalHearingQueries || _soundProbeFault || now < _nextSoundProbe) return;
        var cue = SoundRing[(_soundCursor + SoundRing.Length - 1) % SoundRing.Length];
        if (cue.Sequence <= state.LastSoundSequence || cue.Sequence == state.LastSoundProbe ||
            cue.ProbeRadius <= 0 || !GameSoundPolicy.Recent(now, cue.At, 2) ||
            !Finite(bot.Position) || (cue.Position - bot.Position).sqrMagnitude > cue.ProbeRadius * cue.ProbeRadius)
            return;
        state.LastSoundProbe = cue.Sequence;
        if (_probeSequence != cue.Sequence) { _probeSequence = cue.Sequence; _probesForCue = 0; }
        if (_probesForCue >= (LowImpact ? 2 : 4)) { _soundProbeBudget++; return; }
        _probesForCue++;
        _nextSoundProbe = now + (LowImpact ? .5 : .25);
        long started = Stopwatch.GetTimestamp();
        try
        {
            var hearing = bot.HearingSensor;
            if (hearing == null || bot.BotsController?.BotGame?.TryCast<LocalGame>() == null) return;
            _soundProbeQueries++;
            if (!hearing.IsSoundHeard(cue.Position, cue.ProbeRadius, AISoundType.step, out _)) return;
            _soundProbeAccepted++;
            SetSoundAttention(bot, state, cue, now);
        }
        catch (Exception ex)
        {
            _soundProbeFault = true;
            Warn("Optional spatial hearing query disabled: " + ex.GetType().Name);
        }
        finally
        {
            if (Stopwatch.GetElapsedTime(started).TotalMilliseconds > 2) _soundProbeFault = true;
        }
    }

    private static void SetSoundAttention(BotOwner bot, BotState state, HeardCue cue, double now)
    {
        if (cue.Sequence <= state.LastSoundSequence || bot == null || bot.IsDead ||
            bot.BotState != EBotState.Active || !OrdinaryRole(bot.Role) ||
            bot.BotsController?.BotGame?.TryCast<LocalGame>() == null) return;
        state.LastSoundSequence = cue.Sequence;
        var traits = GetJourneyTraits(state);
        var attention = GameSoundPolicy.Attention(traits.Curiosity, traits.Caution, traits.Fatigue);
        if (attention == SoundAttention.None) return;
        state.SoundAttention = attention;
        state.SoundUntil = now + GameSoundPolicy.AttentionSeconds(attention);
        state.SoundPending = true;
        HumanNote(state, HumanEvent.GameNoise, now);
        _soundAttentionCount++;
        if (attention == SoundAttention.Curious) _soundCurious++;
        else if (attention == SoundAttention.Cautious) _soundCautious++;
        else _soundBrief++;
        // Request only an extra visit using the existing bounded priority slot.
        // Never shorten the world's processing tick or native reaction timer.
        if (PriorityScheduling && PriorityRoster.Offer(bot.Id, (bot, state))) _soundPriorityOffers++;
    }

    private static bool SoundAware(BotState state, double now) =>
        SoundExperiment && state.SoundUntil > now && state.SoundAttention != SoundAttention.None;

    private static bool ConsumeSoundPriority(BotState state, double now)
    {
        if (!SoundAware(state, now)) { state.SoundPending = false; return false; }
        if (!state.SoundPending) return false;
        state.SoundPending = false;
        _soundPriorityVisits++;
        state.NextHuman = Math.Min(state.NextHuman, now);
        return true;
    }

    private static void ResetGameSound()
    {
        Array.Clear(SoundRing);
        _soundCursor = _soundSequence = 0;
        _soundFault = _soundProbeFault = false;
        _soundScope = default;
        _soundMedical = _soundReload = _soundUnclassified = _soundNativeReceipts = 0;
        _medicalRecognized = _reloadRecognized = _playbackUnavailable = _sourceUnavailable = 0;
        _soundProbeQueries = _soundProbeAccepted = _soundCorrelated = _soundAttentionCount = 0;
        _soundCurious = _soundCautious = _soundBrief = _soundPriorityOffers = _soundPriorityVisits = 0;
        _soundGroupQuiet = _soundPeerSelections = _soundProbeBudget = 0;
        _nextSoundProbe = 0;
        _probeSequence = _probesForCue = 0;
    }

    private static void ReportGameSound()
    {
        if (!PerformanceDiagnostics) return;
        Info($"[GameSound250] medical recognized={_medicalRecognized}; reload recognized={_reloadRecognized}; medical playback={_soundMedical}; reload playback={_soundReload}; playback unavailable={_playbackUnavailable}; source unavailable={_sourceUnavailable}; unclassified playback={_soundUnclassified}; native non-shot receipts={_soundNativeReceipts}; correlated receipts={_soundCorrelated}; supplemental hearing queries={_soundProbeQueries}; accepted queries={_soundProbeAccepted}; query cap={_soundProbeBudget}; attention={_soundAttentionCount}; curious={_soundCurious}; cautious={_soundCautious}; brief={_soundBrief}; priority offered={_soundPriorityOffers}; priority processed={_soundPriorityVisits}; ambient speech deferred={_soundGroupQuiet}; individual peers={_soundPeerSelections}; observation fault={_soundFault}; probe fault or slow={_soundProbeFault}");
    }
}
