using System.IO;
using System.Reflection;
using System.Text.Json;

namespace KouAppleManager.Models;

public static class DeviceImageCatalog
{
    private static readonly Lazy<IReadOnlyList<DeviceImageEntry>> Entries = new(LoadEntries);
    private static readonly Lazy<IReadOnlyDictionary<string, DeviceImageEntry>> ByProductType = new(BuildIndex);

    public static IReadOnlyList<DeviceImageEntry> All => Entries.Value;

    public static DeviceImageEntry? Resolve(string productType)
    {
        if (string.IsNullOrWhiteSpace(productType)) return null;
        return ByProductType.Value.TryGetValue(productType.Trim(), out var entry) ? entry : null;
    }

    public static string GetPackUri(string productType) => Resolve(productType) is { } entry
        ? $"pack://application:,,,/KouAppleManager;component/Assets/Devices/{entry.File}"
        : string.Empty;

    private static IReadOnlyList<DeviceImageEntry> LoadEntries()
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("KouAppleManager.Assets.DeviceImages.json")
            ?? throw new InvalidDataException("缺少内置 Apple 设备图片目录。");
        return JsonSerializer.Deserialize<List<DeviceImageEntry>>(stream) ?? [];
    }

    private static IReadOnlyDictionary<string, DeviceImageEntry> BuildIndex()
    {
        var index = new Dictionary<string, DeviceImageEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in Entries.Value)
        foreach (var productType in entry.ProductTypes)
            if (!index.ContainsKey(productType)) index.Add(productType, entry);
        return index;
    }
}

public sealed class DeviceImageEntry
{
    public string Name { get; set; } = string.Empty;
    public List<string> ProductTypes { get; set; } = [];
    public string File { get; set; } = string.Empty;
    public string ImageUrl { get; set; } = string.Empty;
    public string SourcePage { get; set; } = string.Empty;
    public string Specifications { get; set; } = string.Empty;
    public string SHA256 { get; set; } = string.Empty;
    public long Bytes { get; set; }
}
