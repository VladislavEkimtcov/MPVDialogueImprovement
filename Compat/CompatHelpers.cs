using System;

namespace MPVDialogueImprovement.Compat
{
    /// <summary>
    /// Compatibility shims for .NET Framework 4.8 / C# 5.
    /// </summary>
    public static class CompatHelpers
    {
        public static double Clamp(double value, double min, double max)
        {
            if (value < min)
            {
                return min;
            }
            if (value > max)
            {
                return max;
            }
            return value;
        }

        public static int ClampInt(int value, int min, int max)
        {
            if (value < min)
            {
                return min;
            }
            if (value > max)
            {
                return max;
            }
            return value;
        }

        public static bool IsFinite(double value)
        {
            return !double.IsNaN(value) && !double.IsInfinity(value);
        }

        public static string FormatDuration(double seconds)
        {
            if (seconds < 0 || !IsFinite(seconds))
            {
                return "0:00";
            }
            TimeSpan ts = TimeSpan.FromSeconds(seconds);
            if (ts.TotalHours >= 1.0)
            {
                return string.Format("{0}:{1:D2}:{2:D2}", (int)ts.TotalHours, ts.Minutes, ts.Seconds);
            }
            return string.Format("{0}:{1:D2}", ts.Minutes, ts.Seconds);
        }
    }
}
