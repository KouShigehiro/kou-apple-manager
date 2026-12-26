using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Data;
using KouAppleManager.Models;
using KouAppleManager.Services;
using Microsoft.Win32;

namespace KouAppleManager.ViewModels;

public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly IAppleDeviceService _deviceService;
    private readonly IAndroidDeviceService _androidService;
    private readonly ThumbnailService _thumbnailService;
    private readonly CancellationTokenSource _lifetimeCts = new();
    private readonly SemaphoreSlim _connectionGate = new(1, 1);
    private static readonly TimeSpan PageCacheLifetime = TimeSpan.FromSeconds(30);
    private readonly Dictionary<string, (IReadOnlyList<DeviceApp> Items, DateTimeOffset LoadedAt)> _applicationCache = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (IReadOnlyList<MediaItem> Items, DateTimeOffset LoadedAt)> _mediaCache = new(StringComparer.Ordinal);
    private CancellationTokenSource? _operationCts;
    private Task? _monitorTask;
    private string? _currentUdid;
    private DevicePlatform _currentPlatform = DevicePlatform.Apple;
    private int _appleMissingPolls;
    private int _androidMissingPolls;
    private DeviceInformation? _device;
    private DeviceInformation? _selectedDevice;
    private NavigationItem? _selectedNavigation;
    private DeviceApp? _selectedApp;
    private MediaItem? _selectedMediaItem;
    private string _searchText = string.Empty;
    private string _pageTitle = "设备";
    private string _pageSubtitle = "连接并管理 Apple 与 Android 设备";
    private string _statusText = "正在查找 Apple 与 Android 设备…";
    private string _currentPath = "/";
    private string _operationText = string.Empty;
    private string _emptyText = "这里还没有内容";
    private bool _isConnected;
    private bool _isBusy;
    private bool _isDevicePage = true;
    private bool _isAppsPage;
    private bool _isMediaPage;
    private bool _isFilesPage;
    private bool _isBackupPage;
    private bool _isGridView = true;
    private int _progress;
    private int _mediaTotalCount;
    private string _backupDirectory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "设备管理", "备份");
    private string _backupStatus = "选择备份位置后开始备份";
    private string _lastBackupPath = string.Empty;
    private bool _disposed;
    private bool _isPageNavigation;
    private int _navigationVersion;
    private int _operationVersion;

    public MainViewModel() : this(new AppleDeviceService(), new AndroidDeviceService(), new ThumbnailService()) { }

    public MainViewModel(IAppleDeviceService deviceService, IAndroidDeviceService androidService, ThumbnailService thumbnailService)
    {
        _deviceService = deviceService;
        _androidService = androidService;
        _thumbnailService = thumbnailService;
        Navigation = new ObservableCollection<NavigationItem>
        {
            new() { Title = "设备", Glyph = "\uE977" },
            new() { Title = "备份", Glyph = "\uE895", IsBackup = true },
            new() { Title = "应用", Glyph = "\uE71D", Kind = MediaKind.Applications },
            new() { Title = "音乐", Glyph = "\uE189", Kind = MediaKind.Music },
            new() { Title = "视频", Glyph = "\uE714", Kind = MediaKind.Videos },
            new() { Title = "图书", Glyph = "\uE82D", Kind = MediaKind.Books },
            new() { Title = "文件", Glyph = "\uE8B7", Kind = MediaKind.Files }
        };
        Applications = new ObservableCollection<DeviceApp>();
        MediaItems = new ObservableCollection<MediaItem>();
        ApplicationsView = CollectionViewSource.GetDefaultView(Applications);
        MediaItemsView = CollectionViewSource.GetDefaultView(MediaItems);
        ApplicationsView.Filter = FilterApplication;
        MediaItemsView.Filter = FilterMedia;

        RefreshCommand = new AsyncRelayCommand(_ => RunOperationAsync(RefreshCurrentAsync, "正在刷新"), _ => IsConnected && !IsBusy);
        ImportCommand = new AsyncRelayCommand(_ => ImportAsync(), _ => IsConnected && !IsBusy && SelectedNavigation?.Kind is not null);
        ExportCommand = new AsyncRelayCommand(_ => ExportAsync(), _ => IsConnected && !IsBusy && SelectedMediaItem is not null && SelectedNavigation?.Kind is not MediaKind.Applications);
        DeleteCommand = new AsyncRelayCommand(_ => DeleteAsync(), _ => IsConnected && !IsBusy && (SelectedApp is not null || SelectedMediaItem is not null));
        SyncFolderCommand = new AsyncRelayCommand(_ => SyncFolderAsync(), _ => IsConnected && !IsBusy && SelectedNavigation?.Kind is not null and not MediaKind.Applications);
        ScreenshotCommand = new AsyncRelayCommand(_ => CaptureScreenshotAsync(), _ => IsConnected && !IsBusy);
        RestartCommand = new AsyncRelayCommand(_ => RestartAsync(), _ => IsConnected && !IsBusy);
        ShutdownCommand = new AsyncRelayCommand(_ => ShutdownAsync(), _ => IsConnected && !IsBusy && IsAppleDevice);
        CancelCommand = new RelayCommand(_ => _operationCts?.Cancel(), _ => IsBusy);
        ToggleViewCommand = new RelayCommand(_ => IsGridView = !IsGridView);
        BrowseBackupDirectoryCommand = new RelayCommand(_ => BrowseBackupDirectory());
        BackupCommand = new AsyncRelayCommand(_ => BackupAsync(), _ => IsConnected && !IsBusy);
        OpenBackupFolderCommand = new RelayCommand(_ => OpenBackupFolder(), _ => HasBackupResult);
        GoUpCommand = new AsyncRelayCommand(_ => GoUpAsync(), _ => IsConnected && !IsBusy && IsFilesPage && CurrentPath != "/");
        SelectedNavigation = Navigation[0];
    }

    public ObservableCollection<NavigationItem> Navigation { get; }
    public ObservableCollection<DeviceInformation> ConnectedDevices { get; } = new();
    public ObservableCollection<DeviceApp> Applications { get; }
    public ObservableCollection<MediaItem> MediaItems { get; }
    public IReadOnlyList<int> SkeletonItems { get; } = Enumerable.Range(0, 8).ToArray();
    public ICollectionView ApplicationsView { get; }
    public ICollectionView MediaItemsView { get; }

    public AsyncRelayCommand RefreshCommand { get; }
    public AsyncRelayCommand ImportCommand { get; }
    public AsyncRelayCommand ExportCommand { get; }
    public AsyncRelayCommand DeleteCommand { get; }
    public AsyncRelayCommand SyncFolderCommand { get; }
    public AsyncRelayCommand ScreenshotCommand { get; }
    public AsyncRelayCommand RestartCommand { get; }
    public AsyncRelayCommand ShutdownCommand { get; }
    public AsyncRelayCommand GoUpCommand { get; }
    public RelayCommand CancelCommand { get; }
    public RelayCommand ToggleViewCommand { get; }
    public RelayCommand BrowseBackupDirectoryCommand { get; }
    public AsyncRelayCommand BackupCommand { get; }
    public RelayCommand OpenBackupFolderCommand { get; }

    public DeviceInformation? Device
    {
        get => _device;
        private set
        {
            if (SetProperty(ref _device, value)) OnPropertyChanged(nameof(DeviceDetails));
        }
    }
    public DeviceInformation? SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            if (!SetProperty(ref _selectedDevice, value)) return;
            Device = value;
            _currentUdid = value?.Udid;
            if (value is not null) _currentPlatform = value.Platform;
            IsConnected = value is not null;
            OnPropertyChanged(nameof(IsAppleDevice));
            OnPropertyChanged(nameof(IsAndroidDevice));
            OnPropertyChanged(nameof(BackupScopeTitle));
            OnPropertyChanged(nameof(BackupScopeDescription));
            OnPropertyChanged(nameof(BackupButtonText));
            UpdateNavigationAvailability();
            if (value is null)
            {
                _navigationVersion++;
                Applications.Clear();
                MediaItems.Clear();
                PageSubtitle = "等待设备连接";
                StatusText = "请通过 USB 连接 Apple 或 Android 设备";
                UpdateCounts();
                return;
            }
            if (value.IsAndroid && SelectedNavigation?.Kind is not null)
            {
                _selectedNavigation = Navigation[0];
                OnPropertyChanged(nameof(SelectedNavigation));
                UpdatePageState();
            }
            PageSubtitle = IsBackupPage ? "Apple 原生备份与 Android 共享存储备份" : $"{value.DisplayName} · {value.ProductVersion}";
            StatusText = ConnectedDevices.Count > 1 ? $"当前设备：{value.Name} · 共 {ConnectedDevices.Count} 台设备" : $"已连接 {value.Name}";
            _ = NavigateSafelyAsync();
        }
    }
    public IReadOnlyList<KeyValuePair<string, string>> DeviceDetails
    {
        get
        {
            if (Device is null) return [];
            return new[]
            {
                new KeyValuePair<string, string>("设备名称", Device.Name),
                new("产品型号", Device.ProductType),
                new("设备类别", Device.DeviceFamily),
                new("机身颜色", Device.ColorName),
                new("面板颜色", Device.FrontColorName),
                new("颜色匹配依据", Device.ColorMatchSource),
                new("系统版本", Device.SystemDescription),
                new("系统兼容性", Device.CompatibilityText),
                new("型号号码", Device.ModelNumber),
                new("序列号", Device.SerialNumber),
                new("UDID", Device.Udid),
                new("硬件型号", Device.HardwareModel),
                new("处理器架构", Device.CpuArchitecture),
                new("销售地区", Device.RegionInfo),
                new("激活状态", Device.ActivationState),
                new("电池循环", Device.BatteryCycleCount > 0 ? $"{Device.BatteryCycleCount} 次" : "不可用"),
                new("电池健康度", Device.BatteryHealthText)
            };
        }
    }
    public DeviceApp? SelectedApp { get => _selectedApp; set { SetProperty(ref _selectedApp, value); NotifyCommandStates(); } }
    public MediaItem? SelectedMediaItem { get => _selectedMediaItem; set { SetProperty(ref _selectedMediaItem, value); NotifyCommandStates(); } }
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (SetProperty(ref _searchText, value))
            {
                ApplicationsView.Refresh();
                MediaItemsView.Refresh();
                UpdateEmptyText();
            }
        }
    }
    public string PageTitle { get => _pageTitle; private set => SetProperty(ref _pageTitle, value); }
    public string PageSubtitle { get => _pageSubtitle; private set => SetProperty(ref _pageSubtitle, value); }
    public string StatusText { get => _statusText; private set => SetProperty(ref _statusText, value); }
    public string CurrentPath { get => _currentPath; private set { SetProperty(ref _currentPath, value); OnPropertyChanged(nameof(CanGoUp)); } }
    public string OperationText { get => _operationText; private set => SetProperty(ref _operationText, value); }
    public string EmptyText { get => _emptyText; private set => SetProperty(ref _emptyText, value); }
    public bool IsConnected { get => _isConnected; private set { if (SetProperty(ref _isConnected, value)) { OnPropertyChanged(nameof(ConnectionText)); OnPropertyChanged(nameof(IsAppleDevice)); OnPropertyChanged(nameof(IsAndroidDevice)); } NotifyCommandStates(); } }
    public bool IsBusy { get => _isBusy; private set { if (SetProperty(ref _isBusy, value)) { OnPropertyChanged(nameof(IsBackingUp)); OnPropertyChanged(nameof(AreDevicesSelectable)); OnPropertyChanged(nameof(AreNavigationEnabled)); UpdateEmptyText(); } NotifyCommandStates(); } }
    public bool AreDevicesSelectable => !IsBusy;
    public bool AreNavigationEnabled => !IsBusy || _isPageNavigation;
    public bool IsPageLoading => IsBusy && _isPageNavigation && IsResourcePage;
    public bool ShowLoadingSkeleton => IsPageLoading;
    public bool ShowApplicationsEmpty => !IsPageLoading && !ApplicationsView.Cast<object>().Any();
    public bool ShowMediaEmpty => !IsPageLoading && !MediaItemsView.Cast<object>().Any();
    public bool IsDevicePage { get => _isDevicePage; private set => SetProperty(ref _isDevicePage, value); }
    public bool IsAppsPage { get => _isAppsPage; private set => SetProperty(ref _isAppsPage, value); }
    public bool IsMediaPage { get => _isMediaPage; private set => SetProperty(ref _isMediaPage, value); }
    public bool IsFilesPage { get => _isFilesPage; private set => SetProperty(ref _isFilesPage, value); }
    public bool IsBackupPage { get => _isBackupPage; private set { if (SetProperty(ref _isBackupPage, value)) { OnPropertyChanged(nameof(IsResourcePage)); OnPropertyChanged(nameof(IsBackingUp)); } } }
    public bool IsResourcePage => IsAppsPage || IsMediaPage || IsFilesPage;
    public bool IsAppleDevice => IsConnected && _currentPlatform == DevicePlatform.Apple;
    public bool IsAndroidDevice => IsConnected && _currentPlatform == DevicePlatform.Android;
    public bool IsBackingUp => IsBusy && IsBackupPage;
    public bool IsGridView { get => _isGridView; set { SetProperty(ref _isGridView, value); OnPropertyChanged(nameof(IsListView)); } }
    public bool IsListView => !IsGridView;
    public bool CanGoUp => IsFilesPage && CurrentPath != "/";
    public int Progress { get => _progress; private set => SetProperty(ref _progress, value); }
    public int MediaTotalCount { get => _mediaTotalCount; private set => SetProperty(ref _mediaTotalCount, value); }
    public string ConnectionText => ConnectedDevices.Count > 1 ? $"{ConnectedDevices.Count} 台设备已连接" : IsConnected ? "USB 已连接" : "未连接";
    public int ConnectedDeviceCount => ConnectedDevices.Count;
    public bool HasConnectedDevices => ConnectedDevices.Count > 0;
    public string BackupDirectory { get => _backupDirectory; set => SetProperty(ref _backupDirectory, value); }
    public string BackupStatus { get => _backupStatus; private set => SetProperty(ref _backupStatus, value); }
    public string LastBackupPath
    {
        get => _lastBackupPath;
        private set { if (SetProperty(ref _lastBackupPath, value)) { OnPropertyChanged(nameof(HasBackupResult)); OpenBackupFolderCommand.NotifyCanExecuteChanged(); } }
    }
    public bool HasBackupResult => !string.IsNullOrWhiteSpace(LastBackupPath);
    public string BackupScopeTitle => _currentPlatform == DevicePlatform.Android ? "Android 共享存储备份" : "Apple 原生设备备份";
    public string BackupScopeDescription => _currentPlatform == DevicePlatform.Android
        ? "备份 /sdcard 中的照片、视频、音乐、文档、下载和其他可访问文件。无需 Root；不包含应用私有数据、短信、通话记录或系统分区。"
        : "通过 Apple MobileBackup2 服务备份设备数据。请保持设备解锁并连接；加密备份可能需要设备端密码授权。";
    public string BackupButtonText => _currentPlatform == DevicePlatform.Android ? "开始 Android 备份" : "开始 Apple 备份";

    public NavigationItem? SelectedNavigation
    {
        get => _selectedNavigation;
        set
        {
            if (value is null || !value.IsEnabled) return;
            if (!SetProperty(ref _selectedNavigation, value)) return;
            SearchText = string.Empty;
            SelectedApp = null;
            SelectedMediaItem = null;
            UpdatePageState();
            _ = NavigateSafelyAsync();
        }
    }

    public async Task StartAsync()
    {
        await CheckConnectionAsync();
        _monitorTask ??= MonitorDevicesAsync(_lifetimeCts.Token);
    }

    private async Task MonitorDevicesAsync(CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(3));
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken))
                await CheckConnectionAsync();
        }
        catch (OperationCanceledException) { }
    }

    private async Task CheckConnectionAsync()
    {
        if (!await _connectionGate.WaitAsync(0)) return;
        try
        {
            IReadOnlyList<string> appleIds = await _deviceService.GetConnectedDeviceIdsAsync(_lifetimeCts.Token);
            IReadOnlyList<string> androidIds = [];
            string? androidError = null;
            try { androidIds = await _androidService.GetConnectedDeviceIdsAsync(_lifetimeCts.Token); }
            catch (Exception ex) when (ex is UnauthorizedAccessException or InvalidOperationException) { androidError = ex.Message; }

            var knownAppleIds = ConnectedDevices.Where(d => d.IsApple).Select(d => d.Udid).ToList();
            var knownAndroidIds = ConnectedDevices.Where(d => d.IsAndroid).Select(d => d.Udid).ToList();
            if (appleIds.Count > 0) _appleMissingPolls = 0;
            else if (knownAppleIds.Count > 0 && ++_appleMissingPolls <= 3) appleIds = knownAppleIds;
            if (androidIds.Count > 0) _androidMissingPolls = 0;
            else if (knownAndroidIds.Count > 0 && ++_androidMissingPolls <= 3) { androidIds = knownAndroidIds; androidError = null; }
            if (appleIds.Count == 0 && androidIds.Count == 0 && androidError is not null)
                throw new InvalidOperationException(androidError);

            var descriptors = appleIds.Select(id => (Platform: DevicePlatform.Apple, Id: id))
                .Concat(androidIds.Select(id => (Platform: DevicePlatform.Android, Id: id))).ToList();
            var expectedKeys = descriptors.Select(d => $"{d.Platform}:{d.Id}").OrderBy(k => k, StringComparer.Ordinal).ToArray();
            var currentKeys = ConnectedDevices.Select(d => d.ConnectionKey).OrderBy(k => k, StringComparer.Ordinal).ToArray();
            var selectionValid = expectedKeys.Length == 0 || (SelectedDevice is not null && expectedKeys.Contains(SelectedDevice.ConnectionKey));
            if (expectedKeys.SequenceEqual(currentKeys) && selectionValid) return;

            var previousDevices = ConnectedDevices.ToArray();
            var previousKey = SelectedDevice?.ConnectionKey;
            var previousPlatform = SelectedDevice?.Platform ?? _currentPlatform;
            var tasks = descriptors.Select(async descriptor =>
            {
                try
                {
                    return descriptor.Platform == DevicePlatform.Apple
                        ? await _deviceService.GetDeviceInfoAsync(descriptor.Id, _lifetimeCts.Token)
                        : await _androidService.GetDeviceInfoAsync(descriptor.Id, _lifetimeCts.Token);
                }
                catch (OperationCanceledException) { throw; }
                catch { return previousDevices.FirstOrDefault(d => d.ConnectionKey == $"{descriptor.Platform}:{descriptor.Id}"); }
            });
            var loaded = await Task.WhenAll(tasks);
            var devices = loaded.Where(d => d is not null).Cast<DeviceInformation>()
                .OrderBy(d => d.Platform).ThenBy(d => d.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
            if (descriptors.Count > 0 && devices.Count == 0) throw new InvalidOperationException("已检测到设备，但无法读取设备信息。");

            ConnectedDevices.Clear();
            foreach (var device in devices) ConnectedDevices.Add(device);
            OnPropertyChanged(nameof(ConnectedDeviceCount));
            OnPropertyChanged(nameof(HasConnectedDevices));
            OnPropertyChanged(nameof(ConnectionText));
            var selected = devices.FirstOrDefault(d => d.ConnectionKey == previousKey)
                ?? devices.FirstOrDefault(d => d.Platform == previousPlatform)
                ?? devices.FirstOrDefault();
            SelectedDevice = selected;
            if (devices.Count != descriptors.Count && selected is not null)
                StatusText += "；部分设备信息暂不可用";
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            ConnectedDevices.Clear();
            SelectedDevice = null;
            Device = null;
            _currentUdid = null;
            OnPropertyChanged(nameof(ConnectedDeviceCount));
            OnPropertyChanged(nameof(HasConnectedDevices));
            OnPropertyChanged(nameof(ConnectionText));
            UpdateNavigationAvailability();
            StatusText = $"设备读取失败：{GetFriendlyError(ex)}";
        }
        finally { _connectionGate.Release(); }
    }

    private async Task NavigateSafelyAsync()
    {
        var version = ++_navigationVersion;
        if (IsBackupPage)
        {
            if (_isPageNavigation) _operationCts?.Cancel();
            return;
        }
        if (!IsConnected || (IsBusy && !_isPageNavigation)) return;
        await RunOperationAsync(ct => LoadCurrentPageAsync(ct, version), "正在读取", isPageNavigation: true);
    }

    private Task LoadCurrentPageAsync(CancellationToken cancellationToken, int version, bool force = false)
    {
        if (_currentUdid is null || version != _navigationVersion || IsBackupPage) return Task.CompletedTask;
        if (SelectedNavigation?.Kind is null)
            return RefreshDeviceAsync(cancellationToken, version);
        return SelectedNavigation.Kind == MediaKind.Applications
            ? LoadApplicationsAsync(cancellationToken, version, force)
            : LoadMediaAsync(cancellationToken, version, force);
    }

    private async Task RefreshDeviceAsync(CancellationToken cancellationToken, int version)
    {
        if (_currentUdid is not { } udid) return;
        var platform = _currentPlatform;
        var device = platform == DevicePlatform.Apple
            ? await _deviceService.GetDeviceInfoAsync(udid, cancellationToken)
            : await _androidService.GetDeviceInfoAsync(udid, cancellationToken);
        if (version != _navigationVersion || udid != _currentUdid || platform != _currentPlatform) return;
        Device = device;
        PageSubtitle = $"{Device.DisplayName} · {Device.ProductVersion}";
        StatusText = $"已更新 · {DateTime.Now:HH:mm}";
    }

    private Task RefreshCurrentAsync(CancellationToken cancellationToken) => LoadCurrentPageAsync(cancellationToken, _navigationVersion, force: true);

    private async Task LoadApplicationsAsync(CancellationToken cancellationToken, int? navigationVersion = null, bool force = false)
    {
        if (_currentUdid is not { } udid) return;
        var version = navigationVersion ?? _navigationVersion;
        var key = $"{_currentPlatform}:{udid}:{MediaKind.Applications}";
        if (!force && _applicationCache.TryGetValue(key, out var cached) && DateTimeOffset.Now - cached.LoadedAt < PageCacheLifetime)
        {
            if (version != _navigationVersion || udid != _currentUdid || !IsAppsPage) return;
            DisplayApplications(cached.Items, fromCache: true);
            return;
        }
        var apps = await _deviceService.GetApplicationsAsync(udid, cancellationToken);
        if (version != _navigationVersion || udid != _currentUdid || !IsAppsPage) return;
        var pageApps = apps.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToArray();
        _applicationCache[key] = (pageApps, DateTimeOffset.Now);
        DisplayApplications(pageApps, fromCache: false);
    }

    private void DisplayApplications(IReadOnlyList<DeviceApp> apps, bool fromCache)
    {
        Applications.Clear();
        foreach (var app in apps) Applications.Add(app);
        PageSubtitle = $"{Applications.Count} 个用户应用 · {(fromCache ? "最近读取缓存" : "从设备实时读取")}";
        StatusText = $"已读取 {Applications.Count} 个应用";
        UpdateCounts();
        _ = LoadApplicationIconsAsync(apps.Where(a => a.Thumbnail is null).ToArray(), _lifetimeCts.Token);
    }

    private async Task LoadApplicationIconsAsync(IReadOnlyList<DeviceApp> apps, CancellationToken cancellationToken)
    {
        using var limiter = new SemaphoreSlim(3);
        var tasks = apps.Select(async app =>
        {
            await limiter.WaitAsync(cancellationToken);
            try { await _thumbnailService.LoadAppIconAsync(app, cancellationToken); }
            catch (OperationCanceledException) { }
            catch { }
            finally { limiter.Release(); }
        });
        try { await Task.WhenAll(tasks); } catch { }
    }

    private async Task LoadMediaAsync(CancellationToken cancellationToken, int? navigationVersion = null, bool force = false)
    {
        if (_currentUdid is not { } udid || SelectedNavigation?.Kind is not { } kind) return;
        var version = navigationVersion ?? _navigationVersion;
        var path = kind == MediaKind.Files ? CurrentPath : null;
        var key = $"{_currentPlatform}:{udid}:{kind}:{path}";
        if (!force && _mediaCache.TryGetValue(key, out var cached) && DateTimeOffset.Now - cached.LoadedAt < PageCacheLifetime)
        {
            if (!IsCurrentMediaRequest(version, udid, kind, path)) return;
            DisplayMedia(cached.Items, kind, path, fromCache: true);
            return;
        }
        var items = await _deviceService.ListMediaAsync(udid, kind, path, cancellationToken);
        if (!IsCurrentMediaRequest(version, udid, kind, path)) return;
        _mediaCache[key] = (items, DateTimeOffset.Now);
        DisplayMedia(items, kind, path, fromCache: false);
    }

    private bool IsCurrentMediaRequest(int version, string udid, MediaKind kind, string? path) =>
        version == _navigationVersion && udid == _currentUdid && IsMediaPage && SelectedNavigation?.Kind == kind &&
        (kind != MediaKind.Files || CurrentPath == path);

    private void DisplayMedia(IReadOnlyList<MediaItem> items, MediaKind kind, string? path, bool fromCache)
    {
        MediaItems.Clear();
        foreach (var item in items) MediaItems.Add(item);
        MediaTotalCount = MediaItems.Count;
        PageSubtitle = kind == MediaKind.Files
            ? path ?? "/"
            : $"{MediaItems.Count(i => !i.IsDirectory)} 个项目 · {(fromCache ? "最近读取缓存" : "支持缩略图预览与导入导出")}";
        StatusText = $"已读取 {MediaItems.Count} 个项目";
        UpdateCounts();
        _ = LoadMediaThumbnailsAsync(items.Where(i => i.Thumbnail is null).ToArray(), _lifetimeCts.Token);
    }

    private async Task LoadMediaThumbnailsAsync(IReadOnlyList<MediaItem> items, CancellationToken cancellationToken)
    {
        if (_currentUdid is null) return;
        var udid = _currentUdid;
        using var limiter = new SemaphoreSlim(2);
        var tasks = items.Where(i => !i.IsDirectory && i.Size is > 0 and <= 67108864).Take(40).Select(async item =>
        {
            await limiter.WaitAsync(cancellationToken);
            try
            {
                var localPath = await _deviceService.CacheMediaAsync(udid, item, cancellationToken);
                var thumbnail = await Task.Run(() => _thumbnailService.LoadLocalThumbnail(localPath, item.Kind), cancellationToken);
                if (thumbnail is not null) item.Thumbnail = thumbnail;
                if (string.IsNullOrWhiteSpace(item.Subtitle)) item.Subtitle = item.ModifiedText;
            }
            catch (OperationCanceledException) { }
            catch { }
            finally { limiter.Release(); }
        });
        try { await Task.WhenAll(tasks); } catch { }
    }

    private async Task ImportAsync()
    {
        if (_currentUdid is null || SelectedNavigation?.Kind is not { } kind) return;
        var dialog = new OpenFileDialog
        {
            Title = kind == MediaKind.Applications ? "选择要安装的 IPA" : $"导入到{SelectedNavigation.Title}",
            Multiselect = kind != MediaKind.Applications,
            Filter = GetImportFilter(kind),
            CheckFileExists = true
        };
        if (dialog.ShowDialog() != true) return;

        await RunOperationAsync(async ct =>
        {
            var progress = CreateProgress();
            if (kind == MediaKind.Applications)
                await _deviceService.InstallApplicationAsync(_currentUdid, dialog.FileName, progress, ct);
            else
                await _deviceService.ImportAsync(_currentUdid, dialog.FileNames, kind, kind == MediaKind.Files ? CurrentPath : null, progress, ct);
            StatusText = kind == MediaKind.Applications ? "应用安装完成" : $"已导入 {dialog.FileNames.Length} 个项目";
            await LoadCurrentPageAsync(ct, _navigationVersion, force: true);
        }, kind == MediaKind.Applications ? "正在安装应用" : "正在导入");
    }

    private async Task ExportAsync()
    {
        if (_currentUdid is null || SelectedMediaItem is null) return;
        var dialog = new OpenFolderDialog { Title = "选择导出位置" };
        if (dialog.ShowDialog() != true) return;
        var item = SelectedMediaItem;
        await RunOperationAsync(async ct =>
        {
            await _deviceService.ExportAsync(_currentUdid, item, dialog.FolderName, CreateProgress(), ct);
            StatusText = $"已导出到 {dialog.FolderName}";
        }, "正在导出");
    }

    private async Task DeleteAsync()
    {
        if (_currentUdid is null) return;
        if (SelectedNavigation?.Kind == MediaKind.Applications && SelectedApp is not null)
        {
            var app = SelectedApp;
            if (MessageBox.Show($"确定卸载“{app.Name}”吗？\n应用及其数据可能无法恢复。", "卸载应用", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
            await RunOperationAsync(async ct =>
            {
                await _deviceService.UninstallApplicationAsync(_currentUdid, app.BundleId, ct);
                StatusText = $"已卸载 {app.Name}";
                await LoadApplicationsAsync(ct, force: true);
            }, "正在卸载");
            return;
        }
        if (SelectedMediaItem is null) return;
        var item = SelectedMediaItem;
        if (MessageBox.Show($"确定从设备删除“{item.Name}”吗？", "删除项目", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        await RunOperationAsync(async ct =>
        {
            await _deviceService.DeleteAsync(_currentUdid, item, ct);
            StatusText = $"已删除 {item.Name}";
            await LoadMediaAsync(ct, force: true);
        }, "正在删除");
    }

    private async Task SyncFolderAsync()
    {
        if (_currentUdid is null || SelectedNavigation?.Kind is not { } kind || kind == MediaKind.Applications) return;
        var dialog = new OpenFolderDialog { Title = $"选择要同步到{SelectedNavigation.Title}的本地文件夹" };
        if (dialog.ShowDialog() != true) return;
        await RunOperationAsync(async ct =>
        {
            var result = await _deviceService.SyncFolderAsync(_currentUdid, dialog.FolderName, kind, CreateProgress(), ct);
            StatusText = $"同步完成：新增或更新 {result.Imported} 项，跳过 {result.Skipped} 项，共 {Formatters.FormatBytes(result.BytesTransferred)}";
            await LoadCurrentPageAsync(ct, _navigationVersion, force: true);
        }, "正在同步文件夹");
    }

    public async Task CreateFolderAsync(string name)
    {
        if (_currentUdid is null || !IsFilesPage || string.IsNullOrWhiteSpace(name)) return;
        var safeName = name.Trim();
        if (safeName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || safeName.Contains('/') || safeName.Contains('\\') || safeName is "." or "..")
        {
            MessageBox.Show("文件夹名称无效。", "新建文件夹", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        await RunOperationAsync(async ct =>
        {
            var path = CurrentPath == "/" ? $"/{safeName}" : $"{CurrentPath.TrimEnd('/')}/{safeName}";
            await _deviceService.CreateDirectoryAsync(_currentUdid, path, ct);
            StatusText = $"已创建 {safeName}";
            await LoadMediaAsync(ct, force: true);
        }, "正在新建文件夹");
    }

    private async Task GoUpAsync()
    {
        if (!CanGoUp) return;
        var trimmed = CurrentPath.TrimEnd('/');
        var index = trimmed.LastIndexOf('/');
        CurrentPath = index <= 0 ? "/" : trimmed[..index];
        await RunOperationAsync(ct => LoadMediaAsync(ct), "正在打开文件夹");
    }

    public async Task OpenMediaItemAsync(MediaItem item)
    {
        if (item.IsDirectory && IsFilesPage)
        {
            CurrentPath = item.DevicePath;
            await RunOperationAsync(ct => LoadMediaAsync(ct), "正在打开文件夹");
            return;
        }
        if (_currentUdid is null || item.IsDirectory) return;
        await RunOperationAsync(async ct =>
        {
            var path = await _deviceService.CacheMediaAsync(_currentUdid, item, ct);
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            StatusText = $"已打开 {item.Name}";
        }, "正在准备预览");
    }

    private async Task CaptureScreenshotAsync()
    {
        if (_currentUdid is null) return;
        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "设备管理", "截图");
        Directory.CreateDirectory(directory);
        await RunOperationAsync(async ct =>
        {
            var path = _currentPlatform == DevicePlatform.Apple
                ? await _deviceService.CaptureScreenshotAsync(_currentUdid, directory, ct)
                : await _androidService.CaptureScreenshotAsync(_currentUdid, directory, ct);
            StatusText = $"截图已保存：{path}";
        }, "正在截取设备屏幕");
    }

    private async Task RestartAsync()
    {
        if (_currentUdid is null || MessageBox.Show("确定重新启动这台设备吗？", "重新启动", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        await RunOperationAsync(async ct =>
        {
            if (_currentPlatform == DevicePlatform.Apple) await _deviceService.RestartAsync(_currentUdid, ct);
            else await _androidService.RestartAsync(_currentUdid, ct);
            StatusText = "重新启动指令已发送";
        }, "正在重新启动");
    }

    private async Task ShutdownAsync()
    {
        if (_currentUdid is null || MessageBox.Show("确定关闭这台设备吗？", "关闭设备", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        await RunOperationAsync(async ct =>
        {
            await _deviceService.ShutdownAsync(_currentUdid, ct);
            StatusText = "关机指令已发送";
        }, "正在关闭设备");
    }

    private void BrowseBackupDirectory()
    {
        var dialog = new OpenFolderDialog { Title = "选择备份保存位置" };
        if (Directory.Exists(BackupDirectory)) dialog.FolderName = BackupDirectory;
        if (dialog.ShowDialog() == true) BackupDirectory = dialog.FolderName;
    }

    private async Task BackupAsync()
    {
        if (_currentUdid is null) return;
        if (string.IsNullOrWhiteSpace(BackupDirectory))
        {
            MessageBox.Show("请选择备份保存位置。", "设备备份", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        string destination;
        try { destination = Path.GetFullPath(BackupDirectory.Trim()); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            MessageBox.Show("备份位置无效，请重新选择。", "设备备份", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        await RunOperationAsync(async ct =>
        {
            Directory.CreateDirectory(destination);
            BackupStatus = "正在准备备份，请勿断开设备";
            var result = _currentPlatform == DevicePlatform.Apple
                ? await _deviceService.BackupAsync(_currentUdid, destination, CreateProgress(), ct)
                : await _androidService.BackupAsync(_currentUdid, destination, CreateProgress(), ct);
            LastBackupPath = result.Path;
            BackupStatus = $"备份完成 · {result.FileCount} 个文件 · {Formatters.FormatBytes(result.Bytes)}";
            StatusText = $"备份已保存到 {result.Path}";
        }, "正在备份设备");
    }

    private void OpenBackupFolder()
    {
        if (!HasBackupResult) return;
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{LastBackupPath}\"") { UseShellExecute = true });
    }

    private async Task RunOperationAsync(Func<CancellationToken, Task> operation, string operationName, bool isPageNavigation = false)
    {
        if (IsBusy && (!isPageNavigation || !_isPageNavigation)) return;
        var operationVersion = ++_operationVersion;
        var isBackupOperation = IsBackupPage && !isPageNavigation;
        if (IsBusy) _operationCts?.Cancel();
        var operationCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
        _operationCts = operationCts;
        _isPageNavigation = isPageNavigation;
        OnPropertyChanged(nameof(AreNavigationEnabled));
        NotifyPageLoadingState();
        IsBusy = true;
        Progress = 0;
        OperationText = operationName;
        try
        {
            await operation(operationCts.Token);
        }
        catch (OperationCanceledException)
        {
            if (operationVersion != _operationVersion) return;
            StatusText = "操作已取消";
            if (isBackupOperation) BackupStatus = "备份已取消，目标目录可能保留未完成的文件";
        }
        catch (Exception ex)
        {
            if (operationVersion != _operationVersion) return;
            var message = GetFriendlyError(ex);
            StatusText = $"操作失败：{message}";
            if (isBackupOperation) BackupStatus = $"备份失败：{message}";
            MessageBox.Show(message, operationName, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            operationCts.Dispose();
            if (operationVersion == _operationVersion)
            {
                _operationCts = null;
                _isPageNavigation = false;
                IsBusy = false;
                OperationText = string.Empty;
                OnPropertyChanged(nameof(AreNavigationEnabled));
                NotifyPageLoadingState();
            }
        }
    }

    private IProgress<TransferProgress> CreateProgress() => new Progress<TransferProgress>(p =>
    {
        Progress = p.Percent;
        OperationText = p.TotalBytes > 0
            ? $"{p.FileName} · {Formatters.FormatBytes(p.BytesTransferred)} / {Formatters.FormatBytes(p.TotalBytes)}"
            : p.FileName;
    });

    private void UpdatePageState()
    {
        var kind = SelectedNavigation?.Kind;
        IsBackupPage = SelectedNavigation?.IsBackup == true;
        IsDevicePage = kind is null && !IsBackupPage;
        IsAppsPage = kind == MediaKind.Applications;
        IsFilesPage = kind == MediaKind.Files;
        IsMediaPage = kind is not null && kind != MediaKind.Applications;
        PageTitle = SelectedNavigation?.Title ?? "设备";
        PageSubtitle = IsBackupPage ? "Apple 原生备份与 Android 共享存储备份" : IsConnected ? Device?.DisplayName ?? "已连接设备" : "等待设备连接";
        CurrentPath = "/";
        OnPropertyChanged(nameof(CanGoUp));
        OnPropertyChanged(nameof(IsResourcePage));
        UpdateNavigationAvailability();
        UpdateCounts();
        NotifyPageLoadingState();
        NotifyCommandStates();
    }

    private void UpdateNavigationAvailability()
    {
        foreach (var item in Navigation.Where(n => n.Kind is not null))
            item.IsEnabled = !IsConnected || IsAppleDevice;
    }

    private void UpdateCounts()
    {
        foreach (var item in Navigation)
        {
            item.CountText = item.Kind switch
            {
                MediaKind.Applications when Applications.Count > 0 => Applications.Count.ToString(),
                MediaKind.Files => string.Empty,
                not null when IsMediaPage && SelectedNavigation == item && MediaItems.Count > 0 => MediaItems.Count(i => !i.IsDirectory).ToString(),
                _ => string.Empty
            };
        }
        UpdateEmptyText();
    }

    private void UpdateEmptyText()
    {
        EmptyText = !IsConnected ? "连接设备后，你的内容会显示在这里" :
            !string.IsNullOrWhiteSpace(SearchText) ? "没有匹配的项目" :
            IsBusy ? "正在读取设备内容…" : "这里还没有内容\n可以点击“导入”或“同步文件夹”添加内容";
        NotifyPageLoadingState();
    }

    private void NotifyPageLoadingState()
    {
        OnPropertyChanged(nameof(IsPageLoading));
        OnPropertyChanged(nameof(ShowLoadingSkeleton));
        OnPropertyChanged(nameof(ShowApplicationsEmpty));
        OnPropertyChanged(nameof(ShowMediaEmpty));
    }

    private bool FilterApplication(object value) => value is DeviceApp app && MatchesSearch(app.Name, app.BundleId, app.Version);
    private bool FilterMedia(object value) => value is MediaItem item && MatchesSearch(item.Name, item.DevicePath, item.Subtitle);
    private bool MatchesSearch(params string[] values) => string.IsNullOrWhiteSpace(SearchText) || values.Any(v => v?.Contains(SearchText.Trim(), StringComparison.CurrentCultureIgnoreCase) == true);

    private void NotifyCommandStates()
    {
        RefreshCommand.NotifyCanExecuteChanged();
        ImportCommand.NotifyCanExecuteChanged();
        ExportCommand.NotifyCanExecuteChanged();
        DeleteCommand.NotifyCanExecuteChanged();
        SyncFolderCommand.NotifyCanExecuteChanged();
        ScreenshotCommand.NotifyCanExecuteChanged();
        RestartCommand.NotifyCanExecuteChanged();
        ShutdownCommand.NotifyCanExecuteChanged();
        GoUpCommand.NotifyCanExecuteChanged();
        CancelCommand.NotifyCanExecuteChanged();
        BackupCommand.NotifyCanExecuteChanged();
        OpenBackupFolderCommand.NotifyCanExecuteChanged();
    }

    private static string GetFriendlyError(Exception ex)
    {
        var message = ex is AggregateException aggregate ? aggregate.GetBaseException().Message : ex.Message;
        if (message.Contains("pair", StringComparison.OrdinalIgnoreCase) || message.Contains("trust", StringComparison.OrdinalIgnoreCase))
            return "请在设备上解锁并信任这台电脑，然后重试。";
        return message;
    }

    private static string GetImportFilter(MediaKind kind) => kind switch
    {
        MediaKind.Applications => "iOS 应用包 (*.ipa)|*.ipa",
        MediaKind.Books => "图书 (*.epub;*.pdf)|*.epub;*.pdf|所有文件 (*.*)|*.*",
        MediaKind.Music => "音频 (*.mp3;*.m4a;*.aac;*.wav;*.flac;*.aiff)|*.mp3;*.m4a;*.aac;*.wav;*.flac;*.aiff|所有文件 (*.*)|*.*",
        MediaKind.Videos => "视频 (*.mp4;*.mov;*.m4v;*.avi;*.mkv)|*.mp4;*.mov;*.m4v;*.avi;*.mkv|所有文件 (*.*)|*.*",
        _ => "所有文件 (*.*)|*.*"
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _lifetimeCts.Cancel();
        _operationCts?.Cancel();
        _connectionGate.Dispose();
        _lifetimeCts.Dispose();
    }
}
