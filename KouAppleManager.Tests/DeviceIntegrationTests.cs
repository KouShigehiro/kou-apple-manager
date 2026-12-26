using System.Security.Cryptography;
using KouAppleManager.Models;
using KouAppleManager.Services;

namespace KouAppleManager.Tests;

[TestClass]
[TestCategory("Integration")]
public sealed class DeviceIntegrationTests
{
    [TestMethod]
    public async Task ConnectedDevice_ReadsInformationAndApplications()
    {
        var service = new AppleDeviceService();
        var ids = await service.GetConnectedDeviceIdsAsync();
        Assert.IsNotEmpty(ids, "未检测到 USB Apple 设备。");

        var devices = new List<DeviceInformation>();
        foreach (var id in ids)
        {
            var device = await service.GetDeviceInfoAsync(id);
            devices.Add(device);
            Assert.AreEqual(id, device.Udid);
            Assert.IsFalse(string.IsNullOrWhiteSpace(device.Name));
            Assert.IsFalse(string.IsNullOrWhiteSpace(device.ProductType));
            Assert.IsFalse(string.IsNullOrWhiteSpace(device.ProductVersion));
            Assert.IsGreaterThan(0, device.TotalDiskCapacity, "未读取到存储容量。");
            Assert.IsTrue(device.BatteryLevel is >= 0 and <= 100);
            if (device.ProductType is "iPad14,3" or "iPad14,4")
            {
                Assert.AreEqual("深空灰色", device.ColorName, "M2 iPad Pro 外壳颜色应匹配。");
                Assert.AreEqual("黑色", device.FrontColorName);
            }
            if (device.ProductType is "iPad4,7" or "iPad4,8" or "iPad4,9")
            {
                Assert.AreEqual("#e1ccb5", device.DeviceEnclosureColor, "应读取 mini 3 原始外壳颜色字段。");
                Assert.AreNotEqual("未知颜色", device.ColorName, "iPad mini 3 颜色字段应能匹配。");
                Assert.IsTrue(device.HasOfficialImage, "iPad mini 3 必须有独立官方图片。");
            }
        }

        var target = devices.FirstOrDefault(d => d.ProductType is "iPad14,3" or "iPad14,4") ?? devices[0];
        var apps = await service.GetApplicationsAsync(target.Udid);
        Assert.IsNotEmpty(apps, "设备未返回用户应用。");
        Assert.IsTrue(apps.All(a => !string.IsNullOrWhiteSpace(a.BundleId)));

        var root = await service.ListMediaAsync(target.Udid, MediaKind.Files, "/");
        Assert.IsNotEmpty(root, "AFC 根目录为空或不可访问。");
    }

    [TestMethod]
    public async Task AfcImportExportDelete_PreservesFileBytes()
    {
        var service = new AppleDeviceService();
        var ids = await service.GetConnectedDeviceIdsAsync();
        Assert.IsNotEmpty(ids, "未检测到 USB Apple 设备。");
        var udid = ids[0];
        var temp = Path.Combine(Path.GetTempPath(), "KouDeviceTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        var localFile = Path.Combine(temp, "kou-roundtrip.bin");
        var exportDir = Path.Combine(temp, "export");
        Directory.CreateDirectory(exportDir);
        var payload = new byte[256 * 1024];
        new Random(20261219).NextBytes(payload);
        await File.WriteAllBytesAsync(localFile, payload);
        var remoteItem = new MediaItem
        {
            Name = "kou-roundtrip.bin",
            DevicePath = "/KouSync/IntegrationTests/kou-roundtrip.bin",
            Kind = MediaKind.Files,
            Size = payload.Length
        };
        var imported = false;

        try
        {
            await service.ImportAsync(udid, [localFile], MediaKind.Files, "/KouSync/IntegrationTests");
            imported = true;
            var remoteItems = await service.ListMediaAsync(udid, MediaKind.Files, "/KouSync/IntegrationTests");
            Assert.IsTrue(remoteItems.Any(i => i.Name == remoteItem.Name && i.Size == payload.Length));
            await service.ExportAsync(udid, remoteItem, exportDir);
            var exportedFile = Path.Combine(exportDir, remoteItem.Name);
            Assert.IsTrue(File.Exists(exportedFile));
            CollectionAssert.AreEqual(payload, await File.ReadAllBytesAsync(exportedFile));
            Assert.AreEqual(Convert.ToHexString(SHA256.HashData(payload)), Convert.ToHexString(SHA256.HashData(await File.ReadAllBytesAsync(exportedFile))));
        }
        finally
        {
            if (imported) await service.DeleteAsync(udid, remoteItem);
            Directory.Delete(temp, true);
        }
    }

    [TestMethod]
    [DataRow(MediaKind.Books, "pdf")]
    [DataRow(MediaKind.Music, "wav")]
    [DataRow(MediaKind.Videos, "mp4")]
    public async Task MediaCategories_ImportListExportAndDelete(MediaKind kind, string extension)
    {
        var service = new AppleDeviceService();
        var ids = await service.GetConnectedDeviceIdsAsync();
        Assert.IsNotEmpty(ids, "未检测到 USB Apple 设备。");
        var udid = ids[0];
        var temp = Path.Combine(Path.GetTempPath(), "KouDeviceTests", Guid.NewGuid().ToString("N"));
        var exportDir = Path.Combine(temp, "export");
        Directory.CreateDirectory(exportDir);
        var name = $"kou-{Guid.NewGuid():N}.{extension}";
        var localFile = Path.Combine(temp, name);
        var payload = new byte[32 * 1024];
        new Random((int)kind + 20261219).NextBytes(payload);
        await File.WriteAllBytesAsync(localFile, payload);
        var remotePath = $"/KouSync/{kind}/{name}";
        var imported = false;
        var deleted = false;

        try
        {
            await service.ImportAsync(udid, [localFile], kind, $"/KouSync/{kind}");
            imported = true;
            var remote = (await service.ListMediaAsync(udid, kind)).SingleOrDefault(i => i.DevicePath == remotePath);
            Assert.IsNotNull(remote, $"{kind} 列表未显示刚导入的资源。");
            Assert.AreEqual(payload.Length, remote.Size);
            await service.ExportAsync(udid, remote, exportDir);
            var exported = await File.ReadAllBytesAsync(Path.Combine(exportDir, name));
            Assert.AreEqual(Convert.ToHexString(SHA256.HashData(payload)), Convert.ToHexString(SHA256.HashData(exported)));
            await service.DeleteAsync(udid, remote);
            deleted = true;
            Assert.IsFalse((await service.ListMediaAsync(udid, kind)).Any(i => i.DevicePath == remotePath));
        }
        finally
        {
            if (imported && !deleted)
            {
                var leftover = new MediaItem { Name = name, DevicePath = remotePath, Kind = kind, Size = payload.Length };
                try { await service.DeleteAsync(udid, leftover); } catch (IOException) { }
            }
            Directory.Delete(temp, true);
        }
    }
}
