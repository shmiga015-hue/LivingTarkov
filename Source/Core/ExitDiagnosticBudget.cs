namespace LivingTarkov.Core;

// Shared fixed raid limits. Diagnostic work cannot spend the reserved
// personal-eligibility budget. No inference of native permission.
public static class ExitDiagnosticBudget
{
    public static bool MayQueue(bool priority, int priorityJobs, int diagnosticJobs) =>
        priorityJobs >= 0 && diagnosticJobs >= 0 && priorityJobs < 5 && diagnosticJobs < 3 &&
        (priority ? priorityJobs < 4 : diagnosticJobs < 2);

    public static bool CanValidate(bool priority, int priorityUsed, int diagnosticUsed, int segments) =>
        priorityUsed >= 0 && diagnosticUsed >= 0 && segments > 0 && segments <= 16 &&
        priorityUsed <= 16 && diagnosticUsed <= 8 && (priority ? priorityUsed + segments <= 16 : diagnosticUsed + segments <= 8);
}


// Main-thread only: one ledger shared by physical, graph, fallback and connector paths.
public sealed class ExitPathQueryLedger
{
    public int PriorityUsed { get; private set; }
    public int DiagnosticUsed { get; private set; }
    public bool CanReserve(bool priority, int segments) =>
        ExitDiagnosticBudget.CanValidate(priority, PriorityUsed, DiagnosticUsed, segments);
    public bool CanReserveOutside(bool priority, int reserved) =>
        reserved >= 0 && reserved < 16 && CanReserve(priority, reserved + 1);
    public bool TryReserve(bool priority)
    {
        if (!CanReserve(priority, 1)) return false;
        if (priority) PriorityUsed++; else DiagnosticUsed++;
        return true;
    }
    public void Reset() { PriorityUsed = DiagnosticUsed = 0; }
}

// Invalidation must precede any potentially throwing interop remove.
public sealed class LeaveObservationToken
{
    private int _active = 1, _notified;
    public bool Active => System.Threading.Volatile.Read(ref _active) != 0;
    // Called only after the observation adapter validates the callback and
    // owner on the raid thread; a repeated callback is not a unique exit.
    public bool MarkFirstNotification() =>
        Active && System.Threading.Interlocked.Exchange(ref _notified, 1) == 0;
    public bool Deactivate() => System.Threading.Interlocked.Exchange(ref _active, 0) != 0;
}
