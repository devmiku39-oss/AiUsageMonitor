using System;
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

        // Cap scroll viewer height dynamically to monitor work area
        var maxScrollH = Math.Max(320, SystemParameters.WorkArea.Height - 135);
        OverviewScrollViewer.MaxHeight = maxScrollH;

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
            left = a.Right - popupW + 12;
            top = a.Top - popupH - 12;
        }
        else
        {
            left = workArea.Right - popupW - 14;
            top = workArea.Bottom - popupH - 12;
        }

        left = Math.Clamp(left, workArea.Left + 10, Math.Max(workArea.Left + 10, workArea.Right - popupW - 10));
        top = Math.Clamp(top, workArea.Top + 10, Math.Max(workArea.Top + 10, workArea.Bottom - popupH - 10));

        Left = left;
        Top = top;
    }

    public void RefreshUi()
    {
        var now = DateTimeOffset.UtcNow;
        var s = _settingsService.Current;

        UpdateRefreshSpinner(_coordinator.IsRefreshing);
        FooterUpdatedText.Text = _coordinator.IsRefreshing
            ? "最新データを取得中..."
            : PaceCalculator.FormatRelativeUpdated(_coordinator.LastUpdated, now);

        ClaudeCard.Visibility = s.ShowClaude ? Visibility.Visible : Visibility.Collapsed;
        AgyGeminiCard.Visibility = s.ShowAntigravityGemini ? Visibility.Visible : Visibility.Collapsed;
        AgyClaudeGptCard.Visibility = s.ShowAntigravityClaudeGpt ? Visibility.Visible : Visibility.Collapsed;
        CodexCard.Visibility = s.ShowCodex ? Visibility.Visible : Visibility.Collapsed;

        // Clean bottom spacing between visible cards (no trailing gap)
        var visibleCards = new[] { ClaudeCard, AgyGeminiCard, AgyClaudeGptCard, CodexCard }
            .Where(c => c.Visibility == Visibility.Visible)
            .ToArray();

        for (int i = 0; i < visibleCards.Length; i++)
        {
            visibleCards[i].Margin = (i < visibleCards.Length - 1)
                ? new Thickness(0, 0, 0, 10)
                : new Thickness(0);
        }

        EmptyStateCard.Visibility = visibleCards.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (s.ShowClaude) ClaudeCard.Update(_coordinator.ClaudeUsage, now, s.ShowBreakdown);
        if (s.ShowAntigravityGemini) AgyGeminiCard.Update(_coordinator.AntigravityGeminiUsage, now, showBreakdown: false);
        if (s.ShowAntigravityClaudeGpt) AgyClaudeGptCard.Update(_coordinator.AntigravityClaudeGptUsage, now, showBreakdown: false);
        if (s.ShowCodex) CodexCard.Update(_coordinator.CodexUsage, now, showBreakdown: false);

        var anyData =
            (s.ShowClaude && _coordinator.ClaudeUsage.HasData) ||
            (s.ShowAntigravityGemini && _coordinator.AntigravityGeminiUsage.HasData) ||
            (s.ShowAntigravityClaudeGpt && _coordinator.AntigravityClaudeGptUsage.HasData) ||
            (s.ShowCodex && _coordinator.CodexUsage.HasData);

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
        OverviewScrollViewer.Visibility = showSettings ? Visibility.Collapsed : Visibility.Visible;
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

        ShowClaudeToggle.IsChecked = s.ShowClaude;
        ShowAgyGeminiToggle.IsChecked = s.ShowAntigravityGemini;
        ShowAgyClaudeGptToggle.IsChecked = s.ShowAntigravityClaudeGpt;
        ShowCodexToggle.IsChecked = s.ShowCodex;

        Interval2Radio.IsChecked = s.RefreshIntervalMinutes <= 2;
        Interval3Radio.IsChecked = s.RefreshIntervalMinutes == 3;
        Interval5Radio.IsChecked = s.RefreshIntervalMinutes is >= 4 and <= 7;
        Interval10Radio.IsChecked = s.RefreshIntervalMinutes >= 8;

        TaskbarOffsetSlider.Value = s.TaskbarOffsetX;
        OffsetValueText.Text = $"{s.TaskbarOffsetX} px";

        ShowWidgetToggle.IsChecked = s.ShowTaskbarWidget;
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
        s.ShowClaude = ShowClaudeToggle.IsChecked == true;
        s.ShowAntigravityGemini = ShowAgyGeminiToggle.IsChecked == true;
        s.ShowAntigravityClaudeGpt = ShowAgyClaudeGptToggle.IsChecked == true;
        s.ShowCodex = ShowCodexToggle.IsChecked == true;
        s.ShowTaskbarWidget = ShowWidgetToggle.IsChecked == true;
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
