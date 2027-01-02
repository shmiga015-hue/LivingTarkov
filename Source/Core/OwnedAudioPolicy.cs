using System;

namespace LivingTarkov.Core;

public static class OwnedAudioPolicy
{
    // Actual rendered audio only, early in the currently selected clip.
    public static bool CanUseOwnedPlayback(bool virtualized, bool playing, float playbackTime,
        float actualVolume, GameSoundKind kind) => !virtualized && playing && kind != GameSoundKind.None &&
        float.IsFinite(playbackTime) && playbackTime >= 0 && playbackTime <= .3f &&
        float.IsFinite(actualVolume) && actualVolume > 0;

    public static GameSoundKind ResolveScope(GameSoundKind clip, GameSoundKind scoped, bool sameSourceAndRecent)
    {
        if (!sameSourceAndRecent || scoped == GameSoundKind.None) return clip;
        if (clip == GameSoundKind.None) return scoped;
        return clip == scoped ? clip : GameSoundKind.None;
    }
}
