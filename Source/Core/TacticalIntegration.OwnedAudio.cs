#nullable enable
using System;
using EFT;
using Il2CppInterop.Runtime;
using UnityEngine;

namespace LivingTarkov.Core;

// Native point event context and already-playing NPC-owned audio. No hidden
// action state is used as another character's sensory evidence, no culling
// mode is changed, and the original source-specific hearing receipt remains
// mandatory before any optional NPC response.
public static partial class TacticalIntegration
{
    public readonly record struct PointSoundScope(string? Profile, GameSoundKind Kind, double At);
    private static PointSoundScope _pointScope;
    private static bool _pointScopeFault, _ownedAudioFault;
    private static int _pointEvents, _pointKnownNpc, _pointScoped, _ownedActionChecks, _ownedFullVirtual,
        _ownedNoVirtual, _ownedUnknownMode, _ownedProbes, _ownedSourceMissing, _ownedSourceVirtual,
        _ownedPlaying, _ownedClassified, _ownedEarlyVerified, _ownedUnique;
    private static double _nextOwnedProbe;

    internal static PointSoundScope OpenPointSoundScope(BaseSoundPlayer instance, string name)
    {
        if (!SoundContext || _pointScopeFault) return default;
        var previous = _pointScope;
        _pointScope = default;
        try
        {
            _pointEvents++;
            var kind = GameSoundPolicy.Classify(name);
            if (kind != GameSoundKind.None && instance != null &&
                TrySoundSource(instance.playersBridge?.iPlayer, out string profile, out bool npc))
            {
                _pointScope = new(profile, kind, Now);
                if (npc) _pointKnownNpc++;
            }
        }
        catch (Exception ex) { _pointScopeFault = true; Warn("Optional point audio context disabled: " + ex.GetType().Name); }
        return previous;
    }

    internal static void ClosePointSoundScope(PointSoundScope previous)
    {
        if (Environment.CurrentManagedThreadId == _populationThread) _pointScope = previous;
    }

    private static GameSoundKind ResolvePointAudioKind(IPlayer? player, GameSoundKind clipKind)
    {
        bool sameAndRecent = !_pointScopeFault && player != null && !string.IsNullOrEmpty(_pointScope.Profile) &&
            player.ProfileId == _pointScope.Profile && GameSoundPolicy.Recent(Now, _pointScope.At, .2);
        var result = OwnedAudioPolicy.ResolveScope(clipKind, _pointScope.Kind, sameAndRecent);
        if (sameAndRecent && result != GameSoundKind.None && clipKind == GameSoundKind.None) _pointScoped++;
        return result;
    }

    private static void SampleOwnedActionAudio(BotOwner bot, BotState state, double now, bool medicine, bool reload)
    {
        if (!SoundContext || _ownedAudioFault || (!medicine && !reload)) return;
        try
        {
            var player = bot.GetPlayer;
            if (player == null || player.ProfileId != state.ProfileId) return;
            _ownedActionChecks++;
            var mode = player.AudioCullingMode;
            if (mode == EAudioCullingMode.FullVirtualization) _ownedFullVirtual++;
            else if (mode == EAudioCullingMode.None) _ownedNoVirtual++;
            else _ownedUnknownMode++;
            if (now < _nextOwnedProbe) return;
            _nextOwnedProbe = now + (LowImpact ? 2 : 1);
            _ownedProbes++;
            BetterSource? source = null;
            Vector3 position = player.Position;
            if (medicine) source = player._interactionSource;
            else if (reload)
            {
                // The native firearm controller exposes its own sound player.
                // Read only; never perform or interrupt a weapon operation.
                var firearm = player.HandsController?.TryCast<Player.FirearmController>();
                var soundPlayer = firearm?.WeaponSoundPlayer;
                if (soundPlayer != null && soundPlayer.playersBridge?.iPlayer?.ProfileId == state.ProfileId)
                { source = soundPlayer._clipsSource; position = soundPlayer.WeaponPosition; }
            }
            if (source == null || source.Source1 == null)
            { _ownedSourceMissing++; return; }
            bool virtualized = mode != EAudioCullingMode.None || source.CullingMode != EAudioCullingMode.None;
            if (virtualized) _ownedSourceVirtual++;
            var audio = source.Source1;
            bool playing = source.PlayBackState == BetterSource.EPlayBackState.Playing && audio.isPlaying;
            if (playing) _ownedPlaying++;
            var clip = audio.clip;
            var kind = GameSoundPolicy.Classify(clip?.name);
            if (kind != GameSoundKind.None) _ownedClassified++;
            if (!OwnedAudioPolicy.CanUseOwnedPlayback(virtualized, playing, audio.time, audio.volume, kind) ||
                !TrySoundSource(player, out string profile, out bool npc) || !Finite(position) || !Finite(player.Position) ||
                !GameSoundPolicy.AcceptAlternativePlayback(true, playing, true, (position - player.Position).sqrMagnitude, source.BaseVolume)) return;
            _ownedEarlyVerified++;
            if (RecordVerifiedSound(profile, npc, kind, now, position, 0)) _ownedUnique++;
        }
        catch (Exception ex) { _ownedAudioFault = true; Warn("Optional owned audio observation disabled: " + ex.GetType().Name); }
    }

    private static void ResetOwnedAudio()
    {
        _pointScope = default; _pointScopeFault = _ownedAudioFault = false; _nextOwnedProbe = 0;
        _pointEvents = _pointKnownNpc = _pointScoped = _ownedActionChecks = _ownedFullVirtual = _ownedNoVirtual =
            _ownedUnknownMode = _ownedProbes = _ownedSourceMissing = _ownedSourceVirtual = _ownedPlaying = _ownedClassified =
            _ownedEarlyVerified = _ownedUnique = 0;
    }
    private static void ReportOwnedAudio() => Info($"[OwnedAudio260P4] point events={_pointEvents}; explicit NPC point events={_pointKnownNpc}; scoped playback classifications={_pointScoped}; own action culling checks={_ownedActionChecks}; full virtualization={_ownedFullVirtual}; no virtualization={_ownedNoVirtual}; unknown mode={_ownedUnknownMode}; owned source probes={_ownedProbes}; missing={_ownedSourceMissing}; virtualized sources={_ownedSourceVirtual}; actually playing={_ownedPlaying}; classified={_ownedClassified}; early playback verified={_ownedEarlyVerified}; new cues={_ownedUnique}; event fault={_pointScopeFault}; source fault={_ownedAudioFault}");
}
