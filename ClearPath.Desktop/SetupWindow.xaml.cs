using ClearPath.Desktop.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace ClearPath.Desktop;

/// <summary>
/// Asks for the company's enrollment key when the program was installed without one (by hand, not by a script that
/// supplies it). The key is checked with the portal before anything is kept.
/// </summary>
public sealed partial class SetupWindow : Window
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
            ServerBox.Visibility = Visibility.Visible;
        }

        var enter = new KeyboardAccelerator { Key = VirtualKey.Enter };
        enter.Invoked += (_, e) =>
        {
            e.Handled = true;
            OnSetUp(this, new RoutedEventArgs());
        };
        Root.KeyboardAccelerators.Add(enter);
        var escape = new KeyboardAccelerator { Key = VirtualKey.Escape };
        escape.Invoked += (_, e) =>
        {
            e.Handled = true;
            Close();
        };
        Root.KeyboardAccelerators.Add(escape);

        Root.Loaded += (_, _) => KeyBox.Focus(FocusState.Programmatic);
        Closed += (_, _) => closing.Cancel();
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    private async void OnSetUp(object sender, RoutedEventArgs e)
    {
        if (checking) return;
        ErrorBar.IsOpen = false;
        checking = true;
        Busy.IsActive = true;
        SetUpButton.IsEnabled = false;
        try
        {
            var serverUrl = ServerBox.Visibility == Visibility.Visible ? ServerBox.Text : null;
            var portal = await client.EnrollWithKeyAsync(KeyBox.Text, serverUrl, closing.Token);
            Log.Info($"Set up with a typed enrollment key for {portal.CompanyName}");
            Completed?.Invoke();
            MessageBoxes.Info(config.AppName, SetupForm.Done(portal));
            Close();
        }
        catch (OperationCanceledException)
        {
            // The window was closed while the key was being checked.
        }
        catch (ClearPathException exception)
        {
            ErrorBar.Message = SetupForm.Failure(exception);
            ErrorBar.IsOpen = true;
            KeyBox.Focus(FocusState.Programmatic);
        }
        finally
        {
            checking = false;
            Busy.IsActive = false;
            SetUpButton.IsEnabled = true;
        }
    }
}
