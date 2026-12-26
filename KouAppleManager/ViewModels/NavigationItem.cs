using KouAppleManager.Models;

namespace KouAppleManager.ViewModels;

public sealed class NavigationItem : ObservableObject
{
    private string _countText = string.Empty;
    private bool _isEnabled = true;
    public required string Title { get; init; }
    public required string Glyph { get; init; }
    public MediaKind? Kind { get; init; }
    public bool IsBackup { get; init; }
    public bool IsEnabled { get => _isEnabled; set => SetProperty(ref _isEnabled, value); }
    public override string ToString() => Title;
    public string CountText
    {
        get => _countText;
        set => SetProperty(ref _countText, value);
    }
}
