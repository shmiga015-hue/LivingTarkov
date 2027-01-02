#nullable enable
using System;
using System.Diagnostics;
using EFT;
using EFT.Interactive;
using Il2CppInterop.Runtime;

namespace LivingTarkov.Core;

public static partial class TacticalIntegration
{
    private static double _nextExitPermission, _nextExitPathQuery;
    private static int _exitPermissionUnknown, _exitPermissionDenied, _exitPermissionAllowed, _exitPermissionBudget, _exitPathBudget;
    private static bool _exitPermissionFault;

    private static ExitPermission ReadExitPermission(BotOwner bot, BotState state, ExfiltrationPoint physical, double now)
    {
        if (_exitPermissionFault || now < _nextExitPermission)
        { _exitPermissionBudget++; return ExitPermission.Unknown; }
        _nextExitPermission = now + (LowImpact ? 3 : 1.5);
        long started = Stopwatch.GetTimestamp();
        ExitPermission result = ExitPermission.Unknown;
        try
        {
            var profile = bot.Profile;
            var player = bot.GetPlayer;
            var controller = _world?.ExfiltrationController;
            if (profile?.Info == null || player == null || controller == null || string.IsNullOrEmpty(state.ProfileId) ||
                state.ProfileId != bot.ProfileId || profile.ProfileId != bot.ProfileId || player.ProfileId != bot.ProfileId ||
                !MapExitPolicy.SideMatches(RoleExitSide(bot.Role), ProfileExitSide(profile.Info.Side)))
                return result;
            if (!GeometryTrigger(physical, out _, out bool conditional) || conditional)
            { result = ExitPermission.Denied; return result; }
            if (RoleExitSide(bot.Role) == NpcExitSide.Scav)
            {
                var scav = physical.TryCast<ScavExfiltrationPoint>();
                var ids = scav?.EligibleIds;
                if (ids == null || ids.Count > 256) return result;
                result = ids.Contains(state.ProfileId) ? ExitPermission.Eligible : ExitPermission.Denied;
                return result;
            }
            bool captured = CapturedSpawnEntries.TryGetValue(state.ProfileId, out var captureEntry);
            var entryEvidence = MapExitPolicy.ResolveEntry(profile.Info.EntryPoint, player.SpawnPoint?.Infiltration,
                bot.Infiltration, captureEntry, out var entry);
            if ((captured && string.IsNullOrEmpty(captureEntry)) ||
                entryEvidence == ExitEntryEvidence.Missing || entryEvidence == ExitEntryEvidence.Conflict) return result;
            var eligible = entryEvidence == ExitEntryEvidence.Profile ? controller.EligiblePoints(profile) : controller.EligiblePoints(entry!);
            if (eligible == null || eligible.Length > 32) return result;
            foreach (var point in eligible)
            {
                if (Stopwatch.GetElapsedTime(started).TotalMilliseconds > 2) return result;
                if (point != null && point.Pointer == physical.Pointer)
                { result = ExitPermission.Eligible; return result; }
            }
            result = ExitPermission.Denied;
            return result;
        }
        catch (Exception ex)
        {
            _exitPermissionFault = true;
            Warn("Optional personal exit eligibility disabled: " + ex.GetType().Name);
            return ExitPermission.Unknown;
        }
        finally
        {
            if (result == ExitPermission.Eligible) _exitPermissionAllowed++;
            else if (result == ExitPermission.Denied) _exitPermissionDenied++;
            else _exitPermissionUnknown++;
            if (GeometryStagePolicy.IsSlow(Stopwatch.GetElapsedTime(started).TotalMilliseconds))
                _nextExitPermission = now + 30;
        }
    }

    private static readonly ExitPathQueryLedger ExitPathLedger = new();
    private static int _exitRaidQuotaBlocked;

    private static bool CanReserveExitQueries(bool priority, int segments) =>
        ExitPathLedger.CanReserve(priority, segments);

    private static bool ReserveExitPathQuery(double now, bool priority = false, bool graphSegment = false)
    {
        // Preserve the remaining validated chain budget across interleaved direct work.
        int reserved = graphSegment ? 0 : PendingGraphQueryReservation(priority);
        if (!ExitPathLedger.CanReserveOutside(priority, reserved)) { _exitRaidQuotaBlocked++; return false; }
        if (now < _nextExitPathQuery) { _exitPathBudget++; return false; }
        _nextExitPathQuery = now + (LowImpact ? 1.5 : .8);
        // Consume once before entering the native call, even on exception.
        return ExitPathLedger.TryReserve(priority);
    }

    private static void ResetExitPermission()
    {
        _nextExitPermission = _nextExitPathQuery = 0;
        ExitPathLedger.Reset(); _exitRaidQuotaBlocked = 0;
        _exitPermissionUnknown = _exitPermissionDenied = _exitPermissionAllowed = _exitPermissionBudget = _exitPathBudget = 0;
        _exitPermissionFault = false;
    }

    private static void ReportExitPermission() =>
        Info($"[ExitPermission260P8] eligible={_exitPermissionAllowed}; denied={_exitPermissionDenied}; unknown={_exitPermissionUnknown}; budget={_exitPermissionBudget}; shared path gate={_exitPathBudget}; total player-roster priority path reservations={ExitPathLedger.PriorityUsed}; total diagnostic path reservations={ExitPathLedger.DiagnosticUsed}; total raid quota blocked={_exitRaidQuotaBlocked}; fault={_exitPermissionFault}");
}
