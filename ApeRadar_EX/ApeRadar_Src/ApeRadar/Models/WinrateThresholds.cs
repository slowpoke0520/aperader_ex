using ApeRadar.Properties;

namespace ApeRadar.Models;

internal readonly record struct WinrateThresholds(double LowPercent, int LowGames, double HighPercent, int HighGames)
{
    internal static WinrateThresholds Current => new(
        Settings.Default.ApeWinrateThreshold, Settings.Default.ApeBattleCountThreshold,
        Settings.Default.UnicumWinrateThreshold, Settings.Default.UnicumBattleCountThreshold);

    internal bool IsLow(double rate, double battles) => rate >= 0 && rate <= LowPercent / 100 && battles >= LowGames;
    internal bool IsHigh(double rate, double battles) => rate > HighPercent / 100 && battles >= HighGames;

    internal string Badge(double rate, double battles, string lowIcon, string highIcon) =>
        IsLow(rate, battles) ? lowIcon : IsHigh(rate, battles) ? highIcon : "";
}
