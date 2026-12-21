using System.Net;
using System.Net.Mail;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace ClearPath.Desktop.Core;

/// <summary>Builds mailto: links for the "open a new message" menu items.</summary>
public static class Mailto
{
    public static string Build(string to, string cc, string bcc, string subject, string body)
    {
        var query = new List<string>();
        void Add(string name, string value)
        {
            if (!string.IsNullOrWhiteSpace(value)) query.Add($"{name}={Uri.EscapeDataString(value)}");
        }
        Add("cc", cc);
        Add("bcc", bcc);
        Add("subject", subject);
        Add("body", body.Replace("\r\n", "\n").Replace("\n", "\r\n"));
        // Addresses are left readable; only characters that would break the link are escaped.
        var recipients = string.Join(",", SplitAddresses(to).Select(address => Uri.EscapeDataString(address).Replace("%40", "@")));
        return $"mailto:{recipients}{(query.Count > 0 ? "?" + string.Join("&", query) : "")}";
    }

    public static IReadOnlyList<string> SplitAddresses(string addresses) =>
        addresses.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}

/// <summary>
/// Opens a new message with attachments in the user's desktop mail program through Simple MAPI, as Connect2Help did.
/// It only works when a classic mail program of the same bitness (for example classic Outlook) is installed; callers
/// must handle a false return.
/// </summary>
[SupportedOSPlatform("windows")]
public static class MapiMail
{
    private const int MAPI_LOGON_UI = 0x1;
    private const int MAPI_DIALOG = 0x8;
    private const int MAPI_TO = 1;
    private const int MAPI_CC = 2;
    private const int MAPI_BCC = 3;
    private const int SUCCESS_SUCCESS = 0;
    private const int MAPI_USER_ABORT = 1;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    private struct MapiMessage
    {
        public int Reserved;
        public string? Subject;
        public string? NoteText;
        public string? MessageType;
        public string? DateReceived;
        public string? ConversationId;
        public int Flags;
        public IntPtr Originator;
        public int RecipientCount;
        public IntPtr Recipients;
        public int FileCount;
        public IntPtr Files;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    private struct MapiRecipient
    {
        public int Reserved;
        public int RecipientClass;
        public string? Name;
        public string? Address;
        public int EntryIdSize;
        public IntPtr EntryId;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Ansi)]
    private struct MapiFile
    {
        public int Reserved;
        public int Flags;
        public int Position;
        public string? PathName;
        public string? FileName;
        public IntPtr FileType;
    }

    [DllImport("MAPI32.DLL", CharSet = CharSet.Ansi)]
    private static extern int MAPISendMail(IntPtr session, IntPtr windowHandle, ref MapiMessage message, int flags, int reserved);

    /// <summary>Returns true when the compose window opened (or the user closed it); false when MAPI is unavailable or failed.</summary>
    public static bool Compose(string to, string cc, string bcc, string subject, string body, IReadOnlyList<string> attachmentPaths)
    {
        var recipients = new List<MapiRecipient>();
        void AddRecipients(string addresses, int recipientClass)
        {
            foreach (var address in Mailto.SplitAddresses(addresses))
                recipients.Add(new MapiRecipient { RecipientClass = recipientClass, Name = address, Address = "SMTP:" + address });
        }
        AddRecipients(to, MAPI_TO);
        AddRecipients(cc, MAPI_CC);
        AddRecipients(bcc, MAPI_BCC);
        var files = attachmentPaths.Select(path => new MapiFile { Position = -1, PathName = path, FileName = Path.GetFileName(path) }).ToList();

        var recipientsPointer = IntPtr.Zero;
        var filesPointer = IntPtr.Zero;
        var recipientSize = Marshal.SizeOf<MapiRecipient>();
        var fileSize = Marshal.SizeOf<MapiFile>();
        try
        {
            if (recipients.Count > 0)
            {
                recipientsPointer = Marshal.AllocHGlobal(recipientSize * recipients.Count);
                for (var index = 0; index < recipients.Count; index++)
                    Marshal.StructureToPtr(recipients[index], recipientsPointer + index * recipientSize, false);
            }
            if (files.Count > 0)
            {
                filesPointer = Marshal.AllocHGlobal(fileSize * files.Count);
                for (var index = 0; index < files.Count; index++)
                    Marshal.StructureToPtr(files[index], filesPointer + index * fileSize, false);
            }
            var message = new MapiMessage
            {
                Subject = subject,
                NoteText = body,
                RecipientCount = recipients.Count,
                Recipients = recipientsPointer,
                FileCount = files.Count,
                Files = filesPointer,
            };
            var result = MAPISendMail(IntPtr.Zero, IntPtr.Zero, ref message, MAPI_LOGON_UI | MAPI_DIALOG, 0);
            if (result is SUCCESS_SUCCESS or MAPI_USER_ABORT) return true;
            Log.Error($"MAPI could not open a new message (code {result})");
            return false;
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            Log.Error("MAPI is not available", exception);
            return false;
        }
        finally
        {
            if (recipientsPointer != IntPtr.Zero)
            {
                for (var index = 0; index < recipients.Count; index++) Marshal.DestroyStructure<MapiRecipient>(recipientsPointer + index * recipientSize);
                Marshal.FreeHGlobal(recipientsPointer);
            }
            if (filesPointer != IntPtr.Zero)
            {
                for (var index = 0; index < files.Count; index++) Marshal.DestroyStructure<MapiFile>(filesPointer + index * fileSize);
                Marshal.FreeHGlobal(filesPointer);
            }
        }
    }
}

/// <summary>
/// Opens a new message with files attached in the person's own mail program: through Simple MAPI on Windows, and by
/// asking Mail or Outlook to do it on macOS. Returns false when that cannot be done on this computer, and the caller
/// then starts an ordinary message and shows the person the file to attach.
/// </summary>
public static class MailCompose
{
    public static Task<bool> ComposeAsync(string to, string cc, string bcc, string subject, string body, IReadOnlyList<string> attachmentPaths)
    {
        if (OperatingSystem.IsWindows()) return ComposeWithMapiAsync(to, cc, bcc, subject, body, attachmentPaths);
        if (OperatingSystem.IsMacOS()) return Task.Run(() => MacMail.Compose(to, cc, bcc, subject, body, attachmentPaths));
        return Task.FromResult(false);
    }

    /// <summary>Simple MAPI shows a modal window and must run on its own single-threaded apartment, not the UI thread.</summary>
    [SupportedOSPlatform("windows")]
    private static Task<bool> ComposeWithMapiAsync(string to, string cc, string bcc, string subject, string body, IReadOnlyList<string> attachments)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try
            {
                completion.SetResult(MapiMail.Compose(to, cc, bcc, subject, body, attachments));
            }
            catch (Exception exception)
            {
                Log.Error("MAPI compose failed", exception);
                completion.SetResult(false);
            }
        })
        { IsBackground = true, Name = "ClearPath MAPI" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return completion.Task;
    }
}

/// <summary>Sends a message straight to an SMTP server, for computers with no mail program (Connect2Help's "MailNoClient").</summary>
public static class SmtpMail
{
    public static async Task SendAsync(MenuItemConfig item, string subject, string body, IReadOnlyList<string> attachmentPaths, CancellationToken cancellation = default)
    {
        if (string.IsNullOrWhiteSpace(item.SmtpServer)) throw new InvalidOperationException("No mail server is configured for this item.");
        using var message = new MailMessage
        {
            From = new MailAddress(item.SmtpFrom),
            Subject = subject,
            Body = body,
            BodyEncoding = Encoding.UTF8,
            SubjectEncoding = Encoding.UTF8,
        };
        foreach (var address in Mailto.SplitAddresses(item.MailTo)) message.To.Add(address);
        foreach (var address in Mailto.SplitAddresses(item.MailCc)) message.CC.Add(address);
        foreach (var address in Mailto.SplitAddresses(item.MailBcc)) message.Bcc.Add(address);
        foreach (var path in attachmentPaths) message.Attachments.Add(new Attachment(path));

        using var client = new SmtpClient(item.SmtpServer, item.SmtpPort) { EnableSsl = item.SmtpEnableSsl };
        if (item.SmtpUseDefaultCredentials) client.UseDefaultCredentials = true;
        else if (item.SmtpUsername.Length > 0) client.Credentials = new NetworkCredential(item.SmtpUsername, item.SmtpPassword);
        await client.SendMailAsync(message, cancellation);
    }
}
