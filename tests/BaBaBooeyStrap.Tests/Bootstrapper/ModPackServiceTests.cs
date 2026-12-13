using System.Security.Cryptography;
using System.Text;
using BaBaBooeyStrap.Bootstrapper.Mods;
using BaBaBooeyStrap.Core.Models;
using BaBaBooeyStrap.Core.Models.Enums;
using FluentAssertions;
using Xunit;

namespace BaBaBooeyStrap.Tests.Bootstrapper;

public sealed class ModPackServiceTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _packsDir;
    private readonly string _overlayDir;

    public ModPackServiceTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "ModPackServiceTests_" + Guid.NewGuid().ToString("N"));
        _packsDir = Path.Combine(_tempDir, "ModPacks");
        _overlayDir = Path.Combine(_tempDir, "PackOverlay");
        Directory.CreateDirectory(_packsDir);
    }

    public void Dispose()
    {
        try
        {
            ClearReadOnlyRecursive(_tempDir);
            if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, true);
        }
        catch { }
    }

    private static void ClearReadOnlyRecursive(string dir)
    {
        if (!Directory.Exists(dir)) return;
        foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
        {
            var attrs = File.GetAttributes(file);
            if (attrs.HasFlag(FileAttributes.ReadOnly))
                File.SetAttributes(file, attrs & ~FileAttributes.ReadOnly);
        }
    }

    private string CreatePack(string id, string? packJson, params (string RelPath, byte[] Content)[] files)
    {
        string packRoot = Path.Combine(_packsDir, id);
        Directory.CreateDirectory(packRoot);
        if (packJson is not null)
        {
            File.WriteAllText(Path.Combine(packRoot, "pack.json"), packJson);
        }
        foreach (var (rel, content) in files)
        {
            string full = Path.Combine(packRoot, rel.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, content);
        }
        return packRoot;
    }

    [Fact]
    public async Task DiscoverPacksAsync_ReadsMetadataHandlesCorruptPackJsonAndFiltersAssets()
    {
        byte[] soundBytes = [1, 2, 3, 4];
        byte[] fontBytes = [5, 6, 7];
        CreatePack("alpha",
            "{\"name\":\"Alpha Pack\",\"version\":\"1.2\",\"author\":\"Dev\",\"description\":\"Test\"}",
            ("content/sounds/action_jump.mp3", soundBytes),
            ("content/fonts/custom.ttc", fontBytes),
            ("content/textures/Cursors/KeyboardMouse/ArrowCursor.cur", [9, 8]),
            ("ExtraContent/textures/ui.png", [10]),
            ("ExtraContent/places/avatar.rbxl", [11]),
            ("evil.exe", [0x4D, 0x5A]),
            ("scripts/run.ps1", Encoding.UTF8.GetBytes("echo hi")));

        CreatePack("corrupt-meta", "{not valid json", ("content/textures/a.png", [42]));

        var service = new ModPackService(_packsDir, _overlayDir);
        var packs = await service.DiscoverPacksAsync();

        packs.Should().HaveCount(2);
        var alpha = packs.Single(p => p.Id == "alpha");
        alpha.Name.Should().Be("Alpha Pack");
        alpha.Version.Should().Be("1.2");
        alpha.Author.Should().Be("Dev");
        alpha.Description.Should().Be("Test");
        alpha.RelativeFiles.Should().BeEquivalentTo(new[]
        {
            "content/sounds/action_jump.mp3",
            "content/fonts/custom.ttc",
            "content/textures/Cursors/KeyboardMouse/ArrowCursor.cur",
            "ExtraContent/textures/ui.png",
            "ExtraContent/places/avatar.rbxl"
        });
        alpha.FileHashes["content/sounds/action_jump.mp3"].Should().Be(Convert.ToHexString(MD5.HashData(soundBytes)));
        alpha.TotalBytes.Should().Be(soundBytes.Length + fontBytes.Length + 2 + 1 + 1);

        var corrupt = packs.Single(p => p.Id == "corrupt-meta");
        corrupt.Name.Should().Be("corrupt-meta");
        corrupt.RelativeFiles.Should().ContainSingle("content/textures/a.png");
    }

    [Fact]
    public async Task DetectConflictsAsync_ResolvesPriorityOrderIdenticalHashesAndDuplicateIds()
    {
        byte[] sharedBytes = [10, 20, 30];
        CreatePack("pack-a", "{\"name\":\"Pack A\"}",
            ("content/textures/sky.png", [1, 1, 1]),
            ("content/textures/shared.png", sharedBytes));
        CreatePack("pack-b", "{\"name\":\"Pack B\"}",
            ("content/textures/sky.png", [2, 2, 2]),
            ("content/textures/shared.png", sharedBytes));

        var service = new ModPackService(_packsDir, _overlayDir);
        var configs = new[]
        {
            new ModPackConfig { Id = "pack-a", Name = "Pack A", Priority = 0, Enabled = true },
            new ModPackConfig { Id = "pack-b", Name = "Pack B", Priority = 5, Enabled = true },
            new ModPackConfig { Id = "PACK-A", Name = "Pack A Dup", Priority = 10, Enabled = true }, // duplicate ID wins over pack-b!
            new ModPackConfig { Id = "", Enabled = true }
        };

        var conflicts = await service.DetectConflictsAsync(configs);
        conflicts.Should().HaveCount(2);

        var skyConflict = conflicts.Single(c => c.RelativePath == "content/textures/sky.png");
        skyConflict.WinningPackId.Should().Be("pack-a");
        skyConflict.ShadowedPackIds.Should().Equal("pack-b");
        skyConflict.IsIdenticalHash.Should().BeFalse();

        var sharedConflict = conflicts.Single(c => c.RelativePath == "content/textures/shared.png");
        sharedConflict.IsIdenticalHash.Should().BeTrue();
    }

    [Fact]
    public async Task ApplyOrderedPacksAsync_AppliesMaterializesSoundPackHandlesPidsAndReadOnlyCleanup()
    {
        CreatePack("pack-a", null, ("content/textures/tex.png", [1, 2, 3]));
        CreatePack("pack-b", null, ("content/textures/tex.png", [4, 5, 6]));

        var selectedSound = SoundPackPreset.OldJump;
        var service = new ModPackService(_packsDir, _overlayDir, () => selectedSound);
        var configs = new[]
        {
            new ModPackConfig { Id = "pack-a", Priority = 0, Enabled = true },
            new ModPackConfig { Id = "pack-b", Priority = 1, Enabled = true }
        };

        // 1. Initial apply succeeds and pack-b wins
        await service.ApplyOrderedPacksAsync(configs, Array.Empty<int>());
        File.ReadAllBytes(Path.Combine(_overlayDir, "content", "textures", "tex.png")).Should().Equal([4, 5, 6]);
        File.Exists(Path.Combine(_overlayDir, "content", "sounds", "action_jump.mp3")).Should().BeTrue();

        // 2. Identical re-apply succeeds even when Roblox PID is active (no-op bypass)
        await service.ApplyOrderedPacksAsync(configs, [4242]);

        // 3. Mark a file in overlay ReadOnly, then try changing sound pack with active PID -> throws IOException
        string overlayTex = Path.Combine(_overlayDir, "content", "textures", "tex.png");
        File.SetAttributes(overlayTex, File.GetAttributes(overlayTex) | FileAttributes.ReadOnly);
        selectedSound = SoundPackPreset.OldWalk;

        Func<Task> activePidAct = () => service.ApplyOrderedPacksAsync(configs, [4242]);
        await activePidAct.Should().ThrowAsync<IOException>();
        File.Exists(Path.Combine(_overlayDir, "content", "sounds", "action_footsteps_plastic.mp3")).Should().BeFalse();

        // 4. With no active PIDs, swap succeeds AND ReadOnly old overlay directory is deleted cleanly
        await service.ApplyOrderedPacksAsync(configs, Array.Empty<int>());
        File.Exists(Path.Combine(_overlayDir, "content", "sounds", "action_footsteps_plastic.mp3")).Should().BeTrue();
        File.Exists(Path.Combine(_overlayDir, "content", "sounds", "action_jump.mp3")).Should().BeFalse();
        Directory.Exists(_overlayDir + ".previous").Should().BeFalse();
    }

    [Fact]
    public async Task NullGuards_ThrowArgumentNullException()
    {
        var service = new ModPackService(_packsDir, _overlayDir);
        Func<Task> a1 = () => service.DetectConflictsAsync(null!);
        Func<Task> a2 = () => service.ApplyOrderedPacksAsync(null!, Array.Empty<int>());
        Func<Task> a3 = () => service.ApplyOrderedPacksAsync(Array.Empty<ModPackConfig>(), null!);

        await a1.Should().ThrowAsync<ArgumentNullException>();
        await a2.Should().ThrowAsync<ArgumentNullException>();
        await a3.Should().ThrowAsync<ArgumentNullException>();
    }
}
