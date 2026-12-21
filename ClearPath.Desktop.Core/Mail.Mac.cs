namespace ClearPath.Desktop.Core;

/// <summary>
/// macOS has no Simple MAPI. The equivalent is to ask the person's mail program, through the system's scripting tool
/// (osascript), to start a new message with the files attached. Apple Mail and classic Outlook for Mac can do that;
/// anything else (and a person who refuses the one-time "ClearPath wants to control Mail" question) makes this return
/// false, and the caller falls back to an ordinary new message.
/// </summary>
internal static class MacMail
{
    private const string OsaScript = "/usr/bin/osascript";

    /// <summary>
    /// Asks which program opens mail links. The answer is that application's path, for example
    /// /System/Applications/Mail.app.
    /// </summary>
    private const string DefaultMailProgramScript = """
        ObjC.import('AppKit');
        var url = $.NSWorkspace.sharedWorkspace.URLForApplicationToOpenURL($.NSURL.URLWithString('mailto:someone@example.com'));
        url.isNil() ? '' : ObjC.unwrap(url.path);
        """;

    // Both scripts take: subject, body, to, cc, bcc (addresses one per line), then one argument per attachment.
    // Values arrive as arguments, never as part of the script text, so nothing in a subject or address can be run.
    internal const string AppleMailScript = """
        on run argv
            set theSubject to item 1 of argv
            set theBody to item 2 of argv
            set toList to paragraphs of (item 3 of argv)
            set ccList to paragraphs of (item 4 of argv)
            set bccList to paragraphs of (item 5 of argv)
            tell application "Mail"
                set theMessage to make new outgoing message with properties {subject:theSubject, content:theBody & return & return, visible:true}
                tell theMessage
                    repeat with anAddress in toList
                        if (anAddress as text) is not "" then make new to recipient at end of to recipients with properties {address:(anAddress as text)}
                    end repeat
                    repeat with anAddress in ccList
                        if (anAddress as text) is not "" then make new cc recipient at end of cc recipients with properties {address:(anAddress as text)}
                    end repeat
                    repeat with anAddress in bccList
                        if (anAddress as text) is not "" then make new bcc recipient at end of bcc recipients with properties {address:(anAddress as text)}
                    end repeat
                    repeat with index from 6 to (count of argv)
                        make new attachment with properties {file name:(POSIX file (item index of argv))} at after the last paragraph
                    end repeat
                end tell
                activate
            end tell
        end run
        """;

    internal const string OutlookScript = """
        on run argv
            set theSubject to item 1 of argv
            set theBody to item 2 of argv
            set toList to paragraphs of (item 3 of argv)
            set ccList to paragraphs of (item 4 of argv)
            set bccList to paragraphs of (item 5 of argv)
            tell application "Microsoft Outlook"
                set theMessage to make new outgoing message with properties {subject:theSubject, plain text content:theBody}
                repeat with anAddress in toList
                    if (anAddress as text) is not "" then make new to recipient at theMessage with properties {email address:{address:(anAddress as text)}}
                end repeat
                repeat with anAddress in ccList
                    if (anAddress as text) is not "" then make new cc recipient at theMessage with properties {email address:{address:(anAddress as text)}}
                end repeat
                repeat with anAddress in bccList
                    if (anAddress as text) is not "" then make new bcc recipient at theMessage with properties {email address:{address:(anAddress as text)}}
                end repeat
                repeat with index from 6 to (count of argv)
                    make new attachment at theMessage with properties {file:(POSIX file (item index of argv))}
                end repeat
                open theMessage
                activate
            end tell
        end run
        """;

    public static bool Compose(string to, string cc, string bcc, string subject, string body, IReadOnlyList<string> attachmentPaths)
    {
        var program = (Tool.Run(OsaScript, ["-l", "JavaScript", "-e", DefaultMailProgramScript]) ?? "").Trim();
        var script = ScriptFor(program);
        if (script is null)
        {
            Log.Info($"No mail program that can take attachments from ClearPath was found (mail links open with \"{program}\").");
            return false;
        }
        // "-" makes osascript read the script from its input; everything after it is handed to the script.
        var opened = Tool.Run(OsaScript, ["-", .. Arguments(to, cc, bcc, subject, body, attachmentPaths)], timeoutMs: 60_000, input: script) is not null;
        if (!opened) Log.Error($"The mail program ({Path.GetFileNameWithoutExtension(program)}) did not open a new message.");
        return opened;
    }

    /// <summary>The script for the program that opens mail links, or null when ClearPath cannot drive that program.</summary>
    internal static string? ScriptFor(string mailProgramPath)
    {
        var name = Path.GetFileName(mailProgramPath.TrimEnd('/'));
        if (name.Equals("Mail.app", StringComparison.OrdinalIgnoreCase)) return AppleMailScript;
        if (name.Equals("Microsoft Outlook.app", StringComparison.OrdinalIgnoreCase)) return OutlookScript;
        return null;
    }

    internal static IReadOnlyList<string> Arguments(string to, string cc, string bcc, string subject, string body, IReadOnlyList<string> attachmentPaths)
    {
        static string Lines(string addresses) => string.Join("\n", Mailto.SplitAddresses(addresses));
        return [subject, body.ReplaceLineEndings("\n"), Lines(to), Lines(cc), Lines(bcc), .. attachmentPaths];
    }
}
