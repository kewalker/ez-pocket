using System.IO.Compression;
using EzPocket.Models;
using EzPocket.Services;
using Xunit;

namespace EzPocket.Tests;

public sealed class CoreSyncServiceTests
{
    [Fact]
    public async Task PrepareAndApplyCopiesOnlyAllowedPackageFilesAndBacksUpReplacements()
    {
        string root = CreateTempFolder();
        try
        {
            string pocketPath = Path.Combine(root, "Pocket");
            Directory.CreateDirectory(Path.Combine(pocketPath, "Cores", "Example.Core"));
            string existing = Path.Combine(pocketPath, "Cores", "Example.Core", "core.json");
            await File.WriteAllTextAsync(existing, "old");
            string newDefinition = CoreDefinition("new");
            byte[] archive = CreateArchive([
                ("Cores/Example.Core/core.json", newDefinition),
                ("Assets/example/readme.txt", "asset"),
                ("System/unsafe.bin", "must not copy")
            ]);
            var service = new CoreSyncService(new HttpClient(new ArchiveHandler(archive)), Path.Combine(root, "staging"), Path.Combine(root, "backups"));
            var pocket = new PocketDrive(pocketPath, "Pocket", DriveType.Unknown, 0, 0, 2, ["Assets", "Cores"], 1, ["Example.Core"]);
            var core = new CoreComparison("Example.Core", "Example", "Test", "1.0", "2.0", true, true, "Update", "https://packages.example/core.zip");

            CoreSyncPreview preview = await service.PrepareAsync(pocket, [core]);

            Assert.True(preview.CanSync);
            Assert.Equal(2, preview.Changes.Count);
            Assert.Contains(preview.Changes, change => change.RelativePath == Path.Combine("Cores", "Example.Core", "core.json") && change.ReplacesExisting);

            CoreSyncResult result = await service.ApplyAsync(preview);

            Assert.True(result.Succeeded);
            Assert.Equal("Updated 1 core.", result.Message);
            Assert.Equal(newDefinition, await File.ReadAllTextAsync(existing));
            Assert.Equal("asset", await File.ReadAllTextAsync(Path.Combine(pocketPath, "Assets", "example", "readme.txt")));
            Assert.False(File.Exists(Path.Combine(pocketPath, "System", "unsafe.bin")));
            Assert.NotNull(result.BackupPath);
            Assert.Equal("old", await File.ReadAllTextAsync(Path.Combine(result.BackupPath!, "Cores", "Example.Core", "core.json")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task PrepareSkipsIdenticalInstalledFiles()
    {
        string root = CreateTempFolder();
        try
        {
            string pocketPath = Path.Combine(root, "pocket");
            Directory.CreateDirectory(Path.Combine(pocketPath, "Cores", "Example.Core"));
            Directory.CreateDirectory(Path.Combine(pocketPath, "Assets", "example"));
            string coreDefinition = CoreDefinition("same-core");
            await File.WriteAllTextAsync(Path.Combine(pocketPath, "Cores", "Example.Core", "core.json"), coreDefinition);
            await File.WriteAllTextAsync(Path.Combine(pocketPath, "Assets", "example", "readme.txt"), "same-asset");
            byte[] archive = CreateArchive([
                ("Cores/Example.Core/core.json", coreDefinition),
                ("Assets/example/readme.txt", "same-asset")
            ]);
            var service = new CoreSyncService(new HttpClient(new ArchiveHandler(archive)), Path.Combine(root, "staging"), Path.Combine(root, "backups"));
            var pocket = new PocketDrive(pocketPath, "Pocket", DriveType.Unknown, 0, 0, 2, ["Assets", "Cores"], 1, ["Example.Core"]);
            var core = new CoreComparison("Example.Core", "Example", "Test", "1.0", "1.0", true, false, "Installed", "https://packages.example/core.zip");

            CoreSyncPreview preview = await service.PrepareAsync(pocket, [core]);

            Assert.Empty(preview.Changes);
            Assert.False(preview.CanSync);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task PrepareSkipsLicenseRequiredCoreBeforeDownload()
    {
        string root = CreateTempFolder();
        try
        {
            var service = new CoreSyncService(new HttpClient(new ArchiveHandler([])), Path.Combine(root, "staging"), Path.Combine(root, "backups"));
            var pocket = new PocketDrive(Path.Combine(root, "Pocket"), "Pocket", DriveType.Unknown, 0, 0, 0, [], 0, []);
            var core = new CoreComparison("Example.Core", "Example", "Test", "-", "2.0", false, true, "Available", "https://packages.example/core.zip", true);

            CoreSyncPreview preview = await service.PrepareAsync(pocket, [core]);

            Assert.False(preview.CanSync);
            Assert.Contains("requires a license", Assert.Single(preview.Skipped).Reason);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task ApplyRetainsOnlyFiveNewestBackupsForAPocket()
    {
        string root = CreateTempFolder();
        try
        {
            string pocketPath = Path.Combine(root, "Pocket");
            Directory.CreateDirectory(Path.Combine(pocketPath, "Cores", "Example.Core"));
            await File.WriteAllTextAsync(Path.Combine(pocketPath, "Cores", "Example.Core", "core.json"), "old");
            var pocket = new PocketDrive(pocketPath, "Pocket", DriveType.Unknown, 0, 0, 2, ["Assets", "Cores"], 1, ["Example.Core"]);
            var core = new CoreComparison("Example.Core", "Example", "Test", "1.0", "2.0", true, true, "Update", "https://packages.example/core.zip");
            CoreSyncResult? result = null;

            for (int attempt = 0; attempt < 6; attempt++)
            {
                byte[] archive = CreateArchive([("Cores/Example.Core/core.json", CoreDefinition($"new-{attempt}"))]);
                var service = new CoreSyncService(new HttpClient(new ArchiveHandler(archive)), Path.Combine(root, "staging"), Path.Combine(root, "backups"));
                CoreSyncPreview preview = await service.PrepareAsync(pocket, [core]);
                result = await service.ApplyAsync(preview);
                Assert.True(result.Succeeded);
            }

            Assert.NotNull(result?.BackupPath);
            Assert.Equal(1, result!.BackupsPruned);
            Assert.Equal(5, Directory.GetDirectories(Directory.GetParent(result.BackupPath!)!.FullName, "core-sync-*").Length);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task SyncRemovesUnselectedInstalledCoreAndBacksItUp()
    {
        string root = CreateTempFolder();
        try
        {
            string pocketPath = Path.Combine(root, "Pocket");
            string coreDirectory = Path.Combine(pocketPath, "Cores", "Example.Core");
            Directory.CreateDirectory(coreDirectory);
            await File.WriteAllTextAsync(Path.Combine(coreDirectory, "core.json"), "core");
            await File.WriteAllTextAsync(Path.Combine(coreDirectory, "core.rbf"), "bitstream");
            Directory.CreateDirectory(Path.Combine(pocketPath, "Assets", "Example"));
            await File.WriteAllTextAsync(Path.Combine(pocketPath, "Assets", "Example", "keep.txt"), "asset");
            var service = new CoreSyncService(new HttpClient(new ArchiveHandler([])), Path.Combine(root, "staging"), Path.Combine(root, "backups"));
            var pocket = new PocketDrive(pocketPath, "Pocket", DriveType.Unknown, 0, 0, 2, ["Assets", "Cores"], 1, ["Example.Core"]);
            var core = new CoreComparison("Example.Core", "Example", "Test", "1.0", "1.0", true, true, "Installed");

            CoreSyncPreview preview = await service.PrepareAsync(pocket, [], [core]);
            CoreSyncResult result = await service.ApplyAsync(preview);

            Assert.True(preview.CanSync);
            Assert.Single(preview.Removals);
            Assert.True(result.Succeeded);
            Assert.Equal(1, result.CoresRemoved);
            Assert.Equal("Removed 1 core.", result.Message);
            Assert.False(Directory.Exists(coreDirectory));
            Assert.Equal("asset", await File.ReadAllTextAsync(Path.Combine(pocketPath, "Assets", "Example", "keep.txt")));
            Assert.Equal("core", await File.ReadAllTextAsync(Path.Combine(result.BackupPath!, "removed", "Cores", "Example.Core", "core.json")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task SyncPreservesInstalledCoreMissingFromInventory()
    {
        string root = CreateTempFolder();
        try
        {
            string pocketPath = Path.Combine(root, "Pocket");
            string customCoreDirectory = Path.Combine(pocketPath, "Cores", "Custom.Core");
            Directory.CreateDirectory(customCoreDirectory);
            await File.WriteAllTextAsync(Path.Combine(customCoreDirectory, "core.json"), "custom core");
            byte[] archive = CreateArchive([("Cores/Example.Core/core.json", CoreDefinition("example"))]);
            var service = new CoreSyncService(new HttpClient(new ArchiveHandler(archive)), Path.Combine(root, "staging"), Path.Combine(root, "backups"));
            var pocket = new PocketDrive(pocketPath, "Pocket", DriveType.Unknown, 0, 0, 2, ["Assets", "Cores"], 2, ["Custom.Core", "Example.Core"]);
            var custom = new CoreComparison("Custom.Core", "Custom.Core", "Unknown", "Unknown", "-", true, false, "Unknown");
            var available = new CoreComparison("Example.Core", "Example", "Test", "-", "1.0", false, true, "Available", "https://packages.example/core.zip");

            CoreSyncPreview preview = await service.PrepareAsync(pocket, [custom, available], [custom]);
            CoreSyncResult result = await service.ApplyAsync(preview);

            Assert.True(preview.CanSync);
            Assert.Single(preview.Cores);
            Assert.Empty(preview.Removals);
            Assert.True(result.Succeeded);
            Assert.True(Directory.Exists(customCoreDirectory));
            Assert.Equal("custom core", await File.ReadAllTextAsync(Path.Combine(customCoreDirectory, "core.json")));
            Assert.True(File.Exists(Path.Combine(pocketPath, "Cores", "Example.Core", "core.json")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task PrepareDeduplicatesIdenticalFilesSharedBySelectedPackages()
    {
        string root = CreateTempFolder();
        try
        {
            byte[] firstArchive = CreateArchive([("Cores/First/core.json", CoreDefinition("first")), ("Assets/shared/image.bin", "same-image")]);
            byte[] secondArchive = CreateArchive([("Cores/Second/core.json", CoreDefinition("second")), ("Assets/shared/image.bin", "same-image")]);
            var client = new HttpClient(new ArchiveMapHandler(new Dictionary<string, byte[]>
            {
                ["https://packages.example/first.zip"] = firstArchive,
                ["https://packages.example/second.zip"] = secondArchive
            }));
            var service = new CoreSyncService(client, Path.Combine(root, "staging"), Path.Combine(root, "backups"));
            var pocket = new PocketDrive(Path.Combine(root, "Pocket"), "Pocket", DriveType.Unknown, 0, 0, 0, [], 0, []);
            var first = new CoreComparison("First", "First", "Test", "-", "1.0", false, true, "Available", "https://packages.example/first.zip");
            var second = new CoreComparison("Second", "Second", "Test", "-", "1.0", false, true, "Available", "https://packages.example/second.zip");

            CoreSyncPreview preview = await service.PrepareAsync(pocket, [first, second]);

            Assert.True(preview.CanSync);
            Assert.Empty(preview.Skipped);
            Assert.Equal(3, preview.Changes.Count);
            Assert.Single(preview.Changes, change => change.RelativePath == Path.Combine("Assets", "shared", "image.bin"));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task PrepareKeepsFirstSelectedPackageForDifferingSharedFile()
    {
        string root = CreateTempFolder();
        try
        {
            byte[] firstArchive = CreateArchive([("Cores/First/core.json", CoreDefinition("first")), ("Assets/shared/image.bin", "first-image")]);
            byte[] secondArchive = CreateArchive([("Cores/Second/core.json", CoreDefinition("second")), ("Assets/shared/image.bin", "second-image")]);
            var client = new HttpClient(new ArchiveMapHandler(new Dictionary<string, byte[]>
            {
                ["https://packages.example/first.zip"] = firstArchive,
                ["https://packages.example/second.zip"] = secondArchive
            }));
            var service = new CoreSyncService(client, Path.Combine(root, "staging"), Path.Combine(root, "backups"));
            var pocket = new PocketDrive(Path.Combine(root, "Pocket"), "Pocket", DriveType.Unknown, 0, 0, 0, [], 0, []);
            var first = new CoreComparison("First", "First", "Test", "-", "1.0", false, true, "Available", "https://packages.example/first.zip");
            var second = new CoreComparison("Second", "Second", "Test", "-", "1.0", false, true, "Available", "https://packages.example/second.zip");

            CoreSyncPreview preview = await service.PrepareAsync(pocket, [first, second]);

            Assert.True(preview.CanSync);
            CoreSyncOverride overrideFile = Assert.Single(preview.Overrides);
            Assert.Equal(Path.Combine("Assets", "shared", "image.bin"), overrideFile.RelativePath);
            Assert.Equal("First", overrideFile.KeptFromCore);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task PrepareRetriesAnIndividualPackageDownloadOnce()
    {
        string root = CreateTempFolder();
        try
        {
            byte[] archive = CreateArchive([("Cores/Example.Core/core.json", CoreDefinition("new"))]);
            var handler = new FlakyArchiveHandler(archive);
            var service = new CoreSyncService(new HttpClient(handler), Path.Combine(root, "staging"), Path.Combine(root, "backups"));
            var pocket = new PocketDrive(Path.Combine(root, "Pocket"), "Pocket", DriveType.Unknown, 0, 0, 0, [], 0, []);
            var core = new CoreComparison("Example.Core", "Example", "Test", "-", "1.0", false, true, "Available", "https://packages.example/core.zip");

            CoreSyncPreview preview = await service.PrepareAsync(pocket, [core]);

            Assert.True(preview.CanSync);
            Assert.Equal(2, handler.RequestCount);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task PrepareSkipsPackageWithoutTheSelectedCoresDefinition()
    {
        string root = CreateTempFolder();
        try
        {
            byte[] archive = CreateArchive([("Cores/Unexpected.Core/core.json", CoreDefinition("unexpected"))]);
            var service = new CoreSyncService(new HttpClient(new ArchiveHandler(archive)), Path.Combine(root, "staging"), Path.Combine(root, "backups"));
            var pocket = new PocketDrive(Path.Combine(root, "Pocket"), "Pocket", DriveType.Unknown, 0, 0, 0, [], 0, []);
            var core = new CoreComparison("Example.Core", "Example", "Test", "-", "1.0", false, true, "Available", "https://packages.example/core.zip");

            CoreSyncPreview preview = await service.PrepareAsync(pocket, [core]);

            Assert.False(preview.CanSync);
            Assert.Contains("does not contain", Assert.Single(preview.Skipped).Reason, StringComparison.OrdinalIgnoreCase);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task ApplyBlocksWhenPreparedTargetIsNoLongerAvailable()
    {
        string root = CreateTempFolder();
        try
        {
            string pocketPath = Path.Combine(root, "Pocket");
            Directory.CreateDirectory(pocketPath);
            byte[] archive = CreateArchive([("Cores/Example.Core/core.json", CoreDefinition("new"))]);
            var service = new CoreSyncService(new HttpClient(new ArchiveHandler(archive)), Path.Combine(root, "staging"), Path.Combine(root, "backups"));
            var pocket = new PocketDrive(pocketPath, "Pocket", DriveType.Unknown, 0, 0, 0, [], 0, []);
            var core = new CoreComparison("Example.Core", "Example", "Test", "-", "1.0", false, true, "Available", "https://packages.example/core.zip");
            CoreSyncPreview preview = await service.PrepareAsync(pocket, [core]);
            Directory.Delete(pocketPath, true);

            CoreSyncResult result = await service.ApplyAsync(preview);

            Assert.False(result.Succeeded);
            Assert.Contains("no longer available", result.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task UnusableCoresDoNotBlockTheRestOfThePlan()
    {
        string root = CreateTempFolder();
        try
        {
            string pocketPath = Path.Combine(root, "Pocket");
            string removedDirectory = Path.Combine(pocketPath, "Cores", "Removed.Core");
            string deadDirectory = Path.Combine(pocketPath, "Cores", "Dead.Core");
            Directory.CreateDirectory(removedDirectory);
            Directory.CreateDirectory(deadDirectory);
            await File.WriteAllTextAsync(Path.Combine(removedDirectory, "core.json"), "removed");
            await File.WriteAllTextAsync(Path.Combine(deadDirectory, "core.json"), "keep me");
            var client = new HttpClient(new ArchiveMapHandler(new Dictionary<string, byte[]>
            {
                ["https://packages.example/good.zip"] = CreateArchive([("Cores/Good.Core/core.json", CoreDefinition("good"))]),
                ["https://packages.example/corrupt.zip"] = [1, 2, 3]
            }));
            var service = new CoreSyncService(client, Path.Combine(root, "staging"), Path.Combine(root, "backups"));
            var pocket = new PocketDrive(pocketPath, "Pocket", DriveType.Unknown, 0, 0, 2, ["Assets", "Cores"], 2, ["Removed.Core", "Dead.Core"]);
            CoreComparison[] selected =
            [
                new("Dead.Core", "Dead", "Test", "1.0", "2.0", true, true, "Update", "https://packages.example/dead.zip"),
                new("Corrupt.Core", "Corrupt", "Test", "-", "1.0", false, true, "Available", "https://packages.example/corrupt.zip"),
                new("License.Core", "License", "Test", "-", "1.0", false, true, "Available", "https://packages.example/license.zip", true),
                new("NoLink.Core", "No link", "Test", "-", "Unknown", false, true, "Available"),
                new("Good.Core", "Good", "Test", "-", "1.0", false, true, "Available", "https://packages.example/good.zip")
            ];
            var removed = new CoreComparison("Removed.Core", "Removed", "Test", "1.0", "1.0", true, true, "Installed");

            CoreSyncPreview preview = await service.PrepareAsync(pocket, selected, [removed]);
            CoreSyncResult result = await service.ApplyAsync(preview);

            Assert.True(preview.CanSync);
            Assert.Equal("Good.Core", Assert.Single(preview.Cores).Identifier);
            Assert.Equal(["Corrupt.Core", "Dead.Core", "License.Core", "NoLink.Core"], preview.Skipped.Select(core => core.Identifier).Order());
            Assert.Equal("Its download link no longer works.", preview.Skipped.Single(core => core.Identifier == "Dead.Core").Reason);
            Assert.True(result.Succeeded, result.Message);
            Assert.Equal("Added 1 core and removed 1 core. Skipped 4 cores.", result.Message);
            Assert.True(File.Exists(Path.Combine(pocketPath, "Cores", "Good.Core", "core.json")));
            Assert.False(Directory.Exists(removedDirectory));
            Assert.Equal("keep me", await File.ReadAllTextAsync(Path.Combine(deadDirectory, "core.json")));
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("1.0", true, 0)]
    [InlineData("1.0", false, 1)]
    [InlineData("build-b", true, 1)]
    public async Task PrepareDownloadsInstalledCoreOnlyWhenChangedOrDamaged(string latestVersion, bool hasBitstream, int expectedRequests)
    {
        string root = CreateTempFolder();
        try
        {
            string pocketPath = Path.Combine(root, "Pocket");
            string coreDirectory = Path.Combine(pocketPath, "Cores", "Example.Core");
            Directory.CreateDirectory(coreDirectory);
            await File.WriteAllTextAsync(Path.Combine(coreDirectory, "core.json"), "{\"core\":{\"metadata\":{\"version\":\"1.0\",\"platform_ids\":[]},\"cores\":[{\"filename\":\"core.rbf_r\"}]}}");
            await File.WriteAllTextAsync(Path.Combine(coreDirectory, "data.json"), "{\"data\":{\"data_slots\":[]}}");
            if (hasBitstream) await File.WriteAllTextAsync(Path.Combine(coreDirectory, "core.rbf_r"), "bitstream");
            var handler = new CountingArchiveHandler(CreateArchive([("Cores/Example.Core/core.json", CoreDefinition("new")), ("Cores/Example.Core/core.rbf_r", "bitstream")]));
            var service = new CoreSyncService(new HttpClient(handler), Path.Combine(root, "staging"), Path.Combine(root, "backups"));
            var pocket = new PocketDrive(pocketPath, "Pocket", DriveType.Unknown, 0, 0, 2, ["Assets", "Cores"], 1, ["Example.Core"]);
            var core = new CoreComparison("Example.Core", "Example", "Test", "1.0", latestVersion, true, true, "Installed", "https://packages.example/core.zip");

            CoreSyncPreview preview = await service.PrepareAsync(pocket, [core]);

            Assert.Equal(expectedRequests, handler.RequestCount);
            Assert.Equal(1 - expectedRequests, preview.UpToDateCores.Count);
            Assert.Equal(expectedRequests > 0, preview.CanSync);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task CancellingPrepareStopsDownloadsAndRemovesStagedFiles()
    {
        string root = CreateTempFolder();
        try
        {
            string staging = Path.Combine(root, "staging");
            using var cancellation = new CancellationTokenSource();
            var service = new CoreSyncService(new HttpClient(new HangingHandler(cancellation)), staging, Path.Combine(root, "backups"));
            var pocket = new PocketDrive(Path.Combine(root, "Pocket"), "Pocket", DriveType.Unknown, 0, 0, 0, [], 0, []);
            var core = new CoreComparison("Example.Core", "Example", "Test", "-", "1.0", false, true, "Available", "https://packages.example/core.zip");

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => service.PrepareAsync(pocket, [core], [], cancellation.Token));

            Assert.Empty(Directory.GetDirectories(staging));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task PrepareReportsEveryFinishedDownloadInOrder()
    {
        string root = CreateTempFolder();
        try
        {
            CoreComparison[] cores = Enumerable.Range(0, 20)
                .Select(index => new CoreComparison($"Core.{index:D2}", $"Core {index:D2}", "Test", "-", "1.0", false, true, "Available", $"https://packages.example/{index}.zip"))
                .ToArray();
            var client = new HttpClient(new ArchiveMapHandler(cores.ToDictionary(core => core.DownloadUrl!, core => CreateArchive([($"Cores/{core.Identifier}/core.json", CoreDefinition(core.Identifier))]))));
            var service = new CoreSyncService(client, Path.Combine(root, "staging"), Path.Combine(root, "backups"));
            var pocket = new PocketDrive(Path.Combine(root, "Pocket"), "Pocket", DriveType.Unknown, 0, 0, 0, [], 0, []);
            var progress = new RecordingProgress();

            CoreSyncPreview preview = await service.PrepareAsync(pocket, cores, [], progress: progress);

            Assert.Equal(cores.Select(core => core.Identifier), preview.Cores.Select(core => core.Identifier));
            Assert.Equal(Enumerable.Range(0, 21), progress.Updates.Select(update => update.Completed));
            Assert.All(progress.Updates, update => Assert.Equal(20, update.Total));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void CoresThatCannotBeDownloadedAreLabelledAndCannotBeAdded()
    {
        var licensed = new CoreComparison("License.Core", "License", "Test", "-", "1.0", false, true, "Available", "https://packages.example/core.zip", true);
        var missing = new CoreComparison("NoLink.Core", "No link", "Test", "-", "Unknown", false, true, "Available");
        var installed = new CoreComparison("Installed.Core", "Installed", "Test", "1.0", "1.0", true, true, "Installed", "https://packages.example/core.zip", true);
        var selection = new CoreSelectionService();

        foreach (CoreComparison core in new[] { licensed, missing, installed }) selection.SetSelected(core, true);

        Assert.Equal("License file required", licensed.StatusLabel);
        Assert.Equal("No download available", missing.StatusLabel);
        Assert.Equal("Installed", installed.StatusLabel);
        Assert.Equal("Installed.Core", Assert.Single(selection.SelectedCores).Identifier);
        Assert.False(licensed.IsSelected);
    }

    private static byte[] CreateArchive((string Path, string Content)[] files)
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, true))
        {
            foreach ((string path, string content) in files)
            {
                using StreamWriter writer = new(archive.CreateEntry(path).Open());
                writer.Write(content);
            }
        }
        return memory.ToArray();
    }

    private static string CoreDefinition(string marker) => "{\"core\":{\"magic\":\"APF_VER_1\",\"metadata\":{\"version\":\"1.0.0\",\"description\":\"" + marker + "\"},\"framework\":{\"target_product\":\"Analogue Pocket\"}}}";

    private static string CreateTempFolder()
    {
        string path = Path.Combine(Path.GetTempPath(), "ez-pocket-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class ArchiveHandler(byte[] archive) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
        {
            Content = new ByteArrayContent(archive)
        });
    }

    private sealed class ArchiveMapHandler(IReadOnlyDictionary<string, byte[]> archives) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (!archives.TryGetValue(request.RequestUri!.ToString(), out byte[]? archive))
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(archive)
            });
        }
    }

    private sealed class CountingArchiveHandler(byte[] archive) : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new ByteArrayContent(archive) });
        }
    }

    private sealed class HangingHandler(CancellationTokenSource cancellation) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellation.Cancel();
            await Task.Delay(Timeout.Infinite, cancellationToken);
            throw new InvalidOperationException("The request should have been cancelled.");
        }
    }

    private sealed class RecordingProgress : IProgress<CoreSyncPrepareProgress>
    {
        public List<CoreSyncPrepareProgress> Updates { get; } = [];
        public void Report(CoreSyncPrepareProgress value) => Updates.Add(value);
    }

    private sealed class FlakyArchiveHandler(byte[] archive) : HttpMessageHandler
    {
        public int RequestCount { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequestCount++;
            if (RequestCount == 1) throw new HttpRequestException("Temporary network failure.");
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new ByteArrayContent(archive)
            });
        }
    }
}
