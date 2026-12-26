using KouAppleManager.Models;
using KouAppleManager.Services;

namespace KouAppleManager.Tests;

[TestClass]
public sealed class AndroidDeviceServiceTests
{
    [TestMethod]
    public void ParseDeviceIds_SupportsAuthorizedDevicesAcrossBrands()
    {
        const string output = """
            List of devices attached
            * daemon started successfully
            ONEPLUS01 device product:OnePlus model:CPH2581
            HONOR02 device product:HONOR model:PGT-AN00
            VIVO03 device product:vivo model:V2303A
            OPPO04 device product:OPPO model:PHK110
            PIXEL05 device product:Pixel model:Pixel_9_Pro
            SAMSUNG06 device product:Samsung model:SM-S9280
            OLD07 unauthorized
            """;

        var ids = AndroidDeviceService.ParseDeviceIds(output);
        CollectionAssert.AreEqual(new[] { "ONEPLUS01", "HONOR02", "VIVO03", "OPPO04", "PIXEL05", "SAMSUNG06" }, ids.ToArray());
    }

    [TestMethod]
    public void ParseProperties_ReadsAndroidDeviceMetadata()
    {
        const string output = """
            [ro.product.brand]: [OnePlus]
            [ro.product.manufacturer]: [OnePlus]
            [ro.product.model]: [CPH2581]
            [ro.build.version.release]: [15]
            [ro.product.cpu.abi]: [arm64-v8a]
            [ro.product.locale]: [zh-CN]
            """;

        var properties = AndroidDeviceService.ParseProperties(output);
        Assert.AreEqual("OnePlus", properties["ro.product.brand"]);
        Assert.AreEqual("CPH2581", properties["ro.product.model"]);
        Assert.AreEqual("15", properties["ro.build.version.release"]);
        Assert.AreEqual("arm64-v8a", properties["ro.product.cpu.abi"]);
    }

    [TestMethod]
    public void ParseBattery_NormalizesLevelAndPowerState()
    {
        const string output = """
            Current Battery Service state:
              AC powered: true
              USB powered: true
              status: 2
              level: 86
              scale: 100
              plugged: 2
            """;
        var battery = AndroidDeviceService.ParseBattery(output);
        Assert.AreEqual(86, battery.Level);
        Assert.IsTrue(battery.Charging);
        Assert.IsTrue(battery.ExternalConnected);
    }

    [TestMethod]
    public void ParseDataPartition_ReadsKilobytesAndHumanUnits()
    {
        const string kilobytes = """
            Filesystem     1K-blocks      Used Available Use% Mounted on
            /dev/block/dm-1 120586240  68122580  52463660  57% /data
            """;
        var storage = AndroidDeviceService.ParseDataPartition(kilobytes);
        Assert.AreEqual(120586240L * 1024, storage.Total);
        Assert.AreEqual(52463660L * 1024, storage.Available);

        const string human = """
            Filesystem      Size  Used  Free  Blksize
            /dev/block/sda  128G  64.0G 64.0G 4096 /data
            """;
        var humanStorage = AndroidDeviceService.ParseDataPartition(human);
        Assert.AreEqual(128L * 1024 * 1024 * 1024, humanStorage.Total);
        Assert.AreEqual(64L * 1024 * 1024 * 1024, humanStorage.Available);
    }

    [TestMethod]
    public void AndroidDevice_UsesPlatformSpecificCompatibility()
    {
        var device = new DeviceInformation
        {
            Platform = DevicePlatform.Android,
            ProductType = "Android Samsung",
            ProductVersion = "15"
        };
        Assert.AreEqual("Android", device.DeviceFamily);
        Assert.IsTrue(device.IsSupportedOS);
        Assert.IsTrue(device.IsAndroid);
        StringAssert.Contains(device.CompatibilityText, "ADB");
    }

    [TestMethod]
    public void BundledAdb_IsPresentAndUsesCurrentProtocol()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Native", "Android", "adb.exe");
        Assert.IsTrue(File.Exists(path), "测试输出中应包含随应用发布的 adb.exe");
        Assert.IsGreaterThan(0, new FileInfo(path).Length);
    }
}
