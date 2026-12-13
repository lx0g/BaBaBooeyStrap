using BaBaBooeyStrap.Bootstrapper.Mods;
using BaBaBooeyStrap.Core.Models.Enums;
using FluentAssertions;
using Xunit;

namespace BaBaBooeyStrap.Tests.Bootstrapper;

public sealed class SoundPackResourcesTests : IDisposable
{
    private readonly string _tempDir;

    public SoundPackResourcesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "SoundPackTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
            {
                foreach (var file in Directory.EnumerateFiles(_tempDir, "*", SearchOption.AllDirectories))
                {
                    var attrs = File.GetAttributes(file);
                    if (attrs.HasFlag(FileAttributes.ReadOnly))
                        File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);
                }
                Directory.Delete(_tempDir, true);
            }
        }
        catch { }
    }

    [Fact]
    public void GetAvailablePresets_AndGetMetadata_ReturnAccurateEmbeddedAudioInfo()
    {
        var presets = SoundPackResources.GetAvailablePresets();
        presets.Select(p => p.Preset).Should().BeEquivalentTo(Enum.GetValues<SoundPackPreset>());

        var expectedBuiltIns = new[]
        {
            SoundPackPreset.OldJump,
            SoundPackPreset.OldWalk,
            SoundPackPreset.OldGetUp,
            SoundPackPreset.Empty
        };

        foreach (var preset in expectedBuiltIns)
        {
            var meta = SoundPackResources.GetMetadata(preset);
            meta.HasPreviewAudio.Should().BeTrue();
            meta.ByteLength.Should().BeGreaterThan(0);
            meta.ResourceName.Should().NotBeNullOrWhiteSpace();
            meta.TargetRelativePaths.Should().NotBeEmpty();

            using var stream = SoundPackResources.OpenPreview(preset);
            stream.Length.Should().Be(meta.ByteLength);
        }

        SoundPackResources.GetMetadata(SoundPackPreset.Default).HasPreviewAudio.Should().BeFalse();
        SoundPackResources.GetMetadata(SoundPackPreset.Default).ByteLength.Should().Be(0);
        SoundPackResources.GetMetadata(SoundPackPreset.Custom).HasPreviewAudio.Should().BeFalse();
    }

    [Fact]
    public void OpenPreview_AndTryOpenPreview_ProvideIndependentStreamsAndRejectNonEmbeddedPresets()
    {
        Action openDefault = () => SoundPackResources.OpenPreview(SoundPackPreset.Default);
        Action openCustom = () => SoundPackResources.OpenPreview(SoundPackPreset.Custom);
        openDefault.Should().Throw<ArgumentOutOfRangeException>();
        openCustom.Should().Throw<ArgumentOutOfRangeException>();

        SoundPackResources.TryOpenPreview(SoundPackPreset.Default, out var nullStream).Should().BeFalse();
        nullStream.Should().BeNull();
        SoundPackResources.TryOpenPreview(SoundPackPreset.Custom, out var customStream).Should().BeFalse();
        customStream.Should().BeNull();

        SoundPackResources.TryOpenPreview(SoundPackPreset.OldWalk, out var s1).Should().BeTrue();
        SoundPackResources.TryOpenPreview(SoundPackPreset.OldWalk, out var s2).Should().BeTrue();
        s1.Should().NotBeNull();
        s2.Should().NotBeNull();

        using (var s1Owned = s1!)
        {
            s1Owned.ReadByte().Should().NotBe(-1);
        }

        // Disposing s1 must not affect s2
        using (var s2Owned = s2!)
        {
            s2Owned.Position.Should().Be(0);
            s2Owned.CanSeek.Should().BeTrue();
            s2Owned.Length.Should().Be(SoundPackResources.GetMetadata(SoundPackPreset.OldWalk).ByteLength);
        }
    }

    [Fact]
    public void Materialize_DeploysExactBytesAndOverwritesReadOnlyTargets()
    {
        // Default / Custom are no-ops
        SoundPackResources.Materialize(SoundPackPreset.Default, _tempDir);
        SoundPackResources.Materialize(SoundPackPreset.Custom, _tempDir);
        Directory.Exists(Path.Combine(_tempDir, "content")).Should().BeFalse();

        // Empty deploys all three sound targets
        string soundsDir = Path.Combine(_tempDir, "content", "sounds");
        Directory.CreateDirectory(soundsDir);
        string jumpPath = Path.Combine(soundsDir, "action_jump.mp3");
        File.WriteAllBytes(jumpPath, [1, 2, 3]);
        File.SetAttributes(jumpPath, File.GetAttributes(jumpPath) | FileAttributes.ReadOnly);

        SoundPackResources.Materialize(SoundPackPreset.Empty, _tempDir);

        string footstepsPath = Path.Combine(soundsDir, "action_footsteps_plastic.mp3");
        string getUpPath = Path.Combine(soundsDir, "action_get_up.mp3");
        File.Exists(jumpPath).Should().BeTrue();
        File.Exists(footstepsPath).Should().BeTrue();
        File.Exists(getUpPath).Should().BeTrue();

        using var expectedStream = SoundPackResources.OpenPreview(SoundPackPreset.Empty);
        using var ms = new MemoryStream();
        expectedStream.CopyTo(ms);
        byte[] expectedBytes = ms.ToArray();

        File.ReadAllBytes(jumpPath).Should().Equal(expectedBytes);
        File.ReadAllBytes(footstepsPath).Should().Equal(expectedBytes);
        File.ReadAllBytes(getUpPath).Should().Equal(expectedBytes);
    }
}
