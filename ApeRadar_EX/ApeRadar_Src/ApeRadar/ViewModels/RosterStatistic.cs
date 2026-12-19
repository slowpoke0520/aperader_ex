using ApeRadar.Models;
using System.Globalization;

namespace ApeRadar.ViewModels
{
    // One display contract for both roster interfaces. Missing values never become zero.
    internal static class RosterStatistic
    {
        public static bool IsAvailable(double value, RosterMetricKind kind = RosterMetricKind.Neutral) =>
            PlayerStatistics.IsValid(value, kind == RosterMetricKind.Winrate);

        public static string Format(double value, string format, RosterMetricKind kind = RosterMetricKind.Neutral) =>
            IsAvailable(value, kind) ? value.ToString(format, CultureInfo.CurrentCulture) : "—";
    }
}
