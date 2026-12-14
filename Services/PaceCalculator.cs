using System;
using AiUsageMonitor.Models;

namespace AiUsageMonitor.Services;

public static class PaceCalculator
{
    private static readonly string[] JapaneseDays = ["日", "月", "火", "水", "木", "金", "土"];

    public static PaceMetrics Calculate(QuotaWindow window, DateTimeOffset now)
    {
        var used = window.EffectivePercent;
        var duration = window.WindowDuration;

        TimeSpan? remaining = null;
        double elapsedFraction = 0;

        if (window.ResetsAt.HasValue)
        {
            var rem = window.ResetsAt.Value - now;
            if (rem < TimeSpan.Zero) rem = TimeSpan.Zero;
            remaining = rem;

            if (duration.TotalSeconds > 0)
            {
                var elapsed = duration - rem;
                elapsedFraction = Math.Clamp(elapsed.TotalSeconds / duration.TotalSeconds, 0.0, 1.0);
            }
        }

        var expectedPercent = elapsedFraction * 100.0;
        var deltaPts = used - expectedPercent;

        TimeSpan? timeToExhaust = null;
        if (window.ResetsAt.HasValue && used > 0.5 && used < 100.0 && elapsedFraction > 0.01)
        {
            var elapsedHours = duration.TotalHours * elapsedFraction;
            if (elapsedHours >= 0.05)
            {
                var burnRatePerHour = used / elapsedHours;
                if (burnRatePerHour > 0.0001)
                {
                    var remainingQuota = 100.0 - used;
                    var hoursLeft = remainingQuota / burnRatePerHour;
                    if (hoursLeft > 0 && hoursLeft < 24 * 30)
                    {
                        timeToExhaust = TimeSpan.FromHours(hoursLeft);
                    }
                }
            }
        }

        var level = ClassifyWindowLevel(used, deltaPts, remaining, timeToExhaust);
        var resetText = FormatResetText(window.ResetsAt, remaining);
        var summaryText = FormatPaceSummary(used, deltaPts, remaining, timeToExhaust, window.ResetsAt.HasValue);

        return new PaceMetrics
        {
            ElapsedFraction = elapsedFraction,
            ExpectedPercent = expectedPercent,
            DeltaPoints = deltaPts,
            TimeUntilReset = remaining,
            EstimatedTimeToExhaustion = timeToExhaust,
            Level = level,
            ResetText = resetText,
            PaceSummaryText = summaryText
        };
    }

    public static PaceLevel CalculateOverallLevel(ProviderUsage usage, DateTimeOffset now)
    {
        if (!usage.HasData) return PaceLevel.Unknown;

        var fiveLevel = usage.FiveHour != null ? Calculate(usage.FiveHour, now).Level : PaceLevel.Unknown;
        var sevenLevel = usage.SevenDay != null ? Calculate(usage.SevenDay, now).Level : PaceLevel.Unknown;

        return (PaceLevel)Math.Max((int)fiveLevel, (int)sevenLevel);
    }

    public static string GetBadgeText(PaceLevel level) => level switch
    {
        PaceLevel.Relaxed => "余裕あり",
        PaceLevel.Normal => "ペース良好",
        PaceLevel.Elevated => "やや高め",
        PaceLevel.High => "ハイペース",
        PaceLevel.Critical => "上限間近",
        _ => "取得待機"
    };

    public static string FormatRelativeUpdated(DateTimeOffset? lastUpdated, DateTimeOffset now)
    {
        if (!lastUpdated.HasValue) return "未取得";
        var diff = now - lastUpdated.Value;
        if (diff.TotalSeconds < 60) return "たった今更新";
        if (diff.TotalMinutes < 60) return $"{(int)diff.TotalMinutes}分前に更新";
        if (diff.TotalHours < 24) return $"{(int)diff.TotalHours}時間前に更新";
        return $"{lastUpdated.Value.ToLocalTime():M/d HH:mm} 更新";
    }

    private static PaceLevel ClassifyWindowLevel(
        double used,
        double deltaPts,
        TimeSpan? remaining,
        TimeSpan? timeToExhaust)
    {
        if (used >= 95.0) return PaceLevel.Critical;
        if (used >= 85.0 || deltaPts >= 18.0) return PaceLevel.High;
        if (timeToExhaust.HasValue && remaining.HasValue && timeToExhaust.Value < remaining.Value && deltaPts >= 8.0)
            return PaceLevel.High;
        if (deltaPts >= 5.0 || used >= 70.0) return PaceLevel.Elevated;
        if (deltaPts <= -5.0 && used < 60.0) return PaceLevel.Relaxed;
        return PaceLevel.Normal;
    }

    private static string FormatResetText(DateTimeOffset? resetsAt, TimeSpan? remaining)
    {
        if (!resetsAt.HasValue || !remaining.HasValue)
            return "リセット時刻不明";

        if (remaining.Value.TotalSeconds <= 30)
            return "まもなくリセット";

        var local = resetsAt.Value.ToLocalTime();
        var dow = JapaneseDays[(int)local.DayOfWeek];
        var timePart = $"{dow} {local:HH:mm}";
        var durPart = FormatJapaneseDuration(remaining.Value);
        return $"あと {durPart}（{timePart}）";
    }

    private static string FormatPaceSummary(
        double used,
        double deltaPts,
        TimeSpan? remaining,
        TimeSpan? timeToExhaust,
        bool hasResetTime)
    {
        if (used >= 100.0)
            return "上限に到達";

        if (!hasResetTime)
            return $"残り {Math.Max(0, (int)Math.Round(100 - used))}%";

        var roundedDelta = (int)Math.Round(Math.Abs(deltaPts));

        if (deltaPts <= -2.0)
            return $"余裕 +{roundedDelta}pt";

        if (deltaPts < 5.0)
            return "標準ペース";

        if (timeToExhaust.HasValue && remaining.HasValue && timeToExhaust.Value < remaining.Value)
        {
            return $"超過 +{roundedDelta}pt・あと {FormatJapaneseDuration(timeToExhaust.Value)} で上限予測";
        }

        return $"ペース超過 +{roundedDelta}pt";
    }

    public static string FormatJapaneseDuration(TimeSpan span)
    {
        if (span.TotalMinutes < 1)
            return "1分未満";

        var totalMinutes = (int)Math.Ceiling(span.TotalMinutes);
        var days = totalMinutes / (24 * 60);
        var hours = (totalMinutes % (24 * 60)) / 60;
        var minutes = totalMinutes % 60;

        if (days > 0)
        {
            return hours > 0 ? $"{days}日{hours}時間" : $"{days}日";
        }

        if (hours > 0)
        {
            return minutes > 0 ? $"{hours}時間{minutes}分" : $"{hours}時間";
        }

        return $"{minutes}分";
    }
}
