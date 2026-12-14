using System;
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
    private readonly DispatcherTimer _pollTimer;
    private readonly SemaphoreSlim _refreshLock = new(1, 1);

    private CancellationTokenSource _cts = new();

    public ProviderUsage ClaudeUsage { get; private set; } = new()
    {
        Kind = ProviderKind.Claude,
        DisplayName = "Claude Code",
        Availability = ProviderAvailability.Loading
    };

    public ProviderUsage AntigravityUsage { get; private set; } = new()
    {
        Kind = ProviderKind.Antigravity,
        DisplayName = "Antigravity",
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

        _pollTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMinutes(Math.Max(1, _settingsService.Current.RefreshIntervalMinutes))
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
        _pollTimer.Interval = TimeSpan.FromMinutes(Math.Max(1, settings.RefreshIntervalMinutes));
        StateChanged?.Invoke();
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

            var claudeTask = Task.Run(async () =>
            {
                var res = await _claudeService.FetchAsync(force, ct);
                ClaudeUsage = res;
                LastUpdated = DateTimeOffset.UtcNow;
                StateChanged?.Invoke();
            }, ct);

            var agyTask = Task.Run(async () =>
            {
                var res = await _antigravityService.FetchAsync(ct);
                AntigravityUsage = res;
                LastUpdated = DateTimeOffset.UtcNow;
                StateChanged?.Invoke();
            }, ct);

            await Task.WhenAll(claudeTask, agyTask);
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
        _refreshLock.Dispose();
    }
}
