namespace ClearPath.Desktop.Core;

/// <summary>
/// The rules and wording of the "new support ticket" form, shared by both editions so the form behaves the same on
/// Windows and macOS. Each edition only lays the fields out.
/// </summary>
public static class TicketForm
{
    /// <summary>The urgency choices: the value the portal expects, and what the person sees.</summary>
    public static IReadOnlyList<(string Value, string Label)> Urgencies { get; } =
    [
        ("low", "Low — when convenient"),
        ("normal", "Normal"),
        ("high", "High — work is slowed"),
        ("critical", "Critical — work has stopped"),
    ];

    /// <summary>"Normal" is chosen when the form opens.</summary>
    public const int DefaultUrgencyIndex = 1;

    /// <summary>The fields a message can be shown beside, by the portal's own names, in the order they appear on the form.</summary>
    public static IReadOnlyList<string> Fields { get; } =
        ["summary", "description", "urgency", "usersAffected", "contactName", "phone", "contactEmail", "screenshot", "video"];

    public const string SendLabel = "Send ticket";
    public const string SendingLabel = "Sending…";
    public const string SendFailed = "The ticket could not be sent. Try again, or call your IT support.";
    public const string ScreenshotFileName = "screenshot.jpg";

    // --- Screenshot and video ---
    public const string RetakeScreenshotLabel = "Take a new screenshot";
    public const string ScreenshotFailed = "The screenshot could not be taken.";
    public const string RecordVideoLabel = "Record a video";
    public const string RemoveVideoLabel = "Remove video";
    public const string VideoFailed = "The video could not be recorded.";
    public const string VideoTooLarge = "That video is too large to send. Record a shorter one.";
    public const string VideoNotSent = "The video could not be attached.";
    public const string ScreenPermissionNeeded =
        "ClearPath needs permission to record the screen. Turn on ClearPath in the Screen Recording settings that just opened, then quit ClearPath and open it again.";

    /// <summary>How long the form stays out of the way before a new screenshot is taken, so it is not in the picture.</summary>
    public static TimeSpan RetakeDelay { get; } = TimeSpan.FromMilliseconds(400);

    public static string VideoAttached(long bytes) => $"Video attached ({bytes / (1024.0 * 1024.0):0.0} MB)";

    /// <summary>Checks a finished recording. Returns what to tell the person, or null when it can be sent.</summary>
    public static string? CheckVideo(string? path)
    {
        if (path is null || ScreenRecording.ContentType(path) is null || !File.Exists(path)) return VideoFailed;
        var size = new FileInfo(path).Length;
        if (size == 0) return VideoFailed;
        return size > ScreenRecording.MaxBytes ? VideoTooLarge : null;
    }

    public static string Title(AppConfig config) => $"New support ticket — {config.AppName}";

    /// <summary>The checks made before anything is sent. Returns a message per field that needs attention.</summary>
    public static IReadOnlyDictionary<string, string> Validate(string summary, string description, string name, string email)
    {
        var problems = new Dictionary<string, string>();
        if (summary.Trim().Length == 0) problems["summary"] = "Enter a short summary.";
        if (description.Trim().Length == 0) problems["description"] = "Describe the problem.";
        if (name.Trim().Length == 0) problems["contactName"] = "Enter your name.";
        if (email.Trim().Length == 0) problems["contactEmail"] = "Enter your email address.";
        else if (!LooksLikeEmail(email.Trim())) problems["contactEmail"] = "Enter a valid email address.";
        return problems;
    }

    public static TicketRequest BuildRequest(
        string summary, string description, string urgency, string usersAffected, string phone, string name, string email,
        SystemInfo info, NableAgentInfo agent, byte[]? screenshotToSend) =>
        new(
            summary.Trim(),
            description.Trim(),
            urgency,
            NullIfEmpty(usersAffected),
            NullIfEmpty(phone),
            name.Trim(),
            email.Trim(),
            info.ToTicketEnvironment(agent),
            screenshotToSend is null ? null : new TicketScreenshot(ScreenshotFileName, "image/jpeg", Convert.ToBase64String(screenshotToSend)));

    /// <summary>
    /// Sends the ticket and then its video, if there is one. The ticket counts as sent once the portal has it: a video
    /// that fails afterwards is reported in <see cref="Done"/>, never as a failure of the ticket, or the person would
    /// send the ticket twice. The recording is removed either way.
    /// </summary>
    public static async Task<(TicketResult Result, bool VideoSent)> SendAsync(
        ClearPathClient client, TicketRequest request, string? videoPath, CancellationToken cancellation = default)
    {
        var result = await client.SubmitTicketAsync(request, cancellation);
        if (videoPath is null) return (result, true);
        try
        {
            var contentType = ScreenRecording.ContentType(videoPath) ?? throw new IOException("Not a video file this app records.");
            var content = await File.ReadAllBytesAsync(videoPath, cancellation);
            await client.AttachAsync(result.SubmissionId, "screen-video" + Path.GetExtension(videoPath), contentType, content, cancellation);
            return (result, true);
        }
        catch (Exception exception) when (exception is ClearPathException or IOException or UnauthorizedAccessException)
        {
            Log.Error("The ticket was sent, but its video was not", exception);
            return (result, false);
        }
        finally
        {
            ScreenRecording.Discard(videoPath);
        }
    }

    /// <summary>What the person is told once the portal has taken the ticket.</summary>
    public static (string Title, string Message) Done(TicketResult result, bool videoSent = true)
    {
        var note = videoSent ? "" : " " + VideoNotSent;
        if (result.TicketId is { } number) return ($"Ticket #{number} created", "The help desk has your request and will be in touch." + note);
        return ("Request received", (string.IsNullOrWhiteSpace(result.Message)
            ? "Your request is saved and will reach the help desk shortly."
            : result.Message) + note);
    }

    public static string LogLine(TicketResult result) =>
        $"Ticket submitted: {(result.TicketId is { } id ? $"#{id}" : result.SubmissionId)} ({result.Status})";

    /// <summary>
    /// Sorts a failure's messages: those for a field on the form go beside that field, and the rest go in the bar
    /// above the buttons. The general message is only shown when no field took one.
    /// </summary>
    public static (IReadOnlyList<(string Field, string Message)> ByField, string? Bar) PlaceErrors(IReadOnlyDictionary<string, string> fields, string? general)
    {
        var placed = Fields
            .Where(field => fields.TryGetValue(field, out var text) && !string.IsNullOrWhiteSpace(text))
            .Select(field => (field, fields[field]))
            .ToList();
        var leftover = string.Join(" ", fields.Where(pair => !Fields.Contains(pair.Key)).Select(pair => pair.Value));
        var bar = placed.Count > 0 && leftover.Length == 0 ? null : (leftover.Length > 0 ? leftover : general);
        return (placed, string.IsNullOrWhiteSpace(bar) ? null : bar);
    }

    public static bool LooksLikeEmail(string value)
    {
        var at = value.IndexOf('@');
        return at > 0 && at == value.LastIndexOf('@') && value.IndexOf('.', at) > at + 1 && !value.EndsWith('.') && !value.Any(char.IsWhiteSpace);
    }

    private static string? NullIfEmpty(string text) => text.Trim().Length == 0 ? null : text.Trim();
}

/// <summary>The wording of the first-run setup window, shared by both editions.</summary>
public static class SetupForm
{
    public const string Explanation = "Enter the enrollment key for this company. Your IT support has it.";
    public const string KeyRejected = "That key was not accepted. Check it and try again.";

    public static string Title(AppConfig config) => $"Set up {config.AppName}";

    public static string Failure(ClearPathException exception) => exception.Code == "invalid_enrollment_key" ? KeyRejected : exception.Message;

    public static string Done(PortalInfo portal) =>
        portal.CompanyName.Length > 0 ? $"This computer is now set up for {portal.CompanyName}." : "This computer is now set up.";
}

/// <summary>The wording of the "mail without a mail program" window, shared by both editions.</summary>
public static class MessageForm
{
    public const string EmptyMessage = "Enter a message.";
    public const string Sent = "The email was successfully sent.";
    public const string SendFailed = "The email could not be sent. Try again, or contact your IT support another way.";

    public static string Title(AppConfig config, MenuItemConfig item) => $"{item.Text} — {config.AppName}";

    public static string AttachmentNote(IReadOnlyList<string> attachments) => "Attached: " + string.Join(", ", attachments.Select(Path.GetFileName));
}

/// <summary>The wording of the small window shown while a ticket's screen video is being recorded, shared by both editions.</summary>
public static class VideoForm
{
    public const string Heading = "Recording your screen";
    public const string Saving = "Saving the video…";
    public const string StopLabel = "Stop";
    public const string CancelLabel = "Cancel";

    public static string Instructions => $"Show what goes wrong, then choose Stop. Recording stops by itself after {ScreenRecording.MaxSeconds / 60} minutes.";

    public static string Title(AppConfig config) => $"{Heading} — {config.AppName}";

    /// <summary>The running time shown beside the heading, as minutes and seconds.</summary>
    public static string Elapsed(TimeSpan time) => $"{(int)time.TotalMinutes}:{time.Seconds:00}";
}

/// <summary>The wording of the small "record the problem" window, shared by both editions.</summary>
public static class RecordForm
{
    public const string Heading = "Record the problem";
    public const string Instructions = "Choose Start, repeat what went wrong, then choose Stop.";
    public const string RecordingHeading = "Recording…";
    public const string RecordingInstructions = "Repeat what went wrong, then choose Stop.";
    public const string Saving = "Saving the recording…";
    public const string StartLabel = "Start";
    public const string StopLabel = "Stop";

    public static string Title(AppConfig config) => $"{Heading} — {config.AppName}";
}
