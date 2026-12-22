using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Mochi.Frontend.Views;

public partial class TextPromptDialog : Window
{
    public TextPromptDialog(string title, string subtitle, string initial, string placeholder,
        string confirmText, int maxLength = 60)
    {
        InitializeComponent();
        Title = $"Mochi · {title}";
        TitleText.Text = title;
        SubtitleText.Text = subtitle;
        SubtitleText.IsVisible = subtitle.Length > 0;
        Field.Text = initial;
        Field.PlaceholderText = placeholder;
        Field.MaxLength = maxLength;
        ConfirmButton.Content = confirmText;
        AddHandler(KeyDownEvent, OnWindowKeyDown, RoutingStrategies.Tunnel);
        Opened += (_, _) =>
        {
            Field.Focus();
            Field.SelectAll();
        };
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            Submit();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            Close(null);
            e.Handled = true;
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close(null);

    private void OnConfirmClick(object? sender, RoutedEventArgs e) => Submit();

    private void Submit()
    {
        var text = Field.Text?.Trim() ?? "";
        if (text.Length == 0)
        {
            ErrorText.Text = "名称不能为空。";
            ErrorText.IsVisible = true;
            return;
        }

        Close(text);
    }
}
