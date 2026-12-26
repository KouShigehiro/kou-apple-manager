using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media.Imaging;
using KouAppleManager.Models;

namespace KouAppleManager.Tests;

[TestClass]
public sealed class DeviceImageCatalogTests
{
    [TestMethod]
    public void Mini3_UsesItsOwnOfficialImageNotMini2OrIpadPro()
    {
        var mini3 = DeviceImageCatalog.Resolve("iPad4,9");
        var mini2 = DeviceImageCatalog.Resolve("iPad4,4");
        var proM2 = DeviceImageCatalog.Resolve("iPad14,3");

        Assert.IsNotNull(mini3);
        Assert.IsNotNull(mini2);
        Assert.IsNotNull(proM2);
        Assert.AreEqual("iPad mini 3", mini3.Name);
        StringAssert.Contains(mini3.File, "mini3");
        Assert.AreNotEqual(mini2.File, mini3.File);
        Assert.AreNotEqual(proM2.File, mini3.File);
        Assert.AreEqual("https://support.apple.com/kb/SP709?locale=zh_CN", mini3.Specifications);
        var relative = new Uri($"/KouAppleManager;component/Assets/Devices/{mini3.File}", UriKind.Relative);
        Assert.IsNotNull(Application.GetResourceStream(relative));
        var device = new DeviceInformation { ProductType = "iPad4,9" };
        Assert.IsTrue(device.HasOfficialImage);
        var bitmap = new BitmapImage(new Uri(device.OfficialImageSource, UriKind.Absolute));
        Assert.IsGreaterThan(0, bitmap.PixelWidth);
    }

    [TestMethod]
    public void CurrentIpadAndIpodTouch_UseExactModelImages()
    {
        Assert.AreEqual("11 英寸 iPad Pro（第 4 代）", DeviceImageCatalog.Resolve("iPad14,3")?.Name);
        Assert.AreEqual("iPod touch（第 7 代）", DeviceImageCatalog.Resolve("iPod9,1")?.Name);
        StringAssert.Contains(DeviceImageCatalog.Resolve("iPod9,1")!.File, "7th-gen");
    }

    [TestMethod]
    public void UnknownFutureDevice_ShowsPlaceholderInsteadOfWrongModel()
    {
        var device = new DeviceInformation { ProductType = "iPad999,1", Platform = DevicePlatform.Apple };
        Assert.IsFalse(device.HasOfficialImage);
        Assert.IsTrue(device.ShowImagePlaceholder);
        Assert.AreEqual(string.Empty, device.OfficialImageSource);
        Assert.IsNull(DeviceImageCatalog.Resolve("iPad999,1"));
    }

    [TestMethod]
    public void Catalog_Covers179ProductTypesAndAllFilesAreEmbeddedWithMatchingHashes()
    {
        Assert.IsGreaterThanOrEqualTo(109, DeviceImageCatalog.All.Count);
        var types = DeviceImageCatalog.All.SelectMany(e => e.ProductTypes).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.IsGreaterThanOrEqualTo(179, types.Length);

        foreach (var entry in DeviceImageCatalog.All)
        {
            Assert.IsTrue(Uri.TryCreate(entry.ImageUrl, UriKind.Absolute, out var source));
            Assert.AreEqual("cdsassets.apple.com", source!.Host);
            Assert.IsNotEmpty(entry.ProductTypes);
            var uri = new Uri($"/KouAppleManager;component/Assets/Devices/{entry.File}", UriKind.Relative);
            var resource = Application.GetResourceStream(uri);
            Assert.IsNotNull(resource, $"未嵌入设备图片：{entry.File}");
            using var stream = resource.Stream;
            var hash = Convert.ToHexString(SHA256.HashData(stream));
            Assert.AreEqual(entry.SHA256, hash, $"设备图片哈希不一致：{entry.File}");
        }
    }
}
