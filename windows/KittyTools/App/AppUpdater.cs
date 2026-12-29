// JieTu 应用内自动更新：检查 GitHub Releases（hikling/JieTu）最新版本、流式下载单文件 .exe 安装包、
// 校验 PE 头与可信域名后静默覆盖升级并在安装完成后自动重启 JieTu。
using System.Diagnostics;
using System.Net.Http;
using KittyTools.Core;
using KittyTools.Infrastructure;
using Microsoft.UI.Dispatching;

namespace KittyTools;

internal enum UpdateStatus
{
    Idle,
    Checking,
    UpToDate,
    Available,
    Downloading,
    Installing,
    Error,
}

internal static class AppUpdater
{
    private static readonly HttpClient ApiHttp = CreateClient(TimeSpan.FromSeconds(20));
    private static readonly HttpClient DownloadHttp = CreateClient(TimeSpan.FromMinutes(10));

    private static DispatcherQueue? _dispatcher;
    private static DispatcherQueueTimer? _startupTimer;
    private static CancellationTokenSource? _downloadCts;
    private static bool _busy;

    public static UpdateStatus Status { get; private set; } = UpdateStatus.Idle;

    public static JieTuReleaseInfo? Latest { get; private set; }

    public static double Progress { get; private set; }

    public static long DownloadedBytes { get; private set; }

    public static long TotalBytes { get; private set; }

    public static string? Error { get; private set; }

    public static string CurrentVersion
        => typeof(AppUpdater).Assembly.GetName().Version?.ToString(3) ?? "1.2.0";

    public static event Action? Changed;

    private static HttpClient CreateClient(TimeSpan timeout)
    {
        var handler = new HttpClientHandler { UseProxy = true, AllowAutoRedirect = true };
        var client = new HttpClient(handler) { Timeout = timeout };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"JieTu/{CurrentVersion}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    /// <summary>启动时调用一次：若开启自动检查更新，12 秒后静默检查一次（不拖慢启动）。</summary>
    public static void Start(DispatcherQueue dispatcher)
    {
        _dispatcher = dispatcher;
        if (Paths.IsTestProfile || !SettingsService.Current.AutoCheckUpdates)
        {
            return;
        }

        _startupTimer?.Stop();
        _startupTimer = dispatcher.CreateTimer();
        _startupTimer.IsRepeating = false;
        _startupTimer.Interval = TimeSpan.FromSeconds(12);
        _startupTimer.Tick += (_, _) => _ = CheckNowAsync(userInitiated: false);
        _startupTimer.Start();
    }

    public static async Task CheckNowAsync(bool userInitiated)
    {
        if (_busy || Status is UpdateStatus.Downloading or UpdateStatus.Installing)
        {
            return;
        }

        _busy = true;
        Error = null;
        Status = UpdateStatus.Checking;
        Notify();
        try
        {
            using var response = await ApiHttp.GetAsync(JieTuUpdateRules.LatestApiUrl);
            if (!response.IsSuccessStatusCode)
            {
                var code = (int)response.StatusCode;
                Log.Warn($"update.check-http status={code}");
                Status = UpdateStatus.Error;
                Error = code is 403 or 429 ? T("GitHub 接口请求过于频繁，请稍后再试") : T("检查更新失败（HTTP {0}）", code);
                Notify();
                return;
            }

            var json = await response.Content.ReadAsStringAsync();
            var newer = JieTuUpdateRules.ParseIfNewer(json, CurrentVersion);
            if (newer is null)
            {
                Latest = null;
                Status = UpdateStatus.UpToDate;
                Log.Info($"update.up-to-date current={CurrentVersion}");
                Notify();
                if (userInitiated)
                {
                    NoticeHost.Show(T("当前已是最新版本"), T("JieTu {0}", CurrentVersion), NoticeTone.Normal);
                }

                return;
            }

            Latest = newer;
            Status = UpdateStatus.Available;
            Log.Info($"update.available current={CurrentVersion} latest={newer.Version} bytes={newer.SizeBytes}");
            Notify();

            if (!userInitiated)
            {
                var detail = string.IsNullOrWhiteSpace(newer.Summary)
                    ? T("点击立即自动下载并覆盖升级")
                    : newer.Summary;
                NoticeHost.Show(
                    T("发现新版本 JieTu {0}", newer.Version),
                    detail,
                    NoticeTone.Normal,
                    new NoticeAction(T("立即更新"), () => _ = DownloadAndInstallAsync()));
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"update.check-failed {ex.GetType().Name}");
            Status = UpdateStatus.Error;
            Error = T("无法连接 GitHub，请检查网络或代理后重试");
            Notify();
        }
        finally
        {
            _busy = false;
        }
    }

    public static void CancelDownload()
    {
        _downloadCts?.Cancel();
    }

    public static async Task DownloadAndInstallAsync()
    {
        if (Latest is not { } release || Status is UpdateStatus.Downloading or UpdateStatus.Installing)
        {
            return;
        }

        if (!JieTuUpdateRules.IsTrustedDownloadUrl(release.DownloadUrl))
        {
            Status = UpdateStatus.Error;
            Error = T("安装包下载地址未通过安全校验");
            Notify();
            return;
        }

        _downloadCts?.Cancel();
        _downloadCts?.Dispose();
        var cts = new CancellationTokenSource();
        _downloadCts = cts;

        Status = UpdateStatus.Downloading;
        Error = null;
        Progress = 0;
        DownloadedBytes = 0;
        TotalBytes = release.SizeBytes;
        Notify();

        var updatesDir = Path.Combine(Paths.DataDirectory, "updates");
        Directory.CreateDirectory(updatesDir);
        var targetPath = Path.Combine(updatesDir, release.FileName);
        var partPath = targetPath + ".part";

        try
        {
            using var response = await DownloadHttp.GetAsync(release.DownloadUrl, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            response.EnsureSuccessStatusCode();

            var total = response.Content.Headers.ContentLength ?? release.SizeBytes;
            TotalBytes = total;
            await using (var remote = await response.Content.ReadAsStreamAsync(cts.Token))
            await using (var local = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long received = 0;
                var lastTick = Environment.TickCount64;
                int read;
                while ((read = await remote.ReadAsync(buffer, cts.Token)) > 0)
                {
                    await local.WriteAsync(buffer.AsMemory(0, read), cts.Token);
                    received += read;
                    var now = Environment.TickCount64;
                    if (now - lastTick >= 100)
                    {
                        lastTick = now;
                        DownloadedBytes = received;
                        Progress = total > 0 ? Math.Clamp((double)received / total, 0, 1) : 0;
                        Notify();
                    }
                }

                DownloadedBytes = received;
                Progress = 1;
            }

            // 校验文件完整性和 Windows PE 头（MZ）
            var info = new FileInfo(partPath);
            if (info.Length < 1024 * 1024 || !HasPeHeader(partPath))
            {
                TryDelete(partPath);
                throw new InvalidDataException("Invalid installer binary");
            }

            if (File.Exists(targetPath))
            {
                File.Delete(targetPath);
            }

            File.Move(partPath, targetPath);

            Status = UpdateStatus.Installing;
            Notify();
            Log.Info($"update.launching version={release.Version} bytes={info.Length}");

            NoticeHost.Show(T("正在安装更新…"), T("升级完成后将自动重启 JieTu"), NoticeTone.Normal);
            Process.Start(new ProcessStartInfo
            {
                FileName = targetPath,
                Arguments = "/SILENT /SUPPRESSMSGBOXES /LAUNCH=1",
                UseShellExecute = true,
            });
        }
        catch (OperationCanceledException)
        {
            TryDelete(partPath);
            Status = Latest is not null ? UpdateStatus.Available : UpdateStatus.Idle;
            Progress = 0;
            Notify();
        }
        catch (Exception ex)
        {
            TryDelete(partPath);
            Log.Warn($"update.download-failed {ex.GetType().Name}");
            Status = UpdateStatus.Error;
            Error = T("下载安装包失败，请检查网络后重试");
            Notify();
        }
    }

    private static bool HasPeHeader(string path)
    {
        try
        {
            using var fs = File.OpenRead(path);
            return fs.ReadByte() == 0x4D && fs.ReadByte() == 0x5A; // "MZ"
        }
        catch
        {
            return false;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
        }
    }

    private static void Notify()
    {
        var handler = Changed;
        if (handler is null)
        {
            return;
        }

        if (_dispatcher is { } dispatcher)
        {
            dispatcher.TryEnqueue(() => handler());
        }
        else
        {
            handler();
        }
    }
}
