using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using ClearPath.Desktop.Core;

namespace ClearPath.Desktop;

/// <summary>
/// Asks for the company's enrollment key when the program was installed without one (by hand, not by a script that
/// supplies it). The key is checked with the portal before anything is kept.
/// </summary>
public partial class SetupWindow : Window
{
    private readonly AppConfig config;
    private readonly ClearPathClient client;
    private readonly CancellationTokenSource closing = new();
    private bool checking;

    /// <summary>Raised once the portal has accepted the key. The configuration object already holds it.</summary>
    internal event Action? Completed;

    internal SetupWindow(AppConfig config, ClearPathClient client)
    {
        this.config = config;
        this.client = client;
        InitializeComponent();
        this.Prepare(SetupForm.Title(config), 480, 340, resizable: false);

        Heading.Text = SetupForm.Title(config);
        Explanation.Text = SetupForm.Explanation;
        // The portal address normally comes with the program. It is only asked for when it did not.
        if (config.ApiBaseUri() is null)
        {
            ServerBox.Text = config.ServerUrl.Trim();
            ServerPanel.IsVisible = true;
        }

        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Return)
            {
                e.Handled = true;
                OnSetUp(this, new RoutedEventArgs());
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
        }, RoutingStrategies.Tunnel);

        Opened += (_, _) => KeyBox.Focus();
        Closed += (_, _) => closing.Cancel();
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();

    internal async void OnSetUp(object? sender, RoutedEventArgs e)
    {
        if (checking) return;
        ErrorBar.IsVisible = false;
        checking = true;
        Busy.IsVisible = true;
        SetUpButton.IsEnabled = false;
        try
        {
            var serverUrl = ServerPanel.IsVisible ? ServerBox.Text : null;
            var portal = await client.EnrollWithKeyAsync(KeyBox.Text ?? "", serverUrl, closing.Token);
            Log.Info($"Set up with a typed enrollment key for {portal.CompanyName}");
            Completed?.Invoke();
            Alerts.Info(config.AppName, SetupForm.Done(portal));
            Close();
        }
        catch (OperationCanceledException)
        {
            // The window was closed while the key was being checked.
        }
        catch (ClearPathException exception)
        {
            ErrorBarText.Text = SetupForm.Failure(exception);
            ErrorBar.IsVisible = true;
            KeyBox.Focus();
        }
        finally
        {
            checking = false;
            Busy.IsVisible = false;
            SetUpButton.IsEnabled = true;
        }
    }
}
