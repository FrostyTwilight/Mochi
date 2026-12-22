using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Mochi.Frontend.Views;

public partial class ConfirmDialog : Window
{
    public ConfirmDialog(string title, string message, string confirmText, bool danger)
    {
        InitializeComponent();
        Title = $"Mochi · {title}";
        TitleText.Text = title;
        MessageText.Text = message;
        ConfirmButton.Content = confirmText;
        if (danger)
        {
            ConfirmButton.Classes.Add("danger");
        }
        else
        {
            ConfirmButton.Classes.Add("primary");
        }

        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close(false);
            e.Handled = true;
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(false);

    private void OnConfirmClick(object? sender, RoutedEventArgs e) => Close(true);
}
