using System;
using System.Collections.Generic;

namespace AiUsageMonitor.Models;

public enum ProviderKind
{
    Claude,
    AntigravityGemini,
    AntigravityClaudeGpt,
    Codex
}

public enum ProviderAvailability
{
    Loading,
    Available,
    NotInstalled,
    NotAuthenticated,
    TokenExpired,
    RateLimited,
    Error
}

public enum PaceLevel
{
    Unknown,
    Relaxed,
    Normal,
    Elevated,
    High,
    Critical
}

public sealed class QuotaWindow
{
    public string Label { get; init; } = string.Empty;
    public TimeSpan WindowDuration { get; init; }
    public double UtilizationPercent { get; init; }
    public double? PrecisePercent { get; init; }
    public DateTimeOffset? ResetsAt { get; init; }

    public double EffectivePercent => Math.Clamp(PrecisePercent ?? UtilizationPercent, 0, 100);
    public int DisplayPercent => (int)Math.Round(Math.Clamp(UtilizationPercent, 0, 100));
}

public sealed class BreakdownItem
{
    public string Key { get; init; } = string.Empty;
    public string DisplayName { get; init; } = string.Empty;
    public int PercentOfLimit { get; init; }
    public int SharePercent { get; init; }
}

public sealed class ModelGroupQuota
{
    public string GroupName { get; init; } = string.Empty;
    public QuotaWindow? FiveHour { get; init; }
    public QuotaWindow? SevenDay { get; init; }
}

public sealed class ProviderUsage
{
    public ProviderKind Kind { get; init; }
    public string DisplayName { get; init; } = string.Empty;
    public string? PlanLabel { get; init; }
    public ProviderAvailability Availability { get; init; } = ProviderAvailability.Loading;
    public string? StatusMessage { get; init; }
    public string? DetailHint { get; init; }
    public string? InstallCommand { get; init; }
    public string? DocsUrl { get; init; }
    public QuotaWindow? FiveHour { get; init; }
    public QuotaWindow? SevenDay { get; init; }
    public List<ModelGroupQuota> ModelGroups { get; init; } = new();
    public List<BreakdownItem> WeeklyBreakdown { get; init; } = new();
    public DateTimeOffset? LastUpdated { get; init; }
    public bool IsStaleTokenExpired { get; init; }

    public bool HasData => Availability == ProviderAvailability.Available && (FiveHour != null || SevenDay != null);
}

public sealed class PaceMetrics
{
    public double ElapsedFraction { get; init; }
    public double ExpectedPercent { get; init; }
    public double DeltaPoints { get; init; }
    public TimeSpan? TimeUntilReset { get; init; }
    public TimeSpan? EstimatedTimeToExhaustion { get; init; }
    public PaceLevel Level { get; init; }
    public string ResetText { get; init; } = string.Empty;
    public string PaceSummaryText { get; init; } = string.Empty;
}
