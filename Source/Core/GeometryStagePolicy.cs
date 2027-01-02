using System;

namespace LivingTarkov.Core;

// Pure bounded diagnostic scheduler. Geometry never becomes exit permission.
public static class GeometryStagePolicy
{
    public static bool CanAdvance(double now, double next, double created, double lifetime) =>
        double.IsFinite(now) && double.IsFinite(next) && double.IsFinite(created) &&
        double.IsFinite(lifetime) && lifetime > 0 && now >= next && now >= created && now - created <= lifetime;
    public static bool RoleBudget(int used) => used >= 0 && used < 4;
    public static bool RoleBudgetForIntent(int used, bool activeIntent) => RoleBudget(used) && (activeIntent || used < 3);
    public static bool IsSlow(double ms) => !double.IsFinite(ms) || ms > 4;
    public static bool StopPathProbes(int slowCount) => slowCount >= 2;
    public static bool StopGeometry(int slowCount) => slowCount >= 6;
    public static int NextIndex(int cursor, int count) => count <= 0 || count > 32 || cursor < 0 ? -1 : cursor % count;
}
