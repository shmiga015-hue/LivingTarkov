#nullable enable
using System;
using System.Collections.Generic;
using EFT;

namespace LivingTarkov.Core;

// Passive, bounded native NPC contract observations. No extra search,
// permission creation, departure commands or stateful native calls.
public static partial class TacticalIntegration
{
    private static int _contractProbes, _contractExfilMissing, _contractLeaveMissing, _contractPatrolMissing,
        _contractCached, _contractLeaveComplete, _contractNativeDecision, _contractLeaveTimeUnknown,
        _contractLeaveTimeKnown, _contractPmcConsidered, _contractPmcCalls, _contractPmcTrue, _contractPmcUnavailable, _contractPmcUnknown, _contractPmcSuppressed,
        _contractScavSkipped, _contractProfileMismatch, _contractRoleMismatch, _contractEntryBlankProfile,
        _contractEntryBlankSpawn, _contractEntryBlankOwner, _contractEntryBlankCaptured, _contractScavNullIds,
        _contractScavEmptyIds, _contractScavUnmatched, _contractScavMembership, _contractScavCap;
    private static bool _contractFault;
    private sealed class LeaveWatch
    {
        public readonly int BotId;
        public readonly string Profile;
        public readonly IntPtr OwnerIdentity, DataIdentity;
        public readonly BotLeaveData Data;
        public readonly Action<BotOwner> Handler;
        public readonly LeaveObservationToken Token = new();
        public LeaveWatch(BotOwner bot, BotLeaveData data)
        {
            BotId = bot.Id; Profile = bot.ProfileId; OwnerIdentity = bot.Pointer;
            Data = data; DataIdentity = data.Pointer;
            Handler = owner => ObserveNativeLeaveNotification(this, owner);
        }
    }
    // Process-scoped fail closed: a failed remove may leave the inert delegate
    // inside native state. Do not accumulate delegates across future raids.
    private static bool _leaveWatchPoisoned;
    private static readonly List<LeaveWatch> NativeLeaveWatches = new(24);
    private static int _nativeLeaveWatches, _nativeLeaveWatchFailures, _nativeLeaveNotifications, _nativeLeaveNotificationUnknown,
        _nativeLeaveNotificationCompleted, _nativeLeaveEventThenRemoval, _nativeLeaveWantFlag, _nativeLeaveCanFlag,
        _nativeLeaveSelfFlag, _nativeLeavePointKnown;
    private static int _nativeLeaveAddFailures, _nativeLeaveDetachAttempts, _nativeLeaveDetachFailures,
        _nativeLeaveRepeatedNotifications;
    private static bool _contractSearchInstalled, _contractNodeInstalled;
    private static int _contractSearchHookHits, _contractSearchIgnored, _contractNodeHookHits, _contractNodeIgnored;

    internal static void RecordExitHookInstalled(bool search)
    {
        if (search) _contractSearchInstalled = true; else _contractNodeInstalled = true;
    }

    private static void ObserveNpcContract(BotOwner bot)
    {
        if (_contractFault) return;
        try
        {
            _contractProbes++;
            var exfil = bot.Exfiltration;
            if (exfil == null) { _contractExfilMissing++; _contractLeaveTimeUnknown++; }
            else if (SearchEvidence.LeaveTimeIsUnavailable(exfil.LeaveTime)) _contractLeaveTimeUnknown++;
            else _contractLeaveTimeKnown++;
            var leave = bot.LeaveData;
            if (leave == null) _contractLeaveMissing++;
            else
            {
                if (leave.LeaveComplete) _contractLeaveComplete++;
                // These are exposed interop fields/properties, not a permission contract.
                // Read raw values only on the existing bounded observation sample.
                if (leave.WannaLeave) _nativeLeaveWantFlag++;
                if (leave._canLeave) _nativeLeaveCanFlag++;
                if (leave._canLeaveByMyself) _nativeLeaveSelfFlag++;
                if (Finite(leave._pointToLeave) && leave._pointToLeave.sqrMagnitude > .01f) _nativeLeavePointKnown++;
                TryObserveNativeLeaveEvent(bot, leave);
            }
            var patrol = bot.PatrollingData?.ExfiltrationData;
            if (patrol == null) _contractPatrolMissing++;
            else if (patrol.CachedExfiltrationPoint != null) _contractCached++;
            if (TryNativeDecision(bot, out var decision) &&
                (decision == BotLogicDecision.goToExfiltrationPointNode || decision == BotLogicDecision.leaveMap))
                _contractNativeDecision++;
        }
        catch (Exception ex) { _contractFault = true; Warn("Native NPC contract observation disabled: " + ex.GetType().Name); }
    }

    private static void TryObserveNativeLeaveEvent(BotOwner bot, BotLeaveData leave)
    {
        if (_leaveWatchPoisoned || _nativeLeaveWatches >= 24 || leave.Pointer == IntPtr.Zero || bot.Pointer == IntPtr.Zero ||
            string.IsNullOrEmpty(bot.ProfileId)) return;
        foreach (var existing in NativeLeaveWatches)
            if (existing.DataIdentity == leave.Pointer) return;
        var watch = new LeaveWatch(bot, leave);
        NativeLeaveWatches.Add(watch);
        try
        {
            leave.OnLeave += watch.Handler;
            _nativeLeaveWatches++;
        }
        catch
        {
            _nativeLeaveWatchFailures++;
            _nativeLeaveAddFailures++;
            _leaveWatchPoisoned = true;
            DisableLeaveWatch(watch);
            NativeLeaveWatches.Remove(watch);
            Warn("Optional native leave subscription failed; restart before retry.");
        }
    }

    private static void ObserveNativeLeaveNotification(LeaveWatch watch, BotOwner bot)
    {
        if (!watch.Token.Active || _contractFault) return;
        if (_world == null || _disabled || Environment.CurrentManagedThreadId != _populationThread)
        { System.Threading.Interlocked.Increment(ref _nativeLeaveNotificationUnknown); return; }
        try
        {
            if (bot == null || bot.IsDead || bot.Id != watch.BotId || bot.Pointer != watch.OwnerIdentity ||
                bot.ProfileId != watch.Profile || !States.TryGetValue(bot.Id, out var state) ||
                string.IsNullOrEmpty(state.ProfileId) || state.ProfileId != bot.ProfileId ||
                state.NativeOwnerIdentity != watch.OwnerIdentity)
            { _nativeLeaveNotificationUnknown++; return; }
            var leave = bot.LeaveData;
            if (leave == null || leave.Pointer == IntPtr.Zero)
            { _nativeLeaveNotificationUnknown++; return; }
            if (watch.DataIdentity != leave.Pointer || !NativeLeaveWatches.Contains(watch))
            { _nativeLeaveNotificationUnknown++; return; }
            _nativeLeaveNotifications++;
            if (!watch.Token.MarkFirstNotification()) _nativeLeaveRepeatedNotifications++;
            if (leave.LeaveComplete) _nativeLeaveNotificationCompleted++;
            state.LastNativeLeaveNotification = Now;
            state.LastNativeLeaveNotificationIdentity = leave.Pointer;
            state.LastNativeLeaveNotificationOwner = bot.Pointer;
            // Do not interpret the event name as a resolved exit or alter any native state.
        }
        catch { _nativeLeaveNotificationUnknown++; }
    }

    private static void ObserveRemovalAfterNativeNotification(BotOwner bot, BotState state, double now)
    {
        double notified = state.LastNativeLeaveNotification;
        var identity = state.LastNativeLeaveNotificationIdentity;
        var owner = state.LastNativeLeaveNotificationOwner;
        // A notification can correlate with at most one removal.
        state.LastNativeLeaveNotification = 0;
        state.LastNativeLeaveNotificationIdentity = state.LastNativeLeaveNotificationOwner = IntPtr.Zero;
        if (notified > 0 && now >= notified && now - notified <= 60 && owner != IntPtr.Zero &&
            bot.Pointer == owner && state.NativeOwnerIdentity == owner && identity != IntPtr.Zero &&
            bot.LeaveData?.Pointer == identity && bot.LeaveData.LeaveComplete)
            _nativeLeaveEventThenRemoval++;
    }

    private static bool ObserveNpcNativeDesire(BotOwner bot, BotState state)
    {
        if (state.RoleIndex == 0) { _contractScavSkipped++; return false; }
        _contractPmcConsidered++;
        var exfil = bot.Exfiltration;
        if (exfil == null) { _contractPmcUnavailable++; return false; }
        // The native bool-returning method may have side effects. P10A is passive:
        // do not invoke it to obtain a sample. Its natural invocations need a
        // separately verified owner-bound hook before they can be classified.
        _contractPmcSuppressed++;
        return false;
    }

    private static void DisableLeaveWatch(LeaveWatch watch)
    {
        if (!watch.Token.Deactivate()) return;
        _nativeLeaveDetachAttempts++;
        try { watch.Data.OnLeave -= watch.Handler; }
        catch
        {
            _nativeLeaveWatchFailures++;
            _nativeLeaveDetachFailures++;
            if (!_leaveWatchPoisoned) Warn("Optional native leave detach failed; inert handler, no new subscriptions until restart.");
            _leaveWatchPoisoned = true;
        }
    }

    private static void DetachNativeLeaveWatch(int botId, string profile, IntPtr owner = default)
    {
        for (int i = NativeLeaveWatches.Count - 1; i >= 0; i--)
        {
            var watch = NativeLeaveWatches[i];
            if (watch.BotId != botId || watch.Profile != profile || (owner != IntPtr.Zero && owner != watch.OwnerIdentity)) continue;
            DisableLeaveWatch(watch);
            NativeLeaveWatches.RemoveAt(i);
        }
    }

    private static void DetachAllNativeLeaveWatches()
    {
        foreach (var watch in NativeLeaveWatches) DisableLeaveWatch(watch);
        NativeLeaveWatches.Clear();
    }

    private static void ReportNativeLeaveCleanup(int activeBefore)
    {
        if (!PerformanceDiagnostics || (activeBefore == 0 && _nativeLeaveWatches == 0 && _nativeLeaveAddFailures == 0)) return;
        Info($"[NativeLeaveCleanup260P10A] active before reset={activeBefore}; tracked after detach={NativeLeaveWatches.Count}; successful adds={_nativeLeaveWatches}; add failures={_nativeLeaveAddFailures}; remove attempts={_nativeLeaveDetachAttempts}; remove returned without exception={_nativeLeaveDetachAttempts - _nativeLeaveDetachFailures}; remove failures={_nativeLeaveDetachFailures}; process subscriptions poisoned={_leaveWatchPoisoned}; native removal semantics independently unverified=True");
    }

    private static void ResetNativeContract()
    {
        DetachAllNativeLeaveWatches();
        _nativeLeaveWatches = _nativeLeaveWatchFailures = _nativeLeaveNotifications = _nativeLeaveNotificationUnknown =
            _nativeLeaveNotificationCompleted = _nativeLeaveEventThenRemoval = _nativeLeaveWantFlag =
            _nativeLeaveCanFlag = _nativeLeaveSelfFlag = _nativeLeavePointKnown = 0;
        _nativeLeaveAddFailures = _nativeLeaveDetachAttempts = _nativeLeaveDetachFailures = _nativeLeaveRepeatedNotifications = 0;
        _contractFault = false;
        _contractProbes = _contractExfilMissing = _contractLeaveMissing = _contractPatrolMissing =
            _contractCached = _contractLeaveComplete = _contractNativeDecision = _contractLeaveTimeUnknown =
            _contractLeaveTimeKnown = _contractPmcConsidered = _contractPmcCalls = _contractPmcTrue =
            _contractPmcUnavailable = _contractPmcUnknown = _contractPmcSuppressed = _contractScavSkipped = _contractProfileMismatch = _contractRoleMismatch =
            _contractEntryBlankProfile = _contractEntryBlankSpawn = _contractEntryBlankOwner =
            _contractEntryBlankCaptured = _contractScavNullIds = _contractScavEmptyIds =
            _contractScavUnmatched = _contractScavMembership = _contractScavCap = 0;
        System.Threading.Interlocked.Exchange(ref _contractSearchHookHits, 0);
        System.Threading.Interlocked.Exchange(ref _contractSearchIgnored, 0);
        System.Threading.Interlocked.Exchange(ref _contractNodeHookHits, 0);
        System.Threading.Interlocked.Exchange(ref _contractNodeIgnored, 0);
        // Hook installation status is process-scoped and must survive raid reset.
    }

    private static void ReportNativeContract()
    {
        Info($"[NpcContract260P10] probes={_contractProbes}; missing exfil data={_contractExfilMissing}; missing leave data={_contractLeaveMissing}; missing patrol exit data={_contractPatrolMissing}; cached native point={_contractCached}; LeaveComplete={_contractLeaveComplete}; native exit decision={_contractNativeDecision}; raw leave time unknown={_contractLeaveTimeUnknown}; raw leave time available={_contractLeaveTimeKnown}; fault={_contractFault}");
        Info($"[NativeLeaveData260P10] raw wants flag true={_nativeLeaveWantFlag}; raw can leave flag true={_nativeLeaveCanFlag}; raw can leave self true={_nativeLeaveSelfFlag}; raw nonzero leave point={_nativeLeavePointKnown}; installed observations={_nativeLeaveWatches}; failed watches={_nativeLeaveWatchFailures}; process subscriptions poisoned={_leaveWatchPoisoned}; native OnLeave notifications={_nativeLeaveNotifications}; repeated valid notifications (not unique exits)={_nativeLeaveRepeatedNotifications}; unknown notification={_nativeLeaveNotificationUnknown}; notification with LeaveComplete={_nativeLeaveNotificationCompleted}; notification then matching removal={_nativeLeaveEventThenRemoval}; permission inferred=False");
        Info($"[NpcDesire260P10] PMC considered={_contractPmcConsidered}; native WannaLeave calls={_contractPmcCalls}; true={_contractPmcTrue}; false={_contractPmcCalls - _contractPmcTrue - _contractPmcUnknown}; unknown={_contractPmcUnknown}; deliberate passive skips={_contractPmcSuppressed}; unavailable={_contractPmcUnavailable}; Scav skipped={_contractScavSkipped}");
        Info($"[NativeEntryContract260P10] missing or mismatched profile={_contractProfileMismatch}; role mismatch={_contractRoleMismatch}; blank profile entry={_contractEntryBlankProfile}; blank spawn entry={_contractEntryBlankSpawn}; blank owner entry={_contractEntryBlankOwner}; blank capture={_contractEntryBlankCaptured}; Scav null ids={_contractScavNullIds}; empty ids={_contractScavEmptyIds}; nonmember={_contractScavUnmatched}; member={_contractScavMembership}; capped ids={_contractScavCap}");
        Info($"[ExitHooks260P10] legacy layer and leader enabled={ReleaseFeatures.LegacyExitGridDiagnostics}; search installed={_contractSearchInstalled}; search prefix hits={_contractSearchHookHits}; search ignored context={_contractSearchIgnored}; node installed={_contractNodeInstalled}; node hits={_contractNodeHookHits}; node ignored context={_contractNodeIgnored}; exit movement enabled={ReleaseFeatures.ExperimentalExitMovement}");
    }
}
