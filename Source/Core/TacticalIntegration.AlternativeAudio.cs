#nullable enable
using System;
using EFT;
using UnityEngine;

namespace LivingTarkov.Core;

// Three independent routes to actual in-game audio playback. A requested
// animation, private hands action or a matching clip name alone is not a
// hearing event. Existing source-specific native receipt remains mandatory.
public static partial class TacticalIntegration
{
    private static readonly int[] AltCalls = new int[3], AltNpcCalls = new int[3],
        AltRecognized = new int[3], AltVerified = new int[3], AltNew = new int[3], AltUnavailable = new int[3];
    private static readonly bool[] AltFault = new bool[3];
    private static int _ownActionSamples, _ownMedicalEpisodes, _ownReloadEpisodes, _ownActionUnavailable;
    private static bool _ownActionFault;

    internal static void RecordPlayerPointClip(IPlayer player, Vector3 position, AudioClip clip, BetterSource? played) =>
        RecordAlternativePlayback(0, player, position, clip, played);

    internal static void RecordPlayerPointBank(IPlayer player, Vector3 position, BetterSource? played)
    {
        if (!SoundContext || AltFault[1]) return;
        try
        {
            // SoundBank itself does not prove which clip was selected.
            RecordAlternativePlayback(1, player, position, played?.Source1?.clip, played);
        }
        catch (Exception ex) { DisableAlternativeAudio(1, ex); }
    }

    internal static void RecordPlayerInteraction(Player player, AudioClip clip, bool stereo)
    {
        if (!SoundContext || AltFault[2]) return;
        try
        {
            if (player == null || stereo) return; // no first-person-only cues
            var played = player._interactionSource;
            if (played == null) { AltCalls[2]++; AltUnavailable[2]++; return; }
            // This entry point returns void, so require the actual source's
            // selected clip to equal the call's argument before acceptance.
            RecordAlternativePlayback(2, player, played.Position, clip, played);
        }
        catch (Exception ex) { DisableAlternativeAudio(2, ex); }
    }

    private static void RecordAlternativePlayback(int route, IPlayer? player, Vector3 position,
        AudioClip? clip, BetterSource? played)
    {
        if (!SoundContext || AltFault[route]) return;
        try
        {
            AltCalls[route]++;
            if (player != null && player.IsAI) AltNpcCalls[route]++;
            var kind = ResolvePointAudioKind(player, GameSoundPolicy.Classify(clip?.name));
            if (kind == GameSoundKind.None || clip == null) return;
            AltRecognized[route]++;
            if (!TrySoundSource(player, out string profile, out bool npc) || player == null || played == null ||
                !Finite(position) || !Finite(player.Position)) { AltUnavailable[route]++; return; }
            if (played.PlayBackState == BetterSource.EPlayBackState.Scheduled) _scheduledOnly++;
            bool playing = ConfirmedCurrentPlayback(played, clip);
            bool exactIfRequired = playing; // Every accepted source must actually play the exact clip.
            if (!GameSoundPolicy.AcceptAlternativePlayback(true, playing, exactIfRequired,
                (position - player.Position).sqrMagnitude, played.BaseVolume))
            { AltUnavailable[route]++; return; }
            AltVerified[route]++;
            // Extra hearing queries remain disabled. The result is only paired
            // with an actual native receipt of the same identified character.
            if (RecordVerifiedSound(profile, npc, kind, Now, position, 0)) AltNew[route]++;
        }
        catch (Exception ex) { DisableAlternativeAudio(route, ex); }
    }

    private static void DisableAlternativeAudio(int route, Exception ex)
    {
        AltFault[route] = true;
        Warn("Optional alternative audio route " + route + " disabled: " + ex.GetType().Name);
    }

    // Diagnostic only. Sample an NPC's own native action state separately
    // from emitted audio; never use these hidden operations as another NPC's
    // hearing evidence or as a trigger for a response.
    private static void SampleOwnAudioActions(BotOwner bot, BotState state, double now)
    {
        if (!SoundContext || _ownActionFault || now < state.NextActionSample) return;
        state.NextActionSample = now + (VirtualCueActive ? (LowImpact ? 2 : 1.25) : (LowImpact ? 3 : 2));
        try
        {
            var medicine = bot.Medecine;
            var reload = bot.WeaponManager?.Reload;
            if (medicine == null || reload == null)
            { state.ActionSampleKnown = false; _ownActionUnavailable++; return; }
            bool medical = medicine.Using, reloading = reload.Reloading;
            if (now >= state.NextOwnedActionAudioSample)
            {
                state.NextOwnedActionAudioSample = now + (LowImpact ? 3 : 2);
                SampleOwnedActionAudio(bot, state, now, medical, reloading);
            }
            _ownActionSamples++;
            // The first sample is a baseline; only a known rising edge is
            // evidence of a newly observed fictional action.
            bool newMedical = medical && state.ActionSampleKnown && !state.LastOwnMedical;
            bool newReload = reloading && state.ActionSampleKnown && !state.LastOwnReload;
            if (newMedical) _ownMedicalEpisodes++;
            if (newReload) _ownReloadEpisodes++;
            EmitVirtualCue(bot, state, now, newMedical, newReload);
            state.ActionSampleKnown = true;
            state.LastOwnMedical = medical;
            state.LastOwnReload = reloading;
        }
        catch (Exception ex)
        {
            _ownActionFault = true;
            Warn("Optional own action sample disabled: " + ex.GetType().Name);
        }
    }

    private static void ResetAlternativeAudio()
    {
        ResetOwnedAudio();
        _ownActionFault = false;
        _ownActionSamples = _ownMedicalEpisodes = _ownReloadEpisodes = _ownActionUnavailable = 0;
        Array.Clear(AltCalls); Array.Clear(AltNpcCalls); Array.Clear(AltRecognized);
        Array.Clear(AltVerified); Array.Clear(AltNew); Array.Clear(AltUnavailable); Array.Clear(AltFault);
    }

    private static void ReportAlternativeAudio()
    {
        ReportOwnedAudio();
        Info($"[OwnAction260P3] samples={_ownActionSamples}; observed medical episodes={_ownMedicalEpisodes}; observed reload episodes={_ownReloadEpisodes}; unavailable={_ownActionUnavailable}; fault={_ownActionFault}");
        string[] labels = { "point clip", "point bank", "interaction" };
        for (int i = 0; i < labels.Length; i++)
            Info($"[AltAudio260P3] route={labels[i]}; calls={AltCalls[i]}; NPC calls={AltNpcCalls[i]}; recognized={AltRecognized[i]}; verified={AltVerified[i]}; new cues={AltNew[i]}; unavailable={AltUnavailable[i]}; fault={AltFault[i]}");
    }
}
