#nullable enable
using System;
using System.Diagnostics;
using BepInEx.Configuration;
using EFT;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace LivingTarkov.Core;

// Native audio correlation for the local single-player game.
// No sound synthesis, fake sensory events, private actions or target injection.
public static partial class TacticalIntegration
{
    private static ConfigEntry<bool>? _gameSounds, _soundChoices;
    internal static bool GameSoundHooksEnabled => ReleaseFeatures.ExperimentalActionAudio && (_gameSounds?.Value ?? ReleaseFeatures.AudioAttentionDefault);
    private static bool SoundExperiment => Adaptive && HumanEnabled && GameSoundHooksEnabled && !_soundFault;
    private static bool _soundFault, _soundProbeFault;
    private static readonly HeardCue[] SoundRing = new HeardCue[16];
    private static int _soundCursor, _soundSequence;
    private static int _soundMedical, _soundReload, _soundUnclassified, _soundNativeReceipts;
    private static int _medicalRecognized, _reloadRecognized, _playbackUnavailable, _sourceUnavailable, _scheduledOnly;
    private static int _hearingCallbacks, _hearingNegative, _hearingType, _hearingListenerUnavailable,
        _hearingSourceUnavailable, _hearingOpponentMismatch;
    private static int _soundProbeQueries, _soundProbeAccepted, _soundCorrelated, _soundAttentionCount;
    private static int _soundCurious, _soundCautious, _soundBrief, _soundPriorityOffers, _soundPriorityVisits;
    private static int _soundGroupQuiet, _soundProbeBudget;
    private static int _npcMedical, _npcReload, _npcReceipts, _npcCorrelated, _npcAttention;
    private static double _nextSoundProbe;
    private static int _probeSequence, _probesForCue;
    private static SoundScope _soundScope;

    public readonly record struct SoundScope(IntPtr Player, GameSoundKind Kind, double At);
    private readonly record struct HeardCue(int Sequence, GameSoundKind Kind, double At,
        Vector3 Position, float ProbeRadius, string? Source, bool FromNpc);

    private static void BindGameSounds(ConfigFile config)
    {
        _gameSounds = config.Bind("NPC sounds", "Native action audio attention", ReleaseFeatures.AudioAttentionDefault,
            "Correlate actual game playback with native hearing events for players and NPCs. Restart required to install hooks.");
        BindVirtualCue(config);
        _soundChoices = config.Bind("NPC sounds", "Preview 2 individual response", true,
            "Private preview: a confirmed native sound correlation may release a hold previously requested by Living Tarkov. Native movement, perception and weapon handling remain unchanged.");
    }

    private static bool SoundContext => SoundExperiment && _world != null && !_disabled &&
        Environment.CurrentManagedThreadId == _populationThread;

    internal static SoundScope OpenAudioScope(BaseSoundPlayer instance, BaseSoundPlayer.SoundElement element)
    {
        if (!SoundContext) return default;
        var previous = _soundScope;
        try
        {
            _soundScope = default;
            if (instance != null && element != null)
            {
                var kind = GameSoundPolicy.Classify(element.EventName);
                if (kind != GameSoundKind.None) _soundScope = new(instance.Pointer, kind, Now);
            }
        }
        catch { _soundFault = true; }
        return previous;
    }

    internal static void CloseAudioScope(SoundScope previous)
    {
        if (Environment.CurrentManagedThreadId == _populationThread) _soundScope = previous;
    }

    private static bool TrySoundSource(IPlayer? player, out string profile, out bool npc)
    {
        profile = "";
        npc = false;
        if (player == null) return false;
        string? id = player.ProfileId;
        if (string.IsNullOrEmpty(id) || id.Length > 128) return false;
        if (!player.IsAI)
        {
            if (!player.IsYourPlayer || id != _world?.MainPlayer?.ProfileId) return false;
        }
        else
        {
            // Validate native source identity, not proximity to the human or
            // membership of an inferred faction. No roster scan is required.
            var owner = player.AIData?.BotOwner;
            if (player.IsYourPlayer || owner == null || owner.IsDead ||
                owner.BotState != EBotState.Active || owner.ProfileId != id ||
                owner.GetPlayer?.ProfileId != id) return false;
            npc = true;
        }
        profile = id;
        return true;
    }

    internal static void RecordGamePlayback(BaseSoundPlayer instance, AudioClip clip, int rolloff,
        float volume, float spatialBlend)
    {
        if (!SoundContext || instance == null || clip == null || !float.IsFinite(volume) || volume <= 0) return;
        try
        {
            double now = Now;
            var kind = GameSoundPolicy.Classify(clip.name);
            if (_soundScope.Player == instance.Pointer && GameSoundPolicy.Recent(now, _soundScope.At, .2))
            {
                if (kind != GameSoundKind.None && _soundScope.Kind != GameSoundKind.None && kind != _soundScope.Kind)
                    return;
                if (kind == GameSoundKind.None) kind = _soundScope.Kind;
            }
            if (kind == GameSoundKind.None) { _soundUnclassified++; return; }
            var player = instance.playersBridge?.iPlayer;
            if (!TrySoundSource(player, out string profile, out bool npc) || player == null) return;
            if (kind == GameSoundKind.Medical) _medicalRecognized++;
            else _reloadRecognized++;

            var source = instance._clipsSource;
            if (source?.PlayBackState == BetterSource.EPlayBackState.Scheduled) _scheduledOnly++;
            if (!ConfirmedCurrentPlayback(source, clip)) { _playbackUnavailable++; return; }
            var sourcePosition = player.Position;
            var pos = instance.WeaponPosition;
            if (!Finite(pos) || !Finite(sourcePosition) || (pos - sourcePosition).sqrMagnitude > 4f)
            { _sourceUnavailable++; return; }

            RecordVerifiedSound(profile, npc, kind, now, pos,
                GameSoundPolicy.ProbeRadius(rolloff, volume, spatialBlend));
        }
        catch (Exception ex)
        {
            _soundFault = true;
            Warn("Optional audio observation disabled: " + ex.GetType().Name);
        }
    }

    private static bool ConfirmedCurrentPlayback(BetterSource? source, AudioClip clip)
    {
        if (source == null || clip == null ||
            source.CullingMode == EAudioCullingMode.FullVirtualization ||
            source.PlayBackState != BetterSource.EPlayBackState.Playing) return false;
        var audio = source.Source1;
        return audio != null && audio.isPlaying && audio.clip != null && audio.clip.Pointer == clip.Pointer;
    }

    // Shared, bounded deduplication for the original and new native audio
    // adapters. Only genuine playback evidence may reach this method.
    private static bool RecordVerifiedSound(string profile, bool npc, GameSoundKind kind, double now,
        Vector3 position, float radius)
    {
        foreach (var previous in SoundRing)
            if (previous.Source == profile && previous.FromNpc == npc && previous.Kind == kind &&
                GameSoundPolicy.Recent(now, previous.At, .2)) return false;
        SoundRing[_soundCursor] = new(++_soundSequence, kind, now, position, radius, profile, npc);
        _soundCursor = (_soundCursor + 1) % SoundRing.Length;
        if (kind == GameSoundKind.Medical) { if (npc) _npcMedical++; else _soundMedical++; }
        else { if (npc) _npcReload++; else _soundReload++; }
        return true;
    }

    // Only the original game's successful hearing callback is a native
    // receipt. AISoundType has step/gun/silencedGun, not medical/reload.
    // Time + source position correlation is not proof of semantic hearing.
    internal static void RecordNativeHearing(BotHearingSensor sensor, IPlayer source,
        Vector3 position, bool heard, AISoundType type)
    {
        if ((!heard || type != AISoundType.step) && !PerformanceDiagnostics) return;
        if (!SoundContext) return;
        _hearingCallbacks++;
        if (!heard) { _hearingNegative++; return; }
        if (type != AISoundType.step) { _hearingType++; return; }
        if (source == null || !Finite(position)) { _hearingSourceUnavailable++; return; }
        try
        {
            var bot = sensor?._botOwner;
            if (bot == null || !States.TryGetValue(bot.Id, out var state) || state.ProfileId != bot.ProfileId ||
                state.NativeOwnerIdentity != bot.Pointer || source.ProfileId == state.ProfileId ||
                string.IsNullOrEmpty(state.ProfileId))
            { _hearingListenerUnavailable++; return; }
            // Fast filter before resolving every AI sound source through AIData.
            // A native listener must already recognize an NPC as its current
            // opponent. No nearby-player roster or new hostility is invented.
            if (source.IsAI && !GameSoundPolicy.IsKnownOpponent(source.ProfileId, bot.Memory?.GoalEnemy?.ProfileId))
            { _hearingOpponentMismatch++; return; }
            if (!TrySoundSource(source, out string profile, out bool npc)) { _hearingSourceUnavailable++; return; }
            double now = Now;
            state.LastGameNoiseAt = now;
            state.LastNoiseSource = profile;
            state.LastNoiseFromNpc = npc;
            state.LastGameNoisePosition = position;
            if (npc) _npcReceipts++; else _soundNativeReceipts++;
            RememberVirtualReceipt(state, profile, npc, now, position);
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
        // Match genuine audio across the entire bounded receipt history before
        // consuming a fictional game cue. Each real receipt may be used once.
        if (!TryCorrelateBufferedReal(bot, state, now))
            TryCorrelateVirtualCue(bot, state, now);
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
        TryCorrelateGameNoise(bot, state, Now);
        if (!ReleaseFeatures.SupplementalHearingQueries || _soundProbeFault || now < _nextSoundProbe) return;
        var cue = SoundRing[(_soundCursor + SoundRing.Length - 1) % SoundRing.Length];
        if (cue.FromNpc || CueConsumed(state.RealCueHistory, cue.Sequence) || cue.Sequence == state.LastSoundProbe ||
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
            SetSoundAttention(bot, state, cue, now, false);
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

    private static void SetSoundAttention(BotOwner bot, BotState state, HeardCue cue, double now, bool nativeReceipt)
    {
        if (CueConsumed(state.RealCueHistory, cue.Sequence) || bot == null || bot.IsDead ||
            bot.BotState != EBotState.Active || !OrdinaryRole(bot.Role) ||
            bot.BotsController?.BotGame?.TryCast<LocalGame>() == null) return;
        if (!(state.RealCueHistory ??= new ConsumedCueWindow(16)).TryConsume(cue.Sequence)) return;
        if (cue.FromNpc && !GameSoundPolicy.IsKnownOpponent(cue.Source, bot.Memory?.GoalEnemy?.ProfileId)) return;
        var traits = GetJourneyTraits(state);
        var attention = GameSoundPolicy.Attention(traits.Curiosity, traits.Caution, traits.Fatigue);
        if (attention == SoundAttention.None) return;
        state.SoundAttention = attention;
        state.SoundUntil = now + GameSoundPolicy.AttentionSeconds(attention);
        state.SoundPending = true;
        state.SoundSource = cue.Source ?? "";
        state.SoundFromNpc = cue.FromNpc;
        state.SoundCueVirtual = false;
        state.SoundChoicePending = nativeReceipt && _soundChoices?.Value == true && now >= state.NextSoundChoice &&
            GameSoundPolicy.IsKnownOpponent(cue.Source, bot.Memory?.GoalEnemy?.ProfileId);
        state.SoundChoiceExpires = now + 2.5;
        if (cue.FromNpc) _npcAttention++;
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
        ResetSoundResponses();
        ResetVirtualCues();
        ResetAlternativeAudio();
        _npcMedical = _npcReload = _npcReceipts = _npcCorrelated = _npcAttention = 0;
        _soundMedical = _soundReload = _soundUnclassified = _soundNativeReceipts = 0;
        _medicalRecognized = _reloadRecognized = _playbackUnavailable = _sourceUnavailable = _scheduledOnly = 0;
        _hearingCallbacks = _hearingNegative = _hearingType = _hearingListenerUnavailable =
            _hearingSourceUnavailable = _hearingOpponentMismatch = 0;
        _soundProbeQueries = _soundProbeAccepted = _soundCorrelated = _soundAttentionCount = 0;
        _soundCurious = _soundCautious = _soundBrief = _soundPriorityOffers = _soundPriorityVisits = 0;
        _soundGroupQuiet = _soundProbeBudget = 0;
        _nextSoundProbe = 0;
        _probeSequence = _probesForCue = 0;
    }

    private static void ReportGameSound()
    {
        if (!PerformanceDiagnostics) return;
        Info($"[GameSound260P2] NPC medical playback={_npcMedical}; NPC reload playback={_npcReload}; NPC known-opponent receipts={_npcReceipts}; NPC correlated={_npcCorrelated}; NPC attention={_npcAttention}");
        Info($"[HearingIngress260P10A] callbacks in context={_hearingCallbacks}; negative={_hearingNegative}; other type={_hearingType}; listener unavailable={_hearingListenerUnavailable}; source unavailable={_hearingSourceUnavailable}; opponent mismatch={_hearingOpponentMismatch}; scheduled only playback={_scheduledOnly}");
        ReportSoundResponses();
        ReportVirtualCues();
        ReportAlternativeAudio();
        Info($"[GameSound250] medical recognized={_medicalRecognized}; reload recognized={_reloadRecognized}; medical playback={_soundMedical}; reload playback={_soundReload}; playback unavailable={_playbackUnavailable}; source unavailable={_sourceUnavailable}; unclassified playback={_soundUnclassified}; native non-shot receipts={_soundNativeReceipts}; correlated receipts={_soundCorrelated}; supplemental hearing queries={_soundProbeQueries}; accepted queries={_soundProbeAccepted}; query cap={_soundProbeBudget}; attention={_soundAttentionCount}; curious={_soundCurious}; cautious={_soundCautious}; brief={_soundBrief}; priority offered={_soundPriorityOffers}; priority processed={_soundPriorityVisits}; ambient speech deferred={_soundGroupQuiet}; individual peers={_individualPeerSelections}; observation fault={_soundFault}; probe fault or slow={_soundProbeFault}");
    }
}
