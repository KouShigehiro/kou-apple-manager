using KouAppleManager.Models;
using KouAppleManager.Services;
using KouAppleManager.ViewModels;

namespace KouAppleManager.Tests;

[TestClass]
public sealed class MultiDeviceTests
{
    [TestMethod]
    public async Task TwoPlatforms_AreListedAndCanSwitchWithoutLosingEitherDevice()
    {
        using var viewModel = new MainViewModel(new FakeAppleService(), new FakeAndroidService(), new ThumbnailService());
        await viewModel.StartAsync();
        await WaitUntilAsync(() => viewModel.ConnectedDevices.Count == 2 && !viewModel.IsBusy);

        Assert.AreEqual(2, viewModel.ConnectedDeviceCount);
        Assert.IsTrue(viewModel.ConnectedDevices.Any(d => d.ConnectionKey == "Apple:apple-1"));
        Assert.IsTrue(viewModel.ConnectedDevices.Any(d => d.ConnectionKey == "Android:android-1"));
        Assert.AreEqual("iPad4,9", viewModel.ConnectedDevices.Single(d => d.IsApple).ProductType);
        StringAssert.Contains(viewModel.ConnectedDevices.Single(d => d.IsApple).OfficialImageSource, "mini3");

        viewModel.SelectedDevice = viewModel.ConnectedDevices.Single(d => d.IsAndroid);
        await WaitUntilAsync(() => viewModel.IsAndroidDevice && !viewModel.IsBusy);
        Assert.AreEqual("PYR110", viewModel.Device?.ProductName);
        Assert.AreEqual("Android 共享存储备份", viewModel.BackupScopeTitle);
        Assert.IsTrue(viewModel.Navigation.Where(n => n.Kind is not null).All(n => !n.IsEnabled));

        viewModel.SelectedNavigation = viewModel.Navigation.Single(n => n.IsBackup);
        Assert.IsTrue(viewModel.IsBackupPage);
        viewModel.SelectedDevice = viewModel.ConnectedDevices.Single(d => d.IsApple);
        await WaitUntilAsync(() => viewModel.IsAppleDevice && !viewModel.IsBusy);
        Assert.HasCount(2, viewModel.ConnectedDevices);
        Assert.IsTrue(viewModel.IsBackupPage);
        Assert.AreEqual("Apple 原生设备备份", viewModel.BackupScopeTitle);
    }

    [TestMethod]
    public async Task CachedPages_SecondVisitDoesNotReadDeviceAgain()
    {
        var apple = new FakeAppleService();
        using var viewModel = new MainViewModel(apple, new FakeAndroidService(), new ThumbnailService());
        await viewModel.StartAsync();
        await WaitUntilAsync(() => viewModel.ConnectedDevices.Count == 2 && !viewModel.IsBusy);

        viewModel.SelectedNavigation = viewModel.Navigation.Single(n => n.Kind == MediaKind.Applications);
        await WaitUntilAsync(() => viewModel.Applications.Count == 1 && !viewModel.IsBusy);
        Assert.AreEqual(1, apple.ApplicationReads);
        viewModel.SelectedNavigation = viewModel.Navigation.Single(n => n.IsBackup);
        viewModel.SelectedNavigation = viewModel.Navigation.Single(n => n.Kind == MediaKind.Applications);
        await WaitUntilAsync(() => viewModel.Applications.Count == 1 && !viewModel.IsBusy);
        Assert.AreEqual(1, apple.ApplicationReads, "30 秒内返回应用页不应重复读取设备。");
        StringAssert.Contains(viewModel.PageSubtitle, "缓存");

        viewModel.SelectedNavigation = viewModel.Navigation.Single(n => n.Kind == MediaKind.Music);
        await WaitUntilAsync(() => viewModel.MediaItems.Count == 1 && !viewModel.IsBusy);
        Assert.AreEqual(1, apple.MediaReads);
        viewModel.SelectedNavigation = viewModel.Navigation.Single(n => n.IsBackup);
        viewModel.SelectedNavigation = viewModel.Navigation.Single(n => n.Kind == MediaKind.Music);
        await WaitUntilAsync(() => viewModel.MediaItems.Count == 1 && !viewModel.IsBusy);
        Assert.AreEqual(1, apple.MediaReads, "30 秒内返回音乐页不应重复读取设备。");
        Assert.AreEqual(MediaKind.Music, viewModel.MediaItems[0].Kind);
    }

    [TestMethod]
    public async Task RapidNavigation_CancelsOnlyOldPageReadAndDoesNotShowStaleContent()
    {
        var apple = new FakeAppleService { ApplicationDelay = TimeSpan.FromMilliseconds(350) };
        using var viewModel = new MainViewModel(apple, new FakeAndroidService(), new ThumbnailService());
        await viewModel.StartAsync();
        await WaitUntilAsync(() => viewModel.ConnectedDevices.Count == 2 && !viewModel.IsBusy);

        viewModel.SelectedNavigation = viewModel.Navigation.Single(n => n.Kind == MediaKind.Applications);
        await WaitUntilAsync(() => viewModel.IsPageLoading && viewModel.ShowLoadingSkeleton);
        Assert.IsFalse(viewModel.ShowApplicationsEmpty, "读取期间应显示骨架屏，而不是空状态。");
        Assert.IsTrue(viewModel.AreNavigationEnabled, "页面读取期间仍允许切换导航。");

        viewModel.SelectedNavigation = viewModel.Navigation.Single(n => n.Kind == MediaKind.Music);
        await WaitUntilAsync(() => viewModel.MediaItems.Count == 1 && !viewModel.IsBusy);
        await Task.Delay(450);
        Assert.IsEmpty(viewModel.Applications, "已取消的应用请求不得写入后续页面。");
        Assert.HasCount(1, viewModel.MediaItems);
        Assert.AreEqual(MediaKind.Music, viewModel.MediaItems[0].Kind);
        Assert.AreEqual("音乐", viewModel.PageTitle);
        Assert.IsFalse(viewModel.ShowLoadingSkeleton);
        Assert.IsFalse(viewModel.EmptyText.Contains("正在读取", StringComparison.Ordinal), "加载结束后不得残留读取中文案。");
        Assert.IsTrue(viewModel.AreNavigationEnabled);

        viewModel.SelectedNavigation = viewModel.Navigation.Single(n => n.Kind == MediaKind.Applications);
        await WaitUntilAsync(() => viewModel.IsPageLoading);
        viewModel.SelectedNavigation = viewModel.Navigation.Single(n => n.IsBackup);
        await WaitUntilAsync(() => !viewModel.IsBusy);
        Assert.AreEqual("选择备份位置后开始备份", viewModel.BackupStatus, "取消页面读取不得伪装成备份取消。");
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 100; i++)
        {
            if (condition()) return;
            await Task.Delay(50);
        }
        Assert.Fail("等待多设备状态更新超时。");
    }

    private sealed class FakeAppleService : IAppleDeviceService
    {
        private static readonly DeviceInformation Info = new()
        {
            Platform = DevicePlatform.Apple, Udid = "apple-1", Name = "iPad mini 3", ProductName = "iPad mini 3",
            ProductType = "iPad4,9", ProductVersion = "12.5.8", BuildVersion = "16H88"
        };
        public int ApplicationReads { get; private set; }
        public int MediaReads { get; private set; }
        public TimeSpan ApplicationDelay { get; set; }
        public Task<IReadOnlyList<string>> GetConnectedDeviceIdsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>(["apple-1"]);
        public Task<DeviceInformation> GetDeviceInfoAsync(string udid, CancellationToken cancellationToken = default) => Task.FromResult(Info);
        public async Task<IReadOnlyList<DeviceApp>> GetApplicationsAsync(string udid, CancellationToken cancellationToken = default)
        {
            ApplicationReads++;
            if (ApplicationDelay > TimeSpan.Zero) await Task.Delay(ApplicationDelay, cancellationToken);
            return [new DeviceApp { Name = "Test App", BundleId = "local.test.app", Version = "1.0" }];
        }
        public Task<IReadOnlyList<MediaItem>> ListMediaAsync(string udid, MediaKind kind, string? path = null, CancellationToken cancellationToken = default)
        {
            MediaReads++;
            return Task.FromResult<IReadOnlyList<MediaItem>>([new MediaItem { Name = $"{kind} item", DevicePath = $"/{kind}/item", Kind = kind }]);
        }
        public Task ImportAsync(string udid, IEnumerable<string> localFiles, MediaKind kind, string? destinationPath = null, IProgress<TransferProgress>? progress = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ExportAsync(string udid, MediaItem item, string destinationDirectory, IProgress<TransferProgress>? progress = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task DeleteAsync(string udid, MediaItem item, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task CreateDirectoryAsync(string udid, string path, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<string> CacheMediaAsync(string udid, MediaItem item, CancellationToken cancellationToken = default) => Task.FromResult(string.Empty);
        public Task<SyncSummary> SyncFolderAsync(string udid, string localDirectory, MediaKind kind, IProgress<TransferProgress>? progress = null, CancellationToken cancellationToken = default) => Task.FromResult(new SyncSummary(0, 0, 0));
        public Task InstallApplicationAsync(string udid, string packagePath, IProgress<TransferProgress>? progress = null, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task UninstallApplicationAsync(string udid, string bundleId, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<string> CaptureScreenshotAsync(string udid, string destinationDirectory, CancellationToken cancellationToken = default) => Task.FromResult(destinationDirectory);
        public Task RestartAsync(string udid, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task ShutdownAsync(string udid, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<BackupResult> BackupAsync(string udid, string destinationRoot, IProgress<TransferProgress>? progress = null, CancellationToken cancellationToken = default) => Task.FromResult(new BackupResult("Apple", destinationRoot, 0, 0, DateTimeOffset.Now));
    }

    private sealed class FakeAndroidService : IAndroidDeviceService
    {
        private static readonly DeviceInformation Info = new()
        {
            Platform = DevicePlatform.Android, Udid = "android-1", Name = "OnePlus PYR110", ProductName = "PYR110",
            ProductType = "Android OnePlus", ProductVersion = "16", BuildVersion = "PYR110_16.0.5"
        };
        public Task<IReadOnlyList<string>> GetConnectedDeviceIdsAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>(["android-1"]);
        public Task<DeviceInformation> GetDeviceInfoAsync(string serial, CancellationToken cancellationToken = default) => Task.FromResult(Info);
        public Task<BackupResult> BackupAsync(string serial, string destinationRoot, IProgress<TransferProgress>? progress = null, CancellationToken cancellationToken = default) => Task.FromResult(new BackupResult("Android", destinationRoot, 0, 0, DateTimeOffset.Now));
        public Task<string> CaptureScreenshotAsync(string serial, string destinationDirectory, CancellationToken cancellationToken = default) => Task.FromResult(destinationDirectory);
        public Task RestartAsync(string serial, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
