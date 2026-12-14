using System.Net.Http.Headers;
using System.Security.Cryptography;
using EzPocket.Models;
using EzPocket.Services;
using Xunit;

namespace EzPocket.Tests;

public sealed class FirmwareUpdateServiceTests
{
    [Fact]
    public async Task PrepareDownloadsOfficialFirmwareAndVerifiesPublishedChecksum()
    {
        string root = CreateTempFolder();
        try
        {
            byte[] firmware = [1, 2, 3, 4];
            string md5 = Convert.ToHexString(MD5.HashData(firmware)).ToLowerInvariant();
            var service = new FirmwareUpdateService(new HttpClient(new FirmwareHandler(firmware, md5)), Path.Combine(root, "staging"), Path.Combine(root, "backups"));
            string pocketPath = Path.Combine(root, "Pocket");
            Directory.CreateDirectory(pocketPath);
            var pocket = new PocketDrive(pocketPath, "Pocket", DriveType.Unknown, 0, 0, 0, [], 0, []);

            FirmwareUpdatePreview preview = await service.PrepareAsync(pocket);

            Assert.Equal("2.7", preview.Release.Version);
            Assert.Equal(md5, preview.Release.Md5);
            Assert.Equal("pocket_firmware_2.7.bin", preview.FileName);
            Assert.Empty(preview.ExistingFirmwareFiles);
            Assert.Equal(firmware, await File.ReadAllBytesAsync(preview.FirmwareFilePath));
            service.Cleanup(preview);

            await File.WriteAllBytesAsync(Path.Combine(pocketPath, "pocket_firmware_2.7.bin"), firmware);
            FirmwareTargetCheck check = await service.CheckTargetAsync(pocket);

            Assert.True(check.IsLatestFirmwareStaged);
            Assert.Single(check.ExistingFirmwareFiles);
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task ApplyReplacesExistingFirmwareAndKeepsBackup()
    {
        string root = CreateTempFolder();
        try
        {
            byte[] firmware = [1, 2, 3, 4];
            byte[] oldFirmware = [9, 8, 7];
            string md5 = Convert.ToHexString(MD5.HashData(firmware)).ToLowerInvariant();
            var service = new FirmwareUpdateService(new HttpClient(new FirmwareHandler(firmware, md5)), Path.Combine(root, "staging"), Path.Combine(root, "backups"));
            string pocketPath = Path.Combine(root, "Pocket");
            Directory.CreateDirectory(pocketPath);
            string oldPath = Path.Combine(pocketPath, "pocket_firmware_2.6.bin");
            await File.WriteAllBytesAsync(oldPath, oldFirmware);
            var pocket = new PocketDrive(pocketPath, "Pocket", DriveType.Unknown, 0, 0, 0, [], 0, []);

            var progress = new RecordingProgress();
            FirmwareUpdateResult result = await service.ApplyAsync(await service.PrepareAsync(pocket), progress: progress);

            Assert.True(result.Succeeded, result.Message);
            Assert.Equal(0, progress.Updates[0].Fraction);
            Assert.Equal(1, progress.Updates[^1].Fraction);
            Assert.Equal(progress.Updates.OrderBy(update => update.Fraction), progress.Updates);
            Assert.Equal(2, progress.Updates.Select(update => update.Stage).Distinct().Count());
            Assert.False(File.Exists(oldPath));
            Assert.Equal(firmware, await File.ReadAllBytesAsync(Path.Combine(pocketPath, "pocket_firmware_2.7.bin")));
            Assert.Equal(oldFirmware, await File.ReadAllBytesAsync(Path.Combine(result.BackupPath!, "pocket_firmware_2.6.bin")));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task InterruptedWriteKeepsExistingFirmwareAndRemovesPartialFile()
    {
        string root = CreateTempFolder();
        try
        {
            byte[] firmware = [1, 2, 3, 4];
            byte[] oldFirmware = [9, 8, 7];
            string md5 = Convert.ToHexString(MD5.HashData(firmware)).ToLowerInvariant();
            var service = new FirmwareUpdateService(new HttpClient(new FirmwareHandler(firmware, md5)), Path.Combine(root, "staging"), Path.Combine(root, "backups"));
            string pocketPath = Path.Combine(root, "Pocket");
            Directory.CreateDirectory(pocketPath);
            string oldPath = Path.Combine(pocketPath, "pocket_firmware_2.6.bin");
            await File.WriteAllBytesAsync(oldPath, oldFirmware);
            var pocket = new PocketDrive(pocketPath, "Pocket", DriveType.Unknown, 0, 0, 0, [], 0, []);
            var progress = new RecordingProgress(update =>
            {
                if (update.Fraction >= 1) throw new IOException("Simulated write failure.");
            });

            FirmwareUpdateResult result = await service.ApplyAsync(await service.PrepareAsync(pocket), progress: progress);

            Assert.False(result.Succeeded);
            Assert.Equal(oldPath, Assert.Single(Directory.GetFiles(pocketPath)));
            Assert.Equal(oldFirmware, await File.ReadAllBytesAsync(oldPath));
        }
        finally
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void DirectChildCheckSupportsDriveRootsAndFolders()
    {
        string driveRoot = Path.GetPathRoot(Path.GetTempPath())!;
        string folder = Path.Combine(driveRoot, "Pocket");

        Assert.True(TargetPaths.IsDirectChild(driveRoot, Path.Combine(driveRoot, "pocket_firmware_2.7.bin")));
        Assert.True(TargetPaths.IsDirectChild(folder, Path.Combine(folder, "pocket_firmware_2.7.bin")));
        Assert.True(TargetPaths.IsDirectChild(folder + Path.DirectorySeparatorChar, Path.Combine(folder, "pocket_firmware_2.7.bin")));
        Assert.False(TargetPaths.IsDirectChild(driveRoot, Path.Combine(folder, "pocket_firmware_2.7.bin")));
        Assert.False(TargetPaths.IsDirectChild(folder, Path.Combine(folder, "..", "pocket_firmware_2.7.bin")));
    }
    private static string CreateTempFolder()
    {
        string path = Path.Combine(Path.GetTempPath(), "ez-pocket-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class RecordingProgress(Action<FirmwareStagingProgress>? onReport = null) : IProgress<FirmwareStagingProgress>
    {
        public List<FirmwareStagingProgress> Updates { get; } = [];

        public void Report(FirmwareStagingProgress value)
        {
            Updates.Add(value);
            onReport?.Invoke(value);
        }
    }

    private sealed class FirmwareHandler(byte[] firmware, string md5) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/firmware", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent("<h3>Firmware v2.7</h3>") });
            if (path.EndsWith("/firmware/2.7", StringComparison.Ordinal))
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent($"<section data-release=\"2.7\"><h3>MD5</h3><p data-row=\"2\">{md5}</p></section>") });

            var content = new ByteArrayContent(firmware);
            content.Headers.ContentDisposition = new ContentDispositionHeaderValue("attachment") { FileName = "pocket_firmware_2.7.bin" };
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = content });
        }
    }
}
