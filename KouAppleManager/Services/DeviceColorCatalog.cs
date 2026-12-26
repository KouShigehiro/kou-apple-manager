using System.IO;
using System.Reflection;
using System.Text.Json;
using KouAppleManager.Models;

namespace KouAppleManager.Services;

public static class DeviceColorCatalog
{
    private static readonly object CacheLock = new();
    private static readonly string CachePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "KouAppleManager", "DeviceColors.json");
    private static readonly Lazy<List<CatalogGroup>> Catalog = new(LoadCatalog);

    public static DeviceColorResolution Resolve(
        string productType,
        string modelNumber,
        string serialNumber,
        string deviceColor,
        string enclosureColor,
        bool useSerialCache = true) =>
        Resolve(productType, modelNumber, serialNumber, deviceColor, enclosureColor, enclosureColor, string.Empty, deviceColor, useSerialCache);

    public static DeviceColorResolution Resolve(
        string productType,
        string modelNumber,
        string serialNumber,
        string deviceColor,
        string enclosureColor,
        string housingColor,
        string backingColor,
        string coverGlassColor,
        bool useSerialCache = true)
    {
        var group = Catalog.Value.FirstOrDefault(g => g.ProductTypes.Contains(productType, StringComparer.OrdinalIgnoreCase));
        var options = GetOfficialOptions(group);
        CatalogColor? match = null;
        foreach (var code in new[] { housingColor, enclosureColor, deviceColor, backingColor }.Where(IsKnownCode))
        {
            match = group?.Colors.FirstOrDefault(c => c.Codes.Contains(code, StringComparer.OrdinalIgnoreCase));
            if (match is not null) break;
        }

        if (match is not null)
        {
            var resolution = CreateResolution(match.Name, match.Hex, match.FrontName, match.FrontHex, options,
                "ProductType + DeviceHousingColor / DeviceCoverGlassColor");
            SaveSerialMatch(serialNumber, resolution, useSerialCache);
            return resolution;
        }

        if (useSerialCache && !string.IsNullOrWhiteSpace(serialNumber))
        {
            lock (CacheLock)
            {
                if (LoadCache().TryGetValue(serialNumber, out var saved))
                {
                    var front = MapFrontColor(coverGlassColor);
                    return CreateResolution(saved.Name, saved.Hex, front.Name, front.Hex, options, "序列号设备档案（上次设备字段匹配）");
                }
            }
        }

        var unknownFront = MapFrontColor(coverGlassColor);
        return CreateResolution("未知颜色", "#8E8E93", unknownFront.Name, unknownFront.Hex, options, "设备未提供可匹配的颜色字段");
    }

    private static IReadOnlyList<DeviceColorOption> GetOfficialOptions(CatalogGroup? group) => group is null
        ? []
        : group.Colors.Select(c => new DeviceColorOption { Name = c.Name, Hex = c.Hex }).ToList();

    private static DeviceColorResolution CreateResolution(
        string name,
        string hex,
        string frontName,
        string frontHex,
        IReadOnlyList<DeviceColorOption> sourceOptions,
        string source)
    {
        var options = sourceOptions.Count == 0
            ? [new DeviceColorOption { Name = name, Hex = hex, IsSelected = name != "未知颜色" }]
            : sourceOptions.Select(o => new DeviceColorOption { Name = o.Name, Hex = o.Hex, IsSelected = o.Name == name }).ToList();
        return new DeviceColorResolution(name, hex, frontName, frontHex, source, options);
    }

    private static (string Name, string Hex) MapFrontColor(string code) => code switch
    {
        "1" => ("黑色", "#3B3B3C"),
        "2" => ("白色", "#E1E4E3"),
        _ => ("未知颜色", "#8E8E93")
    };

    private static bool IsKnownCode(string code) =>
        !string.IsNullOrWhiteSpace(code) && code.Trim() is not "0" and not "-1" && !code.Equals("unknown", StringComparison.OrdinalIgnoreCase);

    private static void SaveSerialMatch(string serialNumber, DeviceColorResolution resolution, bool useSerialCache)
    {
        if (!useSerialCache || string.IsNullOrWhiteSpace(serialNumber)) return;
        lock (CacheLock)
        {
            var cache = LoadCache();
            cache[serialNumber] = new StoredColor(resolution.Name, resolution.Hex);
            SaveCache(cache);
        }
    }

    private static List<CatalogGroup> LoadCatalog()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("KouAppleManager.Assets.DeviceColors.json")
            ?? throw new InvalidDataException("缺少内置设备颜色映射资源。");
        return JsonSerializer.Deserialize<List<CatalogGroup>>(stream) ?? [];
    }

    private static Dictionary<string, StoredColor> LoadCache()
    {
        try
        {
            return File.Exists(CachePath)
                ? JsonSerializer.Deserialize<Dictionary<string, StoredColor>>(File.ReadAllText(CachePath)) ?? new()
                : new Dictionary<string, StoredColor>();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new Dictionary<string, StoredColor>();
        }
    }

    private static void SaveCache(Dictionary<string, StoredColor> cache)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(CachePath)!);
            File.WriteAllText(CachePath, JsonSerializer.Serialize(cache));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private sealed class CatalogGroup
    {
        public List<string> ProductTypes { get; set; } = [];
        public List<CatalogColor> Colors { get; set; } = [];
    }

    private sealed class CatalogColor
    {
        public string Name { get; set; } = string.Empty;
        public string Hex { get; set; } = "#8E8E93";
        public List<string> Codes { get; set; } = [];
        public string FrontName { get; set; } = "未知颜色";
        public string FrontHex { get; set; } = "#8E8E93";
        public List<string> FrontCodes { get; set; } = [];
    }

    private sealed record StoredColor(string Name, string Hex);
}

public sealed record DeviceColorResolution(
    string Name,
    string Hex,
    string FrontName,
    string FrontHex,
    string Source,
    IReadOnlyList<DeviceColorOption> Options);
