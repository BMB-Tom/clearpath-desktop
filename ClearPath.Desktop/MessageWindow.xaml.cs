using ClearPath.Desktop.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Input;
using Windows.System;

namespace ClearPath.Desktop;

/// <summary>
/// The message box for "mail without a mail program" items: the person types a message and it is sent straight to the
/// item's mail server, with any screenshot or recording attached.
/// </summary>
public sealed partial class MessageWindow : Window
{
    private readonly AppConfig config;
    private readonly MenuItemConfig item;
    private readonly IReadOnlyList<string> attachments;
    private readonly CancellationTokenSource closing = new();
    private bool sending;

    internal MessageWindow(AppConfig config, MenuItemConfig item, string subject, string body, IReadOnlyList<string> attachments)
    {
        this.config = config;
        this.item = item;
        this.attachments = attachments;
        InitializeComponent();
        this.Prepare(MessageForm.Title(config, item), 520, 520);

        Heading.Text = item.Text;
        SubjectBox.Text = subject;
        BodyBox.Text = body;
        if (attachments.Count > 0)
        {
            AttachmentNote.Text = MessageForm.AttachmentNote(attachments);
            AttachmentNote.Visibility = Visibility.Visible;
        }

        var send = new KeyboardAccelerator { Key = VirtualKey.Enter, Modifiers = VirtualKeyModifiers.Control };
        send.Invoked += (_, e) =>
        {
            e.Handled = true;
            OnSend(this, new RoutedEventArgs());
        };
        Root.KeyboardAccelerators.Add(send);
        var escape = new KeyboardAccelerator { Key = VirtualKey.Escape };
        escape.Invoked += (_, e) =>
        {
            e.Handled = true;
            Close();
        };
        Root.KeyboardAccelerators.Add(escape);

        Root.Loaded += (_, _) =>
        {
            BodyBox.Focus(FocusState.Programmatic);
            BodyBox.Select(BodyBox.Text.Length, 0);
        };
        Closed += (_, _) => closing.Cancel();
    }

    /// <summary>Opens the window in front of whatever the person was doing.</summary>
    public void Show() => this.BringToFront();

    private void OnCancel(object sender, RoutedEventArgs e) => Close();

    private async void OnSend(object sender, RoutedEventArgs e)
    {
        if (sending) return;
        ErrorBar.IsOpen = false;
        if (BodyBox.Text.Trim().Length == 0)
        {
            ErrorBar.Message = MessageForm.EmptyMessage;
            ErrorBar.IsOpen = true;
            BodyBox.Focus(FocusState.Programmatic);
            return;
        }

        sending = true;
        Busy.IsActive = true;
        SendButton.IsEnabled = false;
        try
        {
            // Windows text boxes use a bare carriage return between lines; mail needs the full line ending.
            var body = BodyBox.Text.ReplaceLineEndings("\r\n");
            await SmtpMail.SendAsync(item, SubjectBox.Text.Trim(), body, attachments, closing.Token);
            Log.Info($"\"{item.Text}\" message sent");
            MessageBoxes.Info(config.AppName, MessageForm.Sent);
            Close();
        }
        catch (OperationCanceledException)
        {
            // The window was closed while sending.
        }
        catch (Exception exception)
        {
            Log.Error($"\"{item.Text}\" message could not be sent", exception);
            ErrorBar.Message = MessageForm.SendFailed;
            ErrorBar.IsOpen = true;
        }
        finally
        {
            sending = false;
            Busy.IsActive = false;
            SendButton.IsEnabled = true;
        }
    }
}
