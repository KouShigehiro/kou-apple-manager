using KouAppleManager.Services;

namespace KouAppleManager.Tests;

[TestClass]
public sealed class PlistParserTests
{
    [TestMethod]
    public void Parse_ReadsNestedApplicationMetadata()
    {
        const string xml = """
            <?xml version="1.0" encoding="UTF-8"?>
            <plist version="1.0"><array><dict>
              <key>CFBundleDisplayName</key><string>示例应用</string>
              <key>CFBundleIdentifier</key><string>com.example.app</string>
              <key>CFBundleShortVersionString</key><string>1.2.3</string>
              <key>StaticDiskUsage</key><integer>1048576</integer>
              <key>CFBundleIcons~ipad</key><dict><key>CFBundlePrimaryIcon</key><dict>
                <key>CFBundleIconFiles</key><array><string>AppIcon60x60</string><string>AppIcon76x76</string></array>
              </dict></dict>
              <key>IsDemotedApp</key><false/>
            </dict></array></plist>
            """;

        var root = PlistParser.Parse(xml);
        var apps = (IEnumerable<object?>)root!;
        var app = PlistParser.AsDictionary(apps.Single());

        Assert.AreEqual("示例应用", PlistParser.GetString(app, "CFBundleDisplayName"));
        Assert.AreEqual("com.example.app", PlistParser.GetString(app, "CFBundleIdentifier"));
        Assert.AreEqual(1048576L, PlistParser.GetInt64(app, "StaticDiskUsage"));
        Assert.IsFalse(PlistParser.GetBoolean(app, "IsDemotedApp"));
        var icons = (IEnumerable<object?>)PlistParser.FindValue(app, "CFBundleIconFiles")!;
        Assert.AreEqual("AppIcon76x76", icons.Last());
    }

    [TestMethod]
    public void Parse_ReadsBatteryAndStorageValues()
    {
        const string xml = """
            <?xml version="1.0"?><plist version="1.0"><dict>
              <key>BatteryCurrentCapacity</key><integer>100</integer>
              <key>BatteryIsCharging</key><false/>
              <key>ExternalConnected</key><true/>
              <key>TotalDiskCapacity</key><integer>256000000000</integer>
            </dict></plist>
            """;

        var value = PlistParser.AsDictionary(PlistParser.Parse(xml));
        Assert.AreEqual(100L, PlistParser.GetInt64(value, "BatteryCurrentCapacity"));
        Assert.AreEqual(256000000000L, PlistParser.GetInt64(value, "TotalDiskCapacity"));
        Assert.IsFalse(PlistParser.GetBoolean(value, "BatteryIsCharging"));
        Assert.IsTrue(PlistParser.GetBoolean(value, "ExternalConnected"));
    }
}
