using System.Drawing;
using System.Runtime.InteropServices;
using ClearPath.Desktop.Core;
using static ClearPath.Desktop.NativeMethods;

namespace ClearPath.Desktop;

/// <summary>
/// The icon in the Windows notification area. WinUI 3 does not provide one, so this owns a hidden Win32 window that
/// receives the icon's clicks and shows its right-click menu.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private const uint CallbackMessage = WM_APP + 1;
    private const string WindowClassName = "ClearPath.Desktop.TrayWindow";

    private readonly WindowProcedure windowProcedure; // kept in a field so the delegate is not collected while Windows holds it
    private readonly IntPtr window;
    private readonly uint taskbarCreatedMessage;
    private readonly List<(string Text, Action Action)?> menu = [];
    private IntPtr icon;
    private bool ownsIcon;
    private string tooltip = "";
    private bool added;

    /// <summary>Raised on a left click or keyboard activation.</summary>
    public event Action? Clicked;

    /// <summary>Raised when the person clicks a notification shown with <see cref="Notify"/>.</summary>
    public event Action? NotificationClicked;

    public TrayIcon()
    {
        windowProcedure = HandleMessage;
        var instance = GetModuleHandleW(null);
        var windowClass = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(windowProcedure),
            hInstance = instance,
            lpszClassName = WindowClassName,
        };
        RegisterClassExW(ref windowClass);
        // An ordinary hidden window rather than a message-only one, because only top-level windows are told when
        // Explorer restarts and the icon has to be added again.
        window = CreateWindowExW(0, WindowClassName, "ClearPath", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, instance, IntPtr.Zero);
        taskbarCreatedMessage = RegisterWindowMessageW("TaskbarCreated");
    }

    /// <summary>Sets the right-click menu. A null entry is a separator.</summary>
    public void SetMenu(IEnumerable<(string Text, Action Action)?> items)
    {
        menu.Clear();
        menu.AddRange(items);
    }

    /// <summary>Shows or updates the icon and its hover text for the given agent status.</summary>
    public void Update(AgentStatus status, string hoverText, string? customIconPath)
    {
        var size = GetSystemMetrics(SM_CXSMICON);
        var newIcon = IntPtr.Zero;
        var newOwnsIcon = true;
        if (!string.IsNullOrWhiteSpace(customIconPath) && File.Exists(customIconPath))
            newIcon = LoadImageW(IntPtr.Zero, customIconPath, IMAGE_ICON, size, size, LR_LOADFROMFILE);
        if (newIcon == IntPtr.Zero) newIcon = LoadBuiltInIcon(status, size);

        var previous = icon;
        var previousOwned = ownsIcon;
        icon = newIcon;
        ownsIcon = newOwnsIcon;
        tooltip = hoverText.Length > 127 ? hoverText[..127] : hoverText;
        Publish();
        if (previous != IntPtr.Zero && previousOwned) DestroyIcon(previous);
    }

    /// <summary>Shows a Windows notification from the icon. It is not shown during a presentation or Do Not Disturb.</summary>
    public void Notify(string title, string text)
    {
        if (!added) return;
        var data = new NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = window,
            uID = 1,
            uFlags = NIF_INFO,
            szTip = "",
            szInfo = text.Length > 255 ? text[..255] : text,
            szInfoTitle = title.Length > 63 ? title[..63] : title,
            dwInfoFlags = NIIF_INFO | NIIF_RESPECT_QUIET_TIME,
        };
        if (!Shell_NotifyIconW(NIM_MODIFY, ref data)) Log.Error("The notification could not be shown.");
    }

    private void Publish()
    {
        var data = new NOTIFYICONDATAW
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(),
            hWnd = window,
            uID = 1,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP,
            uCallbackMessage = CallbackMessage,
            hIcon = icon,
            szTip = tooltip,
            szInfo = "",
            szInfoTitle = "",
            uVersion = NOTIFYICON_VERSION_4,
        };
        if (added && Shell_NotifyIconW(NIM_MODIFY, ref data)) return;
        added = Shell_NotifyIconW(NIM_ADD, ref data);
        if (added) Shell_NotifyIconW(NIM_SETVERSION, ref data);
        else Log.Error("The notification area icon could not be added (Explorer may not be running yet).");
    }

    private IntPtr HandleMessage(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam)
    {
        try
        {
            if (message == CallbackMessage)
            {
                // With version 4 behaviour the event is in the low word of lParam.
                switch ((int)(lParam.ToInt64() & 0xFFFF))
                {
                    case NIN_SELECT:
                    case NIN_KEYSELECT:
                        Clicked?.Invoke();
                        break;
                    case WM_CONTEXTMENU:
                        ShowMenu();
                        break;
                    case NIN_BALLOONUSERCLICK:
                        NotificationClicked?.Invoke();
                        break;
                }
                return IntPtr.Zero;
            }
            if (message == taskbarCreatedMessage && icon != IntPtr.Zero)
            {
                added = false; // Explorer restarted and forgot the icon
                Publish();
                return IntPtr.Zero;
            }
        }
        catch (Exception exception)
        {
            Log.Error("Tray icon message handling failed", exception);
        }
        return DefWindowProcW(handle, message, wParam, lParam);
    }

    private void ShowMenu()
    {
        if (menu.Count == 0) return;
        var popup = CreatePopupMenu();
        try
        {
            for (var index = 0; index < menu.Count; index++)
            {
                if (menu[index] is { } item) AppendMenuW(popup, MF_STRING, (UIntPtr)(uint)(index + 1), item.Text);
                else AppendMenuW(popup, MF_SEPARATOR, UIntPtr.Zero, null);
            }
            GetCursorPos(out var cursor);
            // Without these two calls the menu would not close when the user clicks elsewhere.
            SetForegroundWindow(window);
            var chosen = TrackPopupMenuEx(popup, TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_NONOTIFY, cursor.X, cursor.Y, window, IntPtr.Zero);
            PostMessageW(window, WM_NULL, IntPtr.Zero, IntPtr.Zero);
            if (chosen > 0 && chosen <= menu.Count && menu[(int)chosen - 1] is { } selected) selected.Action();
        }
        finally
        {
            DestroyMenu(popup);
        }
    }

    /// <summary>
    /// The built-in icon: the BMB ClearPath wordmark, with a red badge when the agent has failed and a grey tile when
    /// its state is unknown, so the state is readable without relying on colour alone. The three icon files are made
    /// by tools\make-icon.ps1 and each holds every size the notification area asks for.
    /// </summary>
    private static IntPtr LoadBuiltInIcon(AgentStatus status, int size)
    {
        var name = status switch
        {
            AgentStatus.Failed => "clearpath-failed.ico",
            AgentStatus.Unknown => "clearpath-unknown.ico",
            _ => "clearpath.ico",
        };
        var path = Path.Combine(AppContext.BaseDirectory, "Assets", name);
        var loaded = File.Exists(path) ? LoadImageW(IntPtr.Zero, path, IMAGE_ICON, size, size, LR_LOADFROMFILE) : IntPtr.Zero;
        if (loaded != IntPtr.Zero) return loaded;

        // The file is missing or unreadable: show a plain tile rather than an empty space in the notification area.
        Log.Error($"The icon file {path} could not be loaded.");
        using var bitmap = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(status switch
            {
                AgentStatus.Failed => Color.FromArgb(255, 214, 40, 40),
                AgentStatus.Unknown => Color.FromArgb(255, 90, 98, 112),
                _ => Color.FromArgb(255, 17, 18, 19),
            });
        }
        return bitmap.GetHicon();
    }

    public void Dispose()
    {
        if (added)
        {
            var data = new NOTIFYICONDATAW { cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATAW>(), hWnd = window, uID = 1, szTip = "", szInfo = "", szInfoTitle = "" };
            Shell_NotifyIconW(NIM_DELETE, ref data);
            added = false;
        }
        if (icon != IntPtr.Zero && ownsIcon) DestroyIcon(icon);
        icon = IntPtr.Zero;
        if (window != IntPtr.Zero) DestroyWindow(window);
    }
}
