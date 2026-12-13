using BaBaBooeyStrap.Core.Interop;
using BaBaBooeyStrap.Integrations.Window;
using BaBaBooeyStrap.Tests.Tier1_FeatureCoverage.Infrastructure;

namespace BaBaBooeyStrap.Tests.Tier1_FeatureCoverage;

[Trait("Tier", "Tier1")]
[Trait("Requirement", "R1")]
[Trait("Feature", "F18")]
public sealed class Integrations_WindowHooksTests
{
    // Valid 1x1 32bpp uncompressed .ico (ICONDIR + ICONDIRENTRY + BITMAPINFOHEADER + 1px BGRA + AND mask)
    private static byte[] CreateMinimalValid1x1IcoBytes() =>
    [
        0x00, 0x00, 0x01, 0x00, 0x01, 0x00, // ICONDIR: reserved=0, type=1, count=1
        0x01, 0x01, 0x00, 0x00, 0x01, 0x00, 0x20, 0x00, // ICONDIRENTRY: 1x1, 1 plane, 32bpp
        0x30, 0x00, 0x00, 0x00, 0x16, 0x00, 0x00, 0x00, // bytesInRes=48, offset=22
        0x28, 0x00, 0x00, 0x00, // biSize=40
        0x01, 0x00, 0x00, 0x00, // biWidth=1
        0x02, 0x00, 0x00, 0x00, // biHeight=2 (XOR + AND)
        0x01, 0x00, 0x20, 0x00, // biPlanes=1, biBitCount=32
        0x00, 0x00, 0x00, 0x00, // biCompression=BI_RGB
        0x00, 0x00, 0x00, 0x00, // biSizeImage
        0x00, 0x00, 0x00, 0x00, // biXPelsPerMeter
        0x00, 0x00, 0x00, 0x00, // biYPelsPerMeter
        0x00, 0x00, 0x00, 0x00, // biClrUsed
        0x00, 0x00, 0x00, 0x00, // biClrImportant
        0xFF, 0x00, 0x00, 0xFF, // 1x1 BGRA pixel
        0x00, 0x00, 0x00, 0x00  // 1x1 AND mask (DWORD aligned)
    ];

    [Fact]
    public void F18_WindowManipulation_CustomTitle_AppliesTitleOverride()
    {
        // Arrange
        using var window = new E2eNativeTestWindow("Original Title", visible: true);
        using var service = new WindowManipulationService(new Win32WindowInterop());

        // Act: Apply custom title
        bool applied = service.SetCustomTitle(
            window.Hwnd,
            "BaBaBooeyStrap - {Label}",
            new Dictionary<string, string> { ["Label"] = "Test Window" });

        // Assert
        applied.Should().BeTrue();
        window.GetTitle().Should().Be("BaBaBooeyStrap - Test Window");
    }

    [Fact]
    public void F18_WindowManipulation_CustomIcon_SendsWmSetIconMessage()
    {
        // Arrange
        using var sandbox = new TestSandboxPaths();
        string iconPath = Path.Combine(sandbox.Base, "custom_valid.ico");
        File.WriteAllBytes(iconPath, CreateMinimalValid1x1IcoBytes());

        using var window = new E2eNativeTestWindow("Icon Window", visible: true);
        using var service = new WindowManipulationService(new Win32WindowInterop());

        // Act
        bool applied = service.SetCustomIcon(window.Hwnd, iconPath);
        bool reset = service.ResetIcon(window.Hwnd);

        // Assert
        applied.Should().BeTrue();
        reset.Should().BeTrue();
    }

    [Fact]
    public void F18_WindowManipulation_BorderlessFullscreen_RemovesWindowBorders()
    {
        // Arrange
        using var window = new E2eNativeTestWindow("Borderless Window", x: 50, y: 60, width: 800, height: 600, visible: true);
        using var service = new WindowManipulationService(new Win32WindowInterop());

        // Act: Enable borderless fullscreen
        bool result = service.SetBorderlessFullscreen(window.Hwnd, enabled: true, x: 0, y: 0, cx: 1280, cy: 720);

        // Assert: Verify real Win32 style & rect mutations
        result.Should().BeTrue();
        uint style = unchecked((uint)User32.GetWindowLongPtr(window.Hwnd, User32.GWL_STYLE).ToInt64());
        (style & User32.WS_POPUP).Should().Be(User32.WS_POPUP);
        (style & User32.WS_CAPTION).Should().Be(0u);
        (style & User32.WS_THICKFRAME).Should().Be(0u);

        var rect = window.GetWindowRect();
        rect.Left.Should().Be(0);
        rect.Top.Should().Be(0);
        rect.Width.Should().Be(1280);
        rect.Height.Should().Be(720);

        // Restore original windowed style & bounds
        service.SetBorderlessFullscreen(window.Hwnd, enabled: false).Should().BeTrue();
        uint restoredStyle = unchecked((uint)User32.GetWindowLongPtr(window.Hwnd, User32.GWL_STYLE).ToInt64());
        (restoredStyle & User32.WS_CAPTION).Should().Be(User32.WS_CAPTION);
    }

    [Fact]
    public void F18_WindowManipulation_BorderlessFullscreen_ResizesToScreenResolution()
    {
        // Arrange
        using var window = new E2eNativeTestWindow("Resize Window", x: 100, y: 100, width: 640, height: 480, visible: true);
        using var service = new WindowManipulationService(new Win32WindowInterop());

        // Act: Resize to 1920x1080
        bool result = service.SetBorderlessFullscreen(window.Hwnd, enabled: true, x: 0, y: 0, cx: 1920, cy: 1080);

        // Assert
        result.Should().BeTrue();
        var rect = window.GetWindowRect();
        rect.Left.Should().Be(0);
        rect.Top.Should().Be(0);
        rect.Width.Should().Be(1920);
        rect.Height.Should().Be(1080);
    }

    [Fact]
    public async Task F18_WindowManipulation_Unhook_ReleasesWinEventHookHandle()
    {
        // Arrange: Start real WinEventHook session via WindowManipulationService
        using var window = new E2eNativeTestWindow("HookTargetWindow", visible: true);
        await using var service = new WindowManipulationService(new Win32WindowInterop(), new WindowManipulationOptions
        {
            WindowPredicate = (_, _, _, _) => false
        });

        await service.StartHookAsync();
        service.IsHookRunning.Should().BeTrue();

        // Act: Stop hook asynchronously and verify idempotency
        await service.StopHookAsync();
        service.IsHookRunning.Should().BeFalse();
        await service.StopHookAsync();
        service.IsHookRunning.Should().BeFalse();
    }
}
