using KouAppleManager.Models;

namespace KouAppleManager.Services;

public interface IAndroidDeviceService
{
    Task<IReadOnlyList<string>> GetConnectedDeviceIdsAsync(CancellationToken cancellationToken = default);
    Task<DeviceInformation> GetDeviceInfoAsync(string serial, CancellationToken cancellationToken = default);
    Task<BackupResult> BackupAsync(string serial, string destinationRoot, IProgress<TransferProgress>? progress = null, CancellationToken cancellationToken = default);
    Task<string> CaptureScreenshotAsync(string serial, string destinationDirectory, CancellationToken cancellationToken = default);
    Task RestartAsync(string serial, CancellationToken cancellationToken = default);
}
