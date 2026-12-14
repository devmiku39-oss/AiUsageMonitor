using System;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AiUsageMonitor.Models;
using AiUsageMonitor.Services;

namespace AiUsageMonitor.Controls;

public partial class ProviderCardControl : UserControl
{
    private string? _installCommand;
    private string? _docsUrl;

    public ProviderCardControl()
    {
        InitializeComponent();
    }

    public void Update(ProviderUsage usage, DateTimeOffset now, bool showBreakdown)
    {
        TitleText.Text = usage.DisplayName;

        // Toggle matching brand emblem
        ClaudeIcon.Visibility = usage.Kind == ProviderKind.Claude ? Visibility.Visible : Visibility.Collapsed;
        AgyGeminiIcon.Visibility = usage.Kind == ProviderKind.AntigravityGemini ? Visibility.Visible : Visibility.Collapsed;
        AgyClaudeGptIcon.Visibility = usage.Kind == ProviderKind.AntigravityClaudeGpt ? Visibility.Visible : Visibility.Collapsed;
        CodexIcon.Visibility = usage.Kind == ProviderKind.Codex ? Visibility.Visible : Visibility.Collapsed;

        FiveBar.ProviderKind = usage.Kind;
        SevenBar.ProviderKind = usage.Kind;

        if (!string.IsNullOrWhiteSpace(usage.PlanLabel))
        {
            PlanBadge.Visibility = Visibility.Visible;
            PlanText.Text = usage.PlanLabel;
            ApplyPlanPillTint(usage.Kind);
        }
        else
        {
            PlanBadge.Visibility = Visibility.Collapsed;
        }

        _installCommand = usage.InstallCommand;
        _docsUrl = usage.DocsUrl;

        if (usage.HasData)
        {
            DataPanel.Visibility = Visibility.Visible;
            StatusPanel.Visibility = Visibility.Collapsed;

            var overall = PaceCalculator.CalculateOverallLevel(usage, now);
            ApplyBadgeStyle(PaceCalculator.GetBadgeText(overall), overall);

            RenderWindowRow(usage.FiveHour, "5時間枠", now, FiveLabelText, FiveResetText, FiveBar, FiveUsedText, FivePaceText);
            RenderWindowRow(usage.SevenDay, "7日間（週次）", now, SevenLabelText, SevenResetText, SevenBar, SevenUsedText, SevenPaceText);

            if (showBreakdown && usage.WeeklyBreakdown.Count > 0)
            {
                var summary = string.Join("  ·  ", usage.WeeklyBreakdown.Take(4).Select(b => $"{b.DisplayName} {b.PercentOfLimit}%"));
                BreakdownText.Text = $"週間内訳:  {summary}";
                BreakdownContainer.Visibility = Visibility.Visible;
            }
            else
            {
                BreakdownContainer.Visibility = Visibility.Collapsed;
            }

            if (!string.IsNullOrWhiteSpace(usage.StatusMessage))
            {
                CacheNoticeText.Text = $"※ {usage.StatusMessage}";
                CacheNoticeText.Visibility = Visibility.Visible;
            }
            else
            {
                CacheNoticeText.Visibility = Visibility.Collapsed;
            }
        }
        else
        {
            DataPanel.Visibility = Visibility.Collapsed;
            StatusPanel.Visibility = Visibility.Visible;

            var badgeLabel = usage.Availability switch
            {
                ProviderAvailability.Loading => "読込中",
                ProviderAvailability.NotInstalled => "未導入",
                ProviderAvailability.NotAuthenticated => "未ログイン",
                ProviderAvailability.RateLimited => "制限中",
                _ => "取得不可"
            };
            ApplyNeutralBadge(badgeLabel);

            StatusTitle.Text = usage.StatusMessage ?? "データを取得しています...";
            StatusHint.Text = usage.DetailHint ?? string.Empty;
            StatusHint.Visibility = string.IsNullOrWhiteSpace(usage.DetailHint) ? Visibility.Collapsed : Visibility.Visible;

            var hasActions = !string.IsNullOrWhiteSpace(_installCommand) || !string.IsNullOrWhiteSpace(_docsUrl);
            ActionPanel.Visibility = hasActions ? Visibility.Visible : Visibility.Collapsed;
            CopyCommandBtn.Visibility = !string.IsNullOrWhiteSpace(_installCommand) ? Visibility.Visible : Visibility.Collapsed;
            OpenDocsBtn.Visibility = !string.IsNullOrWhiteSpace(_docsUrl) ? Visibility.Visible : Visibility.Collapsed;
        }
    }

    private void ApplyPlanPillTint(ProviderKind kind)
    {
        switch (kind)
        {
            case ProviderKind.AntigravityGemini:
                PlanBadge.Background = new SolidColorBrush(Color.FromArgb(30, 56, 189, 248));
                PlanBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(80, 56, 189, 248));
                PlanText.Foreground = new SolidColorBrush(Color.FromRgb(186, 230, 253));
                break;
            case ProviderKind.AntigravityClaudeGpt:
                PlanBadge.Background = new SolidColorBrush(Color.FromArgb(34, 192, 132, 252));
                PlanBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(90, 192, 132, 252));
                PlanText.Foreground = new SolidColorBrush(Color.FromRgb(233, 213, 255));
                break;
            case ProviderKind.Codex:
                PlanBadge.Background = new SolidColorBrush(Color.FromArgb(30, 52, 211, 153));
                PlanBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(80, 52, 211, 153));
                PlanText.Foreground = new SolidColorBrush(Color.FromRgb(167, 243, 208));
                break;
            default:
                PlanBadge.Background = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255));
                PlanBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(36, 255, 255, 255));
                PlanText.Foreground = new SolidColorBrush(Color.FromRgb(200, 208, 223));
                break;
        }
    }

    private static void RenderWindowRow(
        QuotaWindow? window,
        string defaultLabel,
        DateTimeOffset now,
        TextBlock labelText,
        TextBlock resetText,
        PaceProgressBar bar,
        TextBlock usedText,
        TextBlock paceText)
    {
        labelText.Text = string.IsNullOrWhiteSpace(window?.Label) ? defaultLabel : window.Label;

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
            return new SolidColorBrush(Color.FromRgb(74, 222, 128));
        if (m.DeltaPoints < 5.0)
            return new SolidColorBrush(Color.FromRgb(125, 211, 252));
        if (m.Level == PaceLevel.Critical)
            return new SolidColorBrush(Color.FromRgb(251, 113, 133));
        return new SolidColorBrush(Color.FromRgb(251, 191, 36));
    }

    private void ApplyBadgeStyle(string label, PaceLevel level)
    {
        PaceBadgeText.Text = label;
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
                ApplyNeutralBadge(label);
                return;
        }

        PaceBadge.Background = new SolidColorBrush(bg);
        PaceBadge.BorderBrush = new SolidColorBrush(border);
        PaceBadgeText.Foreground = new SolidColorBrush(fg);
    }

    private void ApplyNeutralBadge(string label)
    {
        PaceBadgeText.Text = label;
        PaceBadge.Background = new SolidColorBrush(Color.FromArgb(24, 255, 255, 255));
        PaceBadge.BorderBrush = new SolidColorBrush(Color.FromArgb(42, 255, 255, 255));
        PaceBadgeText.Foreground = new SolidColorBrush(Color.FromRgb(180, 188, 204));
    }

    private async void CopyCommandBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_installCommand)) return;
        try
        {
            System.Windows.Clipboard.SetText(_installCommand);
            CopyCommandBtn.Content = "コピーしました ✓";
            await Task.Delay(2000);
            CopyCommandBtn.Content = "導入コマンドをコピー";
        }
        catch
        {
            // Ignore clipboard contention
        }
    }

    private void OpenDocsBtn_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_docsUrl)) return;
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = _docsUrl,
                UseShellExecute = true
            });
        }
        catch
        {
            // Ignore shell launch error
        }
    }
}
