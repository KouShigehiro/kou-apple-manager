using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using iMobileDevice;
using iMobileDevice.Afc;
using iMobileDevice.iDevice;
using iMobileDevice.Lockdown;
using KouAppleManager.Models;

namespace KouAppleManager.Services;

public sealed class AppleDeviceService : IAppleDeviceService
{
    private static readonly SemaphoreSlim AfcGate = new(1, 1);
    private static readonly object NativeLoadLock = new();
    private static bool _nativeLoaded;
    private const int BufferSize = 1024 * 1024;

    private static readonly Dictionary<MediaKind, string[]> Extensions = new()
    {
        [MediaKind.Books] = [".epub", ".pdf"],
        [MediaKind.Music] = [".mp3", ".m4a", ".aac", ".wav", ".flac", ".aiff", ".alac"],
        [MediaKind.Videos] = [".mp4", ".mov", ".m4v", ".avi", ".mkv"]
    };

    public async Task<IReadOnlyList<string>> GetConnectedDeviceIdsAsync(CancellationToken cancellationToken = default)
    {
        var output = await RunToolAsync("idevice_id.exe", ["-l"], cancellationToken, 20);
        return output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(line => !line.Contains("Usage:", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public async Task<DeviceInformation> GetDeviceInfoAsync(string udid, CancellationToken cancellationToken = default)
    {
        var generalTask = RunToolAsync("ideviceinfo.exe", ["-u", udid, "-x"], cancellationToken, 90);
        var diskTask = RunOptionalToolAsync("ideviceinfo.exe", ["-u", udid, "-q", "com.apple.disk_usage", "-x"], cancellationToken, 90);
        var batteryTask = RunOptionalToolAsync("ideviceinfo.exe", ["-u", udid, "-q", "com.apple.mobile.battery", "-x"], cancellationToken, 90);
        var gasGaugeTask = RunOptionalToolAsync("idevicediagnostics.exe", ["-u", udid, "diagnostics", "GasGauge"], cancellationToken, 90);
        var registryTask = RunOptionalToolAsync("idevicediagnostics.exe", ["-u", udid, "ioregentry", "AppleSmartBattery"], cancellationToken, 90);
        await Task.WhenAll(generalTask, diskTask, batteryTask, gasGaugeTask, registryTask);

        var general = PlistParser.AsDictionary(PlistParser.Parse(await generalTask));
        var disk = PlistParser.AsDictionary(ParseOptional(await diskTask));
        var battery = PlistParser.AsDictionary(ParseOptional(await batteryTask));
        var gasGauge = ParseOptional(await gasGaugeTask);
        var registry = ParseOptional(await registryTask);
        var batteryData = PlistParser.FindDictionary(registry, "DesignCapacity", "FullChargeCapacity");
        var designCapacity = batteryData is null ? 0 : PlistParser.GetInt64(batteryData, "DesignCapacity");
        var fullCapacity = batteryData is null ? 0 : PlistParser.GetInt64(batteryData, "FullChargeCapacity");
        var cycleNode = PlistParser.FindValue(gasGauge, "CycleCount") ?? PlistParser.FindValue(registry, "CycleCount");
        var productType = PlistParser.GetString(general, "ProductType");
        var values = general.ToDictionary(p => p.Key, p => PlistParser.GetString(general, p.Key), StringComparer.Ordinal);
        var serialNumber = PlistParser.GetString(general, "SerialNumber");
        var colorFields = new[] { "DeviceColor", "DeviceEnclosureColor", "DeviceHousingColor", "DeviceBackingColor", "DeviceCoverGlassColor" }
            .ToDictionary(key => key, key => PlistParser.GetString(general, key), StringComparer.Ordinal);
        // 较旧机型可能在完整 Lockdown 字典中省略外壳字段，但单键查询仍能返回官方色值。
        var missingColors = await Task.WhenAll(colorFields.Where(p => string.IsNullOrWhiteSpace(p.Value)).Select(async p =>
            (p.Key, Value: (await RunOptionalToolAsync("ideviceinfo.exe", ["-u", udid, "-k", p.Key], cancellationToken, 15)).Trim())));
        foreach (var field in missingColors.Where(p => !string.IsNullOrWhiteSpace(p.Value)))
        {
            colorFields[field.Key] = field.Value;
            values[field.Key] = field.Value;
        }
        var deviceColor = colorFields["DeviceColor"];
        var enclosureColor = colorFields["DeviceEnclosureColor"];
        var housingColor = colorFields["DeviceHousingColor"];
        var backingColor = colorFields["DeviceBackingColor"];
        var coverGlassColor = colorFields["DeviceCoverGlassColor"];
        var color = DeviceColorCatalog.Resolve(productType, PlistParser.GetString(general, "ModelNumber"), serialNumber,
            deviceColor, enclosureColor, housingColor, backingColor, coverGlassColor);

        return new DeviceInformation
        {
            Udid = FirstNonEmpty(PlistParser.GetString(general, "UniqueDeviceID"), udid),
            Name = FirstNonEmpty(PlistParser.GetString(general, "DeviceName"), "Apple 设备"),
            ProductType = productType,
            ProductName = GetProductName(productType),
            ProductVersion = PlistParser.GetString(general, "ProductVersion"),
            BuildVersion = PlistParser.GetString(general, "BuildVersion"),
            ModelNumber = PlistParser.GetString(general, "ModelNumber"),
            SerialNumber = serialNumber,
            HardwareModel = PlistParser.GetString(general, "HardwareModel"),
            CpuArchitecture = PlistParser.GetString(general, "CPUArchitecture"),
            RegionInfo = PlistParser.GetString(general, "RegionInfo"),
            ActivationState = PlistParser.GetString(general, "ActivationState"),
            DeviceColor = deviceColor,
            DeviceEnclosureColor = enclosureColor,
            DeviceHousingColor = housingColor,
            DeviceBackingColor = backingColor,
            DeviceCoverGlassColor = coverGlassColor,
            FrontColorName = color.FrontName,
            FrontColorHex = color.FrontHex,
            ColorName = color.Name,
            ColorHex = color.Hex,
            ColorMatchSource = color.Source,
            AvailableColors = color.Options,
            TotalDiskCapacity = PlistParser.GetInt64(disk, "TotalDiskCapacity") is var total && total > 0 ? total : PlistParser.GetInt64(disk, "TotalDataCapacity"),
            AvailableDiskCapacity = PlistParser.GetInt64(disk, "AmountDataAvailable"),
            BatteryLevel = Math.Clamp((int)PlistParser.GetInt64(battery, "BatteryCurrentCapacity"), 0, 100),
            BatteryIsCharging = PlistParser.GetBoolean(battery, "BatteryIsCharging"),
            ExternalConnected = PlistParser.GetBoolean(battery, "ExternalConnected"),
            BatteryCycleCount = cycleNode is null ? 0 : (int)Convert.ToInt64(cycleNode, CultureInfo.InvariantCulture),
            BatteryHealth = designCapacity > 0 && fullCapacity > 0 ? Math.Round((double)fullCapacity / designCapacity * 100, 1) : 0,
            Values = values
        };
    }

    public async Task<IReadOnlyList<DeviceApp>> GetApplicationsAsync(string udid, CancellationToken cancellationToken = default)
    {
        var output = await RunToolAsync("ideviceinstaller.exe", ["-u", udid, "-l", "-o", "list_user", "-o", "xml"], cancellationToken, 180);
        var root = PlistParser.Parse(output);
        if (root is not IEnumerable<object?> list) throw new InvalidDataException("设备应用列表格式不受支持。");
        var applications = new List<DeviceApp>();
        foreach (var node in list)
        {
            var app = PlistParser.AsDictionary(node);
            var bundleId = PlistParser.GetString(app, "CFBundleIdentifier");
            if (string.IsNullOrWhiteSpace(bundleId)) continue;
            var name = FirstNonEmpty(
                PlistParser.GetString(app, "CFBundleDisplayName"),
                PlistParser.GetString(app, "CFBundleName"),
                bundleId);
            var iconName = PlistParser.GetString(app, "CFBundleIconName");
            if (string.IsNullOrWhiteSpace(iconName))
            {
                var iconNode = PlistParser.FindValue(app, "CFBundleIconFiles");
                if (iconNode is IEnumerable<object?> icons)
                    iconName = icons.LastOrDefault()?.ToString()?.Trim() ?? string.Empty;
            }
            if (string.IsNullOrWhiteSpace(iconName)) iconName = PlistParser.GetString(app, "CFBundleIconFile");
            var staticSize = PlistParser.GetInt64(app, "StaticDiskUsage");
            var dynamicSize = PlistParser.GetInt64(app, "DynamicDiskUsage");
            applications.Add(new DeviceApp
            {
                Name = name,
                BundleId = bundleId,
                Version = PlistParser.GetString(app, "CFBundleShortVersionString"),
                Build = PlistParser.GetString(app, "CFBundleVersion"),
                BundlePath = PlistParser.GetString(app, "Path"),
                IconName = iconName,
                Size = Math.Max(0, staticSize) + Math.Max(0, dynamicSize)
            });
        }
        return applications;
    }

    public async Task InstallApplicationAsync(string udid, string packagePath, IProgress<TransferProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(packagePath)) throw new FileNotFoundException("找不到要安装的应用包。", packagePath);
        var length = new FileInfo(packagePath).Length;
        progress?.Report(new TransferProgress(Path.GetFileName(packagePath), 0, length, 0));
        await RunToolAsync("ideviceinstaller.exe", ["-u", udid, "-i", packagePath, "-w"], cancellationToken, 900);
        progress?.Report(new TransferProgress(Path.GetFileName(packagePath), length, length, 100));
    }

    public Task UninstallApplicationAsync(string udid, string bundleId, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(bundleId)) throw new ArgumentException("应用 Bundle ID 不能为空。", nameof(bundleId));
        return RunToolAsync("ideviceinstaller.exe", ["-u", udid, "-U", bundleId, "-w"], cancellationToken, 300);
    }

    public Task<IReadOnlyList<MediaItem>> ListMediaAsync(string udid, MediaKind kind, string? path = null, CancellationToken cancellationToken = default)
    {
        return WithAfcAsync(udid, client =>
        {
            if (kind == MediaKind.Files)
            {
                var directory = NormalizeDevicePath(string.IsNullOrWhiteSpace(path) ? "/" : path);
                return (IReadOnlyList<MediaItem>)ListDirectory(client, directory, kind)
                    .OrderByDescending(i => i.IsDirectory)
                    .ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
                    .ToList();
            }

            var roots = kind switch
            {
                MediaKind.Books => new[] { "/Books", "/KouSync/Books" },
                MediaKind.Music => new[] { "/Music", "/Recordings", "/KouSync/Music" },
                MediaKind.Videos => new[] { "/Videos", "/DCIM", "/KouSync/Videos" },
                _ => throw new ArgumentOutOfRangeException(nameof(kind))
            };
            var result = new List<MediaItem>();
            var successfulRoots = 0;
            var errors = new List<Exception>();
            foreach (var root in roots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var before = result.Count;
                    ListFilesRecursive(client, root, kind, result, 0, cancellationToken);
                    successfulRoots++;
                    if (result.Count == before && !DirectoryExists(client, root)) successfulRoots--;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { errors.Add(new IOException($"无法读取 {root}：{ex.Message}", ex)); }
            }
            if (successfulRoots == 0 && errors.Count == roots.Length)
                throw new AggregateException("设备媒体目录均不可访问。", errors);
            return (IReadOnlyList<MediaItem>)result
                .GroupBy(i => i.DevicePath, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .OrderByDescending(i => i.Modified)
                .ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }, cancellationToken);
    }

    public Task ExportAsync(string udid, MediaItem item, string destinationDirectory, IProgress<TransferProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(destinationDirectory)) throw new ArgumentException("导出目录不能为空。", nameof(destinationDirectory));
        Directory.CreateDirectory(destinationDirectory);
        return WithAfcAsync(udid, client =>
        {
            ExportItem(client, item, destinationDirectory, progress, cancellationToken);
            return true;
        }, cancellationToken);
    }

    public Task ImportAsync(string udid, IEnumerable<string> localFiles, MediaKind kind, string? destinationPath = null, IProgress<TransferProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        var files = localFiles?.Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            ?? throw new ArgumentNullException(nameof(localFiles));
        if (files.Count == 0) return Task.CompletedTask;
        foreach (var file in files)
        {
            if (!File.Exists(file)) throw new FileNotFoundException("找不到要导入的文件。", file);
            ValidateMediaExtension(kind, file);
        }
        var destination = NormalizeDevicePath(string.IsNullOrWhiteSpace(destinationPath) ? $"/KouSync/{kind}" : destinationPath);
        return WithAfcAsync(udid, client =>
        {
            EnsureDirectory(client, destination);
            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var remotePath = CombineDevicePath(destination, Path.GetFileName(file));
                UploadFile(client, file, remotePath, progress, cancellationToken);
            }
            return true;
        }, cancellationToken);
    }

    public Task DeleteAsync(string udid, MediaItem item, CancellationToken cancellationToken = default)
    {
        var path = NormalizeDevicePath(item.DevicePath);
        if (path == "/") throw new InvalidOperationException("不能删除 AFC 根目录。");
        return WithAfcAsync(udid, client =>
        {
            var error = item.IsDirectory
                ? Afc.afc_remove_path_and_contents(client, path)
                : Afc.afc_remove_path(client, path);
            EnsureAfcSuccess(error, $"删除 {path}");
            return true;
        }, cancellationToken);
    }

    public Task CreateDirectoryAsync(string udid, string path, CancellationToken cancellationToken = default)
    {
        var normalized = NormalizeDevicePath(path);
        if (normalized == "/") return Task.CompletedTask;
        return WithAfcAsync(udid, client =>
        {
            EnsureDirectory(client, normalized);
            return true;
        }, cancellationToken);
    }

    public Task<SyncSummary> SyncFolderAsync(string udid, string localDirectory, MediaKind kind, IProgress<TransferProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (!Directory.Exists(localDirectory)) throw new DirectoryNotFoundException("找不到要同步的本地文件夹。");
        if (kind is MediaKind.Applications or MediaKind.Files) throw new NotSupportedException("文件夹同步用于图书、音乐或视频；文件页可直接导入。");
        var allowed = Extensions[kind];
        var files = Directory.EnumerateFiles(localDirectory, "*", SearchOption.AllDirectories)
            .Where(f => allowed.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return WithAfcAsync(udid, client =>
        {
            var imported = 0;
            var skipped = 0;
            long transferred = 0;
            var root = $"/KouSync/{kind}";
            EnsureDirectory(client, root);
            foreach (var file in files)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var relative = Path.GetRelativePath(localDirectory, file);
                var relativeDirectory = Path.GetDirectoryName(relative);
                var remoteDirectory = string.IsNullOrWhiteSpace(relativeDirectory)
                    ? root
                    : CombineDevicePath(root, relativeDirectory.Replace('\\', '/'));
                EnsureDirectory(client, remoteDirectory);
                var remotePath = CombineDevicePath(remoteDirectory, Path.GetFileName(file));
                var length = new FileInfo(file).Length;
                if (TryGetInfo(client, remotePath, out var info) && !info.IsDirectory && info.Size == length)
                {
                    skipped++;
                    continue;
                }
                UploadFile(client, file, remotePath, progress, cancellationToken);
                imported++;
                transferred += length;
            }
            return new SyncSummary(imported, skipped, transferred);
        }, cancellationToken);
    }

    public async Task<string> CacheMediaAsync(string udid, MediaItem item, CancellationToken cancellationToken = default)
    {
        if (item.IsDirectory) throw new NotSupportedException("文件夹不能直接缓存为预览文件。");
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(item.DevicePath)));
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KouAppleManager", "Cache", "Media", hash);
        Directory.CreateDirectory(directory);
        var localPath = Path.Combine(directory, item.Name);
        if (File.Exists(localPath) && (item.Size <= 0 || new FileInfo(localPath).Length == item.Size)) return localPath;
        await ExportAsync(udid, item, directory, null, cancellationToken);
        return localPath;
    }

    public async Task<string> CaptureScreenshotAsync(string udid, string destinationDirectory, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(destinationDirectory);
        var path = Path.Combine(destinationDirectory, $"iPad-{DateTime.Now:yyyyMMdd-HHmmss}.png");
        await RunToolAsync("idevicescreenshot.exe", ["-u", udid, path], cancellationToken, 90);
        if (!File.Exists(path)) throw new IOException("设备截图服务未生成图片。请确认已挂载开发者磁盘映像。 ");
        return path;
    }

    public Task RestartAsync(string udid, CancellationToken cancellationToken = default) =>
        RunToolAsync("idevicediagnostics.exe", ["-u", udid, "restart"], cancellationToken, 30);

    public Task ShutdownAsync(string udid, CancellationToken cancellationToken = default) =>
        RunToolAsync("idevicediagnostics.exe", ["-u", udid, "shutdown"], cancellationToken, 30);

    public async Task<BackupResult> BackupAsync(string udid, string destinationRoot, IProgress<TransferProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(destinationRoot)) throw new ArgumentException("备份位置不能为空。", nameof(destinationRoot));
        var backupRoot = Path.Combine(destinationRoot, "Apple");
        Directory.CreateDirectory(backupRoot);
        progress?.Report(new TransferProgress("正在通过 Apple 设备备份服务创建备份，请保持设备解锁和连接", 0, 0, 0));
        await RunStreamingToolAsync("idevicebackup2.exe", ["-u", udid, "backup", backupRoot], progress, cancellationToken);
        var backupPath = Path.Combine(backupRoot, udid);
        if (!File.Exists(Path.Combine(backupPath, "Manifest.db")))
            throw new IOException("Apple 备份进程已结束，但未找到完整的 Manifest.db。");
        var files = Directory.EnumerateFiles(backupPath, "*", SearchOption.AllDirectories).Select(f => new FileInfo(f)).ToList();
        var result = new BackupResult("Apple", backupPath, files.Count, files.Sum(f => f.Length), DateTimeOffset.Now);
        progress?.Report(new TransferProgress($"Apple 备份完成 · {result.FileCount} 个文件", result.Bytes, result.Bytes, 100));
        return result;
    }

    private static iMobileDevice.Afc.IAfcApi Afc => LibiMobileDevice.Instance.Afc;

    private static async Task<T> WithAfcAsync<T>(string udid, Func<AfcClientHandle, T> action, CancellationToken cancellationToken)
    {
        await AfcGate.WaitAsync(cancellationToken);
        try
        {
            return await Task.Run(() =>
            {
                EnsureNativeLibrariesLoaded();
                var idevice = LibiMobileDevice.Instance.iDevice;
                var lockdown = LibiMobileDevice.Instance.Lockdown;
                idevice.idevice_new(out var device, udid).ThrowOnError();
                using (device)
                {
                    lockdown.lockdownd_client_new_with_handshake(device, out var lockdownClient, "KouAppleManager").ThrowOnError();
                    using (lockdownClient)
                    {
                        lockdown.lockdownd_start_service(lockdownClient, "com.apple.afc", out var service).ThrowOnError();
                        using (service)
                        {
                            Afc.afc_client_new(device, service, out var client).ThrowOnError();
                            using (client) return action(client);
                        }
                    }
                }
            }, cancellationToken);
        }
        finally { AfcGate.Release(); }
    }

    private static void EnsureNativeLibrariesLoaded()
    {
        lock (NativeLoadLock)
        {
            if (_nativeLoaded) return;
            NativeLibraries.Load();
            _nativeLoaded = true;
        }
    }

    private static List<MediaItem> ListDirectory(AfcClientHandle client, string path, MediaKind kind)
    {
        var names = ReadDirectory(client, path);
        var items = new List<MediaItem>();
        foreach (var name in names)
        {
            if (name is "." or ".." || string.IsNullOrWhiteSpace(name)) continue;
            var childPath = CombineDevicePath(path, name);
            if (!TryGetInfo(client, childPath, out var info)) continue;
            items.Add(new MediaItem
            {
                Name = name,
                DevicePath = childPath,
                Kind = kind,
                Size = info.Size,
                Modified = info.Modified,
                IsDirectory = info.IsDirectory,
                Subtitle = path
            });
        }
        return items;
    }

    private static void ListFilesRecursive(AfcClientHandle client, string path, MediaKind kind, List<MediaItem> result, int depth, CancellationToken cancellationToken)
    {
        if (depth > 5) return;
        foreach (var item in ListDirectory(client, path, kind))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item.IsDirectory)
            {
                if (item.Name is "iTunes_Control" or "PhotoData" or "Photos" && kind != MediaKind.Files) continue;
                ListFilesRecursive(client, item.DevicePath, kind, result, depth + 1, cancellationToken);
            }
            else if (IsSupportedMedia(kind, item.Name))
            {
                item.Subtitle = path;
                result.Add(item);
            }
        }
    }

    private static ReadOnlyCollection<string> ReadDirectory(AfcClientHandle client, string path)
    {
        EnsureAfcSuccess(Afc.afc_read_directory(client, path, out var names), $"读取目录 {path}");
        return names;
    }

    private static bool TryGetInfo(AfcClientHandle client, string path, out AfcEntryInfo info)
    {
        var error = Afc.afc_get_file_info(client, path, out var values);
        if (error != 0 || values is null)
        {
            info = default;
            return false;
        }
        var dictionary = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i + 1 < values.Count; i += 2) dictionary[values[i]] = values[i + 1];
        dictionary.TryGetValue("st_ifmt", out var format);
        var size = dictionary.TryGetValue("st_size", out var sizeText) && long.TryParse(sizeText, out var parsedSize) ? parsedSize : 0;
        DateTimeOffset? modified = null;
        if (dictionary.TryGetValue("st_mtime", out var modifiedText) && long.TryParse(modifiedText, out var nanoseconds) && nanoseconds > 0)
        {
            try { modified = DateTimeOffset.FromUnixTimeMilliseconds(nanoseconds / 1_000_000); }
            catch (ArgumentOutOfRangeException) { }
        }
        info = new AfcEntryInfo(size, string.Equals(format, "S_IFDIR", StringComparison.OrdinalIgnoreCase), modified);
        return true;
    }

    private static bool DirectoryExists(AfcClientHandle client, string path) => TryGetInfo(client, path, out var info) && info.IsDirectory;

    private static void EnsureDirectory(AfcClientHandle client, string path)
    {
        path = NormalizeDevicePath(path);
        if (path == "/" || DirectoryExists(client, path)) return;
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var current = string.Empty;
        foreach (var segment in segments)
        {
            current += "/" + segment;
            if (DirectoryExists(client, current)) continue;
            EnsureAfcSuccess(Afc.afc_make_directory(client, current), $"创建目录 {current}");
        }
    }

    private static void UploadFile(AfcClientHandle client, string localPath, string remotePath, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
    {
        var total = new FileInfo(localPath).Length;
        using var input = new FileStream(localPath, System.IO.FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, FileOptions.SequentialScan);
        ulong handle = 0;
        EnsureAfcSuccess(Afc.afc_file_open(client, remotePath, (AfcFileMode)3, ref handle), $"打开设备文件 {remotePath}");
        try
        {
            var buffer = new byte[BufferSize];
            long transferred = 0;
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                uint written = 0;
                EnsureAfcSuccess(Afc.afc_file_write(client, handle, buffer, (uint)read, ref written), $"写入 {remotePath}");
                if (written != read) throw new IOException($"设备文件写入不完整：{remotePath}");
                transferred += written;
                progress?.Report(new TransferProgress(Path.GetFileName(localPath), transferred, total, Percent(transferred, total)));
            }
        }
        finally { Afc.afc_file_close(client, handle); }
        progress?.Report(new TransferProgress(Path.GetFileName(localPath), total, total, 100));
    }

    private static void DownloadFile(AfcClientHandle client, string remotePath, string localPath, long total, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
    {
        using var output = new FileStream(localPath, System.IO.FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, FileOptions.SequentialScan);
        ulong handle = 0;
        EnsureAfcSuccess(Afc.afc_file_open(client, remotePath, (AfcFileMode)1, ref handle), $"打开设备文件 {remotePath}");
        try
        {
            var buffer = new byte[BufferSize];
            long transferred = 0;
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                uint read = 0;
                EnsureAfcSuccess(Afc.afc_file_read(client, handle, buffer, (uint)buffer.Length, ref read), $"读取 {remotePath}");
                if (read == 0) break;
                output.Write(buffer, 0, (int)read);
                transferred += read;
                progress?.Report(new TransferProgress(Path.GetFileName(localPath), transferred, total, Percent(transferred, total)));
            }
        }
        finally { Afc.afc_file_close(client, handle); }
        progress?.Report(new TransferProgress(Path.GetFileName(localPath), total, total, 100));
    }

    private static void ExportItem(AfcClientHandle client, MediaItem item, string destinationDirectory, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
    {
        var destination = Path.Combine(destinationDirectory, item.Name);
        if (item.IsDirectory)
        {
            Directory.CreateDirectory(destination);
            foreach (var child in ListDirectory(client, item.DevicePath, item.Kind))
                ExportItem(client, child, destination, progress, cancellationToken);
        }
        else DownloadFile(client, item.DevicePath, destination, item.Size, progress, cancellationToken);
    }

    private static string NormalizeDevicePath(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return "/";
        path = path.Replace('\\', '/').Trim();
        if (!path.StartsWith('/')) path = "/" + path;
        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(s => s == "..")) throw new InvalidOperationException("设备路径不能包含上级目录跳转。");
        var normalized = "/" + string.Join('/', segments.Where(s => s != "."));
        return normalized.Length > 1 ? normalized.TrimEnd('/') : normalized;
    }

    private static string CombineDevicePath(string left, string right) => NormalizeDevicePath(left.TrimEnd('/') + "/" + right.Trim('/'));
    private static bool IsSupportedMedia(MediaKind kind, string path) => Extensions.TryGetValue(kind, out var allowed) && allowed.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
    private static void ValidateMediaExtension(MediaKind kind, string path)
    {
        if (kind != MediaKind.Files && !IsSupportedMedia(kind, path))
            throw new NotSupportedException($"{Path.GetFileName(path)} 不是受支持的 {kind} 文件。");
    }
    private static int Percent(long value, long total) => total > 0 ? Math.Clamp((int)(value * 100 / total), 0, 100) : 0;
    private static void EnsureAfcSuccess(AfcError error, string operation)
    {
        if (error != 0) throw new IOException($"{operation}失败：{error}");
    }
    private static string FirstNonEmpty(params string[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? string.Empty;

    private static string GetProductName(string productType) => productType switch
    {
        "iPad14,3" => "11 英寸 iPad Pro（第 4 代）",
        "iPad14,4" => "11 英寸 iPad Pro（第 4 代，蜂窝网络）",
        "iPad14,5" or "iPad14,6" => "12.9 英寸 iPad Pro（第 6 代）",
        "iPad13,4" or "iPad13,5" or "iPad13,6" or "iPad13,7" => "11 英寸 iPad Pro（第 3 代）",
        "iPad13,8" or "iPad13,9" or "iPad13,10" or "iPad13,11" => "12.9 英寸 iPad Pro（第 5 代）",
        "iPad16,3" or "iPad16,4" => "11 英寸 iPad Pro（M4）",
        "iPad16,5" or "iPad16,6" => "13 英寸 iPad Pro（M4）",
        _ when productType.StartsWith("iPhone", StringComparison.OrdinalIgnoreCase) => $"iPhone（{productType}）",
        _ when productType.StartsWith("iPod", StringComparison.OrdinalIgnoreCase) => $"iPod touch（{productType}）",
        _ when productType.StartsWith("iPad", StringComparison.OrdinalIgnoreCase) => $"iPad（{productType}）",
        _ => productType
    };

    private static object? ParseOptional(string xml) => string.IsNullOrWhiteSpace(xml) ? null : PlistParser.Parse(xml);

    private static async Task<string> RunOptionalToolAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken, int timeoutSeconds)
    {
        try { return await RunToolAsync(fileName, arguments, cancellationToken, timeoutSeconds); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or TimeoutException) { return string.Empty; }
    }

    private static string ResolveTool(string fileName)
    {
        var runtimePath = Path.Combine(AppContext.BaseDirectory, "runtimes", "win-x64", "native", fileName);
        if (File.Exists(runtimePath)) return runtimePath;
        var localPath = Path.Combine(AppContext.BaseDirectory, fileName);
        if (File.Exists(localPath)) return localPath;
        throw new FileNotFoundException($"缺少 Apple 设备通信组件 {fileName}。请重新安装设备管理。", localPath);
    }

    private static async Task RunStreamingToolAsync(string fileName, IReadOnlyList<string> arguments, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
    {
        var tool = ResolveTool(fileName);
        var startInfo = new ProcessStartInfo
        {
            FileName = tool,
            WorkingDirectory = Path.GetDirectoryName(tool)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        if (!process.Start()) throw new InvalidOperationException($"无法启动 {fileName}。");
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        var outputTask = Task.Run(async () =>
        {
            while (await process.StandardOutput.ReadLineAsync(cancellationToken) is { } line)
            {
                var text = line.Trim();
                if (text.Length == 0) continue;
                var match = System.Text.RegularExpressions.Regex.Match(text, @"(\d{1,3})(?:\.\d+)?\s*%");
                var percent = match.Success && int.TryParse(match.Groups[1].Value, out var parsed) ? Math.Clamp(parsed, 0, 99) : 0;
                progress?.Report(new TransferProgress(text, 0, 0, percent));
            }
        }, cancellationToken);
        try { await process.WaitForExitAsync(cancellationToken); }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(true); } catch { }
            throw;
        }
        await outputTask;
        var error = await errorTask;
        if (process.ExitCode != 0)
            throw new InvalidOperationException($"Apple 备份失败：{error.Trim()}");
    }

    private static async Task<string> RunToolAsync(string fileName, IReadOnlyList<string> arguments, CancellationToken cancellationToken, int timeoutSeconds)
    {
        var tool = ResolveTool(fileName);
        var startInfo = new ProcessStartInfo
        {
            FileName = tool,
            WorkingDirectory = Path.GetDirectoryName(tool)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
        using var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        if (!process.Start()) throw new InvalidOperationException($"无法启动 {fileName}。");
        var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(true); } catch { }
            if (cancellationToken.IsCancellationRequested) throw;
            throw new TimeoutException($"{fileName} 执行超时。请检查设备连接和解锁状态。");
        }
        var output = await outputTask;
        var error = await errorTask;
        if (process.ExitCode != 0)
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? $"{fileName} 执行失败（退出代码 {process.ExitCode}）。{output}" : error.Trim());
        if (!string.IsNullOrWhiteSpace(error) && string.IsNullOrWhiteSpace(output))
            throw new InvalidOperationException(error.Trim());
        return output;
    }

    private readonly record struct AfcEntryInfo(long Size, bool IsDirectory, DateTimeOffset? Modified);
}
