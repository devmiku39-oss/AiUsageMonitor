using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using AiUsageMonitor.Models;

namespace AiUsageMonitor.Services;

public sealed class AntigravityUsageService
{
    public const string InstallCommand = "irm https://antigravity.google/cli/install.ps1 | iex";
    public const string DocsUrl = "https://antigravity.google/docs/getting-started";

    private ProviderUsage? _lastGoodUsage;

    public async Task<ProviderUsage> FetchAsync(CancellationToken ct)
    {
        var cliPath = FindAgyCliPath();
        if (cliPath == null)
        {
            return new ProviderUsage
            {
                Kind = ProviderKind.Antigravity,
                DisplayName = "Antigravity",
                Availability = ProviderAvailability.NotInstalled,
                StatusMessage = "公式 CLI（agy）が未インストールです",
                DetailHint = "公式 CLI をインストールしてログインすると 5時間枠・週間枠の使用量が自動表示されます。"
            };
        }

        try
        {
            var (exitCode, stdout, stderr) = await RunAgyCommandAsync(cliPath, "usage --json", ct);
            var combined = $"{stdout}\n{stderr}";

            if (IsAuthRequired(combined))
            {
                return new ProviderUsage
                {
                    Kind = ProviderKind.Antigravity,
                    DisplayName = "Antigravity",
                    Availability = ProviderAvailability.NotAuthenticated,
                    StatusMessage = "Antigravity CLI に未ログインです",
                    DetailHint = "ターミナルで `agy` を実行し、Google アカウントでログインしてください。"
                };
            }

            if (IsApiKeyUnsupported(combined))
            {
                return new ProviderUsage
                {
                    Kind = ProviderKind.Antigravity,
                    DisplayName = "Antigravity",
                    Availability = ProviderAvailability.Error,
                    StatusMessage = "API キー認証ではクォータ取得に対応していません",
                    DetailHint = "Google AI Pro / Ultra 等のアカウントログインで利用できます。"
                };
            }

            if (!string.IsNullOrWhiteSpace(stdout))
            {
                var parsed = ParseOutput(stdout);
                if (parsed != null && parsed.HasData)
                {
                    _lastGoodUsage = parsed;
                    return parsed;
                }
            }

            // Fallback: try plain text `agy usage` if `--json` returned non-JSON or unrecognized format
            if (exitCode != 0 || string.IsNullOrWhiteSpace(stdout))
            {
                var (_, textOut, textErr) = await RunAgyCommandAsync(cliPath, "usage", ct);
                var textCombined = $"{textOut}\n{textErr}";
                if (IsAuthRequired(textCombined))
                {
                    return new ProviderUsage
                    {
                        Kind = ProviderKind.Antigravity,
                        DisplayName = "Antigravity",
                        Availability = ProviderAvailability.NotAuthenticated,
                        StatusMessage = "Antigravity CLI に未ログインです",
                        DetailHint = "ターミナルで `agy` を実行してログインしてください。"
                    };
                }

                var fallbackParsed = ParsePlainText(textOut);
                if (fallbackParsed != null && fallbackParsed.HasData)
                {
                    _lastGoodUsage = fallbackParsed;
                    return fallbackParsed;
                }
            }

            if (_lastGoodUsage != null)
            {
                return _lastGoodUsage;
            }

            return new ProviderUsage
            {
                Kind = ProviderKind.Antigravity,
                DisplayName = "Antigravity",
                Availability = ProviderAvailability.Error,
                StatusMessage = "クォータ情報を読み取れませんでした",
                DetailHint = string.IsNullOrWhiteSpace(stderr)
                    ? "ターミナルで `agy usage` が正常に動作するか確認してください。"
                    : stderr.Trim().Split('\n')[0]
            };
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (_lastGoodUsage != null)
                return _lastGoodUsage;

            return new ProviderUsage
            {
                Kind = ProviderKind.Antigravity,
                DisplayName = "Antigravity",
                Availability = ProviderAvailability.Error,
                StatusMessage = "Antigravity の取得中にエラーが発生しました",
                DetailHint = ex.Message
            };
        }
    }

    public static string? FindAgyCliPath()
    {
        var candidates = new List<string>();
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

        candidates.Add(Path.Combine(localAppData, "agy", "bin", "agy.exe"));
        candidates.Add(Path.Combine(localAppData, "Programs", "agy", "agy.exe"));
        candidates.Add(Path.Combine(userProfile, ".local", "bin", "agy.exe"));
        candidates.Add(Path.Combine(appData, "npm", "agy.cmd"));

        var pathEnv = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = dir.Trim().Trim('"');
            if (string.IsNullOrEmpty(trimmed)) continue;
            candidates.Add(Path.Combine(trimmed, "agy.exe"));
            candidates.Add(Path.Combine(trimmed, "agy.cmd"));
        }

        return candidates.FirstOrDefault(File.Exists);
    }

    private static async Task<(int ExitCode, string StdOut, string StdErr)> RunAgyCommandAsync(
        string cliPath,
        string arguments,
        CancellationToken ct)
    {
        var isCmd = cliPath.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase);
        var psi = new ProcessStartInfo
        {
            FileName = isCmd ? "cmd.exe" : cliPath,
            Arguments = isCmd ? $"/c \"\"{cliPath}\" {arguments}\"" : arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        using var proc = new Process { StartInfo = psi };
        proc.Start();
        try { proc.StandardInput.Close(); } catch { }

        var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        var stderrTask = proc.StandardError.ReadToEndAsync(ct);

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(25));

        try
        {
            await proc.WaitForExitAsync(timeoutCts.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            try { proc.Kill(entireProcessTree: true); } catch { }
            return (-1, string.Empty, "タイムアウトしました");
        }

        var stdout = await stdoutTask;
        var stderr = await stderrTask;
        return (proc.ExitCode, stdout, stderr);
    }

    private static bool IsAuthRequired(string text)
    {
        var lower = text.ToLowerInvariant();
        return lower.Contains("not logged in") ||
               lower.Contains("not authenticated") ||
               lower.Contains("please sign in") ||
               lower.Contains("agy login") ||
               lower.Contains("unauthenticated");
    }

    private static bool IsApiKeyUnsupported(string text)
    {
        var lower = text.ToLowerInvariant();
        return lower.Contains("api key") && (lower.Contains("not supported") || lower.Contains("unavailable"));
    }

    private static ProviderUsage? ParseOutput(string stdout)
    {
        var trimmed = stdout.Trim();
        var jsonStart = trimmed.IndexOf('{');
        var arrayStart = trimmed.IndexOf('[');
        int start = -1;
        if (jsonStart >= 0 && arrayStart >= 0) start = Math.Min(jsonStart, arrayStart);
        else start = Math.Max(jsonStart, arrayStart);

        if (start >= 0)
        {
            var jsonText = trimmed[start..];
            try
            {
                using var doc = JsonDocument.Parse(jsonText);
                var fromJson = ParseJsonRoot(doc.RootElement);
                if (fromJson != null && fromJson.HasData)
                    return fromJson;

                // If the JSON envelope includes a formatted `response` text, parse that
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("response", out var respEl) &&
                    respEl.ValueKind == JsonValueKind.String)
                {
                    var fromResp = ParsePlainText(respEl.GetString() ?? string.Empty);
                    if (fromResp != null && fromResp.HasData)
                        return fromResp;
                }
            }
            catch
            {
                // Fall through to plain text parser
            }
        }

        return ParsePlainText(trimmed);
    }

    private static ProviderUsage? ParseJsonRoot(JsonElement root)
    {
        // Unwrap envelope objects like { command: { data: ... } } or { data: ... }
        var target = root;
        if (target.ValueKind == JsonValueKind.Object)
        {
            if (target.TryGetProperty("command", out var cmd) && cmd.ValueKind == JsonValueKind.Object &&
                cmd.TryGetProperty("data", out var cmdData))
            {
                target = cmdData;
            }
            else if (target.TryGetProperty("data", out var data))
            {
                target = data;
            }
        }

        var groups = new List<ModelGroupQuota>();

        // Shape A: groups / model_groups / quota_groups array
        if (target.ValueKind == JsonValueKind.Object)
        {
            foreach (var arrKey in new[] { "groups", "model_groups", "quota_groups", "modelGroups" })
            {
                if (target.TryGetProperty(arrKey, out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var g in arr.EnumerateArray())
                    {
                        var parsedGroup = ParseModelGroup(g);
                        if (parsedGroup != null) groups.Add(parsedGroup);
                    }
                }
            }

            // Shape B: direct buckets / limits / quotas array
            if (groups.Count == 0)
            {
                foreach (var arrKey in new[] { "buckets", "limits", "quotas" })
                {
                    if (target.TryGetProperty(arrKey, out var arr) && arr.ValueKind == JsonValueKind.Array)
                    {
                        var (five, seven) = ParseBucketArray(arr);
                        if (five != null || seven != null)
                        {
                            groups.Add(new ModelGroupQuota
                            {
                                GroupName = "Gemini モデル群",
                                FiveHour = five,
                                SevenDay = seven
                            });
                        }
                    }
                }
            }

            // Shape C: direct five_hour & seven_day / weekly objects
            if (groups.Count == 0)
            {
                var five = TryParseWindowObject(target, "five_hour", "5時間枠", TimeSpan.FromHours(5))
                        ?? TryParseWindowObject(target, "fiveHour", "5時間枠", TimeSpan.FromHours(5))
                        ?? TryParseWindowObject(target, "session", "5時間枠", TimeSpan.FromHours(5));
                var seven = TryParseWindowObject(target, "seven_day", "7日間（週次）", TimeSpan.FromDays(7))
                         ?? TryParseWindowObject(target, "weekly", "7日間（週次）", TimeSpan.FromDays(7))
                         ?? TryParseWindowObject(target, "sevenDay", "7日間（週次）", TimeSpan.FromDays(7));

                if (five != null || seven != null)
                {
                    groups.Add(new ModelGroupQuota
                    {
                        GroupName = "Gemini モデル群",
                        FiveHour = five,
                        SevenDay = seven
                    });
                }
            }
        }
        else if (target.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in target.EnumerateArray())
            {
                var parsedGroup = ParseModelGroup(item);
                if (parsedGroup != null) groups.Add(parsedGroup);
            }
        }

        if (groups.Count == 0) return null;

        // Prefer Gemini group as primary display on taskbar
        var primary = groups.FirstOrDefault(g => g.GroupName.Contains("Gemini", StringComparison.OrdinalIgnoreCase))
                      ?? groups[0];

        return new ProviderUsage
        {
            Kind = ProviderKind.Antigravity,
            DisplayName = "Antigravity",
            PlanLabel = groups.Count > 1 ? primary.GroupName : null,
            Availability = ProviderAvailability.Available,
            FiveHour = primary.FiveHour,
            SevenDay = primary.SevenDay,
            ModelGroups = groups,
            LastUpdated = DateTimeOffset.UtcNow
        };
    }

    private static ModelGroupQuota? ParseModelGroup(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object) return null;

        var name = ReadString(el, "group_name")
                ?? ReadString(el, "model_group")
                ?? ReadString(el, "display_name")
                ?? ReadString(el, "name")
                ?? "Gemini モデル群";

        QuotaWindow? five = null;
        QuotaWindow? seven = null;

        foreach (var arrKey in new[] { "buckets", "limits", "windows", "quotas" })
        {
            if (el.TryGetProperty(arrKey, out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                (five, seven) = ParseBucketArray(arr);
                break;
            }
        }

        five ??= TryParseWindowObject(el, "five_hour", "5時間枠", TimeSpan.FromHours(5))
              ?? TryParseWindowObject(el, "fiveHour", "5時間枠", TimeSpan.FromHours(5));
        seven ??= TryParseWindowObject(el, "weekly", "7日間（週次）", TimeSpan.FromDays(7))
               ?? TryParseWindowObject(el, "seven_day", "7日間（週次）", TimeSpan.FromDays(7))
               ?? TryParseWindowObject(el, "sevenDay", "7日間（週次）", TimeSpan.FromDays(7));

        if (five == null && seven == null) return null;

        return new ModelGroupQuota
        {
            GroupName = LocalizeGroupName(name),
            FiveHour = five,
            SevenDay = seven
        };
    }

    private static (QuotaWindow? FiveHour, QuotaWindow? SevenDay) ParseBucketArray(JsonElement arr)
    {
        QuotaWindow? five = null;
        QuotaWindow? seven = null;

        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;

            var windowType = (ReadString(item, "window")
                           ?? ReadString(item, "period")
                           ?? ReadString(item, "kind")
                           ?? ReadString(item, "type")
                           ?? ReadString(item, "name")
                           ?? string.Empty).ToLowerInvariant();

            var usedPct = ExtractUsedPercent(item);
            if (!usedPct.HasValue) continue;

            var resetsAt = ExtractResetTime(item);

            if (windowType.Contains("5h") || windowType.Contains("five") || windowType.Contains("hour") || windowType.Contains("session"))
            {
                five ??= new QuotaWindow
                {
                    Label = "5時間枠",
                    WindowDuration = TimeSpan.FromHours(5),
                    UtilizationPercent = usedPct.Value,
                    PrecisePercent = usedPct.Value,
                    ResetsAt = resetsAt
                };
            }
            else if (windowType.Contains("week") || windowType.Contains("7d") || windowType.Contains("seven"))
            {
                seven ??= new QuotaWindow
                {
                    Label = "7日間（週次）",
                    WindowDuration = TimeSpan.FromDays(7),
                    UtilizationPercent = usedPct.Value,
                    PrecisePercent = usedPct.Value,
                    ResetsAt = resetsAt
                };
            }
        }

        return (five, seven);
    }

    private static QuotaWindow? TryParseWindowObject(JsonElement parent, string key, string label, TimeSpan duration)
    {
        if (!parent.TryGetProperty(key, out var el) || el.ValueKind != JsonValueKind.Object)
            return null;

        var usedPct = ExtractUsedPercent(el);
        if (!usedPct.HasValue) return null;

        return new QuotaWindow
        {
            Label = label,
            WindowDuration = duration,
            UtilizationPercent = usedPct.Value,
            PrecisePercent = usedPct.Value,
            ResetsAt = ExtractResetTime(el)
        };
    }

    private static double? ExtractUsedPercent(JsonElement el)
    {
        // Direct used percentage fields
        foreach (var key in new[] { "utilization", "used_percent", "usedPercent", "percent_used", "percent" })
        {
            var v = ReadDouble(el, key);
            if (v.HasValue) return Math.Clamp(v.Value <= 1.0 && key == "utilization" && v.Value > 0 ? v.Value : v.Value, 0, 100);
        }

        // Used fraction (0.0 .. 1.0)
        foreach (var key in new[] { "used_fraction", "usedFraction" })
        {
            var v = ReadDouble(el, key);
            if (v.HasValue) return Math.Clamp(v.Value <= 1.0 ? v.Value * 100.0 : v.Value, 0, 100);
        }

        // Remaining fraction (0.0 .. 1.0) -> convert to used %
        foreach (var key in new[] { "remaining_fraction", "remainingFraction" })
        {
            var v = ReadDouble(el, key);
            if (v.HasValue)
            {
                var remPct = v.Value <= 1.0 ? v.Value * 100.0 : v.Value;
                return Math.Clamp(100.0 - remPct, 0, 100);
            }
        }

        // Remaining percent (0 .. 100) -> convert to used %
        foreach (var key in new[] { "remaining_percent", "remainingPercent", "percent_remaining" })
        {
            var v = ReadDouble(el, key);
            if (v.HasValue) return Math.Clamp(100.0 - v.Value, 0, 100);
        }

        return null;
    }

    private static DateTimeOffset? ExtractResetTime(JsonElement el)
    {
        foreach (var key in new[] { "reset_time", "resetTime", "resets_at", "resetsAt" })
        {
            var s = ReadString(el, key);
            if (string.IsNullOrWhiteSpace(s)) continue;
            if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dto))
                return dto;

            var parsedSpan = TryParseRelativeDuration(s);
            if (parsedSpan.HasValue) return DateTimeOffset.UtcNow + parsedSpan.Value;
        }

        return null;
    }

    private static ProviderUsage? ParsePlainText(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        // Strip ANSI escape sequences
        var clean = Regex.Replace(text, @"\x1B\[[0-9;]*[mK]", string.Empty);

        QuotaWindow? five = null;
        QuotaWindow? seven = null;

        foreach (var line in clean.Split('\n'))
        {
            var lower = line.ToLowerInvariant();
            var pctMatch = Regex.Match(line, @"(\d{1,3}(?:\.\d+)?)\s*%");
            if (!pctMatch.Success) continue;

            if (!double.TryParse(pctMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var val))
                continue;

            var isRemaining = lower.Contains("remain") || lower.Contains("left") || lower.Contains("残り");
            var used = isRemaining ? Math.Clamp(100.0 - val, 0, 100) : Math.Clamp(val, 0, 100);
            var span = TryParseRelativeDuration(line);
            DateTimeOffset? resetsAt = span.HasValue ? DateTimeOffset.UtcNow + span.Value : null;

            if (five == null && (lower.Contains("5h") || lower.Contains("5 hour") || lower.Contains("5時間")))
            {
                five = new QuotaWindow
                {
                    Label = "5時間枠",
                    WindowDuration = TimeSpan.FromHours(5),
                    UtilizationPercent = used,
                    PrecisePercent = used,
                    ResetsAt = resetsAt
                };
            }
            else if (seven == null && (lower.Contains("week") || lower.Contains("7d") || lower.Contains("7 day") || lower.Contains("週間") || lower.Contains("7日")))
            {
                seven = new QuotaWindow
                {
                    Label = "7日間（週次）",
                    WindowDuration = TimeSpan.FromDays(7),
                    UtilizationPercent = used,
                    PrecisePercent = used,
                    ResetsAt = resetsAt
                };
            }
        }

        if (five == null && seven == null) return null;

        return new ProviderUsage
        {
            Kind = ProviderKind.Antigravity,
            DisplayName = "Antigravity",
            Availability = ProviderAvailability.Available,
            FiveHour = five,
            SevenDay = seven,
            LastUpdated = DateTimeOffset.UtcNow
        };
    }

    private static TimeSpan? TryParseRelativeDuration(string text)
    {
        var dMatch = Regex.Match(text, @"(\d+)\s*d(?:ays?)?\b", RegexOptions.IgnoreCase);
        var hMatch = Regex.Match(text, @"(\d+)\s*h(?:ours?|rs?)?\b", RegexOptions.IgnoreCase);
        var mMatch = Regex.Match(text, @"(\d+)\s*m(?:ins?|inutes?)?\b", RegexOptions.IgnoreCase);

        if (!dMatch.Success && !hMatch.Success && !mMatch.Success) return null;

        var days = dMatch.Success ? int.Parse(dMatch.Groups[1].Value) : 0;
        var hours = hMatch.Success ? int.Parse(hMatch.Groups[1].Value) : 0;
        var mins = mMatch.Success ? int.Parse(mMatch.Groups[1].Value) : 0;
        return new TimeSpan(days, hours, mins, 0);
    }

    private static string LocalizeGroupName(string raw)
    {
        if (raw.Contains("Gemini", StringComparison.OrdinalIgnoreCase)) return "Gemini モデル群";
        if (raw.Contains("Claude", StringComparison.OrdinalIgnoreCase)) return "Claude / GPT モデル群";
        return raw;
    }

    private static string? ReadString(JsonElement el, string name)
    {
        return el.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
    }

    private static double? ReadDouble(JsonElement el, string name)
    {
        return el.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetDouble(out var d) ? d : null;
    }
}
