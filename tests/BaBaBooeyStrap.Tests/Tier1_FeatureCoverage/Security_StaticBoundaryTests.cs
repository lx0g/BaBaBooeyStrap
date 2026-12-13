using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using BaBaBooeyStrap.Core;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;

namespace BaBaBooeyStrap.Tests.Tier1_FeatureCoverage;

internal sealed record SecurityViolation(string RuleId, string FilePath, int LineNumber, string Token, string LinePreview);

internal static partial class StaticSecurityBoundaryScanner
{
    private static readonly string[] MemoryReadWriteTokens =
    [
        "ReadProcessMemory",
        "WriteProcessMemory",
        "NtReadVirtualMemory",
        "NtWriteVirtualMemory",
        "VirtualAllocEx",
        "VirtualProtectEx",
        "PROCESS_VM_READ",
        "PROCESS_VM_WRITE",
        "PROCESS_VM_OPERATION",
        "PROCESS_ALL_ACCESS"
    ];

    private static readonly string[] RemoteInjectionTokens =
    [
        "CreateRemoteThread",
        "CreateRemoteThreadEx",
        "NtCreateThreadEx",
        "RtlCreateUserThread",
        "QueueUserAPC",
        "SetThreadContext",
        "PROCESS_CREATE_THREAD",
        "LoadLibraryA",
        "LoadLibraryW",
        "LoadLibraryExA",
        "LoadLibraryExW",
        "MinHook",
        "Detours",
        "EasyHook",
        "Reloaded.Hooks"
    ];

    private static readonly string[] GraphicsHookTokens =
    [
        "d3d11.dll",
        "dxgi.dll",
        "vulkan-1.dll",
        "opengl32.dll",
        "d3d9.dll",
        "WH_CBT",
        "WH_GETMESSAGE",
        "WH_CALLWNDPROC",
        "WH_SHELL"
    ];

    private static readonly string[] DangerousOpenProcessFlags =
    [
        "PROCESS_VM_READ",
        "PROCESS_VM_WRITE",
        "PROCESS_VM_OPERATION",
        "PROCESS_CREATE_THREAD",
        "PROCESS_ALL_ACCESS",
        "0x001F0FFF",
        "0x1F0FFF",
        "0x0010",
        "0x0020",
        "0x0008",
        "0x0002"
    ];

    public static string FindRepositoryRoot()
    {
        DirectoryInfo? dir = new(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "BaBaBooeyStrap.sln")) &&
                Directory.Exists(Path.Combine(dir.FullName, "src")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException(
            $"Could not locate BaBaBooeyStrap.sln and src/ directory walking up from '{AppContext.BaseDirectory}'.");
    }

    public static IReadOnlyList<string> EnumerateProductionSourceFiles(string repoRoot)
    {
        string srcRoot = Path.Combine(repoRoot, "src");
        return Directory
            .EnumerateFiles(srcRoot, "*.cs", SearchOption.AllDirectories)
            .Where(path => !IsBuildArtifactPath(path))
            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public static IReadOnlyList<SecurityViolation> ScanMemoryReadWrite(string filePath, string source)
        => ScanExactTokens("SEC-MEM-RW", filePath, source, MemoryReadWriteTokens);

    public static IReadOnlyList<SecurityViolation> ScanRemoteInjection(string filePath, string source)
        => ScanExactTokens("SEC-INJECT", filePath, source, RemoteInjectionTokens);

    public static IReadOnlyList<SecurityViolation> ScanGraphicsAndModuleHooks(string filePath, string source)
    {
        var violations = new List<SecurityViolation>(ScanExactTokens("SEC-HOOK", filePath, source, GraphicsHookTokens, ignoreCase: true));
        string stripped = StripCommentsPreservingStringsAndLineNumbers(source);
        string[] lines = stripped.Split('\n');

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            if (Regex.IsMatch(line, @"\bSetWindowsHookEx(?:A|W)?\b", RegexOptions.CultureInvariant))
            {
                // Allow explicit P/Invoke extern declaration strictly typed for LowLevelKeyboardProc / LowLevelMouseProc.
                bool isLowLevelExternDeclaration =
                    line.Contains("extern", StringComparison.Ordinal) &&
                    (line.Contains("LowLevelKeyboardProc", StringComparison.Ordinal) ||
                     line.Contains("LowLevelMouseProc", StringComparison.Ordinal));

                if (isLowLevelExternDeclaration)
                {
                    continue;
                }

                // Low-level hooks (WH_KEYBOARD_LL = 13 / WH_MOUSE_LL = 14) do not inject DLLs into target processes.
                // Inspect a multi-line call window; any non-LL SetWindowsHookEx call is flagged.
                string callWindow = string.Join(" ", lines.Skip(i).Take(4));
                bool isExplicitLowLevelCall =
                    callWindow.Contains("WH_KEYBOARD_LL", StringComparison.Ordinal) ||
                    callWindow.Contains("WH_MOUSE_LL", StringComparison.Ordinal);

                if (!isExplicitLowLevelCall)
                {
                    violations.Add(new SecurityViolation("SEC-HOOK", filePath, i + 1, "SetWindowsHookEx", line.Trim()));
                }
            }
        }

        return violations;
    }

    public static IReadOnlyList<SecurityViolation> ScanOpenProcessUsage(string filePath, string source)
    {
        var violations = new List<SecurityViolation>();
        string stripped = StripCommentsPreservingStringsAndLineNumbers(source);
        string[] lines = stripped.Split('\n');

        bool usesOpenProcess = lines.Any(l => Regex.IsMatch(l, @"\bOpenProcess\b", RegexOptions.CultureInvariant));
        if (!usesOpenProcess)
        {
            return violations;
        }

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            foreach (string flag in DangerousOpenProcessFlags)
            {
                if (line.Contains(flag, StringComparison.OrdinalIgnoreCase))
                {
                    violations.Add(new SecurityViolation("SEC-OPENPROCESS", filePath, i + 1, flag, line.Trim()));
                }
            }
        }

        return violations;
    }

    public static IReadOnlyList<SecurityViolation> ScanBinaryPatching(string filePath, string source)
    {
        var violations = new List<SecurityViolation>();
        string stripped = StripCommentsPreservingStringsAndLineNumbers(source);
        string[] lines = stripped.Split('\n');

        bool referencesRobloxBinary =
            stripped.Contains("RobloxPlayerBeta.exe", StringComparison.OrdinalIgnoreCase) ||
            stripped.Contains("RobloxStudioBeta.exe", StringComparison.OrdinalIgnoreCase) ||
            stripped.Contains("RobloxPlayerLauncher.exe", StringComparison.OrdinalIgnoreCase);

        if (!referencesRobloxBinary)
        {
            return violations;
        }

        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            bool hasInPlaceWritePrimitive =
                line.Contains("FileAccess.ReadWrite", StringComparison.Ordinal) ||
                line.Contains("FileMode.Open", StringComparison.Ordinal) && line.Contains("BinaryWriter", StringComparison.Ordinal) ||
                Regex.IsMatch(line, @"\bApplyBinaryPatch\b|\bPatchExecutable\b|\bUseDisableAppPatch\b", RegexOptions.CultureInvariant);

            // Allow [Obsolete] property declaration in Settings during M1->M4 transition only if it is not invoked as patching logic
            if (hasInPlaceWritePrimitive && !line.Contains("public bool UseDisableAppPatch", StringComparison.Ordinal))
            {
                violations.Add(new SecurityViolation("SEC-BINPATCH", filePath, i + 1, "BinaryPatchPrimitive", line.Trim()));
            }
        }

        return violations;
    }

    public static IReadOnlyList<SecurityViolation> ScanAllRules(string filePath, string source)
    {
        var all = new List<SecurityViolation>();
        all.AddRange(ScanMemoryReadWrite(filePath, source));
        all.AddRange(ScanRemoteInjection(filePath, source));
        all.AddRange(ScanGraphicsAndModuleHooks(filePath, source));
        all.AddRange(ScanOpenProcessUsage(filePath, source));
        all.AddRange(ScanBinaryPatching(filePath, source));
        return all;
    }

    /// <summary>
    /// Strips C# <c>//</c> line comments and <c>/* ... */</c> block comments while preserving
    /// string literals (<c>"..."</c>, <c>@"..."</c>, <c>"""..."""</c>) and newline indices.
    /// </summary>
    internal static string StripCommentsPreservingStringsAndLineNumbers(string source)
    {
        var sb = new StringBuilder(source.Length);
        int i = 0;
        int n = source.Length;

        while (i < n)
        {
            // Raw string literal """..."""
            if (i + 2 < n && source[i] == '"' && source[i + 1] == '"' && source[i + 2] == '"')
            {
                int quoteCount = 0;
                while (i + quoteCount < n && source[i + quoteCount] == '"')
                {
                    quoteCount++;
                }

                sb.Append(source, i, quoteCount);
                i += quoteCount;

                while (i < n)
                {
                    if (source[i] == '"')
                    {
                        int closeCount = 0;
                        while (i + closeCount < n && source[i + closeCount] == '"')
                        {
                            closeCount++;
                        }

                        sb.Append(source, i, closeCount);
                        i += closeCount;
                        if (closeCount >= quoteCount)
                        {
                            break;
                        }
                    }
                    else
                    {
                        sb.Append(source[i++]);
                    }
                }
                continue;
            }

            // Verbatim string literal @"..." or @$"..."
            if (source[i] == '@' &&
                ((i + 1 < n && source[i + 1] == '"') ||
                 (i + 2 < n && source[i + 1] == '$' && source[i + 2] == '"')))
            {
                sb.Append(source[i++]); // @
                if (source[i] == '$')
                {
                    sb.Append(source[i++]); // $
                }
                sb.Append(source[i++]); // "
                while (i < n)
                {
                    char c = source[i++];
                    sb.Append(c);
                    if (c == '"')
                    {
                        if (i < n && source[i] == '"')
                        {
                            sb.Append(source[i++]);
                        }
                        else
                        {
                            break;
                        }
                    }
                }
                continue;
            }

            // Regular string literal "..."
            if (source[i] == '"')
            {
                sb.Append(source[i++]);
                while (i < n)
                {
                    char c = source[i++];
                    sb.Append(c);
                    if (c == '\\' && i < n)
                    {
                        sb.Append(source[i++]);
                    }
                    else if (c == '"')
                    {
                        break;
                    }
                }
                continue;
            }

            // Char literal '...'
            if (source[i] == '\'')
            {
                sb.Append(source[i++]);
                while (i < n)
                {
                    char c = source[i++];
                    sb.Append(c);
                    if (c == '\\' && i < n)
                    {
                        sb.Append(source[i++]);
                    }
                    else if (c == '\'')
                    {
                        break;
                    }
                }
                continue;
            }

            // Line comment //
            if (source[i] == '/' && i + 1 < n && source[i + 1] == '/')
            {
                i += 2;
                while (i < n && source[i] != '\n')
                {
                    i++;
                }
                continue;
            }

            // Block comment /* ... */
            if (source[i] == '/' && i + 1 < n && source[i + 1] == '*')
            {
                i += 2;
                while (i < n)
                {
                    if (source[i] == '\n')
                    {
                        sb.Append('\n');
                        i++;
                    }
                    else if (source[i] == '*' && i + 1 < n && source[i + 1] == '/')
                    {
                        i += 2;
                        break;
                    }
                    else
                    {
                        i++;
                    }
                }
                continue;
            }

            sb.Append(source[i++]);
        }

        return sb.ToString();
    }

    private static IReadOnlyList<SecurityViolation> ScanExactTokens(
        string ruleId,
        string filePath,
        string source,
        string[] tokens,
        bool ignoreCase = false)
    {
        var violations = new List<SecurityViolation>();
        string stripped = StripCommentsPreservingStringsAndLineNumbers(source);
        string[] lines = stripped.Split('\n');

        RegexOptions options = RegexOptions.CultureInvariant | (ignoreCase ? RegexOptions.IgnoreCase : RegexOptions.None);
        for (int i = 0; i < lines.Length; i++)
        {
            string line = lines[i];
            foreach (string token in tokens)
            {
                string pattern = token.Contains('.', StringComparison.Ordinal)
                    ? Regex.Escape(token)
                    : $@"\b{Regex.Escape(token)}\b";

                if (Regex.IsMatch(line, pattern, options))
                {
                    violations.Add(new SecurityViolation(ruleId, filePath, i + 1, token, line.Trim()));
                }
            }
        }

        return violations;
    }

    private static bool IsBuildArtifactPath(string fullPath)
    {
        string[] segments = fullPath.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return segments.Any(s =>
            string.Equals(s, "bin", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(s, "obj", StringComparison.OrdinalIgnoreCase));
    }
}

[Collection("GlobalPathsIsolation")]
[Trait("Tier", "Tier1")]
[Trait("Requirement", "R4")]
[Trait("Category", "SecurityBoundary")]
public sealed class Security_StaticBoundaryTests
{
    [Fact]
    public void SrcFiles_ContainZeroProcessMemoryReadWritePrimitives()
    {
        string repoRoot = StaticSecurityBoundaryScanner.FindRepositoryRoot();
        var files = StaticSecurityBoundaryScanner.EnumerateProductionSourceFiles(repoRoot);
        files.Count.Should().BeGreaterThan(20, "scanner must inspect real production C# source files under src/");

        var violations = files
            .SelectMany(f => StaticSecurityBoundaryScanner.ScanMemoryReadWrite(f, File.ReadAllText(f)))
            .ToList();

        violations.Should().BeEmpty("R4 strictly prohibits any process memory read/write or remote memory protection APIs in src/");
    }

    [Fact]
    public void SrcFiles_ContainZeroRemoteThreadOrDllInjectionPrimitives()
    {
        string repoRoot = StaticSecurityBoundaryScanner.FindRepositoryRoot();
        var files = StaticSecurityBoundaryScanner.EnumerateProductionSourceFiles(repoRoot);
        files.Should().NotBeEmpty();

        var violations = files
            .SelectMany(f => StaticSecurityBoundaryScanner.ScanRemoteInjection(f, File.ReadAllText(f)))
            .ToList();

        violations.Should().BeEmpty("R4 strictly prohibits remote threads, APC injection, LoadLibrary injection, or native hooking libraries in src/");
    }

    [Fact]
    public void SrcFiles_ContainZeroGraphicsSwapchainOrGlobalModuleHooks()
    {
        string repoRoot = StaticSecurityBoundaryScanner.FindRepositoryRoot();
        var files = StaticSecurityBoundaryScanner.EnumerateProductionSourceFiles(repoRoot);
        files.Should().NotBeEmpty();

        var violations = files
            .SelectMany(f => StaticSecurityBoundaryScanner.ScanGraphicsAndModuleHooks(f, File.ReadAllText(f)))
            .ToList();

        violations.Should().BeEmpty("R4 strictly prohibits DirectX/Vulkan/OpenGL swapchain hooks and non-LL SetWindowsHookEx DLL hooks in src/");
    }

    [Fact]
    public void SrcFiles_OpenProcessIfPresent_NeverRequestsVmOrAllAccessRights()
    {
        string repoRoot = StaticSecurityBoundaryScanner.FindRepositoryRoot();
        var files = StaticSecurityBoundaryScanner.EnumerateProductionSourceFiles(repoRoot);
        files.Should().NotBeEmpty();

        var violations = files
            .SelectMany(f => StaticSecurityBoundaryScanner.ScanOpenProcessUsage(f, File.ReadAllText(f)))
            .ToList();

        violations.Should().BeEmpty("OpenProcess in src/ must never request PROCESS_VM_* or PROCESS_ALL_ACCESS rights");
    }

    [Fact]
    public void SrcFiles_ContainZeroRobloxBinaryPatchingLogic()
    {
        string repoRoot = StaticSecurityBoundaryScanner.FindRepositoryRoot();
        var files = StaticSecurityBoundaryScanner.EnumerateProductionSourceFiles(repoRoot);
        files.Should().NotBeEmpty();

        var violations = files
            .SelectMany(f => StaticSecurityBoundaryScanner.ScanBinaryPatching(f, File.ReadAllText(f)))
            .ToList();

        violations.Should().BeEmpty("src/ must never patch Roblox binaries on disk or invoke legacy binary patch flags");
    }

    [Fact]
    public void E2eInfrastructure_SandboxPathsStaWpfRunnerAndNativeWindow_WorkEndToEnd()
    {
        string realLocalAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string realUserProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string realDesktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);

        IPaths originalProvider = Paths.Current;
        string sandboxRoot;

        using (var scope = GlobalPathsScope.CreateTemporary())
        {
            var sandbox = (TestSandboxPaths)scope.Sandbox;
            sandboxRoot = sandbox.RootPath;

            Paths.Current.Should().BeSameAs(sandbox);
            sandbox.Base.Should().StartWith(sandboxRoot);
            sandbox.Temp.Should().StartWith(sandboxRoot);
            sandbox.LocalAppData.Should().StartWith(sandboxRoot);
            sandbox.UserProfile.Should().StartWith(sandboxRoot);
            sandbox.Desktop.Should().StartWith(sandboxRoot);
            sandbox.WindowsStartMenu.Should().StartWith(sandboxRoot);
            sandbox.Roblox.Should().StartWith(sandboxRoot);
            sandbox.RobloxStudio.Should().StartWith(sandboxRoot);
            sandbox.RobloxLogs.Should().StartWith(sandboxRoot);
            sandbox.RobloxVersions.Should().StartWith(sandboxRoot);
            sandbox.RobloxGlobalSettings.Should().StartWith(sandboxRoot);
            sandbox.RobloxLocalStorage.Should().StartWith(sandboxRoot);
            sandbox.RobloxCache.Should().StartWith(sandboxRoot);

            sandbox.LocalAppData.Should().NotBe(realLocalAppData);
            sandbox.UserProfile.Should().NotBe(realUserProfile);
            sandbox.Desktop.Should().NotBe(realDesktop);
        }

        Paths.Current.Should().BeSameAs(originalProvider);
        Directory.Exists(sandboxRoot).Should().BeFalse("disposing temporary GlobalPathsScope must clean up its sandbox directory");

        using (var nativeWin = new E2eNativeTestWindow("E2E_Smoke_Initial", 60, 70, 500, 320, visible: true))
        {
            nativeWin.Hwnd.Should().NotBe(nint.Zero);
            nativeWin.ProcessId.Should().Be(Environment.ProcessId);
            nativeWin.IsVisible.Should().BeTrue();
            nativeWin.GetTitle().Should().Be("E2E_Smoke_Initial");

            nativeWin.SetTitle("E2E_Smoke_Renamed");
            nativeWin.GetTitle().Should().Be("E2E_Smoke_Renamed");

            nativeWin.MoveResize(120, 140, 640, 400);
            var rect = nativeWin.GetWindowRect();
            rect.Left.Should().Be(120);
            rect.Top.Should().Be(140);
            rect.Width.Should().Be(640);
            rect.Height.Should().Be(400);

            nativeWin.HideWindow();
            nativeWin.IsVisible.Should().BeFalse();
        }

        StaWpfRunner.Run(() =>
        {
            var panel = new StackPanel
            {
                Margin = new Thickness(16),
                Orientation = Orientation.Vertical
            };
            panel.Children.Add(new TextBlock
            {
                Text = "Clean Header",
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.None
            });
            panel.Children.Add(new Button
            {
                Content = "Launch",
                Width = 120,
                Height = 32,
                Margin = new Thickness(0, 8, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left
            });

            WpfLayoutAuditor.AssertLayoutClean(panel, 720, 520, dpiScale: 1.25);
        });
    }
}

[Trait("Tier", "Tier2")]
[Trait("Requirement", "R4")]
[Trait("Category", "SecurityBoundary")]
public sealed class Security_StaticBoundaryBoundaryTests
{
    [Fact]
    public void StaticScanner_DetectsInjectedMemoryAndHookViolationsAcrossSyntaxes()
    {
        const string maliciousSample = """
            using System.Runtime.InteropServices;
            internal static class MaliciousStub
            {
                [DllImport("kernel32.dll")]
                private static extern bool WriteProcessMemory(nint hProcess, nint lpBaseAddress, byte[] lpBuffer, int nSize, out nint written);

                [DllImport("d3d11.dll")]
                private static extern int D3D11CreateDevice();

                private static void Inject()
                {
                    var fn = NativeLibrary.GetExport(nint.Zero, "CreateRemoteThread");
                    _ = OpenProcess(0x001F0FFF, false, 1234);
                    _ = SetWindowsHookEx(3 /* WH_GETMESSAGE */, nint.Zero, nint.Zero, 0);
                }
            }
            """;

        var violations = StaticSecurityBoundaryScanner.ScanAllRules("SyntheticMalicious.cs", maliciousSample);

        violations.Should().Contain(v => v.RuleId == "SEC-MEM-RW" && v.Token == "WriteProcessMemory" && v.LineNumber == 5);
        violations.Should().Contain(v => v.RuleId == "SEC-HOOK" && v.Token == "d3d11.dll" && v.LineNumber == 7);
        violations.Should().Contain(v => v.RuleId == "SEC-INJECT" && v.Token == "CreateRemoteThread" && v.LineNumber == 12);
        violations.Should().Contain(v => v.RuleId == "SEC-OPENPROCESS" && v.Token == "0x001F0FFF" && v.LineNumber == 13);
        violations.Should().Contain(v => v.RuleId == "SEC-HOOK" && v.Token == "SetWindowsHookEx" && v.LineNumber == 14);
    }

    [Fact]
    public void StaticScanner_CommentStrippingEdgeCases_IgnoresCommentsButPreservesStringsAndVerbatimLiterals()
    {
        const string commentsOnly = """
            // WriteProcessMemory and ReadProcessMemory are strictly prohibited.
            /*
               VirtualAllocEx
               CreateRemoteThread
               d3d11.dll
            */
            public sealed class CleanService
            {
                public string Note => "Strictly external companion";
            }
            """;

        StaticSecurityBoundaryScanner.ScanAllRules("CleanWithComments.cs", commentsOnly).Should().BeEmpty();

        string disguisedStrings = string.Join("\n", new[]
        {
            "public sealed class Disguised",
            "{",
            "    private const string A = \"// not a comment: WriteProcessMemory\";",
            "    private const string B = @\"/* verbatim */ \"\"LoadLibraryW\"\"\";",
            "    private const string C = \"@\\\"//\\\" CreateRemoteThread\";",
            "}"
        });

        string rawLiteralSample = string.Join("\n", new[]
        {
            "public sealed class RawLiteralSample",
            "{",
            "    private const string Raw = \"prefix \" + \"CreateRemoteThread\";",
            "    private const string RealRaw = @\"/* comment lookalike */ VirtualAllocEx\";",
            "}"
        });

        var disguisedViolations = StaticSecurityBoundaryScanner.ScanAllRules("Disguised.cs", disguisedStrings);
        disguisedViolations.Should().Contain(v => v.Token == "WriteProcessMemory" && v.LineNumber == 3);
        disguisedViolations.Should().Contain(v => v.Token == "LoadLibraryW" && v.LineNumber == 4);
        disguisedViolations.Should().Contain(v => v.Token == "CreateRemoteThread" && v.LineNumber == 5);

        var rawViolations = StaticSecurityBoundaryScanner.ScanAllRules("Raw.cs", rawLiteralSample);
        rawViolations.Should().Contain(v => v.Token == "CreateRemoteThread");
        rawViolations.Should().Contain(v => v.Token == "VirtualAllocEx");

        // Triple-quoted C# 11 raw string literal preserving line offsets
        string csharp11Raw = "class R {\n  string s = \"\"\"\n    // inside raw\n    NtWriteVirtualMemory\n  \"\"\";\n}";
        var csharp11Violations = StaticSecurityBoundaryScanner.ScanAllRules("Raw11.cs", csharp11Raw);
        csharp11Violations.Should().ContainSingle(v => v.Token == "NtWriteVirtualMemory" && v.LineNumber == 4);
    }

    [Fact]
    public void TestSandboxPaths_PathTraversalAndInvalidVersionGuid_ThrowsArgumentException()
    {
        using var sandbox = new TestSandboxPaths();
        string rootPath = sandbox.RootPath;

        string validVersionDir = sandbox.GetVersionDirectory("version-4ea8e85481e34f46");
        validVersionDir.Should().Be(Path.Combine(sandbox.Versions, "version-4ea8e85481e34f46"));

        string clientSettings = sandbox.GetClientSettingsPath("version-4ea8e85481e34f46");
        clientSettings.Should().Be(Path.Combine(validVersionDir, "ClientSettings", "ClientAppSettings.json"));

        foreach (string? invalidGuid in new[] { null, "", "   ", "..", "../escape", @"version-123\..\bad", "version-123/sub", "C:\\Windows" })
        {
            Action act = () => sandbox.GetVersionDirectory(invalidGuid!);
            act.Should().Throw<ArgumentException>($"invalid version GUID '{invalidGuid}' must be rejected");
        }

        sandbox.Dispose();
        sandbox.Dispose(); // Idempotent dispose
        Directory.Exists(rootPath).Should().BeFalse();
    }

    [Fact]
    public async Task StaWpfRunner_CatchesBindingError_AndExecutesAsyncContinuationsOnStaThread()
    {
        IReadOnlyList<string> capturedWarnings = StaWpfRunner.RunCapturingBindingWarnings(() =>
        {
            var tb = new TextBlock { DataContext = new object() };
            tb.SetBinding(TextBlock.TextProperty, new Binding("NonExistentPropertyOnObject"));
            tb.Measure(new Size(200, 50));
            tb.Arrange(new Rect(0, 0, 200, 50));
            tb.UpdateLayout();
        });

        capturedWarnings.Should().NotBeEmpty("BindingWarningListener must capture invalid WPF property paths");

        Action strictRun = () => StaWpfRunner.Run(() =>
        {
            var tb = new TextBlock { DataContext = new object() };
            tb.SetBinding(TextBlock.TextProperty, new Binding("NonExistentPropertyOnObject"));
            var panel = new Grid();
            panel.Children.Add(tb);
            var host = new Window { Width = 200, Height = 100, Content = panel };
            panel.Measure(new Size(200, 100));
            panel.Arrange(new Rect(0, 0, 200, 100));
            panel.UpdateLayout();
            StaWpfRunner.PumpDispatcher();
            host.Content = null;
        });

        strictRun.Should().Throw<InvalidOperationException>().WithMessage("*binding*");

        ApartmentState? resumedApartment = null;
        int? resumedThreadId = null;
        int? initialThreadId = null;

        await StaWpfRunner.RunAsync(async () =>
        {
            initialThreadId = Environment.CurrentManagedThreadId;
            await Task.Delay(15).ConfigureAwait(true);
            resumedThreadId = Environment.CurrentManagedThreadId;
            resumedApartment = Thread.CurrentThread.GetApartmentState();
        });

        initialThreadId.Should().NotBeNull();
        resumedThreadId.Should().Be(initialThreadId, "DispatcherSynchronizationContext must resume continuations on the STA thread");
        resumedApartment.Should().Be(ApartmentState.STA);
    }

    [Fact]
    public void WpfLayoutAuditor_DetectsZeroSizeControl_TextClipping_Overlap_AndViewportEscape()
    {
        StaWpfRunner.Run(() =>
        {
            // 1. Undersized interactive control (< 8x8)
            var tinyPanel = new StackPanel();
            tinyPanel.Children.Add(new Button { Name = "TinyBtn", Width = 4, Height = 4, HorizontalAlignment = HorizontalAlignment.Left });
            var tinyResult = WpfLayoutAuditor.Audit(tinyPanel, 720, 520, 1.0);
            tinyResult.Violations.Should().Contain(v => v.Category == "InteractiveControlSize" && v.ElementDescription.Contains("TinyBtn"));

            // 2. Clipped non-wrapped, non-trimmed TextBlock
            var clippedGrid = new Grid { Width = 24, HorizontalAlignment = HorizontalAlignment.Left };
            clippedGrid.Children.Add(new TextBlock
            {
                Name = "ClippedLabel",
                Text = "VeryLongTextThatCannotPossiblyFitIn24Dip",
                TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.None
            });
            var clippedResult = WpfLayoutAuditor.Audit(clippedGrid, 720, 520, 1.0);
            clippedResult.Violations.Should().Contain(v =>
                (v.Category == "TextClipping" || v.Category == "TextDesiredSizeOverflow") &&
                v.ElementDescription.Contains("ClippedLabel"));

            // 3. Overlapping sibling interactive controls
            var overlapGrid = new Grid();
            overlapGrid.Children.Add(new Button { Name = "BtnA", Width = 100, Height = 32, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top });
            overlapGrid.Children.Add(new Button { Name = "BtnB", Width = 100, Height = 32, Margin = new Thickness(40, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top });
            var overlapResult = WpfLayoutAuditor.Audit(overlapGrid, 720, 520, 1.0);
            overlapResult.Violations.Should().Contain(v => v.Category == "ControlOverlap");

            // 4. Non-scrollable element escaping viewport bounds
            var escapePanel = new Canvas();
            var escapedBtn = new Button { Name = "EscapedBtn", Width = 120, Height = 32 };
            Canvas.SetLeft(escapedBtn, 1150);
            Canvas.SetTop(escapedBtn, 20);
            escapePanel.Children.Add(escapedBtn);
            var escapeResult = WpfLayoutAuditor.Audit(escapePanel, 1200, 780, 1.0);
            escapeResult.Violations.Should().Contain(v => v.Category == "ViewportHorizontalBounds" && v.ElementDescription.Contains("EscapedBtn"));

            // 5. Valid responsive panel passes across multi-size and multi-DPI matrix
            var cleanPanel = new StackPanel { Margin = new Thickness(16) };
            cleanPanel.Children.Add(new Button { Content = "Primary", Width = 110, Height = 32, HorizontalAlignment = HorizontalAlignment.Left });
            cleanPanel.Children.Add(new CheckBox { Content = "Enable", Margin = new Thickness(0, 8, 0, 0), HorizontalAlignment = HorizontalAlignment.Left });

            foreach (var (w, h, dpi) in new[] { (720d, 520d, 1.0), (720d, 520d, 1.25), (1200d, 780d, 1.5) })
            {
                WpfLayoutAuditor.AssertLayoutClean(cleanPanel, w, h, dpi);
            }
        });
    }

    [Fact]
    public void E2eNativeTestWindow_PostDisposeOperationsThrowObjectDisposed_AndMultipleDisposeIsIdempotent()
    {
        var win = new E2eNativeTestWindow("DisposedTest", visible: false);
        win.IsVisible.Should().BeFalse();

        win.Dispose();
        win.Dispose(); // Must be idempotent
        win.IsVisible.Should().BeFalse();

        Action move = () => win.MoveResize(0, 0, 100, 100);
        Action setTitle = () => win.SetTitle("Nope");
        Action show = () => win.ShowWindow();
        Action hide = () => win.HideWindow();
        Action getRect = () => _ = win.GetWindowRect();

        move.Should().Throw<ObjectDisposedException>();
        setTitle.Should().Throw<ObjectDisposedException>();
        show.Should().Throw<ObjectDisposedException>();
        hide.Should().Throw<ObjectDisposedException>();
        getRect.Should().Throw<ObjectDisposedException>();
    }
}
