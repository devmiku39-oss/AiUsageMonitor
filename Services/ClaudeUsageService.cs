using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using AiUsageMonitor.Models;

namespace AiUsageMonitor.Services;

public sealed class ClaudeUsageService : IDisposable
{
    private const string UsageEndpoint = "https://api.anthropic.com/api/oauth/usage";

    private readonly HttpClient _httpClient;
    private DateTimeOffset _rateLimitedUntil = DateTimeOffset.MinValue;
    private ProviderUsage? _lastGoodUsage;

    public ClaudeUsageService()
    {
        _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(15)
        };
    }

    public async Task<ProviderUsage> FetchAsync(bool force, CancellationToken ct)
    {
        var now = DateTimeOffset.UtcNow;

        if (!force && now < _rateLimitedUntil && _lastGoodUsage != null)
        {
            return _lastGoodUsage;
        }

        var credPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            ".claude",
            ".credentials.json");

        if (!File.Exists(credPath))
        {
            return new ProviderUsage
            {
                Kind = ProviderKind.Claude,
                DisplayName = "Claude Code",
                Availability = ProviderAvailability.NotInstalled,
                StatusMessage = "Claude Code の認証情報が見つかりません",
                DetailHint = "Claude Code をインストールしてログインすると自動で連携されます。"
            };
        }

        string? accessToken;
        string? planLabel;

        try
        {
            var raw = await File.ReadAllTextAsync(credPath, ct);
            using var doc = JsonDocument.Parse(raw);

            if (!doc.RootElement.TryGetProperty("claudeAiOauth", out var oauth))
            {
                return new ProviderUsage
                {
                    Kind = ProviderKind.Claude,
                    DisplayName = "Claude Code",
                    Availability = ProviderAvailability.NotAuthenticated,
                    StatusMessage = "Claude Code に未ログインです",
                    DetailHint = "ターミナルで `claude` を起動してログインしてください。"
                };
            }

            accessToken = oauth.TryGetProperty("accessToken", out var tokProp) ? tokProp.GetString() : null;
            var subType = oauth.TryGetProperty("subscriptionType", out var subProp) ? subProp.GetString() : null;
            planLabel = FormatPlanLabel(subType);
        }
        catch (Exception ex)
        {
            return new ProviderUsage
            {
                Kind = ProviderKind.Claude,
                DisplayName = "Claude Code",
                Availability = ProviderAvailability.Error,
                StatusMessage = "認証ファイルの読み込みに失敗しました",
                DetailHint = ex.Message
            };
        }

        if (string.IsNullOrWhiteSpace(accessToken))
        {
            return new ProviderUsage
            {
                Kind = ProviderKind.Claude,
                DisplayName = "Claude Code",
                PlanLabel = planLabel,
                Availability = ProviderAvailability.NotAuthenticated,
                StatusMessage = "アクセストークンがありません",
                DetailHint = "Claude Code で再ログインしてください。"
            };
        }

        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, UsageEndpoint);
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            req.Headers.TryAddWithoutValidation("anthropic-beta", "oauth-2025-04-20");
            req.Headers.TryAddWithoutValidation("User-Agent", "claude-code/2.1.346");
            req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

            using var res = await _httpClient.SendAsync(req, ct);

            if (res.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var retryAfter = res.Headers.RetryAfter?.Delta ?? TimeSpan.FromMinutes(5);
                if (retryAfter < TimeSpan.FromMinutes(1)) retryAfter = TimeSpan.FromMinutes(2);
                _rateLimitedUntil = DateTimeOffset.UtcNow + retryAfter;

                if (_lastGoodUsage != null)
                {
                    return new ProviderUsage
                    {
                        Kind = ProviderKind.Claude,
                        DisplayName = "Claude Code",
                        PlanLabel = _lastGoodUsage.PlanLabel,
                        Availability = ProviderAvailability.Available,
                        FiveHour = _lastGoodUsage.FiveHour,
                        SevenDay = _lastGoodUsage.SevenDay,
                        WeeklyBreakdown = _lastGoodUsage.WeeklyBreakdown,
                        LastUpdated = _lastGoodUsage.LastUpdated,
                        StatusMessage = "API取得制限中のためキャッシュを表示中"
                    };
                }

                return new ProviderUsage
                {
                    Kind = ProviderKind.Claude,
                    DisplayName = "Claude Code",
                    PlanLabel = planLabel,
                    Availability = ProviderAvailability.RateLimited,
                    StatusMessage = "一時的にレート制限中です",
                    DetailHint = "数分後に自動で再取得します。"
                };
            }

            if (res.StatusCode == HttpStatusCode.Unauthorized || res.StatusCode == HttpStatusCode.Forbidden)
            {
                return new ProviderUsage
                {
                    Kind = ProviderKind.Claude,
                    DisplayName = "Claude Code",
                    PlanLabel = planLabel,
                    Availability = ProviderAvailability.NotAuthenticated,
                    StatusMessage = "セッションの有効期限が切れました",
                    DetailHint = "Claude Code を開いてトークンを更新してください。"
                };
            }

            res.EnsureSuccessStatusCode();

            var body = await res.Content.ReadAsStringAsync(ct);
            using var json = JsonDocument.Parse(body);
            var root = json.RootElement;

            var fiveHour = ParseWindow(root, "five_hour", "5時間枠", TimeSpan.FromHours(5));
            var sevenDay = ParseWindow(root, "seven_day", "7日間（週次）", TimeSpan.FromDays(7));

            // Fallback to `limits` array if top-level properties are absent
            if ((fiveHour == null || sevenDay == null) &&
                root.TryGetProperty("limits", out var limitsProp) &&
                limitsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in limitsProp.EnumerateArray())
                {
                    var group = item.TryGetProperty("group", out var g) ? g.GetString() : null;
                    var pct = ReadDouble(item, "percent");
                    var precise = ReadDouble(item, "percent_precise");
                    var resetsAt = ReadDateTimeOffset(item, "resets_at");

                    if (fiveHour == null && string.Equals(group, "session", StringComparison.OrdinalIgnoreCase) && pct.HasValue)
                    {
                        fiveHour = new QuotaWindow
                        {
                            Label = "5時間枠",
                            WindowDuration = TimeSpan.FromHours(5),
                            UtilizationPercent = pct.Value,
                            PrecisePercent = precise,
                            ResetsAt = resetsAt
                        };
                    }
                    else if (sevenDay == null && string.Equals(group, "weekly", StringComparison.OrdinalIgnoreCase) && pct.HasValue)
                    {
                        sevenDay = new QuotaWindow
                        {
                            Label = "7日間（週次）",
                            WindowDuration = TimeSpan.FromDays(7),
                            UtilizationPercent = pct.Value,
                            PrecisePercent = precise,
                            ResetsAt = resetsAt
                        };
                    }
                }
            }

            var breakdown = ParseBreakdown(root);

            var usage = new ProviderUsage
            {
                Kind = ProviderKind.Claude,
                DisplayName = "Claude Code",
                PlanLabel = planLabel,
                Availability = ProviderAvailability.Available,
                FiveHour = fiveHour,
                SevenDay = sevenDay,
                WeeklyBreakdown = breakdown,
                LastUpdated = DateTimeOffset.UtcNow
            };

            _lastGoodUsage = usage;
            return usage;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (_lastGoodUsage != null)
            {
                return new ProviderUsage
                {
                    Kind = ProviderKind.Claude,
                    DisplayName = "Claude Code",
                    PlanLabel = _lastGoodUsage.PlanLabel,
                    Availability = ProviderAvailability.Available,
                    FiveHour = _lastGoodUsage.FiveHour,
                    SevenDay = _lastGoodUsage.SevenDay,
                    WeeklyBreakdown = _lastGoodUsage.WeeklyBreakdown,
                    LastUpdated = _lastGoodUsage.LastUpdated,
                    StatusMessage = "通信エラーのため前回値を表示中"
                };
            }

            return new ProviderUsage
            {
                Kind = ProviderKind.Claude,
                DisplayName = "Claude Code",
                PlanLabel = planLabel,
                Availability = ProviderAvailability.Error,
                StatusMessage = "使用量の取得に失敗しました",
                DetailHint = ex.Message
            };
        }
    }

    private static QuotaWindow? ParseWindow(JsonElement root, string propName, string label, TimeSpan duration)
    {
        if (!root.TryGetProperty(propName, out var el) || el.ValueKind != JsonValueKind.Object)
            return null;

        var util = ReadDouble(el, "utilization");
        if (!util.HasValue) return null;

        var precise = ReadDouble(el, "utilization_precise");
        var resetsAt = ReadDateTimeOffset(el, "resets_at");

        return new QuotaWindow
        {
            Label = label,
            WindowDuration = duration,
            UtilizationPercent = util.Value,
            PrecisePercent = precise,
            ResetsAt = resetsAt
        };
    }

    private static List<BreakdownItem> ParseBreakdown(JsonElement root)
    {
        var list = new List<BreakdownItem>();
        if (!root.TryGetProperty("seven_day_breakdown", out var bd) || bd.ValueKind != JsonValueKind.Object)
            return list;

        if (!bd.TryGetProperty("rows", out var rows) || rows.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var row in rows.EnumerateArray())
        {
            var key = row.TryGetProperty("key", out var k) ? k.GetString() ?? "" : "";
            var name = row.TryGetProperty("display_name", out var n) ? n.GetString() ?? key : key;
            var pctLimit = (int)Math.Round(ReadDouble(row, "percent_of_limit") ?? 0);
            var share = (int)Math.Round(ReadDouble(row, "percent") ?? 0);

            if (pctLimit <= 0 && share <= 0) continue;

            list.Add(new BreakdownItem
            {
                Key = key,
                DisplayName = LocalizeBreakdownName(key, name),
                PercentOfLimit = pctLimit,
                SharePercent = share
            });
        }

        list.Sort((a, b) => b.PercentOfLimit.CompareTo(a.PercentOfLimit));
        return list;
    }

    private static string LocalizeBreakdownName(string key, string fallback) => key switch
    {
        "claude_code" => "Code",
        "chat" => "Chat",
        "claude_duet" => "Duet",
        "cowork" => "Cowork",
        "other" => "その他",
        _ => fallback
    };

    private static string? FormatPlanLabel(string? subType)
    {
        if (string.IsNullOrWhiteSpace(subType)) return null;
        return subType.ToLowerInvariant() switch
        {
            "pro" => "Pro",
            "max" => "Max",
            "team" => "Team",
            "enterprise" => "Enterprise",
            _ => char.ToUpperInvariant(subType[0]) + subType[1..]
        };
    }

    private static double? ReadDouble(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var prop)) return null;
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out var d)) return d;
        return null;
    }

    private static DateTimeOffset? ReadDateTimeOffset(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.String) return null;
        var s = prop.GetString();
        if (DateTimeOffset.TryParse(s, out var dto)) return dto;
        return null;
    }

    public void Dispose()
    {
        _httpClient.Dispose();
    }
}
