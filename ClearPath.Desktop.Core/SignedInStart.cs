using System.Diagnostics;
using System.Text;
using System.Xml.Linq;

namespace ClearPath.Desktop.Core;

/// <summary>
/// Starts ClearPath for the people who are signed in, from an installer that is not one of them.
///
/// Every install is for the whole computer, so it runs as an administrator or, from the RMM, as the system account.
/// Neither is the person at the desk: a program the installer starts itself would run in the wrong account, and the
/// system account has no desktop to show it on. Without this, a pushed install or update leaves people with no
/// ClearPath until they next sign in.
///
/// Windows: a scheduled task whose principal is the Users group runs in the session of each signed-in person, as
/// that person. It is registered, run once and removed. Its action is "ClearPath --start-detached", which starts the
/// program and ends at once, so the program does not belong to the task and outlives it.
/// macOS: the install script's own step, the LaunchAgent loaded into the console user's session.
/// </summary>
public static class SignedInStart
{
    public const string TaskName = "ClearPath start";

    /// <summary>The well-known id of the local Users group. Its name differs by language; this does not.</summary>
    private const string UsersGroup = "S-1-5-32-545";

    private const string MacLaunchAgent = "/Library/LaunchAgents/" + StartupRegistration.MacIdentifier + ".plist";

    /// <summary>The program in an application folder.</summary>
    public static string ProgramPath(string applicationFolder) =>
        Path.Combine(applicationFolder, OperatingSystem.IsWindows() ? "ClearPath.exe" : "ClearPath");

    /// <summary>The task, as Task Scheduler's XML. Limited rights, no trigger, and gone if it ever hangs.</summary>
    internal static string TaskXml(string programPath)
    {
        XNamespace task = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        return new XDocument(
            new XElement(task + "Task", new XAttribute("version", "1.2"),
                new XElement(task + "RegistrationInfo",
                    new XElement(task + "Description", "Starts ClearPath for the people signed in, after an install or update. Removed as soon as it has run.")),
                new XElement(task + "Principals",
                    new XElement(task + "Principal", new XAttribute("id", "Author"),
                        new XElement(task + "GroupId", UsersGroup),
                        new XElement(task + "RunLevel", "LeastPrivilege"))),
                new XElement(task + "Settings",
                    new XElement(task + "MultipleInstancesPolicy", "Parallel"),
                    new XElement(task + "DisallowStartIfOnBatteries", "false"),
                    new XElement(task + "StopIfGoingOnBatteries", "false"),
                    new XElement(task + "ExecutionTimeLimit", "PT5M"),
                    new XElement(task + "Enabled", "true")),
                new XElement(task + "Actions", new XAttribute("Context", "Author"),
                    new XElement(task + "Exec",
                        new XElement(task + "Command", programPath),
                        new XElement(task + "Arguments", "--start-detached"))))).ToString();
    }

    /// <summary>What "--start-for-signed-in-users" does. Needs an administrator or the system account.</summary>
    public static int StartForSignedInUsers(string applicationFolder)
    {
        var program = ProgramPath(applicationFolder);
        if (!File.Exists(program))
        {
            Console.Error.WriteLine($"{program} was not found.");
            return 3;
        }
        if (OperatingSystem.IsMacOS()) return StartOnMac();
        if (!OperatingSystem.IsWindows())
        {
            Console.Error.WriteLine("Not available on this system.");
            return 1;
        }

        var definition = Path.Combine(Path.GetTempPath(), $"clearpath-start-{Environment.ProcessId}.xml");
        var schtasks = Path.Combine(Environment.SystemDirectory, "schtasks.exe");
        try
        {
            // Task Scheduler reads its XML as UTF-16.
            File.WriteAllText(definition, "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" + TaskXml(program), Encoding.Unicode);
            if (Tool.Run(schtasks, ["/Create", "/TN", TaskName, "/XML", definition, "/F"], 20000) is null)
            {
                Console.Error.WriteLine($"The start task could not be registered. {Platform.AdminHint}");
                return 5;
            }
            var started = Tool.Run(schtasks, ["/Run", "/TN", TaskName], 20000) is not null;
            // The task only has to start the program; give it a moment before it is taken away again.
            if (started) Thread.Sleep(3000);
            Console.WriteLine(started ? "ClearPath was started for the people signed in." : "Nobody is signed in to start ClearPath for. It starts when they sign in.");
            return 0;
        }
        finally
        {
            Tool.Run(schtasks, ["/Delete", "/TN", TaskName, "/F"], 20000);
            try
            {
                File.Delete(definition);
            }
            catch (IOException)
            {
                // Left for the operating system's temp cleanup.
            }
        }
    }

    private static int StartOnMac()
    {
        var user = Tool.Run("/usr/bin/stat", ["-f%Su", "/dev/console"])?.Trim();
        if (string.IsNullOrEmpty(user) || user is "root" or "loginwindow")
        {
            Console.WriteLine("Nobody is signed in to start ClearPath for. It starts when they sign in.");
            return 0;
        }
        var uid = Tool.Run("/usr/bin/id", ["-u", user])?.Trim();
        if (string.IsNullOrEmpty(uid)) return 1;
        // Loading the agent starts it. When it is loaded already, it is started again in place.
        var started = Tool.Run("/bin/launchctl", ["bootstrap", $"gui/{uid}", MacLaunchAgent], 20000) is not null
            || Tool.Run("/bin/launchctl", ["kickstart", $"gui/{uid}/{StartupRegistration.MacIdentifier}"], 20000) is not null;
        Console.WriteLine(started ? $"ClearPath was started for {user}." : $"ClearPath could not be started for {user}. {Platform.AdminHint}");
        return started ? 0 : 5;
    }

    /// <summary>What "--start-detached" does: starts the program on its own and returns straight away.</summary>
    public static int StartDetached(string applicationFolder)
    {
        var program = ProgramPath(applicationFolder);
        using var started = Process.Start(new ProcessStartInfo(program) { UseShellExecute = true, WorkingDirectory = applicationFolder });
        return started is null ? 1 : 0;
    }
}
