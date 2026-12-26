using KouAppleManager.Models;

namespace KouAppleManager.Services;

public interface IAppleDeviceService
{
    Task<IReadOnlyList<string>> GetConnectedDeviceIdsAsync(CancellationToken cancellationToken = default);
    Task<DeviceInformation> GetDeviceInfoAsync(string udid, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<DeviceApp>> GetApplicationsAsync(string udid, CancellationToken cancellationToken = default);
    Task InstallApplicationAsync(string udid, string packagePath, IProgress<TransferProgress>? progress = null, CancellationToken cancellationToken = default);
    Task UninstallApplicationAsync(string udid, string bundleId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<MediaItem>> ListMediaAsync(string udid, MediaKind kind, string? path = null, CancellationToken cancellationToken = default);
    Task ExportAsync(string udid, MediaItem item, string destinationDirectory, IProgress<TransferProgress>? progress = null, CancellationToken cancellationToken = default);
    Task ImportAsync(string udid, IEnumerable<string> localFiles, MediaKind kind, string? destinationPath = null, IProgress<TransferProgress>? progress = null, CancellationToken cancellationToken = default);
    Task DeleteAsync(string udid, MediaItem item, CancellationToken cancellationToken = default);
    Task CreateDirectoryAsync(string udid, string path, CancellationToken cancellationToken = default);
    Task<SyncSummary> SyncFolderAsync(string udid, string localDirectory, MediaKind kind, IProgress<TransferProgress>? progress = null, CancellationToken cancellationToken = default);
    Task<string> CacheMediaAsync(string udid, MediaItem item, CancellationToken cancellationToken = default);
    Task<string> CaptureScreenshotAsync(string udid, string destinationDirectory, CancellationToken cancellationToken = default);
    Task RestartAsync(string udid, CancellationToken cancellationToken = default);
    Task ShutdownAsync(string udid, CancellationToken cancellationToken = default);
    Task<BackupResult> BackupAsync(string udid, string destinationRoot, IProgress<TransferProgress>? progress = null, CancellationToken cancellationToken = default);
}
