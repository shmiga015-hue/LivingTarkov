#nullable enable
using System;
using EFT;
using BotCurrentTactic = global::BotsGroup.BotCurrentTactic;

namespace LivingTarkov.Core;

// Private game-only adapter. A cue never creates a target, changes native
// perception or cancels an action selected by the original game. The only
// new write is releasing a temporary hold previously requested by this mod.
public static partial class TacticalIntegration
{
    private static bool _soundResponseFault;
    private static int _responseObserved, _responseResume, _responseNativeAlready,
        _responseBusy, _responseOther, _responseExpired, _responseNpc, _responsePlayer;
    private static int _responseRequested, _responseAttackObserved, _responseMovementObserved, _responseSprintObserved;
    private static double _nextSoundResponse;

    private static bool TrySoundResponse(BotOwner bot, BotState state, double now,
        bool decisionKnown, BotLogicDecision decision)
    {
        if (_soundResponseFault || _soundChoices?.Value != true || !SoundContext)
            return false;
        try
        {
            ObserveSoundResponse(bot, state, now);
            if (!state.SoundChoicePending) return false;
            // Single consumption: do not retry an unsafe or missed opportunity.
            state.SoundChoicePending = false;
            if (now > state.SoundChoiceExpires || !SoundAware(state, now))
            { _responseExpired++; return false; }
            var memory = bot.Memory;
            var enemy = memory?.GoalEnemy;
            var tactic = bot.Tactic;
            if (memory == null || enemy == null || tactic == null || !enemy.HaveSeenPersonal ||
                !GameSoundPolicy.IsKnownOpponent(state.SoundSource, enemy.ProfileId))
            { _responseOther++; return false; }
            state.NextSoundChoice = now + 5;
            if (state.SoundCueVirtual) _virtualChoices++;
            else if (state.SoundFromNpc) _responseNpc++; else _responsePlayer++;
            var traits = GetJourneyTraits(state);
            if (GameSoundPolicy.ChooseResponse(traits.Curiosity, traits.Caution, traits.Fatigue,
                ProfileRandom.Next(ref state.SoundRandomState, 100)) == SoundChoice.Observe)
            { _responseObserved++; return false; }
            _responseResume++;
            // Observe an existing Attack state rather than renewing it or
            // interfering with native actions. Never treat it as a new request.
            if (tactic.Tactic == BotCurrentTactic.Attack)
            { _responseNativeAlready++; BeginSoundOutcome(state, now); return false; }

            // Protect, group orders, healing, reload, shooting, active paths,
            // and any unknown state always keep their native priority. Do not
            // shorten native timers, or any hold other than one we requested.
            var mover = bot.Mover;
            var requests = bot.BotRequestController;
            var weapon = bot.WeaponManager;
            var group = bot.BotsGroup;
            bool ownHold = decisionKnown && decision == BotLogicDecision.holdPosition &&
                tactic.Tactic == BotCurrentTactic.Ambush && state.RequestedTactic == BotCurrentTactic.Ambush &&
                !state.TacticPending && state.TacticObserveUntil > now && state.RequestedTacticEnemy == enemy.ProfileId;
            bool healthy = state.HealthKnown && !state.Wounded && !memory.IsUnderFire && !memory.IsHit(6f);
            bool free = !state.TrackingOwnMove && !state.PreparedCover && mover != null && !mover.IsMoving &&
                !mover.HasPathAndNoComplete && !mover.Pause && !mover.Blocked && mover.CurrentState == global::EBotMoverState.Default &&
                requests != null && requests.CurRequest == null && !requests.HaveActivatedRequests();
            bool ready = bot.Medecine != null && !bot.Medecine.Using && bot.ShootData != null && !bot.ShootData.Shooting &&
                weapon != null && weapon.Reload != null && !weapon.Reload.Reloading && !weapon.IsChangingWeapon && weapon.IsWeaponReady;
            if (!GameSoundPolicy.MayReleaseOwnHold(true, ownHold, group != null && group.MembersCount == 1,
                free, healthy, ready, now >= _nextSoundResponse))
            { _responseBusy++; return false; }

            // Native BotTacticData.SetTactic accepts the existing game state.
            // The engine alone decides what animation and movement follow.
            _nextSoundResponse = now + (LowImpact ? 2 : 1);
            RequestTactic(bot, state, BotCurrentTactic.Attack, now, 3f);
            if (state.SoundCueVirtual) _virtualNativeRequests++; else _responseRequested++;
            BeginSoundOutcome(state, now);
            return true;
        }
        catch (Exception ex)
        {
            _soundResponseFault = true;
            Warn("Optional sound response disabled: " + ex.GetType().Name);
            return false;
        }
    }

    private static void BeginSoundOutcome(BotState state, double now)
    {
        state.SoundOutcomeUntil = now + 5;
        state.SoundOutcomeSource = state.SoundSource;
        state.SoundOutcomeAttack = state.SoundOutcomeMove = state.SoundOutcomeSprint = false;
    }

    private static void ObserveSoundResponse(BotOwner bot, BotState state, double now)
    {
        if (state.SoundOutcomeUntil <= now) return;
        if (!GameSoundPolicy.IsKnownOpponent(state.SoundOutcomeSource, bot.Memory?.GoalEnemy?.ProfileId))
        { state.SoundOutcomeUntil = 0; return; }
        // These are observations, not proof this mod caused the action, and
        // not measurements of damage or successful attacks.
        if (!state.SoundOutcomeAttack && bot.Tactic?.Tactic == BotCurrentTactic.Attack)
        { state.SoundOutcomeAttack = true; _responseAttackObserved++; }
        var mover = bot.Mover;
        if (mover == null) return;
        if (!state.SoundOutcomeMove && mover.IsMoving)
        { state.SoundOutcomeMove = true; _responseMovementObserved++; }
        if (!state.SoundOutcomeSprint && mover.IsMoving && mover.Sprinting)
        { state.SoundOutcomeSprint = true; _responseSprintObserved++; }
    }

    private static void ResetSoundResponses()
    {
        _soundResponseFault = false;
        _nextSoundResponse = 0;
        _responseObserved = _responseResume = _responseNativeAlready = _responseBusy = _responseOther = _responseExpired = 0;
        _responseNpc = _responsePlayer = _responseRequested = _responseAttackObserved = _responseMovementObserved = _responseSprintObserved = 0;
    }

    private static void ReportSoundResponses() => Info($"[SoundResponse260P2] player choices={_responsePlayer}; NPC choices={_responseNpc}; observe={_responseObserved}; reconsider={_responseResume}; already native Attack={_responseNativeAlready}; busy or unsafe={_responseBusy}; unknown opponent={_responseOther}; expired={_responseExpired}; native Attack requests={_responseRequested}; Attack state observed={_responseAttackObserved}; moving observed={_responseMovementObserved}; sprinting observed={_responseSprintObserved}; fault={_soundResponseFault}");
}
