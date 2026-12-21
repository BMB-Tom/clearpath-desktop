using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using CoreDesign = ClearPath.Desktop.Core.Design;

namespace ClearPath.Desktop;

/// <summary>A small message with an OK button, in front of everything: this edition's message box.</summary>
internal static class Alerts
{
    public static void Info(string caption, string text) => Show(caption, text, isError: false);

    public static void Error(string caption, string text) => Show(caption, text, isError: true);

    internal static Window Build(string caption, string text, bool isError)
    {
        var ok = new Button { Content = "OK", MinWidth = 96, HorizontalAlignment = HorizontalAlignment.Right, HorizontalContentAlignment = HorizontalAlignment.Center, IsDefault = true, IsCancel = true };
        ok.Classes.Add("accent");
        var mark = new TextBlock
        {
            Text = isError ? "!" : "i",
            FontSize = 18,
            FontWeight = FontWeight.Bold,
            Foreground = new SolidColorBrush(Glass.Parse(CoreDesign.OnAccent)),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var badge = new Border
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(16),
            Background = new SolidColorBrush(Glass.Parse(isError ? CoreDesign.Pink : CoreDesign.Blue)),
            VerticalAlignment = VerticalAlignment.Top,
            Child = mark,
        };
        var message = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 14 };
        row.Children.Add(badge);
        Grid.SetColumn(message, 1);
        row.Children.Add(message);
        var body = new StackPanel { Margin = new Thickness(24, 20, 24, 16), Spacing = 18 };
        body.Children.Add(row);
        body.Children.Add(ok);

        var window = new Window
        {
            Title = caption,
            Width = 420,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            Topmost = true,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterScreen,
            Icon = TrayImages.WindowIcon(),
            Content = body,
        };
        Glass.Dress(window);
        ok.Click += (_, _) => window.Close();
        window.Opened += (_, _) => ok.Focus();
        return window;
    }

    private static void Show(string caption, string text, bool isError)
    {
        var window = Build(caption, text, isError);
        window.Show();
        window.Activate();
    }
}
