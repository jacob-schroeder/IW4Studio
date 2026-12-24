using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace IW4.Studio.Desktop.Views;

[SupportedOSPlatform("macos")]
internal static partial class CocoaMetalLayerNative
{
    private const string ObjectiveC = "/usr/lib/libobjc.A.dylib";
    private const string Metal = "/System/Library/Frameworks/Metal.framework/Metal";
    private static readonly nint AppKitHandle = NativeLibrary.Load(
        "/System/Library/Frameworks/AppKit.framework/AppKit");
    private static readonly nint MetalHandle = NativeLibrary.Load(Metal);
    private static readonly nint QuartzCoreHandle = NativeLibrary.Load(
        "/System/Library/Frameworks/QuartzCore.framework/QuartzCore");
    private static readonly nint Alloc = Selector("alloc");
    private static readonly nint Init = Selector("init");
    private static readonly nint ContentView = Selector("contentView");
    private static readonly nint WantsLayer = Selector("wantsLayer");
    private static readonly nint Layer = Selector("layer");
    private static readonly nint RetainSelector = Selector("retain");
    private static readonly nint ReleaseSelector = Selector("release");
    private static readonly nint SetWantsLayerSelector = Selector("setWantsLayer:");
    private static readonly nint SetLayerSelector = Selector("setLayer:");
    private static readonly nint SetDeviceSelector = Selector("setDevice:");
    private static readonly nint SetPixelFormatSelector = Selector("setPixelFormat:");
    private static readonly nint SetFramebufferOnlySelector = Selector("setFramebufferOnly:");
    private static readonly nint SetMaximumDrawableCountSelector = Selector("setMaximumDrawableCount:");
    private static readonly nint SetDisplaySyncEnabledSelector = Selector("setDisplaySyncEnabled:");
    private static readonly nint SetAllowsNextDrawableTimeoutSelector = Selector("setAllowsNextDrawableTimeout:");
    private static readonly nint SetDrawableSizeSelector = Selector("setDrawableSize:");

    internal static void EnsureFrameworksLoaded()
    {
        _ = AppKitHandle;
        _ = MetalHandle;
        _ = QuartzCoreHandle;
    }

    internal static nint CreateDefaultDevice() => MTLCreateSystemDefaultDevice();

    private static nint Application => Send(objc_getClass("NSApplication"), Selector("sharedApplication"));

    internal static nint ApplicationDelegate
    {
        get => Send(Application, Selector("delegate"));
        set => SendPointer(Application, Selector("setDelegate:"), value);
    }

    internal static nint CreateLayer()
    {
        nint layerClass = objc_getClass("CAMetalLayer");
        if (layerClass == 0)
            throw new PlatformNotSupportedException("CAMetalLayer is unavailable.");
        nint allocated = Send(layerClass, Alloc);
        if (allocated == 0)
            throw new InvalidOperationException("CAMetalLayer allocation failed.");
        nint initialized = Send(allocated, Init);
        if (initialized == 0)
            throw new InvalidOperationException("CAMetalLayer initialization failed.");
        return initialized;
    }

    internal static nint GetContentView(nint window) => Send(window, ContentView);
    internal static nint GetLayer(nint view) => Send(view, Layer);
    internal static bool GetWantsLayer(nint view) => SendBool(view, WantsLayer);
    internal static void SetLayer(nint view, nint layer) => SendPointer(view, SetLayerSelector, layer);
    internal static void SetWantsLayer(nint view, bool value) => SendBoolArgument(view, SetWantsLayerSelector, value);
    internal static void SetDevice(nint layer, nint device) => SendPointer(layer, SetDeviceSelector, device);
    internal static void SetPixelFormat(nint layer, ulong format) => SendInteger(layer, SetPixelFormatSelector, format);
    internal static void SetFramebufferOnly(nint layer, bool value) => SendBoolArgument(layer, SetFramebufferOnlySelector, value);
    internal static void SetMaximumDrawableCount(nint layer, ulong count) => SendInteger(layer, SetMaximumDrawableCountSelector, count);
    internal static void SetDisplaySyncEnabled(nint layer, bool value) => SendBoolArgument(layer, SetDisplaySyncEnabledSelector, value);
    internal static void SetAllowsNextDrawableTimeout(nint layer, bool value) => SendBoolArgument(layer, SetAllowsNextDrawableTimeoutSelector, value);
    internal static void SetDrawableSize(nint layer, int width, int height) =>
        SendSize(layer, SetDrawableSizeSelector, new CGSize(width, height));
    internal static void Retain(nint value) { if (value != 0) Send(value, RetainSelector); }
    internal static void Release(nint value) { if (value != 0) SendVoid(value, ReleaseSelector); }

    private static nint Selector(string name) => sel_registerName(name);

    [LibraryImport(ObjectiveC, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint objc_getClass(string name);
    [LibraryImport(ObjectiveC, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint sel_registerName(string name);
    [LibraryImport(Metal, EntryPoint = "MTLCreateSystemDefaultDevice")]
    private static partial nint MTLCreateSystemDefaultDevice();
    [LibraryImport(ObjectiveC, EntryPoint = "objc_msgSend")]
    private static partial nint Send(nint receiver, nint selector);
    [LibraryImport(ObjectiveC, EntryPoint = "objc_msgSend")]
    private static partial void SendVoid(nint receiver, nint selector);
    [LibraryImport(ObjectiveC, EntryPoint = "objc_msgSend")]
    [return: MarshalAs(UnmanagedType.I1)]
    private static partial bool SendBool(nint receiver, nint selector);
    [LibraryImport(ObjectiveC, EntryPoint = "objc_msgSend")]
    private static partial void SendBoolArgument(nint receiver, nint selector, [MarshalAs(UnmanagedType.I1)] bool value);
    [LibraryImport(ObjectiveC, EntryPoint = "objc_msgSend")]
    private static partial void SendPointer(nint receiver, nint selector, nint value);
    [LibraryImport(ObjectiveC, EntryPoint = "objc_msgSend")]
    private static partial void SendInteger(nint receiver, nint selector, ulong value);
    [LibraryImport(ObjectiveC, EntryPoint = "objc_msgSend")]
    private static partial void SendSize(nint receiver, nint selector, CGSize value);

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct CGSize(double width, double height)
    {
        private readonly double _width = width;
        private readonly double _height = height;
    }
}
