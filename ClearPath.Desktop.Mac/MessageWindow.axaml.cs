using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using ClearPath.Desktop.Core;

namespace ClearPath.Desktop;

/// <summary>
/// The message box for "mail without a mail program" items: the person types a message and it is sent straight to the
/// item's mail server, with any screenshot or recording attached.
/// </summary>
public partial class MessageWindow : Window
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
            AttachmentNote.IsVisible = true;
        }

        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.IsSendShortcut())
            {
                e.Handled = true;
                OnSend(this, new RoutedEventArgs());
            }
            else if (e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
        }, RoutingStrategies.Tunnel);

        Opened += (_, _) =>
        {
            BodyBox.Focus();
            BodyBox.CaretIndex = BodyBox.Text?.Length ?? 0;
        };
        Closed += (_, _) => closing.Cancel();
    }

    private void OnCancel(object? sender, RoutedEventArgs e) => Close();

    internal async void OnSend(object? sender, RoutedEventArgs e)
    {
        if (sending) return;
        ErrorBar.IsVisible = false;
        if ((BodyBox.Text ?? "").Trim().Length == 0)
        {
            ErrorBarText.Text = MessageForm.EmptyMessage;
            ErrorBar.IsVisible = true;
            BodyBox.Focus();
            return;
        }

        sending = true;
        Busy.IsVisible = true;
        SendButton.IsEnabled = false;
        try
        {
            // Mail needs the full line ending between lines, whatever the text box uses.
            var body = (BodyBox.Text ?? "").ReplaceLineEndings("\r\n");
            await SmtpMail.SendAsync(item, (SubjectBox.Text ?? "").Trim(), body, attachments, closing.Token);
            Log.Info($"\"{item.Text}\" message sent");
            Alerts.Info(config.AppName, MessageForm.Sent);
            Close();
        }
        catch (OperationCanceledException)
        {
            // The window was closed while sending.
        }
        catch (Exception exception)
        {
            Log.Error($"\"{item.Text}\" message could not be sent", exception);
            ErrorBarText.Text = MessageForm.SendFailed;
            ErrorBar.IsVisible = true;
        }
        finally
        {
            sending = false;
            Busy.IsVisible = false;
            SendButton.IsEnabled = true;
        }
    }
}
