using System.Text.RegularExpressions;
using BaBaBooeyStrap.Core;

namespace BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;

[CollectionDefinition("GlobalPathsIsolation", DisableParallelization = true)]
public sealed class GlobalPathsIsolationCollection
{
}

/// <summary>
/// Full-surface <see cref="IPaths"/> implementation redirecting every directory and file path
/// into an isolated <c>%TEMP%\BaBaBooeyStrap_E2E_&lt;guid&gt;</c> sandbox so tests never touch
/// <c>%LOCALAPPDATA%\BaBaBooeyStrap</c>, <c>%LOCALAPPDATA%\Roblox</c>, <c>%USERPROFILE%</c>,
/// <c>Desktop</c>, or <c>Start Menu</c>.
/// </summary>
public sealed partial class TestSandboxPaths : IPaths, IDisposable
{
    [GeneratedRegex(@"^version-[A-Za-z0-9][A-Za-z0-9_-]{0,127}$", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 100)]
    private static partial Regex SafeVersionGuidRegex();

    private readonly bool _ownsRootDirectory;
    private volatile string _base;
    private volatile bool _initialized;
    private int _disposed;

    public string RootPath { get; }

    public string Base => _base;
    public string Downloads => Path.Combine(Base, "Downloads");
    public string Logs => Path.Combine(Base, "Logs");
    public string Versions => Path.Combine(Base, "Versions");
    public string Modifications => Path.Combine(Base, "Modifications");
    public string CustomThemes => Path.Combine(Base, "CustomThemes");
    public string SavedFlagProfiles => Path.Combine(Base, "SavedFlagProfiles");
    public string Integrations => Path.Combine(Base, "Integrations");
    public string Application => Path.Combine(Base, "BaBaBooeyStrap.exe");

    public string AccountsFile => Path.Combine(Base, "accounts.dat");
    public string TargetsFile => Path.Combine(Base, "targets.json");
    public string SettingsFile => Path.Combine(Base, "Settings.json");
    public string StateFile => Path.Combine(Base, "State.json");
    public string RobloxStateFile => Path.Combine(Base, "RobloxState.json");

    public string Temp { get; }
    public string TempUpdates => Path.Combine(Temp, "BaBaBooeyStrap", "Updates");
    public string TempLogs => Path.Combine(Temp, "BaBaBooeyStrap", "Logs");

    public string UserProfile { get; }
    public string LocalAppData { get; }
    public string Desktop { get; }
    public string WindowsStartMenu { get; }
    public string System { get; }
    public string Process => Application;

    public string Roblox => Path.Combine(LocalAppData, "Roblox");
    public string RobloxStudio => Path.Combine(LocalAppData, "Roblox Studio");
    public string RobloxLogs => Path.Combine(Roblox, "logs");
    public string RobloxVersions => Path.Combine(Roblox, "Versions");
    public string RobloxGlobalSettings => Path.Combine(Roblox, "GlobalBasicSettings_13.xml");
    public string RobloxLocalStorage => Path.Combine(Roblox, "LocalStorage");
    public string RobloxCache => Path.Combine(Temp, "Roblox");

    public bool Initialized => _initialized;

    public TestSandboxPaths(string? customRootPath = null, bool createDirectories = true)
    {
        if (string.IsNullOrWhiteSpace(customRootPath))
        {
            RootPath = Path.Combine(Path.GetTempPath(), $"BaBaBooeyStrap_E2E_{Guid.NewGuid():N}");
            _ownsRootDirectory = true;
        }
        else
        {
            RootPath = Path.GetFullPath(customRootPath);
            _ownsRootDirectory = false;
        }

        _base = Path.Combine(RootPath, "BaBaBooeyStrap");
        Temp = Path.Combine(RootPath, "Temp");
        UserProfile = Path.Combine(RootPath, "UserProfile");
        LocalAppData = Path.Combine(RootPath, "LocalAppData");
        Desktop = Path.Combine(RootPath, "Desktop");
        WindowsStartMenu = Path.Combine(RootPath, "StartMenu", "Programs");
        System = Path.Combine(RootPath, "System");
        _initialized = true;

        if (createDirectories)
        {
            EnsureDirectoriesExist();
        }
    }

    public void Initialize(string? baseDirectory = null)
    {
        if (!string.IsNullOrWhiteSpace(baseDirectory))
        {
            _base = Path.GetFullPath(baseDirectory);
        }

        _initialized = true;
    }

    public void EnsureDirectoriesExist()
    {
        Directory.CreateDirectory(RootPath);
        Directory.CreateDirectory(Base);
        Directory.CreateDirectory(Downloads);
        Directory.CreateDirectory(Logs);
        Directory.CreateDirectory(Versions);
        Directory.CreateDirectory(Modifications);
        Directory.CreateDirectory(CustomThemes);
        Directory.CreateDirectory(SavedFlagProfiles);
        Directory.CreateDirectory(Integrations);
        Directory.CreateDirectory(Temp);
        Directory.CreateDirectory(TempUpdates);
        Directory.CreateDirectory(TempLogs);
        Directory.CreateDirectory(UserProfile);
        Directory.CreateDirectory(LocalAppData);
        Directory.CreateDirectory(Desktop);
        Directory.CreateDirectory(WindowsStartMenu);
        Directory.CreateDirectory(System);
        Directory.CreateDirectory(Roblox);
        Directory.CreateDirectory(RobloxStudio);
        Directory.CreateDirectory(RobloxLogs);
        Directory.CreateDirectory(RobloxVersions);
        Directory.CreateDirectory(RobloxLocalStorage);
        Directory.CreateDirectory(RobloxCache);
    }

    public string GetVersionDirectory(string versionGuid)
    {
        if (string.IsNullOrWhiteSpace(versionGuid))
        {
            throw new ArgumentException("Version GUID cannot be null or whitespace.", nameof(versionGuid));
        }

        string trimmed = versionGuid.Trim();
        if (!SafeVersionGuidRegex().IsMatch(trimmed) ||
            trimmed.Contains("..", StringComparison.Ordinal) ||
            trimmed.IndexOfAny(['/', '\\', ':']) >= 0)
        {
            throw new ArgumentException($"Invalid Roblox version GUID '{versionGuid}'.", nameof(versionGuid));
        }

        string versionsRoot = Path.GetFullPath(Versions);
        string combined = Path.GetFullPath(Path.Combine(versionsRoot, trimmed));
        string prefix = versionsRoot.EndsWith(Path.DirectorySeparatorChar)
            ? versionsRoot
            : versionsRoot + Path.DirectorySeparatorChar;

        if (!combined.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException($"Version directory '{versionGuid}' escapes Versions root.", nameof(versionGuid));
        }

        return combined;
    }

    public string GetClientSettingsPath(string? versionGuid = null)
    {
        if (!string.IsNullOrWhiteSpace(versionGuid))
        {
            return Path.Combine(GetVersionDirectory(versionGuid), "ClientSettings", "ClientAppSettings.json");
        }

        return Path.Combine(Modifications, "ClientSettings", "ClientAppSettings.json");
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        if (!_ownsRootDirectory || !Directory.Exists(RootPath))
        {
            return;
        }

        for (int attempt = 1; attempt <= 5; attempt++)
        {
            try
            {
                var dirInfo = new DirectoryInfo(RootPath);
                foreach (var file in dirInfo.GetFiles("*", SearchOption.AllDirectories))
                {
                    try { file.Attributes = FileAttributes.Normal; } catch { }
                }

                foreach (var subDir in dirInfo.GetDirectories("*", SearchOption.AllDirectories))
                {
                    try { subDir.Attributes = FileAttributes.Normal; } catch { }
                }

                try { dirInfo.Attributes = FileAttributes.Normal; } catch { }
                Directory.Delete(RootPath, recursive: true);
                break;
            }
            catch (IOException) when (attempt < 5)
            {
                Thread.Sleep(50 * attempt);
            }
            catch (UnauthorizedAccessException) when (attempt < 5)
            {
                Thread.Sleep(50 * attempt);
            }
            catch
            {
                break;
            }
        }
    }
}

/// <summary>
/// Scoped guard that temporarily sets <see cref="Paths.Current"/> to a sandbox <see cref="IPaths"/>
/// provider and deterministically restores the prior provider on <see cref="Dispose"/>.
/// Tests using this scope should be decorated with <c>[Collection("GlobalPathsIsolation")]</c>.
/// </summary>
public sealed class GlobalPathsScope : IDisposable
{
    private readonly IPaths _previousProvider;
    private readonly TestSandboxPaths? _ownedSandbox;
    private int _disposed;

    public IPaths Sandbox { get; }

    public GlobalPathsScope(IPaths sandboxPaths, bool disposeSandboxOnExit = false)
    {
        Sandbox = sandboxPaths ?? throw new ArgumentNullException(nameof(sandboxPaths));
        _ownedSandbox = disposeSandboxOnExit ? sandboxPaths as TestSandboxPaths : null;
        _previousProvider = Paths.Current;
        Paths.SetProvider(Sandbox);
    }

    public static GlobalPathsScope CreateTemporary()
    {
        var sandbox = new TestSandboxPaths();
        return new GlobalPathsScope(sandbox, disposeSandboxOnExit: true);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            Paths.SetProvider(_previousProvider);
        }
        finally
        {
            _ownedSandbox?.Dispose();
        }
    }
}
