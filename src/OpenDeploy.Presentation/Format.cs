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

    /// <summary>"512 bytes", "48 KB", "120.5 MB", "1.2 GB".</summary>
    public static string Size(long bytes) => bytes switch
    {
        < 1024 => string.Create(CultureInfo.CurrentCulture, $"{bytes} bytes"),
        < 1024 * 1024 => string.Create(CultureInfo.CurrentCulture, $"{bytes / 1024.0:0} KB"),
        < 1024L * 1024 * 1024 => string.Create(CultureInfo.CurrentCulture, $"{bytes / (1024.0 * 1024):0.#} MB"),
        _ => string.Create(CultureInfo.CurrentCulture, $"{bytes / (1024.0 * 1024 * 1024):0.##} GB"),
    };

    /// <summary>"1 computer", "3 computers".</summary>
    public static string Count(int n, string noun) =>
        string.Create(CultureInfo.CurrentCulture, $"{n} {noun}{(n == 1 ? string.Empty : "s")}");

    /// <summary>A certificate fingerprint in groups of four, easier to compare by eye.</summary>
    public static string Fingerprint(string hex)
    {
        ArgumentNullException.ThrowIfNull(hex);
        return string.Join(" ", Enumerable.Range(0, (hex.Length + 3) / 4).Select(i => hex.Substring(i * 4, Math.Min(4, hex.Length - (i * 4)))));
    }
}
