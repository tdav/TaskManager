using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace TaskManager.Services;

// Avalonia's macOS WindowImpl.SetIcon is empty. Set the running app's Dock image
// on the UI thread without changing the signed bundle or the Finder icon.
[SupportedOSPlatform("macos")]
internal static partial class MacDockIcon
{
    private const string ObjC = "/usr/lib/libobjc.A.dylib";

    public static void Set(byte[] png)
    {
        // Reading NSApp avoids creating an NSApplication in a headless process.
        if (!NativeLibrary.TryGetExport(NativeLibrary.GetMainProgramHandle(), "NSApp", out var address))
            return;
        var app = Marshal.ReadIntPtr(address);
        if (app == 0 || png.Length == 0) return;

        var data = InitBytes(Alloc(Class("NSData"), Selector("alloc")),
            Selector("initWithBytes:length:"), png, (nuint)png.Length);
        if (data == 0) return;
        nint image = 0;
        try
        {
            image = InitImage(Alloc(Class("NSImage"), Selector("alloc")), Selector("initWithData:"), data);
            if (image != 0)
                SetImage(app, Selector("setApplicationIconImage:"), image);
        }
        finally
        {
            // NSApplication retains its image. Balance our two alloc calls.
            Release(image, Selector("release"));
            Release(data, Selector("release"));
        }
    }

    [LibraryImport(ObjC, EntryPoint = "objc_getClass", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint Class(string name);
    [LibraryImport(ObjC, EntryPoint = "sel_registerName", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint Selector(string name);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial nint Alloc(nint receiver, nint selector);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial nint InitBytes(nint receiver, nint selector, ReadOnlySpan<byte> bytes, nuint length);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial nint InitImage(nint receiver, nint selector, nint data);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial void SetImage(nint receiver, nint selector, nint image);
    [LibraryImport(ObjC, EntryPoint = "objc_msgSend")]
    private static partial void Release(nint receiver, nint selector);
}
