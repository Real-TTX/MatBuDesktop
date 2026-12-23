using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace MatBuDesktop.Core.Platform;

/// <summary>A program with a window cannot start on a Mac while the display sleeps (Avalonia: "RenderTimer", -6661); one that already runs is not disturbed by it.</summary>
[SupportedOSPlatform("macos")]
public static partial class MacDisplay
{
    private const string CoreGraphics = "/System/Library/Frameworks/CoreGraphics.framework/CoreGraphics";

    public static bool IsAsleep => CGDisplayIsAsleep(CGMainDisplayID()) != 0;

    public static void WaitUntilOn()
    {
        while (IsAsleep) Thread.Sleep(TimeSpan.FromSeconds(2));
    }

    [LibraryImport(CoreGraphics)]
    private static partial uint CGMainDisplayID();

    [LibraryImport(CoreGraphics)]
    private static partial uint CGDisplayIsAsleep(uint display);
}
