namespace AiUsageMonitor.Models;

public sealed class AppSettings
{
    public int RefreshIntervalMinutes { get; set; } = 3;
    public int TaskbarOffsetX { get; set; } = -36;
    public bool ShowClaude { get; set; } = true;
    public bool ShowAntigravityGemini { get; set; } = true;
    public bool ShowAntigravityClaudeGpt { get; set; } = true;
    public bool ShowCodex { get; set; } = true;
    public bool ShowTaskbarWidget { get; set; } = true;
    public bool HideOnFullscreen { get; set; } = true;
    public bool LaunchAtStartup { get; set; } = false;
    public bool ShowBreakdown { get; set; } = true;
    public bool AutoCheckUpdates { get; set; } = true;
    /// <summary>"auto", "ja", or "en"</summary>
    public string Language { get; set; } = "auto";
}
