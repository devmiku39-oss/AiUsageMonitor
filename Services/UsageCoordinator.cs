using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;
using AiUsageMonitor.Models;

namespace AiUsageMonitor.Services;

public sealed class UsageCoordinator : IDisposable
{
    private readonly SettingsService _settingsService;
    private readonly ClaudeUsageService _claudeService;
    private readonly AntigravityUsageService _antigravityService;
    private readonly CodexUsageService _codexService;
    private readonly DispatcherTimer _pollTimer;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    private readonly CancellationTokenSource _cts = new();

    public ProviderUsage ClaudeUsage { get; private set; } = new()
    {
        Kind = ProviderKind.Claude,
        DisplayName = "Claude Code",
        Availability = ProviderAvailability.Loading
    };

    public ProviderUsage AntigravityGeminiUsage { get; private set; } = new()
    {
        Kind = ProviderKind.AntigravityGemini,
        DisplayName = "Antigravity",
        PlanLabel = "Gemini 群",
        Availability = ProviderAvailability.Loading
    };

    public ProviderUsage AntigravityClaudeGptUsage { get; private set; } = new()
    {
        Kind = ProviderKind.AntigravityClaudeGpt,
        DisplayName = "Antigravity",
        PlanLabel = "Claude / GPT 群",
        Availability = ProviderAvailability.Loading
    };

    public ProviderUsage CodexUsage { get; private set; } = new()
    {
        Kind = ProviderKind.Codex,
        DisplayName = "Codex",
        Availability = ProviderAvailability.Loading
    };

    public DateTimeOffset? LastUpdated { get; private set; }
    public bool IsRefreshing { get; private set; }

    public event Action? StateChanged;

    public UsageCoordinator(SettingsService settingsService)
    {
        _settingsService = settingsService;
        _claudeService = new ClaudeUsageService();
        _antigravityService = new AntigravityUsageService();
        _codexService = new CodexUsageService();

        _pollTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(Math.Clamp(_settingsService.Current.RefreshIntervalSeconds, AppSettings.MinRefreshSeconds, AppSettings.MaxRefreshSeconds))
        };
        _pollTimer.Tick += async (_, _) => await RefreshAsync(force: false);

        _settingsService.SettingsChanged += OnSettingsChanged;
    }

    public void Start()
    {
        _pollTimer.Start();
        _ = RefreshAsync(force: true);
    }

    private void OnSettingsChanged(AppSettings settings)
    {
        _pollTimer.Interval = TimeSpan.FromSeconds(Math.Clamp(settings.RefreshIntervalSeconds, AppSettings.MinRefreshSeconds, AppSettings.MaxRefreshSeconds));
        StateChanged?.Invoke();

        // If a newly enabled provider has never been fetched yet, fetch right away
        var needsFetch =
            (settings.ShowClaude && ClaudeUsage.Availability == ProviderAvailability.Loading) ||
            ((settings.ShowAntigravityGemini || settings.ShowAntigravityClaudeGpt) &&
             AntigravityGeminiUsage.Availability == ProviderAvailability.Loading) ||
            (settings.ShowCodex && CodexUsage.Availability == ProviderAvailability.Loading);

        if (needsFetch)
        {
            _ = RefreshAsync(force: false);
        }
    }

    public async Task RefreshAsync(bool force)
    {
        if (!await _refreshLock.WaitAsync(0))
            return;

        try
        {
            IsRefreshing = true;
            StateChanged?.Invoke();

            var ct = _cts.Token;
            var s = _settingsService.Current;
            var tasks = new List<Task>();

            if (s.ShowClaude)
            {
                tasks.Add(Task.Run(async () =>
                {
                    var res = await _claudeService.FetchAsync(force, ct);
                    ClaudeUsage = res;
                    LastUpdated = DateTimeOffset.UtcNow;
                    StateChanged?.Invoke();
                }, ct));
            }

            if (s.ShowAntigravityGemini || s.ShowAntigravityClaudeGpt)
            {
                tasks.Add(Task.Run(async () =>
                {
                    var split = await _antigravityService.FetchAllGroupsAsync(ct);
                    AntigravityGeminiUsage = split.GeminiUsage;
                    AntigravityClaudeGptUsage = split.ClaudeGptUsage;
                    LastUpdated = DateTimeOffset.UtcNow;
                    StateChanged?.Invoke();
                }, ct));
            }

            if (s.ShowCodex)
            {
                tasks.Add(Task.Run(async () =>
                {
                    var res = await _codexService.FetchAsync(force, ct);
                    CodexUsage = res;
                    LastUpdated = DateTimeOffset.UtcNow;
                    StateChanged?.Invoke();
                }, ct));
            }

            if (tasks.Count > 0)
            {
                await Task.WhenAll(tasks);
            }
        }
        catch (OperationCanceledException)
        {
            // Shutting down
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"UsageCoordinator error: {ex}");
        }
        finally
        {
            IsRefreshing = false;
            _refreshLock.Release();
            StateChanged?.Invoke();
        }
    }

    public void Dispose()
    {
        _pollTimer.Stop();
        _settingsService.SettingsChanged -= OnSettingsChanged;
        _cts.Cancel();
        _cts.Dispose();
        _claudeService.Dispose();
        _codexService.Dispose();
        _refreshLock.Dispose();
    }
}
