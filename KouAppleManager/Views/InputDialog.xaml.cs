using System.Windows;
using System.Windows.Input;

namespace KouAppleManager.Views;

public partial class InputDialog : Window
{
    public InputDialog(string title, string placeholder, string initialValue)
    {
        InitializeComponent();
        Title = title;
        HeadingText.Text = title;
        ValueTextBox.Text = initialValue;
        ValueTextBox.ToolTip = placeholder;
        Loaded += (_, _) =>
        {
            ValueTextBox.Focus();
            ValueTextBox.SelectAll();
        };
    }

    public string Value => ValueTextBox.Text.Trim();

    private void Accept_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(Value)) return;
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = false;

    private void ValueTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) Accept_Click(sender, e);
        if (e.Key == Key.Escape) Cancel_Click(sender, e);
    }
}
