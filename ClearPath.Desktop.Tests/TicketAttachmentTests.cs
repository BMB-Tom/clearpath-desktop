using System.Net;
using System.Text;
using ClearPath.Desktop.Core;

namespace ClearPath.Desktop.Tests;

/// <summary>The screen video that follows a ticket: how it is uploaded, and what happens to the ticket when it fails.</summary>
public sealed class TicketAttachmentTests : IDisposable
{
    private const string Server = "https://clearpath.example.com";
    private const string TicketReply = """{ "submissionId": "3f0c9a5e-1111-4222-8333-444455556666", "ticketId": 4821, "status": "synced", "message": "" }""";

    /// <summary>One upload as the portal received it, with the bytes kept exactly.</summary>
    private sealed record Upload(string PathAndQuery, string? ContentType, long? DeclaredLength, byte[] Body, string? DeviceToken);

    /// <summary>A portal that enrolls, takes tickets, and answers uploads from a function.</summary>
    private sealed class Portal(Func<Upload, HttpResponseMessage> onUpload) : HttpMessageHandler
    {
        public List<string> Calls { get; } = [];
        public List<Upload> Uploads { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            lock (Calls) Calls.Add($"{request.Method} {path}");
            if (path == "/api/agent/enroll") return Json(HttpStatusCode.Created, """{ "deviceToken": "token-1", "company": { "name": "Northwind Dental" } }""");
            if (path == "/api/agent/tickets") return Json(HttpStatusCode.Created, TicketReply);
            var upload = new Upload(
                request.RequestUri.PathAndQuery,
                request.Content?.Headers.ContentType?.ToString(),
                request.Content?.Headers.ContentLength,
                request.Content is null ? [] : await request.Content.ReadAsByteArrayAsync(cancellationToken),
                request.Headers.TryGetValues("x-clearpath-device", out var values) ? string.Join(",", values) : null);
            lock (Uploads) Uploads.Add(upload);
            return onUpload(upload);
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string json) => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static readonly TicketRequest Ticket = new(
        "Printer will not print", "Front desk printer shows offline.", "normal", null, null,
        "Marcus Oyelaran", "marcus@example.com", new Dictionary<string, string>(), null);

    private static readonly SystemInfo Computer = new(
        "FRONT-01", ["10.0.0.5"], [], "DC01", @"ACME\marcus", "Marcus Oyelaran", "marcus@example.com", "Windows 11 Pro", "machine-1", "0.1.0");

    private readonly TempFolder folder = new();

    public TicketAttachmentTests() => Directory.CreateDirectory(folder.Path);

    public void Dispose() => folder.Dispose();

    private static CancellationToken Cancel => TestContext.Current.CancellationToken;

    private ClearPathClient Client(HttpMessageHandler portal) =>
        new(new AppConfig { ServerUrl = Server, EnrollmentKey = "cp_key" }, new DeviceTokenStore(folder.File("device.dat")), portal, () => Computer);

    private string VideoFile(string name = "ClearPath-video.mp4", int bytes = 2048)
    {
        var path = folder.File(name);
        var content = new byte[bytes];
        new Random(7).NextBytes(content);
        File.WriteAllBytes(path, content);
        return path;
    }

    [Fact]
    public async Task A_file_is_uploaded_as_it_is_with_its_type_name_and_length()
    {
        var portal = new Portal(_ => Json(HttpStatusCode.Created, """{ "status": "attached" }"""));
        using var client = Client(portal);
        var content = new byte[] { 0, 0, 0, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p', 0xFF, 0x00, 0x80 };

        var attached = await client.AttachAsync("3f0c9a5e-1111-4222-8333-444455556666", "screen video.mp4", "video/mp4", content, Cancel);

        Assert.True(attached);
        var upload = Assert.Single(portal.Uploads);
        Assert.Equal("/api/agent/tickets/3f0c9a5e-1111-4222-8333-444455556666/attachments?fileName=screen%20video.mp4", upload.PathAndQuery);
        Assert.Equal("video/mp4", upload.ContentType);
        Assert.Equal(content.Length, upload.DeclaredLength);
        Assert.Equal(content, upload.Body);
        Assert.Equal("token-1", upload.DeviceToken);
    }

    [Fact]
    public async Task A_file_the_portal_keeps_for_later_is_not_reported_as_attached()
    {
        using var client = Client(new Portal(_ => Json(HttpStatusCode.Accepted, """{ "status": "saved" }""")));

        Assert.False(await client.AttachAsync("sub", "a.mp4", "video/mp4", [1, 2, 3], Cancel));
    }

    [Fact]
    public async Task The_ticket_is_sent_first_and_the_video_follows_it()
    {
        var portal = new Portal(_ => Json(HttpStatusCode.Created, """{ "status": "attached" }"""));
        using var client = Client(portal);
        var video = VideoFile();
        var expected = File.ReadAllBytes(video);

        var (result, videoSent) = await TicketForm.SendAsync(client, Ticket, video, Cancel);

        Assert.Equal(4821, result.TicketId);
        Assert.True(videoSent);
        Assert.Equal(["POST /api/agent/enroll", "POST /api/agent/tickets", "POST /api/agent/tickets/3f0c9a5e-1111-4222-8333-444455556666/attachments"], portal.Calls);
        var upload = Assert.Single(portal.Uploads);
        Assert.EndsWith("?fileName=screen-video.mp4", upload.PathAndQuery);
        Assert.Equal("video/mp4", upload.ContentType);
        Assert.Equal(expected, upload.Body);
        Assert.False(File.Exists(video)); // the temporary recording is removed once sent
        Assert.Equal(("Ticket #4821 created", "The help desk has your request and will be in touch."), TicketForm.Done(result, videoSent));
    }

    [Fact]
    public async Task A_Mac_recording_is_sent_as_QuickTime()
    {
        var portal = new Portal(_ => Json(HttpStatusCode.Created, """{ "status": "attached" }"""));
        using var client = Client(portal);

        await TicketForm.SendAsync(client, Ticket, VideoFile("ClearPath-recording.mov"), Cancel);

        var upload = Assert.Single(portal.Uploads);
        Assert.EndsWith("?fileName=screen-video.mov", upload.PathAndQuery);
        Assert.Equal("video/quicktime", upload.ContentType);
    }

    [Fact]
    public async Task A_video_that_fails_does_not_fail_the_ticket()
    {
        // If this were reported as a failure the person would send the ticket again and it would be filed twice.
        var portal = new Portal(_ => Json(HttpStatusCode.RequestEntityTooLarge, """{ "error": "The file is too large. The limit is 25 MB.", "code": "attachment_refused" }"""));
        using var client = Client(portal);
        var video = VideoFile();

        var (result, videoSent) = await TicketForm.SendAsync(client, Ticket, video, Cancel);

        Assert.Equal(4821, result.TicketId);
        Assert.False(videoSent);
        Assert.False(File.Exists(video));
        Assert.Equal(("Ticket #4821 created", "The help desk has your request and will be in touch. The video could not be attached."), TicketForm.Done(result, videoSent));
    }

    [Fact]
    public async Task A_video_that_has_gone_missing_does_not_fail_the_ticket()
    {
        var portal = new Portal(_ => Json(HttpStatusCode.Created, """{ "status": "attached" }"""));
        using var client = Client(portal);

        var (result, videoSent) = await TicketForm.SendAsync(client, Ticket, folder.File("never-recorded.mp4"), Cancel);

        Assert.Equal(4821, result.TicketId);
        Assert.False(videoSent);
        Assert.Empty(portal.Uploads);
    }

    [Fact]
    public async Task A_ticket_without_a_video_makes_no_upload()
    {
        var portal = new Portal(_ => throw new InvalidOperationException("No upload was expected."));
        using var client = Client(portal);

        var (_, videoSent) = await TicketForm.SendAsync(client, Ticket, null, Cancel);

        Assert.True(videoSent);
        Assert.Equal(["POST /api/agent/enroll", "POST /api/agent/tickets"], portal.Calls);
    }

    [Fact]
    public void A_recording_is_checked_before_it_is_offered_for_sending()
    {
        Assert.Null(TicketForm.CheckVideo(VideoFile()));
        Assert.Null(TicketForm.CheckVideo(VideoFile("clip.MOV")));
        Assert.Equal(TicketForm.VideoFailed, TicketForm.CheckVideo(null));
        Assert.Equal(TicketForm.VideoFailed, TicketForm.CheckVideo(folder.File("missing.mp4")));
        Assert.Equal(TicketForm.VideoFailed, TicketForm.CheckVideo(VideoFile("empty.mp4", 0)));
        Assert.Equal(TicketForm.VideoFailed, TicketForm.CheckVideo(VideoFile("steps.zip")));

        // One byte over the portal's limit. The file is only given a length; nothing that size is written.
        var tooBig = folder.File("long.mp4");
        using (var stream = File.Create(tooBig)) stream.SetLength(ScreenRecording.MaxBytes + 1);
        Assert.Equal(TicketForm.VideoTooLarge, TicketForm.CheckVideo(tooBig));
        var justFits = folder.File("fits.mp4");
        using (var stream = File.Create(justFits)) stream.SetLength(ScreenRecording.MaxBytes);
        Assert.Null(TicketForm.CheckVideo(justFits));
    }

    [Fact]
    public void The_form_can_show_a_message_beside_the_video()
    {
        Assert.Contains("video", TicketForm.Fields);
        var (byField, bar) = TicketForm.PlaceErrors(new Dictionary<string, string> { ["video"] = TicketForm.VideoTooLarge }, "Check the highlighted fields.");
        Assert.Equal([("video", TicketForm.VideoTooLarge)], byField);
        Assert.Null(bar);
    }

    [Fact]
    public void Wording_for_the_recording_window()
    {
        Assert.Equal("0:00", VideoForm.Elapsed(TimeSpan.Zero));
        Assert.Equal("1:05", VideoForm.Elapsed(TimeSpan.FromSeconds(65.9)));
        Assert.Equal("Video attached (3.2 MB)", TicketForm.VideoAttached((long)(3.2 * 1024 * 1024)));
        Assert.Contains("2 minutes", VideoForm.Instructions);
        Assert.Equal(120, ScreenRecording.MaxSeconds);
    }

    [Fact]
    public void Discarding_a_recording_never_throws()
    {
        var video = VideoFile();
        ScreenRecording.Discard(video);
        Assert.False(File.Exists(video));
        ScreenRecording.Discard(video);
        ScreenRecording.Discard(null);
        ScreenRecording.Discard("");
    }
}
