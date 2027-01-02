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
// Existing game-native movement integration; no new behavior in 2.4.0.
public static partial class TacticalIntegration
{

    private static void ApplyNativeTactics(BotOwner bot, BotState state, double now)
    {
        var memory = bot.Memory;
        var tactic = bot.Tactic;
        if (memory == null || tactic == null)
            return;
        ObserveTactic(bot, state, now);
        if (state.Adaptation > 0 && now >= state.NextAdaptationDecay)
        {
            state.Adaptation--;
            state.NextAdaptationDecay = now + 90;
        }

        TrackOwnMove(bot, state, now);
        var enemy = memory.GoalEnemy;
        GroupState? squad = ObserveSquad(bot, state, now);
        HumanObserve(bot, state, squad, now);
        if (enemy == null)
        {
            state.EnemyId = "";
            state.SoundChoicePending = false;
            state.SoundOutcomeUntil = 0;
            ObserveNativePace(bot, state, now, false, default);
            state.LastVisible = double.NegativeInfinity;
            state.IdleSince = 0;
            state.CoverIdleSince = state.CoverIdleLast = 0;
            if (state.PreparedCover)
            {
                ClearPreparedCover(state, true);
                _preparedAbandoned++;
            }

            // Target disappearance alone is not proof of failure. Observe our
            // last destination first, and let the native route finish or expire.
            if (ReleaseFeatures.ExperimentalExitMovement && TryGraphApproach(bot, state, now)) return;
            if (state.TrackingOwnMove || SoundAware(state, now))
                return;
            if (IdleGoals && !_localGoalFailed)
            {
                try
                {
                    TryLocalGoal(bot, state, now, squad);
                }
                catch (Exception ex)
                {
                    _localGoalFailed = true;
                    CancelAmbientTracking(state);
                    Warn("[AdvancedAI] Local goals disabled for this raid: " + ex.GetType().Name);
                }
            }
            else
            {
                state.QuietSince = 0;
                CancelAmbientTracking(state);
            }

            return;
        }

        // A native encounter interrupts planning, not the game's mover.
        if (state.GraphApproach?.Pending == true) AbandonGraphApproach(state);
        // A live native combat target always supersedes our quiet objective.
        state.QuietSince = 0;
        state.QuietFallbackSince = 0;
        state.QuietFallbackLast = 0;
        ClearClusterQuiet(state);
        ClearPeaceQuiet(state);
        CancelAmbientTracking(state);
        string enemyId = enemy.ProfileId ?? "";
        if (string.IsNullOrEmpty(enemyId))
            return;
        if (state.EnemyId != enemyId)
        {
            state.EnemyId = enemyId;
            ObserveNativePace(bot, state, now, false, default);
            if (state.PreparedCover)
            {
                ClearPreparedCover(state, true);
                _preparedAbandoned++;
            }

            state.CoverIdleSince = state.CoverIdleLast = 0;
            state.RejectedUntil = state.PreviousRejectedUntil = 0;
            state.FailStreak = 0;
            state.CoverSearchTier = 0;
            state.IdleSince = 0;
            if (state.TrackingOwnMove && state.MovePurpose == MoveKind.Combat)
            {
                _combatInterrupted++;
                if (state.NativeCoverMove)
                    _coverInterrupted++;
            }

            state.TrackingOwnMove = false;
            state.MovePurpose = MoveKind.None;
            state.LastVisible = double.NegativeInfinity;
        }

        bool visible = enemy.IsVisible;
        if (visible && enemy.HaveSeenPersonal)
            state.LastVisible = now;
        ObserveHealth(bot, state, now);
        int temperament = state.Character;
        var traits = TraitsFor(state);
        bool wounded = !_healthSensorFailed && state.HealthKnown && state.Wounded;
        bool underFire = memory.IsUnderFire;
        bool recentHit = memory.IsHit(6f);
        state.AiRestStreak = 0;
        // Supplementary planning must not infer a visually known opponent
        // from the native roster. Native AI remains free to hear/react.
        if (AiFair && !enemy.HaveSeenPersonal && !underFire && !recentHit)
        {
            _aiFairDeferred++;
            ObserveNativePace(bot, state, now, false, default);
            state.CoverIdleSince = state.CoverIdleLast = 0;
            return;
        }

        var mover = bot.Mover;
        if (mover == null || mover.IsMoving)
            state.IdleSince = 0;
        else if (state.IdleSince == 0)
            state.IdleSince = now;
        ObservePreparedCover(bot, state, now, squad);
        // Native cover actions run regardless of the tactical Attack/Protect
        // flag. They may occur with a visible enemy: don't replace their path,
        // only recover a confirmed stopped action that has no active route.
        bool decisionKnown = TryNativeDecision(bot, out var nativeDecision);
        ObserveNativePace(bot, state, now, decisionKnown, nativeDecision);
        if (ReleaseFeatures.ExperimentalActionAudio && TrySoundResponse(bot, state, now, decisionKnown, nativeDecision)) return;
        if (decisionKnown && NativeCoverDecision(nativeDecision))
        {
            TryRecoverCoverAction(bot, state, now, squad, enemy.PersonalLastPos, enemy.HaveSeenPersonal, visible, wounded, nativeDecision, false);
            return;
        }

        // Own decision: the engine does not have to select a cover node first.
        // On a confirmed stationary hold, choose a cover objective from the
        // mod and hand it to the native navigation API. Never interrupt shooting,
        // a visible contact, an active path or a native task.
        if (decisionKnown && OwnCoverDecision(nativeDecision) && AutonomousCoverEligible(bot, state, now))
        {
            TryRecoverCoverAction(bot, state, now, squad, enemy.PersonalLastPos, true, false, wounded, nativeDecision, true);
            if (state.TrackingOwnMove)
                return;
        }
        else
            state.CoverIdleSince = state.CoverIdleLast = 0;
        if (now < state.NextDecision || tactic.Tactic != BotCurrentTactic.Attack || state.TrackingOwnMove)
            return;
        // Do not change tactics during a native request or while healing.
        if (bot.BotRequestController?.CurRequest != null || bot.Medecine == null || bot.Medecine.Using)
            return;
        var group = bot.BotsGroup;
        // Native or voluntarily associated group. The existing native group
        // remains responsible for actual enemies, requests and movement.
        GroupState? groupState = squad;
        bool outnumbered = false;
        if (groupState != null && group != null && group.MembersCount > 1 && !_pressureSensorFailed)
        {
            if (now >= groupState.NextPressure)
            {
                groupState.NextPressure = now + 5;
                try
                {
                    // Native group-level active-enemy estimate, not the roster of
                    // all spawned characters and not hidden player coordinates.
                    var active = group.CurrentEnemies;
                    groupState.Outnumbered = active != null && active.ActiveEnemies > group.MembersCount;
                }
                catch (Exception ex)
                {
                    _pressureSensorFailed = true;
                    groupState.Outnumbered = false;
                    Warn("[AdvancedAI] Group pressure sensor skipped: " + ex.GetType().Name);
                }
            }

            outnumbered = !_pressureSensorFailed && groupState.Outnumbered;
        }
        else if (group != null && !_pressureSensorFailed)
        {
            if (now >= state.NextSoloPressure)
            {
                state.NextSoloPressure = now + 7;
                try
                {
                    var active = group.CurrentEnemies;
                    state.SoloOutnumbered = active != null && active.ActiveEnemies > Math.Max(1, group.MembersCount);
                }
                catch (Exception ex)
                {
                    _pressureSensorFailed = true;
                    state.SoloOutnumbered = false;
                    Warn("[AdvancedAI] Solo pressure sensor skipped: " + ex.GetType().Name);
                }
            }

            outnumbered = !_pressureSensorFailed && state.SoloOutnumbered;
        }

        // An optional additional survival preference; never interrupt
        // shooting, medicine, an active path or a request for this new action.
        bool survival = AiPersona && wounded && enemy.HaveSeenPersonal && (visible || now - state.LastVisible <= RecentContact) && !memory.IsInCover && mover != null && !mover.IsMoving && !mover.HasPathAndNoComplete && !mover.Pause && !mover.Blocked && mover.CurrentState == global::EBotMoverState.Default && bot.ShootData != null && !bot.ShootData.Shooting && bot.BotRequestController != null && !bot.BotRequestController.HaveActivatedRequests();
        if (survival && !underFire && !recentHit)
        {
            RequestTactic(bot, state, BotCurrentTactic.Protect, now, 8f);
            _healthDefenses++;
            _aiSurvivalProtect++;
            FirstAction("Survival protection requested");
            return;
        }

        // Native Protect is preferred when the NPC is pressured or wounded.
        // Personality changes prioritization, not damage, accuracy or perception.
        if (!memory.IsInCover && (underFire || ((wounded || temperament == 0 || outnumbered) && recentHit)))
        {
            RequestTactic(bot, state, BotCurrentTactic.Protect, now, wounded ? 8f : 6f);
            if (wounded)
                _healthDefenses++;
            if (outnumbered)
                _pressureDefenses++;
            FirstAction(wounded ? "Health-aware Protect requested" : "Protect requested");
            return;
        }

        bool recentContact = now - state.LastVisible <= RecentContact;
        if (!recentContact || visible || enemy.CanShoot)
            return;
        if (groupState != null && groupState.SupportUntil > now && groupState.EnemyId == enemyId && groupState.MovingBot != bot.Id
            && memory.IsInCover && States.TryGetValue(groupState.MovingBot, out var movingState) && movingState.TrackingOwnMove
            && movingState.MovePurpose == MoveKind.Combat && movingState.MoveObserved && movingState.RouteMatched)
        {
            RequestTactic(bot, state, BotCurrentTactic.Ambush, now, 5f);
            _supportOrders++;
            FirstAction("Ambush requested");
            return;
        }

        // Each profile chooses different bounded native behavior after loss of contact.
        // Health, previous unsuccessful requests and temperament affect the next choice.
        if (memory.IsInCover && !underFire && (wounded || temperament == 0 || state.Adaptation >= 2) && state.IdleSince != 0
            && now - state.IdleSince >= 4 && enemy.HaveSeenPersonal)
        {
            int preferWait = wounded ? 90 : temperament == 0 ? 75 : 55;
            if (Roll(state, 100) < preferWait)
            {
                RequestTactic(bot, state, BotCurrentTactic.Ambush, now, wounded ? 7f : 5f);
                FirstAction("Personality native hold requested");
                return;
            }
        }

        // A non-cover combat node must not be forced into an unrelated path.
        // Request the game's existing protection tactic once, then wait for
        // its native cover action. Cover recovery below is the only direct
        // combat navigation entry point.
        if (!CoverRecovery || _coverMoveFailed || _routeSensorFailed || !EnableGroupReposition || underFire
            || !enemy.HaveSeenPersonal || memory.IsInCover || mover == null || mover.IsMoving || mover.HasPathAndNoComplete
            || mover.Pause || mover.Blocked || mover.CurrentState != global::EBotMoverState.Default || state.IdleSince == 0
            || now - state.IdleSince < 3 || now < state.NextCoverIntent || bot.BotRequestController == null
            || bot.BotRequestController.CurRequest != null || bot.BotRequestController.HaveActivatedRequests()
            || bot.ShootData == null || bot.ShootData.Shooting)
            return;
        if (groupState != null)
        {
            if (groupState.NextMove > now)
                return;
            if (groupState.PreferredMoverId >= 0)
            {
                if (!groupState.CommandPending || groupState.CommandEnemy != enemyId)
                {
                    groupState.CommandPending = true;
                    groupState.CommandEnemy = enemyId;
                    groupState.CommandUntil = now + 3;
                    _commandWindows++;
                }

                if (now < groupState.CommandUntil && bot.Id != groupState.PreferredMoverId)
                    return;
            }
        }

        state.NextCoverIntent = now + Math.Max(15, traits.ThinkDelay);
        // Leave destination selection to the game.
        if (_coverMoveFailed)
            return;
        RequestTactic(bot, state, BotCurrentTactic.Protect, now, 8f);
        _coverIntent++;
        FirstAction("Native cover intent requested");
    }
}
