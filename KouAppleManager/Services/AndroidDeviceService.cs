using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using KouAppleManager.Models;

namespace KouAppleManager.Services;

public sealed class AndroidDeviceService : IAndroidDeviceService
{
    public async Task<IReadOnlyList<string>> GetConnectedDeviceIdsAsync(CancellationToken cancellationToken = default)
    {
        var output = await RunAdbAsync(null, ["devices", "-l"], cancellationToken, 30);
        var ids = ParseDeviceIds(output);
        if (ids.Count > 0) return ids;
        if (ContainsDeviceState(output, "unauthorized"))
            throw new UnauthorizedAccessException("Android 设备已连接，请在设备上允许此电脑的 USB 调试授权。");
        if (ContainsDeviceState(output, "offline"))
            throw new InvalidOperationException("Android 设备处于离线状态，请重新插拔数据线并确认 USB 调试授权。");
        return ids;
    }

    public async Task<DeviceInformation> GetDeviceInfoAsync(string serial, CancellationToken cancellationToken = default)
    {
        var propertiesTask = RunAdbAsync(serial, ["shell", "getprop"], cancellationToken, 60);
        var batteryTask = RunAdbAsync(serial, ["shell", "dumpsys", "battery"], cancellationToken, 60);
        var storageTask = RunAdbAsync(serial, ["shell", "df", "-k", "/data"], cancellationToken, 60);
        await Task.WhenAll(propertiesTask, batteryTask, storageTask);
        var properties = ParseProperties(await propertiesTask);
        var battery = ParseBattery(await batteryTask);
        var storage = ParseDataPartition(await storageTask);
        var brand = GetProperty(properties, "ro.product.brand");
        var manufacturer = GetProperty(properties, "ro.product.manufacturer");
        var model = FirstNonEmpty(GetProperty(properties, "ro.product.model"), "Android 设备");
        var displayName = model.StartsWith(brand, StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(brand)
            ? model
            : $"{brand} {model}";

        return new DeviceInformation
        {
            Platform = DevicePlatform.Android,
            Udid = serial,
            SerialNumber = serial,
            Name = displayName,
            ProductName = model,
            ProductType = string.IsNullOrWhiteSpace(manufacturer) ? $"Android {brand}" : $"Android {manufacturer}",
            ProductVersion = GetProperty(properties, "ro.build.version.release"),
            BuildVersion = FirstNonEmpty(GetProperty(properties, "ro.build.display.id"), GetProperty(properties, "ro.build.version.incremental")),
            ModelNumber = model,
            HardwareModel = GetProperty(properties, "ro.product.device"),
            CpuArchitecture = GetProperty(properties, "ro.product.cpu.abi"),
            RegionInfo = GetProperty(properties, "ro.product.locale"),
            ActivationState = "ADB 已授权",
            ColorMatchSource = "Android 不提供统一的设备颜色读取接口",
            TotalDiskCapacity = storage.Total,
            AvailableDiskCapacity = storage.Available,
            BatteryLevel = battery.Level,
            BatteryIsCharging = battery.Charging,
            ExternalConnected = battery.ExternalConnected,
            Values = properties.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal)
        };
    }

    public async Task<BackupResult> BackupAsync(string serial, string destinationRoot, IProgress<TransferProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(destinationRoot)) throw new ArgumentException("备份位置不能为空。", nameof(destinationRoot));
        var device = await GetDeviceInfoAsync(serial, cancellationToken);
        var folderName = SafeName($"{device.ProductName}-{serial}");
        var backupDirectory = Path.Combine(destinationRoot, "Android", folderName, DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture));
        var sharedStorage = Path.Combine(backupDirectory, "SharedStorage");
        Directory.CreateDirectory(sharedStorage);
        await File.WriteAllTextAsync(Path.Combine(backupDirectory, "device.json"), JsonSerializer.Serialize(new
        {
            Platform = "Android",
            Serial = serial,
            device.Name,
            device.ProductName,
            device.ProductType,
            device.ProductVersion,
            device.BuildVersion,
            device.HardwareModel,
            device.CpuArchitecture,
            BackupScope = "Shared storage (/sdcard): photos, videos, music, documents, downloads and other user-accessible files",
            Excluded = "Private app data, SMS, call history, system settings and protected partitions"
        }, new JsonSerializerOptions { WriteIndented = true }), cancellationToken);

        progress?.Report(new TransferProgress("正在备份 Android 共享存储（照片、视频、音乐、文档、下载）", 0, 0, 0));
        await RunAdbStreamingAsync(serial, ["pull", "-a", "/sdcard/.", sharedStorage], progress, cancellationToken);
        var files = Directory.EnumerateFiles(sharedStorage, "*", SearchOption.AllDirectories).Select(f => new FileInfo(f)).ToList();
        var result = new BackupResult("Android", backupDirectory, files.Count, files.Sum(f => f.Length), DateTimeOffset.Now);
        await File.WriteAllTextAsync(Path.Combine(backupDirectory, "backup.json"), JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }), cancellationToken);
        progress?.Report(new TransferProgress($"Android 备份完成 · {result.FileCount} 个文件", result.Bytes, result.Bytes, 100));
        return result;
    }

    public async Task<string> CaptureScreenshotAsync(string serial, string destinationDirectory, CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(destinationDirectory);
        var path = Path.Combine(destinationDirectory, $"Android-{DateTime.Now:yyyyMMdd-HHmmss}.png");
        using var process = StartAdb(serial, ["exec-out", "screencap", "-p"], true);
        await using (var output = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1024 * 1024, true))
            await process.StandardOutput.BaseStream.CopyToAsync(output, cancellationToken);
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        try { await process.WaitForExitAsync(cancellationToken); }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(true); } catch { }
            throw;
        }
        var error = await errorTask;
        if (process.ExitCode != 0) throw new InvalidOperationException($"Android 截图失败：{error}");
        return path;
    }

    public async Task RestartAsync(string serial, CancellationToken cancellationToken = default) =>
        await RunAdbAsync(serial, ["reboot"], cancellationToken, 30);

    public static IReadOnlyList<string> ParseDeviceIds(string output)
    {
        var result = new List<string>();
        foreach (var line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (line.StartsWith("List of devices", StringComparison.OrdinalIgnoreCase) || line.StartsWith("*") || line.StartsWith("adb ", StringComparison.OrdinalIgnoreCase)) continue;
            var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2 && parts[1].Equals("device", StringComparison.OrdinalIgnoreCase)) result.Add(parts[0]);
        }
        return result.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static IReadOnlyDictionary<string, string> ParseProperties(string output)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var match = new Regex(@"^\[([^\]]+)\]:\s*\[(.*)\]$", RegexOptions.Compiled);
        foreach (var line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var property = match.Match(line);
            if (property.Success) result[property.Groups[1].Value] = property.Groups[2].Value;
        }
        return result;
    }

    public static (int Level, bool Charging, bool ExternalConnected) ParseBattery(string output)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var separator = line.IndexOf(':');
            if (separator > 0) values[line[..separator].Trim()] = line[(separator + 1)..].Trim();
        }
        var level = GetInt(values, "level");
        var scale = Math.Max(1, GetInt(values, "scale", 100));
        var status = GetInt(values, "status");
        var plugged = GetInt(values, "plugged");
        return (Math.Clamp((int)Math.Round(level * 100d / scale), 0, 100), status is 2 or 5, plugged > 0);
    }

    public static (long Total, long Available) ParseDataPartition(string output)
    {
        var line = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .LastOrDefault(l => l.Contains("/data", StringComparison.OrdinalIgnoreCase) && !l.StartsWith("Filesystem", StringComparison.OrdinalIgnoreCase));
        if (line is null) throw new InvalidDataException("ADB 未返回 /data 分区容量。");
        var parts = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 4) throw new InvalidDataException("ADB 返回的存储格式不受支持。");
        return (ParseSize(parts[1]), ParseSize(parts[3]));
    }

    private static long ParseSize(string value)
    {
        var match = Regex.Match(value.Trim(), @"^([\d.,]+)\s*([KMGTPE]?)(?:B)?$", RegexOptions.IgnoreCase);
        if (!match.Success) return 0;
        var number = double.Parse(match.Groups[1].Value.Replace(",", string.Empty), CultureInfo.InvariantCulture);
        var power = match.Groups[2].Value.ToUpperInvariant() switch
        {
            "K" => 1,
            "M" => 2,
            "G" => 3,
            "T" => 4,
            "P" => 5,
            "E" => 6,
            _ => 0
        };
        var multiplier = Math.Pow(1024, match.Groups[2].Success && match.Groups[2].Length > 0 ? power : 1);
        return (long)Math.Round(number * multiplier);
    }

    private static bool ContainsDeviceState(string output, string state) => output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
        .Any(line => line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Skip(1).FirstOrDefault()?.Equals(state, StringComparison.OrdinalIgnoreCase) == true);

    private static string GetProperty(IReadOnlyDictionary<string, string> properties, string key) => properties.TryGetValue(key, out var value) ? value : string.Empty;
    private static string FirstNonEmpty(params string[] values) => values.FirstOrDefault(v => !string.IsNullOrWhiteSpace(v)) ?? string.Empty;
    private static int GetInt(IReadOnlyDictionary<string, string> values, string key, int fallback = 0) => values.TryGetValue(key, out var value) && int.TryParse(value, out var parsed) ? parsed : fallback;

    private static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var result = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(result) ? "Android" : result;
    }

    private static string ResolveAdb()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Native", "Android", "adb.exe");
        if (File.Exists(path)) return path;
        throw new FileNotFoundException("缺少 Google ADB 通信组件，请重新安装设备管理。", path);
    }

    private static Process StartAdb(string? serial, IReadOnlyList<string> arguments, bool binaryOutput = false)
    {
        var executable = ResolveAdb();
        var startInfo = new ProcessStartInfo
        {
            FileName = executable,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = binaryOutput ? null : Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        if (!string.IsNullOrWhiteSpace(serial))
        {
            startInfo.ArgumentList.Add("-s");
            startInfo.ArgumentList.Add(serial);
        }
        foreach (var argument in arguments) startInfo.ArgumentList.Add(argument);
        var process = new Process { StartInfo = startInfo, EnableRaisingEvents = true };
        if (!process.Start()) throw new InvalidOperationException("无法启动 ADB。");
        return process;
    }

    private static async Task<string> RunAdbAsync(string? serial, IReadOnlyList<string> arguments, CancellationToken cancellationToken, int timeoutSeconds)
    {
        using var process = StartAdb(serial, arguments);
        var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(timeoutSeconds));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch (OperationCanceledException)
        {
            try { if (!process.HasExited) process.Kill(true); } catch { }
            if (cancellationToken.IsCancellationRequested) throw;
            throw new TimeoutException("ADB 执行超时，请检查设备连接和 USB 调试授权。");
        }
        var output = await outputTask;
        var error = await errorTask;
        if (process.ExitCode != 0) throw new InvalidOperationException(string.IsNullOrWhiteSpace(error) ? output : error.Trim());
        return output;
    }

    private static async Task RunAdbStreamingAsync(string serial, IReadOnlyList<string> arguments, IProgress<TransferProgress>? progress, CancellationToken cancellationToken)
    {
        using var process = StartAdb(serial, arguments);
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        var outputTask = Task.Run(async () =>
        {
            while (await process.StandardOutput.ReadLineAsync(cancellationToken) is { } line)
            {
                var text = line.Trim();
                if (text.Length > 0) progress?.Report(new TransferProgress(text, 0, 0, 0));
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
        if (process.ExitCode != 0) throw new InvalidOperationException($"Android 备份失败：{error.Trim()}");
    }
}
