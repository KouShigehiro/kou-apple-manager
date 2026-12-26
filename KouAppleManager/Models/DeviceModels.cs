using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace KouAppleManager.Models;

public enum MediaKind
{
    Applications,
    Books,
    Music,
    Videos,
    Files
}

public enum DevicePlatform
{
    Apple,
    Android
}

public sealed class DeviceInformation
{
    public DevicePlatform Platform { get; init; } = DevicePlatform.Apple;
    public string Udid { get; init; } = string.Empty;
    public string ConnectionKey => $"{Platform}:{Udid}";
    public string PlatformGlyph => Platform == DevicePlatform.Apple ? "\uE977" : "\uE703";
    public string ListSubtitle => $"{ProductType} · USB";
    public string Name { get; init; } = "Apple 设备";
    public string ProductType { get; init; } = string.Empty;
    public string ProductName { get; init; } = string.Empty;
    public string ProductVersion { get; init; } = string.Empty;
    public string BuildVersion { get; init; } = string.Empty;
    public string ModelNumber { get; init; } = string.Empty;
    public string SerialNumber { get; init; } = string.Empty;
    public string HardwareModel { get; init; } = string.Empty;
    public string CpuArchitecture { get; init; } = string.Empty;
    public string RegionInfo { get; init; } = string.Empty;
    public string ActivationState { get; init; } = string.Empty;
    public string DeviceColor { get; init; } = string.Empty;
    public string DeviceEnclosureColor { get; init; } = string.Empty;
    public string DeviceHousingColor { get; init; } = string.Empty;
    public string DeviceBackingColor { get; init; } = string.Empty;
    public string DeviceCoverGlassColor { get; init; } = string.Empty;
    public string FrontColorName { get; init; } = "未知颜色";
    public string FrontColorHex { get; init; } = "#8E8E93";
    public string ColorName { get; init; } = "未知颜色";
    public string ColorHex { get; init; } = "#8E8E93";
    public string ColorMatchSource { get; init; } = string.Empty;
    public IReadOnlyList<DeviceColorOption> AvailableColors { get; init; } = Array.Empty<DeviceColorOption>();
    public long TotalDiskCapacity { get; init; }
    public long AvailableDiskCapacity { get; init; }
    public int BatteryLevel { get; init; }
    public int BatteryCycleCount { get; init; }
    public double BatteryHealth { get; init; }
    public bool BatteryIsCharging { get; init; }
    public bool ExternalConnected { get; init; }
    public IReadOnlyDictionary<string, string> Values { get; init; } =
        new ReadOnlyDictionary<string, string>(new Dictionary<string, string>());

    public string DisplayName => string.IsNullOrWhiteSpace(ProductName) ? Name : ProductName;
    public bool IsApple => Platform == DevicePlatform.Apple;
    public bool IsAndroid => Platform == DevicePlatform.Android;
    public string DeviceFamily => Platform == DevicePlatform.Android ? "Android" :
        ProductType.StartsWith("iPhone", StringComparison.OrdinalIgnoreCase) ? "iPhone" :
        ProductType.StartsWith("iPod", StringComparison.OrdinalIgnoreCase) ? "iPod touch" :
        ProductType.StartsWith("iPad", StringComparison.OrdinalIgnoreCase) ? "iPad" : "Apple 设备";
    public string OfficialImageSource => IsApple ? DeviceImageCatalog.GetPackUri(ProductType) : string.Empty;
    public bool HasOfficialImage => !string.IsNullOrWhiteSpace(OfficialImageSource);
    public bool ShowImagePlaceholder => IsApple && !HasOfficialImage;
    public string OfficialImageName => DeviceImageCatalog.Resolve(ProductType)?.Name ?? "图片待更新";
    public string OfficialImagePage => DeviceImageCatalog.Resolve(ProductType)?.SourcePage ?? string.Empty;
    public bool IsSupportedOS => Platform == DevicePlatform.Android ||
        (Version.TryParse(ProductVersion.Split('-')[0], out var version) && version.Major >= 12);
    public string CompatibilityText => Platform == DevicePlatform.Android
        ? "通过 ADB 读取信息并备份共享存储，需要开启 USB 调试"
        : IsSupportedOS ? "支持 iOS 12 及以上的 iPhone、iPod 和 iPad" : "需要 iOS 12 或更高版本";
    public string SystemDescription => string.IsNullOrWhiteSpace(BuildVersion)
        ? ProductVersion
        : $"{ProductVersion} ({BuildVersion})";
    public string TotalStorageText => Formatters.FormatBytes(TotalDiskCapacity);
    public string AvailableStorageText => Formatters.FormatBytes(AvailableDiskCapacity);
    public string UsedStorageText => Formatters.FormatBytes(Math.Max(0, TotalDiskCapacity - AvailableDiskCapacity));
    public double StorageUsedRatio => TotalDiskCapacity > 0
        ? Math.Clamp((double)(TotalDiskCapacity - AvailableDiskCapacity) / TotalDiskCapacity, 0, 1)
        : 0;
    public string BatteryDescription => BatteryIsCharging ? "正在充电" : ExternalConnected ? "已连接电源" : "使用电池";
    public string BatteryHealthText => BatteryHealth > 0 ? $"{BatteryHealth:0}%" : "不可用";
    public override string ToString() => Name;
}

public sealed class DeviceApp : INotifyPropertyChanged
{
    private ImageSource? _thumbnail;

    public required string Name { get; init; }
    public required string BundleId { get; init; }
    public string Version { get; init; } = string.Empty;
    public string Build { get; init; } = string.Empty;
    public string BundlePath { get; init; } = string.Empty;
    public string IconName { get; init; } = string.Empty;
    public long Size { get; init; }
    public ImageSource? Thumbnail
    {
        get => _thumbnail;
        set
        {
            if (ReferenceEquals(_thumbnail, value)) return;
            _thumbnail = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
        }
    }
    public string Initial => string.IsNullOrWhiteSpace(Name) ? "A" : Name.Trim()[0].ToString().ToUpperInvariant();
    public string SizeText => Formatters.FormatBytes(Size);
    public string VersionText => string.IsNullOrWhiteSpace(Version) ? "版本未知" : $"版本 {Version}";
    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed class DeviceColorOption
{
    public required string Name { get; init; }
    public required string Hex { get; init; }
    public bool IsSelected { get; init; }
}

public sealed class MediaItem : INotifyPropertyChanged
{
    private ImageSource? _thumbnail;

    public required string Name { get; init; }
    public required string DevicePath { get; init; }
    public MediaKind Kind { get; init; }
    public long Size { get; init; }
    public DateTimeOffset? Modified { get; init; }
    public bool IsDirectory { get; init; }
    public ImageSource? Thumbnail
    {
        get => _thumbnail;
        set
        {
            if (ReferenceEquals(_thumbnail, value)) return;
            _thumbnail = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Thumbnail)));
        }
    }
    public string Subtitle { get; set; } = string.Empty;
    public string Extension => IsDirectory ? string.Empty : Path.GetExtension(Name).ToLowerInvariant();
    public string SizeText => IsDirectory ? "文件夹" : Formatters.FormatBytes(Size);
    public string ModifiedText => Modified?.LocalDateTime.ToString("yyyy-MM-dd HH:mm") ?? "—";
    public string Initial => IsDirectory ? "⌁" : string.IsNullOrWhiteSpace(Name) ? "·" : Name.Trim()[0].ToString().ToUpperInvariant();
    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed record TransferProgress(string FileName, long BytesTransferred, long TotalBytes, int Percent);

public sealed record SyncSummary(int Imported, int Skipped, long BytesTransferred);

public sealed record BackupResult(string Platform, string Path, long FileCount, long Bytes, DateTimeOffset CompletedAt);

public static class Formatters
{
    public static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "—";
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        var value = (double)bytes;
        var unit = 0;
        while (value >= 1024 && unit < units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return $"{value:0.#} {units[unit]}";
    }
}
