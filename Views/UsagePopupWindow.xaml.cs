using System;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AiUsageMonitor.Models;
using AiUsageMonitor.Native;
using AiUsageMonitor.Services;

namespace AiUsageMonitor.Views;

public partial class UsagePopupWindow : Window
{
    private readonly SettingsService _settingsService;
    private readonly UsageCoordinator _coordinator;
    private readonly UpdateService _updateService;
    private readonly DispatcherTimer _clockTimer;
    private bool _isLoadingSettingsUi;
    private bool _inSettingsMode;
    private int _selectedAgyGroupIndex;
    private DateTimeOffset _lastDeactivatedAt = DateTimeOffset.MinValue;
    private DoubleAnimation? _spinAnimation;
    private Rect? _lastAnchorDip;

    public event Action? ExitRequested;

    public UsagePopupWindow(SettingsService settingsService, UsageCoordinator coordinator, UpdateService updateService)
    {
        InitializeComponent();
        _settingsService = settingsService;
        _coordinator = coordinator;
        _updateService = updateService;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            Win32Interop.ApplyToolWindow(hwnd);
            DwmHelper.ApplyWin11DarkGlass(hwnd);
        };

        SizeChanged += (_, _) =>
        {
            if (IsVisible)
            {
                PositionAboveAnchor(_lastAnchorDip);
            }
        };

        Deactivated += (_, _) =>
        {
            _lastDeactivatedAt = DateTimeOffset.UtcNow;
            if (IsVisible)
            {
                Hide();
            }
        };

        _coordinator.StateChanged += () => Dispatcher.BeginInvoke(RefreshUi);
        _settingsService.SettingsChanged += _ => Dispatcher.BeginInvoke(RefreshUi);
        _updateService.StateChanged += () => Dispatcher.BeginInvoke(RefreshUpdateUi);

        _clockTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(30)
        };
        _clockTimer.Tick += (_, _) =>
        {
            if (IsVisible) RefreshUi();
        };
        _clockTimer.Start();

        LoadSettingsControls();
        RefreshUi();
    }

    public bool WasJustDeactivated => (DateTimeOffset.UtcNow - _lastDeactivatedAt).TotalMilliseconds < 240;

    public void ShowAnchoredAbove(Rect? anchorDip, bool openSettings = false)
    {
        _lastAnchorDip = anchorDip;
        SetSettingsMode(openSettings);
        RefreshUi();

        Opacity = 0;
        Show();
        UpdateLayout();

        PositionAboveAnchor(anchorDip);

        Activate();
        BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(150))
        {
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        });
    }

    private void PositionAboveAnchor(Rect? anchorDip)
    {
        var workArea = SystemParameters.WorkArea;
        var popupW = ActualWidth > 10 ? ActualWidth : Width;
        var popupH = ActualHeight > 10 ? ActualHeight : 420;

        double left;
        double top;

        if (anchorDip.HasValue && anchorDip.Value.Width > 0)
        {
            var a = anchorDip.Value;
            // Align popup right edge near widget right edge
            left = a.Right - popupW + 12;
            top = a.Top - popupH - 12;
        }
        else
        {
            left = workArea.Right - popupW - 14;
            top = workArea.Bottom - popupH - 12;
        }

        // Clamp within screen work area
        left = Math.Clamp(left, workArea.Left + 10, Math.Max(workArea.Left + 10, workArea.Right - popupW - 10));
        top = Math.Clamp(top, workArea.Top + 10, Math.Max(workArea.Top + 10, workArea.Bottom - popupH - 10));

        Left = left;
        Top = top;
    }

    public void RefreshUi()
    {
        var now = DateTimeOffset.UtcNow;
        var settings = _settingsService.Current;

        // Refresh spinner & footer
        UpdateRefreshSpinner(_coordinator.IsRefreshing);
        FooterUpdatedText.Text = _coordinator.IsRefreshing
            ? "最新データを取得中..."
            : PaceCalculator.FormatRelativeUpdated(_coordinator.LastUpdated, now);

        // Claude Card
        ClaudeCard.Visibility = settings.ShowClaude ? Visibility.Visible : Visibility.Collapsed;
        RenderClaudeCard(_coordinator.ClaudeUsage, now, settings.ShowBreakdown);

        // Antigravity Card
        AntigravityCard.Visibility = settings.ShowAntigravity ? Visibility.Visible : Visibility.Collapsed;
        RenderAntigravityCard(_coordinator.AntigravityUsage, now);

        // Live dot color
        var anyData = _coordinator.ClaudeUsage.HasData || _coordinator.AntigravityUsage.HasData;
        LiveStatusDot.Fill = _coordinator.IsRefreshing
            ? new SolidColorBrush(Color.FromRgb(96, 165, 250))
            : anyData
                ? new SolidColorBrush(Color.FromRgb(52, 211, 153))
                : new SolidColorBrush(Color.FromRgb(148, 163, 184));

        RefreshUpdateUi();
    }

    private void RefreshUpdateUi()
    {
        SettingsVersionText.Text = $"現在: {_updateService.CurrentVersionText}";

        var state = _updateService.State;
        var update = _updateService.AvailableUpdate;

        var showBanner = update != null &&
            (state == UpdateState.UpdateAvailable || state == UpdateState.Downloading || state == UpdateState.Applying);

        UpdateBanner.Visibility = showBanner ? Visibility.Visible : Visibility.Collapsed;

        if (showBanner && update != null)
        {
            UpdateBannerTitle.Text = state switch
            {
                UpdateState.Downloading => $"更新をダウンロード中 ({_updateService.DownloadProgress}%)",
                UpdateState.Applying => "アップデートを適用して再起動中...",
                _ => $"新しいバージョン {update.TagName} が利用可能です"
            };
            UpdateBannerSub.Text = state == UpdateState.UpdateAvailable
                ? "ワンクリックで自動ダウンロード＆再起動します"
                : _updateService.StatusMessage;
            ApplyUpdateBtn.IsEnabled = state == UpdateState.UpdateAvailable;
            ApplyUpdateBtn.Content = state == UpdateState.Downloading
                ? $"{_updateService.DownloadProgress}%"
                : state == UpdateState.Applying
                    ? "適用中..."
                    : "今すぐ更新";
        }

        SettingsUpdateStatusText.Text = string.IsNullOrWhiteSpace(_updateService.StatusMessage)
            ? "GitHub Releases から最新を確認"
            : _updateService.StatusMessage;

        CheckUpdateBtn.IsEnabled = state != UpdateState.Checking &&
                                   state != UpdateState.Downloading &&
                                   state != UpdateState.Applying;

        CheckUpdateBtn.Content = state == UpdateState.UpdateAvailable ? "今すぐ更新" : "更新を確認";
    }

    private void RenderClaudeCard(ProviderUsage usage, DateTimeOffset now, bool showBreakdown)
    {
        if (!string.IsNullOrWhiteSpace(usage.PlanLabel))
        {
            ClaudePlanBadge.Visibility = Visibility.Visible;
            ClaudePlanText.Text = usage.PlanLabel;
        }
        else
        {
            ClaudePlanBadge.Visibility = Visibility.Collapsed;
        }

        if (usage.HasData)
        {
            ClaudeDataPanel.Visibility = Visibility.Visible;
            ClaudeStatusPanel.Visibility = Visibility.Collapsed;

            var overall = PaceCalculator.CalculateOverallLevel(usage, now);
            ApplyBadgeStyle(ClaudePaceBadge, ClaudePaceBadgeText, PaceCalculator.GetBadgeText(overall), overall);

            RenderWindowRow(usage.FiveHour, now, ClaudeFiveResetText, ClaudeFiveBar, ClaudeFiveUsedText, ClaudeFivePaceText);
            RenderWindowRow(usage.SevenDay, now, ClaudeSevenResetText, ClaudeSevenBar, ClaudeSevenUsedText, ClaudeSevenPaceText);

            if (showBreakdown && usage.WeeklyBreakdown.Count > 0)
            {
                var summary = string.Join("  ·  ", usage.WeeklyBreakdown.Take(4).Select(b => $"{b.DisplayName} {b.PercentOfLimit}%"));
                ClaudeBreakdownText.Text = $"週間内訳:  {summary}";
                ClaudeBreakdownContainer.Visibility = Visibility.Visible;
            }
            else
            {
                ClaudeBreakdownContainer.Visibility = Visibility.Collapsed;
            }

            if (!string.IsNullOrWhiteSpace(usage.StatusMessage))
            {
                ClaudeCacheNoticeText.Text = $"※ {usage.StatusMessage}";
                ClaudeCacheNoticeText.Visibility = Visibility.Visible;
            }
            else
            {
                ClaudeCacheNoticeText.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            ClaudeDataPanel.Visibility = Visibility.Collapsed;
            ClaudeStatusPanel.Visibility = Visibility.Visible;

            var badgeLabel = usage.Availability switch
            {
                ProviderAvailability.Loading => "読込中",
                ProviderAvailability.NotAuthenticated => "未ログイン",
                ProviderAvailability.RateLimited => "制限中",
                ProviderAvailability.NotInstalled => "未導入",
                _ => "エラー"
            };
            ApplyNeutralBadge(ClaudePaceBadge, ClaudePaceBadgeText, badgeLabel);

            ClaudeStatusTitle.Text = usage.StatusMessage ?? "データを取得しています...";
            ClaudeStatusHint.Text = usage.DetailHint ?? string.Empty;
        }
    }

    private void RenderAntigravityCard(ProviderUsage usage, DateTimeOffset now)
    {
        if (!string.IsNullOrWhiteSpace(usage.PlanLabel))
        {
            AgyGroupBadge.Visibility = Visibility.Visible;
            AgyGroupText.Text = usage.PlanLabel;
        }
        else
        {
            AgyGroupBadge.Visibility = Visibility.Collapsed;
        }

        if (usage.HasData)
        {
            AgyDataPanel.Visibility = Visibility.Visible;
            AgyStatusPanel.Visibility = Visibility.Collapsed;

            QuotaWindow? activeFive = usage.FiveHour;
            QuotaWindow? activeSeven = usage.SevenDay;

            if (usage.ModelGroups.Count > 1)
            {
                if (_selectedAgyGroupIndex >= usage.ModelGroups.Count) _selectedAgyGroupIndex = 0;
                var selectedGroup = usage.ModelGroups[_selectedAgyGroupIndex];
                activeFive = selectedGroup.FiveHour;
                activeSeven = selectedGroup.SevenDay;
                AgyGroupText.Text = selectedGroup.GroupName;
                AgyGroupBadge.Visibility = Visibility.Visible;
                BuildAgyGroupTabs(usage);
                AgyGroupTabsPanel.Visibility = Visibility.Visible;
            }
            else
            {
                AgyGroupTabsPanel.Visibility = Visibility.Collapsed;
            }

            var effectiveUsage = new ProviderUsage
            {
                Kind = ProviderKind.Antigravity,
                Availability = ProviderAvailability.Available,
                FiveHour = activeFive,
                SevenDay = activeSeven
            };

            var overall = PaceCalculator.CalculateOverallLevel(effectiveUsage, now);
            ApplyBadgeStyle(AgyPaceBadge, AgyPaceBadgeText, PaceCalculator.GetBadgeText(overall), overall);

            RenderWindowRow(activeFive, now, AgyFiveResetText, AgyFiveBar, AgyFiveUsedText, AgyFivePaceText);
            RenderWindowRow(activeSeven, now, AgySevenResetText, AgySevenBar, AgySevenUsedText, AgySevenPaceText);
        }
        else
        {
            AgyDataPanel.Visibility = Visibility.Collapsed;
            AgyStatusPanel.Visibility = Visibility.Visible;

            var badgeLabel = usage.Availability switch
            {
                ProviderAvailability.Loading => "読込中",
                ProviderAvailability.NotInstalled => "CLI未導入",
                ProviderAvailability.NotAuthenticated => "未ログイン",
                _ => "取得不可"
            };
            ApplyNeutralBadge(AgyPaceBadge, AgyPaceBadgeText, badgeLabel);

            AgyStatusTitle.Text = usage.StatusMessage ?? "公式 CLI（agy）が未インストールです";
            AgyStatusHint.Text = usage.DetailHint ?? string.Empty;
            AgyInstallActions.Visibility = usage.Availability == ProviderAvailability.NotInstalled
                ? Visibility.Visible
                : Visibility.Collapsed;
        }
    }

    private void BuildAgyGroupTabs(ProviderUsage usage)
    {
        AgyGroupTabsPanel.Children.Clear();
        for (int i = 0; i < usage.ModelGroups.Count; i++)
        {
            var idx = i;
            var group = usage.ModelGroups[i];
            var isSelected = idx == _selectedAgyGroupIndex;

            var btn = new System.Windows.Controls.Button
            {
                Content = group.GroupName,
                Margin = new Thickness(0, 0, 6, 0),
                Padding = new Thickness(9, 4, 9, 4),
                FontSize = 11,
                Style = (Style)FindResource(isSelected ? "AccentPillButtonStyle" : "GlassPillButtonStyle")
            };
            btn.Click += (_, _) =>
            {
                _selectedAgyGroupIndex = idx;
                RefreshUi();
            };
            AgyGroupTabsPanel.Children.Add(btn);
        }
    }

    private static void RenderWindowRow(
        QuotaWindow? window,
        DateTimeOffset now,
        System.Windows.Controls.TextBlock resetText,
        Controls.PaceProgressBar bar,
        System.Windows.Controls.TextBlock usedText,
        System.Windows.Controls.TextBlock paceText)
    {
        if (window == null)
        {
            resetText.Text = "データなし";
            bar.Percent = 0;
            bar.PaceFraction = null;
            bar.PaceLevel = PaceLevel.Unknown;
            usedText.Text = "--% 使用済み";
            paceText.Text = string.Empty;
            return;
        }

        var metrics = PaceCalculator.Calculate(window, now);
        resetText.Text = metrics.ResetText;
        bar.Percent = window.EffectivePercent;
        bar.PaceFraction = window.ResetsAt.HasValue ? metrics.ElapsedFraction : null;
        bar.PaceLevel = metrics.Level;
        usedText.Text = $"{window.DisplayPercent}% 使用済み";
        paceText.Text = metrics.PaceSummaryText;
        paceText.Foreground = GetPaceTextBrush(metrics);
    }

    private static Brush GetPaceTextBrush(PaceMetrics m)
    {
        if (m.DeltaPoints <= -2.0)
            return new SolidColorBrush(Color.FromRgb(74, 222, 128)); // Emerald
        if (m.DeltaPoints < 5.0)
            return new SolidColorBrush(Color.FromRgb(125, 211, 252)); // Sky
        if (m.Level == PaceLevel.Critical)
            return new SolidColorBrush(Color.FromRgb(251, 113, 133)); // Rose-Red
        return new SolidColorBrush(Color.FromRgb(251, 191, 36)); // Warm Amber
    }

    private static void ApplyBadgeStyle(
        System.Windows.Controls.Border badge,
        System.Windows.Controls.TextBlock text,
        string label,
        PaceLevel level)
    {
        text.Text = label;
        Color bg, border, fg;
        switch (level)
        {
            case PaceLevel.Relaxed:
                bg = Color.FromArgb(34, 52, 211, 153);
                border = Color.FromArgb(115, 52, 211, 153);
                fg = Color.FromRgb(110, 231, 183);
                break;
            case PaceLevel.Normal:
                bg = Color.FromArgb(34, 56, 189, 248);
                border = Color.FromArgb(115, 56, 189, 248);
                fg = Color.FromRgb(125, 211, 252);
                break;
            case PaceLevel.Elevated:
                bg = Color.FromArgb(36, 251, 191, 36);
                border = Color.FromArgb(120, 251, 191, 36);
                fg = Color.FromRgb(253, 224, 71);
                break;
            case PaceLevel.High:
                bg = Color.FromArgb(40, 249, 115, 22);
                border = Color.FromArgb(135, 251, 146, 60);
                fg = Color.FromRgb(253, 186, 116);
                break;
            case PaceLevel.Critical:
                bg = Color.FromArgb(44, 244, 63, 94);
                border = Color.FromArgb(150, 251, 113, 133);
                fg = Color.FromRgb(253, 164, 175);
                break;
            default:
                ApplyNeutralBadge(badge, text, label);
                return;
        }

        badge.Background = new SolidColorBrush(bg);
        badge.BorderBrush = new SolidColorBrush(border);
        text.Foreground = new SolidColorBrush(fg);
    }

    private static void ApplyNeutralBadge(
        System.Windows.Controls.Border badge,
        System.Windows.Controls.TextBlock text,
        string label)
    {
        text.Text = label;
        badge.Background = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255));
        badge.BorderBrush = new SolidColorBrush(Color.FromArgb(42, 255, 255, 255));
        text.Foreground = new SolidColorBrush(Color.FromRgb(180, 188, 204));
    }

    private void UpdateRefreshSpinner(bool spinning)
    {
        RefreshBtn.IsEnabled = !spinning;
        if (spinning)
        {
            _spinAnimation ??= new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(900))
            {
                RepeatBehavior = RepeatBehavior.Forever
            };
            RefreshIconRotate.BeginAnimation(RotateTransform.AngleProperty, _spinAnimation);
        }
        else
        {
            RefreshIconRotate.BeginAnimation(RotateTransform.AngleProperty, null);
            RefreshIconRotate.Angle = 0;
        }
    }

    private void SetSettingsMode(bool showSettings)
    {
        _inSettingsMode = showSettings;
        OverviewPanel.Visibility = showSettings ? Visibility.Collapsed : Visibility.Visible;
        SettingsPanel.Visibility = showSettings ? Visibility.Visible : Visibility.Collapsed;
        HeaderTitleText.Text = showSettings ? "設定" : "AI 使用量モニター";
        HeaderSubtitleText.Text = showSettings ? $"AI Usage Monitor {_updateService.CurrentVersionText}" : "5時間枠 / 7日間枠";

        if (showSettings)
        {
            LoadSettingsControls();
        }
    }

    private void LoadSettingsControls()
    {
        _isLoadingSettingsUi = true;
        var s = _settingsService.Current;

        Interval2Radio.IsChecked = s.RefreshIntervalMinutes <= 2;
        Interval3Radio.IsChecked = s.RefreshIntervalMinutes == 3;
        Interval5Radio.IsChecked = s.RefreshIntervalMinutes is >= 4 and <= 7;
        Interval10Radio.IsChecked = s.RefreshIntervalMinutes >= 8;

        TaskbarOffsetSlider.Value = s.TaskbarOffsetX;
        OffsetValueText.Text = $"{s.TaskbarOffsetX} px";

        ShowWidgetToggle.IsChecked = s.ShowTaskbarWidget;
        ShowClaudeToggle.IsChecked = s.ShowClaude;
        ShowAgyToggle.IsChecked = s.ShowAntigravity;
        HideFullscreenToggle.IsChecked = s.HideOnFullscreen;
        StartupToggle.IsChecked = s.LaunchAtStartup;
        AutoUpdateToggle.IsChecked = s.AutoCheckUpdates;

        _isLoadingSettingsUi = false;
    }

    private void IntervalRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (_isLoadingSettingsUi) return;

        var mins = sender == Interval2Radio ? 2
                 : sender == Interval3Radio ? 3
                 : sender == Interval5Radio ? 5
                 : 10;

        _settingsService.Current.RefreshIntervalMinutes = mins;
        _settingsService.Save();
    }

    private void TaskbarOffsetSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OffsetValueText == null) return;
        var px = (int)Math.Round(e.NewValue);
        OffsetValueText.Text = $"{px} px";
        if (_isLoadingSettingsUi) return;

        _settingsService.Current.TaskbarOffsetX = px;
        _settingsService.Save();
    }

    private void SettingToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_isLoadingSettingsUi) return;

        var s = _settingsService.Current;
        s.ShowTaskbarWidget = ShowWidgetToggle.IsChecked == true;
        s.ShowClaude = ShowClaudeToggle.IsChecked == true;
        s.ShowAntigravity = ShowAgyToggle.IsChecked == true;
        s.HideOnFullscreen = HideFullscreenToggle.IsChecked == true;
        s.LaunchAtStartup = StartupToggle.IsChecked == true;
        s.AutoCheckUpdates = AutoUpdateToggle.IsChecked == true;
        _settingsService.Save();
    }

    private async void CheckUpdateBtn_Click(object sender, RoutedEventArgs e)
    {
        if (_updateService.State == UpdateState.UpdateAvailable && _updateService.AvailableUpdate != null)
        {
            await _updateService.DownloadAndApplyUpdateAsync(() => ExitRequested?.Invoke());
        }
        else
        {
            await _updateService.CheckForUpdatesAsync(manual: true);
        }
    }

    private async void ApplyUpdateBtn_Click(object sender, RoutedEventArgs e)
    {
        await _updateService.DownloadAndApplyUpdateAsync(() => ExitRequested?.Invoke());
    }

    private void OpenReleasePageBtn_Click(object sender, RoutedEventArgs e)
    {
        _updateService.OpenReleasePage();
    }

    private async void RefreshBtn_Click(object sender, RoutedEventArgs e)
    {
        await _coordinator.RefreshAsync(force: true);
    }

    private void SettingsBtn_Click(object sender, RoutedEventArgs e)
    {
        SetSettingsMode(!_inSettingsMode);
        UpdateLayout();
    }

    private void BackToOverviewBtn_Click(object sender, RoutedEventArgs e)
    {
        SetSettingsMode(false);
        UpdateLayout();
    }

    private void ExitAppBtn_Click(object sender, RoutedEventArgs e)
    {
        ExitRequested?.Invoke();
    }

    private async void CopyAgyInstallBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Windows.Clipboard.SetText(AntigravityUsageService.InstallCommand);
            CopyAgyInstallBtn.Content = "コピーしました ✓";
            await System.Threading.Tasks.Task.Delay(2000);
            CopyAgyInstallBtn.Content = "導入コマンドをコピー";
        }
        catch
        {
            // Ignore clipboard lock error
        }
    }

    private void OpenAgyDocsBtn_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = AntigravityUsageService.DocsUrl,
                UseShellExecute = true
            });
        }
        catch
        {
            // Ignore shell launch error
        }
    }

    private void Window_KeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            if (_inSettingsMode) SetSettingsMode(false);
            else Hide();
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _clockTimer.Stop();
        base.OnClosed(e);
    }
}
