using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using KouAppleManager.Models;
using KouAppleManager.ViewModels;
using KouAppleManager.Views;

namespace KouAppleManager;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;

    public MainWindow()
    {
        InitializeComponent();
        _viewModel = new MainViewModel();
        DataContext = _viewModel;
        _viewModel.PropertyChanged += ViewModel_PropertyChanged;
        Loaded += async (_, _) => await _viewModel.StartAsync();
        Closed += (_, _) =>
        {
            _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
            _viewModel.Dispose();
        };
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.SelectedNavigation)) return;
        Dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() =>
        {
            UIElement page = _viewModel.IsDevicePage ? DevicePage : _viewModel.IsAppsPage ? ApplicationsPage : _viewModel.IsMediaPage ? MediaPage : BackupPage;
            page.BeginAnimation(OpacityProperty, new DoubleAnimation(0.72, 1, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            });
        }));
    }

    private void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void Maximize_Click(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void Close_Click(object sender, RoutedEventArgs e) => Close();

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private async void MediaItem_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_viewModel.SelectedMediaItem is { } item)
            await _viewModel.OpenMediaItemAsync(item);
    }

    private async void NewFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new InputDialog("新建文件夹", "输入文件夹名称", "未命名文件夹") { Owner = this };
        if (dialog.ShowDialog() == true)
            await _viewModel.CreateFolderAsync(dialog.Value);
    }
}
