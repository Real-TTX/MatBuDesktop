using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace MatBuDesktop;

/// <summary>The icon in the Dock: there while the window is open, gone while MatBu only sits in the menu bar.</summary>
[SupportedOSPlatform("macos")]
internal static class MacDock
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";
    private const long Regular = 0;
    private const long Accessory = 1;

    public static void Show(bool inDock)
    {
        try
        {
            var application = Send(GetClass("NSApplication"), Selector("sharedApplication"));
            if (application == IntPtr.Zero)
            {
                return;
            }

            SendLong(application, Selector("setActivationPolicy:"), inDock ? Regular : Accessory);
            if (inDock)
            {
                SendBool(application, Selector("activateIgnoringOtherApps:"), true);
            }
        }
        catch (Exception exception) when (exception is DllNotFoundException or EntryPointNotFoundException)
        {
            // The window works without an icon in the Dock.
        }
    }

    [DllImport(ObjC, EntryPoint = "objc_getClass")]
    private static extern IntPtr GetClass([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(ObjC, EntryPoint = "sel_registerName")]
    private static extern IntPtr Selector([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern IntPtr Send(IntPtr receiver, IntPtr selector);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static extern bool SendLong(IntPtr receiver, IntPtr selector, long value);

    [DllImport(ObjC, EntryPoint = "objc_msgSend")]
    private static extern void SendBool(IntPtr receiver, IntPtr selector, [MarshalAs(UnmanagedType.I1)] bool value);
}
