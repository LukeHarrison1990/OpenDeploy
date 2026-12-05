using System.Globalization;

namespace OpenDeploy.Presentation;

/// <summary>How times, durations and counts are shown.</summary>
public static class Format
{
    /// <summary>"12s", "3m 05s", "1h 02m".</summary>
    public static string Duration(double? seconds)
    {
        if (seconds is not { } s || s < 0)
        {
            return string.Empty;
        }
        var t = TimeSpan.FromSeconds(Math.Round(s));
        return t.TotalHours >= 1
            ? string.Create(CultureInfo.InvariantCulture, $"{(int)t.TotalHours}h {t.Minutes:00}m")
            : t.TotalMinutes >= 1
                ? string.Create(CultureInfo.InvariantCulture, $"{t.Minutes}m {t.Seconds:00}s")
                : string.Create(CultureInfo.InvariantCulture, $"{t.Seconds}s");
    }

    /// <summary>Local time: "4 Dec 23:45", with the year if it isn't this year.</summary>
    public static string When(DateTimeOffset time, DateTimeOffset? now = null)
    {
        var local = time.ToLocalTime();
        var year = (now ?? DateTimeOffset.Now).ToLocalTime().Year;
        return local.ToString(local.Year == year ? "d MMM HH:mm" : "d MMM yyyy HH:mm", CultureInfo.CurrentCulture);
    }

    /// <summary>"1 computer", "3 computers".</summary>
    public static string Count(int n, string noun) =>
        string.Create(CultureInfo.CurrentCulture, $"{n} {noun}{(n == 1 ? string.Empty : "s")}");
}
