using KouAppleManager.Models;
using KouAppleManager.Services;

namespace KouAppleManager.Tests;

[TestClass]
public sealed class DeviceModelsTests
{
    [TestMethod]
    [DataRow(0, "—")]
    [DataRow(512, "512 B")]
    [DataRow(1024, "1 KB")]
    [DataRow(1536, "1.5 KB")]
    [DataRow(1048576, "1 MB")]
    public void FormatBytes_UsesBinaryUnits(long bytes, string expected)
    {
        Assert.AreEqual(expected, Formatters.FormatBytes(bytes));
    }

    [TestMethod]
    public void DeviceInfo_ComputesStorageAndBatteryPresentation()
    {
        var device = new DeviceInformation
        {
            Name = "测试设备",
            ProductName = "iPad Pro",
            ProductVersion = "27.3",
            BuildVersion = "24C69",
            TotalDiskCapacity = 200,
            AvailableDiskCapacity = 50,
            BatteryLevel = 100,
            BatteryHealth = 83,
            ExternalConnected = true
        };

        Assert.AreEqual("iPad Pro", device.DisplayName);
        Assert.AreEqual("27.3 (24C69)", device.SystemDescription);
        Assert.AreEqual(0.75, device.StorageUsedRatio, 0.001);
        Assert.AreEqual("已连接电源", device.BatteryDescription);
        Assert.AreEqual("83%", device.BatteryHealthText);
    }

    [TestMethod]
    [DataRow("iPhone6,1", "12.5.7", "iPhone", true)]
    [DataRow("iPod9,1", "15.8.4", "iPod touch", true)]
    [DataRow("iPad5,1", "16.7.12", "iPad", true)]
    [DataRow("iPhone14,7", "27.0", "iPhone", true)]
    [DataRow("iPad14,3", "11.4", "iPad", false)]
    public void DeviceFamilyAndCompatibility_AreModelIndependent(string productType, string systemVersion, string family, bool supported)
    {
        var device = new DeviceInformation { ProductType = productType, ProductVersion = systemVersion };
        Assert.AreEqual(family, device.DeviceFamily);
        Assert.AreEqual(supported, device.IsSupportedOS);
        StringAssert.Contains(device.OfficialImageSource, "/Assets/");
    }

    [TestMethod]
    [DataRow("iPad14,3", "1", "深空灰色", 2)]
    [DataRow("iPad14,3", "2", "银色", 2)]
    [DataRow("iPad16,3", "1", "深空黑色", 2)]
    [DataRow("iPad4,9", "#e1ccb5", "金色", 3)]
    [DataRow("iPhone999,1", "9", "未知颜色", 1)]
    public void DeviceColor_MatchesOfficialModelPalette(string productType, string colorCode, string expected, int optionCount)
    {
        var result = DeviceColorCatalog.Resolve(productType, string.Empty, string.Empty, colorCode, colorCode, false);
        Assert.AreEqual(expected, result.Name);
        Assert.HasCount(optionCount, result.Options);
        if (expected != "未知颜色") Assert.AreEqual(expected, result.Options.Single(o => o.IsSelected).Name);
    }

    [TestMethod]
    public void MediaItem_DirectoryHasNoExtension()
    {
        var item = new MediaItem
        {
            Name = "Books",
            DevicePath = "/Books",
            Kind = MediaKind.Files,
            IsDirectory = true
        };

        Assert.AreEqual(string.Empty, item.Extension);
        Assert.AreEqual("文件夹", item.SizeText);
    }
}
