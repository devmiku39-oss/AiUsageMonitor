using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace AiUsageMonitor.Services;

public enum UpdateState
{
    Idle,
    Checking,
    UpToDate,
    UpdateAvailable,
    Downloading,
    Applying,
    Error
}

public sealed class ReleaseUpdateInfo
{
    public Version Version { get; init; } = new(1, 0, 0);
    public string TagName { get; init; } = string.Empty;
    public string ReleaseUrl { get; init; } = string.Empty;
    public string AssetDownloadUrl { get; init; } = string.Empty;
    public string AssetName { get; init; } = string.Empty;
    public string ReleaseNotes { get; init; } = string.Empty;
}

public sealed class UpdateService : IDisposable
{
    public const string RepoOwner = "kitsunejai";
    public const string RepoName = "AiUsageMonitor";
    public const string ReleasesPageUrl = $"https://github.com/{RepoOwner}/{RepoName}/releases";
    private const string LatestReleaseApiUrl = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";

    private readonly SettingsService _settingsService;
    private readonly HttpClient _httpClient;
    private readonly DispatcherTimer _periodicTimer;
    private readonly SemaphoreSlim _opLock = new(1, 1);

    public Version CurrentVersion { get; }
    public string CurrentVersionText => $"v{CurrentVersion.Major}.{CurrentVersion.Minor}.{CurrentVersion.Build}";

    public UpdateState State { get; private set; } = UpdateState.Idle;
    public ReleaseUpdateInfo? AvailableUpdate { get; private set; }
    public int DownloadProgress { get; private set; }
    public string StatusMessage { get; private set; } = string.Empty;

    public event Action? StateChanged;

    public UpdateService(SettingsService settingsService)
    {
        _settingsService = settingsService;
        var asmVer = Assembly.GetExecutingAssembly().GetName().Version;
        CurrentVersion = asmVer != null
            ? new Version(asmVer.Major, asmVer.Minor, Math.Max(0, asmVer.Build))
            : new Version(1, 0, 0);

        _httpClient = new HttpClient
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
        _httpClient.DefaultRequestHeaders.UserAgent.Add(
            new ProductInfoHeaderValue("AiUsageMonitor", $"{CurrentVersion.Major}.{CurrentVersion.Minor}.{CurrentVersion.Build}"));
        _httpClient.DefaultRequestHeaders.Accept.Add(
            new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));

        _periodicTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromHours(6)
        };
        _periodicTimer.Tick += async (_, _) =>
        {
            if (_settingsService.Current.AutoCheckUpdates)
            {
                await CheckForUpdatesAsync(manual: false);
            }
        };
    }

    public void Start()
    {
        _periodicTimer.Start();

        if (_settingsService.Current.AutoCheckUpdates)
        {
            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromSeconds(12));
                if (_settingsService.Current.AutoCheckUpdates)
                {
                    await CheckForUpdatesAsync(manual: false);
                }
            });
        }
    }

    public async Task CheckForUpdatesAsync(bool manual, CancellationToken ct = default)
    {
        if (!await _opLock.WaitAsync(0, ct))
            return;

        try
        {
            State = UpdateState.Checking;
            StatusMessage = Loc.T("アップデートを確認中...", "Checking for updates...");
            StateChanged?.Invoke();

            using var res = await _httpClient.GetAsync(LatestReleaseApiUrl, ct);
            if (!res.IsSuccessStatusCode)
            {
                if (manual)
                {
                    State = UpdateState.Error;
                    StatusMessage = res.StatusCode == System.Net.HttpStatusCode.NotFound
                        ? Loc.T("公開リリースがまだありません", "No published releases yet")
                        : Loc.T($"確認に失敗しました (HTTP {(int)res.StatusCode})", $"Check failed (HTTP {(int)res.StatusCode})");
                }
                else
                {
                    State = AvailableUpdate != null ? UpdateState.UpdateAvailable : UpdateState.Idle;
                    StatusMessage = string.Empty;
                }
                StateChanged?.Invoke();
                return;
            }

            var json = await res.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var tagName = root.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() ?? "" : "";
            var htmlUrl = root.TryGetProperty("html_url", out var urlProp) ? urlProp.GetString() ?? ReleasesPageUrl : ReleasesPageUrl;
            var body = root.TryGetProperty("body", out var bodyProp) ? bodyProp.GetString() ?? "" : "";

            if (!TryParseTagVersion(tagName, out var latestVersion))
            {
                State = manual ? UpdateState.UpToDate : UpdateState.Idle;
                StatusMessage = manual ? Loc.T($"最新版です ({CurrentVersionText})", $"Up to date ({CurrentVersionText})") : string.Empty;
                StateChanged?.Invoke();
                return;
            }

            if (latestVersion <= CurrentVersion)
            {
                AvailableUpdate = null;
                State = UpdateState.UpToDate;
                StatusMessage = Loc.T($"最新版です ({CurrentVersionText})", $"Up to date ({CurrentVersionText})");
                StateChanged?.Invoke();
                return;
            }

            // Locate best release asset (prefer direct .exe, fallback to .zip)
            string? assetUrl = null;
            string? assetName = null;

            if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assets.EnumerateArray())
                {
                    var name = a.TryGetProperty("name", out var n) ? n.GetString() ?? "" : "";
                    var dl = a.TryGetProperty("browser_download_url", out var d) ? d.GetString() ?? "" : "";
                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(dl)) continue;

                    if (name.Equals("AiUsageMonitor.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        assetName = name;
                        assetUrl = dl;
                        break;
                    }

                    if (assetUrl == null &&
                        name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) &&
                        name.Contains("AiUsageMonitor", StringComparison.OrdinalIgnoreCase))
                    {
                        assetName = name;
                        assetUrl = dl;
                    }
                    else if (assetUrl == null &&
                             name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
                             name.Contains("AiUsageMonitor", StringComparison.OrdinalIgnoreCase))
                    {
                        assetName = name;
                        assetUrl = dl;
                    }
                }
            }

            AvailableUpdate = new ReleaseUpdateInfo
            {
                Version = latestVersion,
                TagName = tagName,
                ReleaseUrl = htmlUrl,
                AssetDownloadUrl = assetUrl ?? string.Empty,
                AssetName = assetName ?? string.Empty,
                ReleaseNotes = body
            };

            State = UpdateState.UpdateAvailable;
            StatusMessage = Loc.T($"新しいバージョン {tagName} が利用可能です", $"Version {tagName} is available");
            StateChanged?.Invoke();
        }
        catch (OperationCanceledException)
        {
            // Ignore
        }
        catch
        {
            if (manual)
            {
                State = UpdateState.Error;
                StatusMessage = Loc.T("アップデートの確認に失敗しました", "Failed to check for updates");
            }
            else
            {
                State = AvailableUpdate != null ? UpdateState.UpdateAvailable : UpdateState.Idle;
                StatusMessage = string.Empty;
            }
            StateChanged?.Invoke();
        }
        finally
        {
            _opLock.Release();
        }
    }

    public async Task<bool> DownloadAndApplyUpdateAsync(Action requestShutdown, CancellationToken ct = default)
    {
        if (AvailableUpdate == null) return false;

        // If release has no downloadable binary asset, open the releases page
        if (string.IsNullOrWhiteSpace(AvailableUpdate.AssetDownloadUrl) ||
            !IsTrustedGitHubUrl(AvailableUpdate.AssetDownloadUrl))
        {
            OpenReleasePage();
            return false;
        }

        if (!await _opLock.WaitAsync(0, ct))
            return false;

        try
        {
            var currentExePath = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(currentExePath) || !File.Exists(currentExePath))
            {
                State = UpdateState.Error;
                StatusMessage = Loc.T("実行ファイルのパスを特定できませんでした", "Could not locate executable path");
                StateChanged?.Invoke();
                return false;
            }

            State = UpdateState.Downloading;
            DownloadProgress = 0;
            StatusMessage = Loc.T($"{AvailableUpdate.TagName} をダウンロード中...", $"Downloading {AvailableUpdate.TagName}...");
            StateChanged?.Invoke();

            var stagingDir = Path.Combine(Path.GetTempPath(), "AiUsageMonitor_Update");
            if (Directory.Exists(stagingDir))
            {
                try { Directory.Delete(stagingDir, recursive: true); } catch { }
            }
            Directory.CreateDirectory(stagingDir);

            var downloadFilePath = Path.Combine(stagingDir, AvailableUpdate.AssetName);

            using (var res = await _httpClient.GetAsync(AvailableUpdate.AssetDownloadUrl, HttpCompletionOption.ResponseHeadersRead, ct))
            {
                res.EnsureSuccessStatusCode();
                var totalBytes = res.Content.Headers.ContentLength ?? -1L;

                await using var netStream = await res.Content.ReadAsStreamAsync(ct);
                await using var fileStream = new FileStream(downloadFilePath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);

                var buffer = new byte[81920];
                long readTotal = 0;
                int lastReportedPct = -1;

                while (true)
                {
                    var read = await netStream.ReadAsync(buffer, ct);
                    if (read == 0) break;
                    await fileStream.WriteAsync(buffer.AsMemory(0, read), ct);
                    readTotal += read;

                    if (totalBytes > 0)
                    {
                        var pct = (int)Math.Clamp(readTotal * 100L / totalBytes, 0, 100);
                        if (pct != lastReportedPct && (pct - lastReportedPct >= 3 || pct == 100))
                        {
                            lastReportedPct = pct;
                            DownloadProgress = pct;
                            StatusMessage = Loc.T($"ダウンロード中... {pct}%", $"Downloading... {pct}%");
                            StateChanged?.Invoke();
                        }
                    }
                }
            }

            string newExePath;
            if (downloadFilePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
            {
                var extractDir = Path.Combine(stagingDir, "extracted");
                ZipFile.ExtractToDirectory(downloadFilePath, extractDir, overwriteFiles: true);
                newExePath = Directory.GetFiles(extractDir, "AiUsageMonitor.exe", SearchOption.AllDirectories)
                    .FirstOrDefault() ?? string.Empty;
            }
            else
            {
                newExePath = downloadFilePath;
            }

            if (string.IsNullOrWhiteSpace(newExePath) || !IsValidPeExecutable(newExePath))
            {
                State = UpdateState.Error;
                StatusMessage = Loc.T("ダウンロードした更新ファイルの検証に失敗しました", "Update verification failed");
                StateChanged?.Invoke();
                return false;
            }

            State = UpdateState.Applying;
            StatusMessage = Loc.T("アップデートを適用して再起動しています...", "Applying update and restarting...");
            StateChanged?.Invoke();

            var scriptPath = Path.Combine(stagingDir, "apply_update.cmd");
            var currentPid = Environment.ProcessId;
            var script = new StringBuilder();
            script.AppendLine("@echo off");
            script.AppendLine("chcp 65001 >nul");
            script.AppendLine(":waitloop");
            script.AppendLine($"tasklist /FI \"PID eq {currentPid}\" 2>nul | find \"{currentPid}\" >nul");
            script.AppendLine("if %ERRORLEVEL%==0 (");
            script.AppendLine("  timeout /t 1 /nobreak >nul");
            script.AppendLine("  goto waitloop");
            script.AppendLine(")");
            script.AppendLine("set RETRIES=0");
            script.AppendLine(":copyloop");
            script.AppendLine($"copy /Y \"{newExePath}\" \"{currentExePath}\" >nul 2>&1");
            script.AppendLine("if %ERRORLEVEL% NEQ 0 (");
            script.AppendLine("  set /a RETRIES+=1");
            script.AppendLine("  if %RETRIES% LSS 6 (");
            script.AppendLine("    timeout /t 1 /nobreak >nul");
            script.AppendLine("    goto copyloop");
            script.AppendLine("  )");
            script.AppendLine(")");
            script.AppendLine($"start \"\" \"{currentExePath}\"");
            script.AppendLine($"rmdir /S /Q \"{stagingDir}\" >nul 2>&1");

            await File.WriteAllTextAsync(scriptPath, script.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct);

            Process.Start(new ProcessStartInfo
            {
                FileName = "cmd.exe",
                Arguments = $"/c \"\"{scriptPath}\"\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });

            requestShutdown();
            return true;
        }
        catch (Exception)
        {
            State = UpdateState.Error;
            StatusMessage = Loc.T("アップデートの適用に失敗しました", "Failed to apply update");
            StateChanged?.Invoke();
            return false;
        }
        finally
        {
            _opLock.Release();
        }
    }

    public void OpenReleasePage()
    {
        var url = AvailableUpdate?.ReleaseUrl;
        if (string.IsNullOrWhiteSpace(url)) url = ReleasesPageUrl;
        try
        {
            Process.Start(new ProcessStartInfo { FileName = url, UseShellExecute = true });
        }
        catch
        {
            // Ignore shell open failures
        }
    }

    private static bool TryParseTagVersion(string tag, out Version version)
    {
        version = new Version(0, 0, 0);
        if (string.IsNullOrWhiteSpace(tag)) return false;

        var cleaned = tag.Trim().TrimStart('v', 'V');
        var dashIdx = cleaned.IndexOf('-');
        if (dashIdx >= 0) cleaned = cleaned[..dashIdx];

        if (!Version.TryParse(cleaned, out var parsed) || parsed == null)
            return false;

        version = new Version(parsed.Major, Math.Max(0, parsed.Minor), Math.Max(0, parsed.Build));
        return true;
    }

    private static bool IsTrustedGitHubUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri)) return false;
        if (!uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)) return false;
        var host = uri.Host.ToLowerInvariant();
        return host == "github.com" ||
               host.EndsWith(".githubusercontent.com", StringComparison.Ordinal);
    }

    private static bool IsValidPeExecutable(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists || fi.Length < 32 * 1024) return false;
            using var fs = File.OpenRead(path);
            var b0 = fs.ReadByte();
            var b1 = fs.ReadByte();
            return b0 == 0x4D && b1 == 0x5A; // 'M', 'Z'
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        _periodicTimer.Stop();
        _httpClient.Dispose();
        _opLock.Dispose();
    }
}
