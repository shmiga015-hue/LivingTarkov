using System;

namespace LivingTarkov.Core;

/// <summary>Pure calculations over the existing bounded performance histogram.</summary>
internal static class HistogramStatistics
{
    public static double Percentile(int[] bins, int count, double fraction, double unit)
    {
        if (count <= 0)
            return 0;

        int target = (int)Math.Ceiling(count * fraction);
        int total = 0;
        for (int index = 0; index < bins.Length; index++)
        {
            total += bins[index];
            if (total >= target)
                return index * unit;
        }

        return (bins.Length - 1) * unit;
    }
}
