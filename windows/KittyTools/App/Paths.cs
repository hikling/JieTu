// 进程级路径和名字（JieTu）。首次启动时自动从旧目录 hikling 或 KittyTools 平滑迁移设置、历史和凭据。
namespace KittyTools.Infrastructure;

internal static class Paths
{
#if DEBUG
    private static readonly string Suffix =
        Environment.GetEnvironmentVariable("KITTY_DEV_SUFFIX") is { Length: > 0 } value ? "." + value : string.Empty;

    public static string ProductName => "JieTu Dev" + Suffix;

    public static string DataFolderName => "JieTu.Dev" + Suffix;

    public static string MutexName => @"Local\JieTu.Dev" + Suffix;

    public static string InstancePipeName => "JieTu.Dev.Instance" + Suffix;

    public static string RunValueName => "JieTu.Dev" + Suffix;

    public static string CredentialPrefix => "JieTu.Dev/" + Suffix;
#else
    private static readonly string Suffix =
        Environment.GetEnvironmentVariable("KITTY_PROBE_PROFILE") is { Length: > 0 and <= 32 } value &&
        value.All(char.IsAsciiLetterOrDigit)
            ? ".Probe." + value
            : string.Empty;

    public static string ProductName => "JieTu" + Suffix;

    public static string DataFolderName => "JieTu" + Suffix;

    public static string MutexName => @"Local\JieTu" + Suffix;

    public static string InstancePipeName => "JieTu.Instance" + Suffix;

    public static string RunValueName => "JieTu" + Suffix;

    public static string CredentialPrefix => "JieTu/" + Suffix;
#endif

#if DEBUG
    public static bool IsTestProfile => true;
#else
    public static bool IsTestProfile => Suffix.Length > 0;
#endif

    public static string DataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), DataFolderName);

    public static string SettingsFile => Path.Combine(DataDirectory, "settings.json");

    public static string LogsDirectory => Path.Combine(DataDirectory, "logs");

    public static string ImagesDirectory => Path.Combine(DataDirectory, "images");

    public static string ImagesFile(long id) => Path.Combine(ImagesDirectory, $"{id}.png");

    public static string DatabaseFile => Path.Combine(DataDirectory, "kitty.sqlite3");

    public static string ExecutablePath => Environment.ProcessPath ?? string.Empty;

    /// <summary>随包的应用图标（AppWindow.SetIcon 只认 .ico 文件）。</summary>
    public static string AppIconFile => Path.Combine(AppContext.BaseDirectory, "Resources", "AppIcon.ico");

    /// <summary>
    /// 首次从旧版 hikling 或 KittyTools 升级到 JieTu 时，自动把旧数据目录里的设置、剪贴板/截图历史
    /// 及凭据管理器密钥平滑复制到 %LOCALAPPDATA%\JieTu，不破坏原目录。
    /// </summary>
    public static void MigrateLegacyDataIfNeeded()
    {
        if (IsTestProfile)
        {
            return;
        }

        try
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!File.Exists(SettingsFile) && !File.Exists(DatabaseFile))
            {
                foreach (var legacyName in new[] { "hikling", "KittyTools" })
                {
                    var legacyDir = Path.Combine(localAppData, legacyName);
                    if (Directory.Exists(legacyDir))
                    {
                        CopyDirectory(legacyDir, DataDirectory);
                        UpgradeMigratedAccent();
                        break;
                    }
                }
            }

            Credentials.MigrateLegacy("hikling/");
            Credentials.MigrateLegacy("KittyTools/");
        }
        catch
        {
            // 迁移失败不影响正常启动
        }
    }

    private static void UpgradeMigratedAccent()
    {
        try
        {
            if (!File.Exists(SettingsFile))
            {
                return;
            }

            var json = File.ReadAllText(SettingsFile);
            if (json.Contains("\"accent\": \"graphite\"", StringComparison.OrdinalIgnoreCase))
            {
                var updated = json.Replace("\"accent\": \"graphite\"", "\"accent\": \"brand\"", StringComparison.OrdinalIgnoreCase);
                File.WriteAllText(SettingsFile, updated);
            }
        }
        catch
        {
        }
    }

    private static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source))
        {
            var name = Path.GetFileName(file);
            if (name.EndsWith(".log", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var destination = Path.Combine(target, name);
            if (!File.Exists(destination))
            {
                try
                {
                    File.Copy(file, destination, overwrite: false);
                }
                catch
                {
                }
            }
        }

        foreach (var dir in Directory.EnumerateDirectories(source))
        {
            var name = Path.GetFileName(dir);
            if (string.Equals(name, "logs", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(name, "updates", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            CopyDirectory(dir, Path.Combine(target, name));
        }
    }
}
