using System.Runtime.InteropServices;
using Silk.NET.Core.Contexts;
using Silk.NET.WebGPU;
using Silk.NET.WebGPU.Extensions.WGPU;

namespace IW4.Render.WebGpu.Graphics;

internal sealed unsafe class GpuDevice : IDisposable
{
    private readonly Wgpu _native;
    private readonly PfnErrorCallback _errors;
    private readonly PfnDeviceLostCallback _lost;
    private Instance* _instance;
    private Adapter* _adapter;
    private Surface* _surface;
    private Texture* _acquired;
    private uint _width;
    private uint _height;
    private bool _configured;
    private bool _disposed;
    private string? _failure;

    internal WebGPU Api { get; }
    internal Device* Device { get; private set; }
    internal Queue* Queue { get; private set; }
    internal string Description { get; private set; } = "";
    internal TextureFormat SurfaceFormat { get; private set; } = TextureFormat.Rgba8Unorm;
    internal uint Samples { get; private set; } = 4;
    internal bool IsAppleSiliconMetal { get; private set; }
    internal bool SupportsBc { get; private set; }
    internal bool SupportsGpuTimestamps { get; private set; }
    internal bool NanosecondTimestamps => IsAppleSiliconMetal;

    internal GpuDevice(INativeWindow? native = null, nint metalLayer = 0)
    {
        Api = WebGPU.GetApi();
        _native = new Wgpu(Api.Context);
        _errors = new((type, message, _) => Fail($"{type}: {Text(message)}"));
        _lost = new((reason, message, _) => Fail($"{reason}: {Text(message)}"));
        try
        {
            var descriptor = new InstanceDescriptor();
            _instance = Api.CreateInstance(&descriptor);
            if (_instance == null) throw new InvalidOperationException("No native wgpu instance.");
            if (native is not null)
                CreateSurface(native, metalLayer);
            RequestDevice();
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private void CreateSurface(INativeWindow native, nint metalLayer)
    {
        if (OperatingSystem.IsMacOS() && native.Cocoa is not null && metalLayer != 0)
        {
            var metal = new SurfaceDescriptorFromMetalLayer
            {
                Chain = new ChainedStruct { SType = SType.SurfaceDescriptorFromMetalLayer },
                Layer = (void*)metalLayer
            };
            Attach(&metal.Chain);
        }
        else if (OperatingSystem.IsWindows() && native.Win32 is { } win)
        {
            var windows = new SurfaceDescriptorFromWindowsHWND
            {
                Chain = new ChainedStruct { SType = SType.SurfaceDescriptorFromWindowsHwnd },
                Hwnd = (void*)win.Item1,
                Hinstance = (void*)win.Item3
            };
            Attach(&windows.Chain);
        }
        else if (OperatingSystem.IsLinux() && native.Wayland is { } wl)
        {
            var wayland = new SurfaceDescriptorFromWaylandSurface
            {
                Chain = new ChainedStruct { SType = SType.SurfaceDescriptorFromWaylandSurface },
                Display = (void*)wl.Item1,
                Surface = (void*)wl.Item2
            };
            Attach(&wayland.Chain);
        }
        else if (OperatingSystem.IsLinux() && native.X11 is { } x11)
        {
            var xlib = new SurfaceDescriptorFromXlibWindow
            {
                Chain = new ChainedStruct { SType = SType.SurfaceDescriptorFromXlibWindow },
                Display = (void*)x11.Item1,
                Window = (ulong)x11.Item2
            };
            Attach(&xlib.Chain);
        }
        else
        {
            throw new PlatformNotSupportedException($"Unsupported window system {native.Kind}.");
        }
    }

    private void Attach(ChainedStruct* chain)
    {
        var descriptor = new SurfaceDescriptor { NextInChain = chain };
        _surface = Api.InstanceCreateSurface(_instance, &descriptor);
        if (_surface == null) throw new InvalidOperationException($"No surface for {chain->SType}.");
    }

    private void RequestDevice()
    {
        // The bundled wgpu-native implementation completes adapter and device requests synchronously.
        using var adapterCallback = new PfnRequestAdapterCallback((status, adapter, message, _) =>
        {
            if (status == RequestAdapterStatus.Success) _adapter = adapter;
            else Fail($"Adapter {status}: {Text(message)}");
        });
        var options = new RequestAdapterOptions
        {
            CompatibleSurface = _surface,
            PowerPreference = PowerPreference.HighPerformance
        };
        Api.InstanceRequestAdapter(_instance, &options, adapterCallback, null);
        Check();
        if (_adapter == null) throw new InvalidOperationException("Adapter request did not complete.");

        var properties = new AdapterProperties();
        Api.AdapterGetProperties(_adapter, &properties);
        if (properties.AdapterType == AdapterType.Cpu)
            throw new PlatformNotSupportedException("A hardware adapter is required.");

        SupportsBc = Api.AdapterHasFeature(_adapter, FeatureName.TextureCompressionBC);
        IsAppleSiliconMetal = OperatingSystem.IsMacOS() &&
            RuntimeInformation.ProcessArchitecture == Architecture.Arm64 &&
            properties.BackendType == BackendType.Metal;
        SupportsGpuTimestamps = _surface != null && Api.AdapterHasFeature(_adapter, FeatureName.TimestampQuery);
        FeatureName nativeFormats = (FeatureName)NativeFeature.TextureAdapterSpecificFormatFeatures;
        // The audited Apple silicon Metal path supports 2x RGBA8 and depth/stencil.
        bool native2x = IsAppleSiliconMetal && Api.AdapterHasFeature(_adapter, nativeFormats);
        FeatureName* features = stackalloc FeatureName[3];
        uint featureCount = 0;
        if (SupportsBc) features[featureCount++] = FeatureName.TextureCompressionBC;
        if (native2x) features[featureCount++] = nativeFormats;
        if (SupportsGpuTimestamps) features[featureCount++] = FeatureName.TimestampQuery;
        using var deviceCallback = new PfnRequestDeviceCallback((status, device, message, _) =>
        {
            if (status == RequestDeviceStatus.Success) Device = device;
            else Fail($"Device {status}: {Text(message)}");
        });
        var descriptor = new DeviceDescriptor
        {
            RequiredFeatureCount = featureCount,
            RequiredFeatures = featureCount == 0 ? null : features,
            DeviceLostCallback = _lost
        };
        Api.AdapterRequestDevice(_adapter, &descriptor, deviceCallback, null);
        Check();
        if (Device == null) throw new InvalidOperationException("Device request did not complete.");
        Api.DeviceSetUncapturedErrorCallback(Device, _errors, null);
        Queue = Api.DeviceGetQueue(Device);
        if (Queue == null) throw new InvalidOperationException("No GPU queue.");
        Samples = native2x ? 2u : 4u;
        Description = $"wgpu-native {properties.BackendType} {Text(properties.Name)}";
    }

    internal bool TryAttachSurface(INativeWindow native, nint metalLayer)
    {
        if (_disposed || Volatile.Read(ref _failure) is not null)
            return false;
        if (_surface != null)
            throw new InvalidOperationException("The preview device is already attached.");

        CreateSurface(native, metalLayer);
        var caps = new SurfaceCapabilities();
        Api.SurfaceGetCapabilities(_surface, _adapter, &caps);
        try
        {
            return Volatile.Read(ref _failure) is null && SelectFormat(caps) != TextureFormat.Undefined;
        }
        finally
        {
            Api.SurfaceCapabilitiesFreeMembers(caps);
        }
    }

    internal void DetachSurface()
    {
        Release(_acquired);
        _acquired = null;
        if (_configured) Api.SurfaceUnconfigure(_surface);
        if (_surface != null) Api.SurfaceRelease(_surface);
        _surface = null;
        _configured = false;
        SurfaceFormat = TextureFormat.Rgba8Unorm;
    }

    private static TextureFormat SelectFormat(SurfaceCapabilities caps)
    {
        var formats = new ReadOnlySpan<TextureFormat>(caps.Formats, checked((int)caps.FormatCount));
        return formats.Contains(TextureFormat.Bgra8Unorm) ? TextureFormat.Bgra8Unorm
            : formats.Contains(TextureFormat.Rgba8Unorm) ? TextureFormat.Rgba8Unorm
            : formats.Contains(TextureFormat.Bgra8UnormSrgb) ? TextureFormat.Bgra8UnormSrgb
            : formats.Contains(TextureFormat.Rgba8UnormSrgb) ? TextureFormat.Rgba8UnormSrgb
            : TextureFormat.Undefined;
    }

    private void ConfigureSurface(uint width, uint height)
    {
        var caps = new SurfaceCapabilities();
        Api.SurfaceGetCapabilities(_surface, _adapter, &caps);
        try
        {
            SurfaceFormat = SelectFormat(caps);
            if (SurfaceFormat == TextureFormat.Undefined)
                throw new PlatformNotSupportedException("No supported 8-bit RGBA or BGRA surface format.");
            var modes = new ReadOnlySpan<PresentMode>(caps.PresentModes, checked((int)caps.PresentModeCount));
            var config = new SurfaceConfiguration
            {
                Device = Device,
                Format = SurfaceFormat,
                Usage = TextureUsage.RenderAttachment,
                Width = width,
                Height = height,
                AlphaMode = CompositeAlphaMode.Auto,
                PresentMode = modes.Contains(PresentMode.Immediate) ? PresentMode.Immediate : PresentMode.Fifo
            };
            Api.SurfaceConfigure(_surface, &config);
            _configured = true;
            _width = width;
            _height = height;
            Check();
        }
        finally
        {
            Api.SurfaceCapabilitiesFreeMembers(caps);
        }
    }

    internal Texture* Acquire(int width, int height)
    {
        Check();
        if (_surface == null) throw new InvalidOperationException("This device has no presentation surface.");
        if (_acquired != null) throw new InvalidOperationException("Present the current surface texture before acquiring another.");
        if (width <= 0 || height <= 0) return null;
        uint newWidth = checked((uint)width);
        uint newHeight = checked((uint)height);
        if (!_configured || _width != newWidth || _height != newHeight)
            ConfigureSurface(newWidth, newHeight);

        var output = new SurfaceTexture();
        Api.SurfaceGetCurrentTexture(_surface, &output);
        try { Check(); }
        catch
        {
            Release(output.Texture);
            throw;
        }
        switch (output.Status)
        {
            case SurfaceGetCurrentTextureStatus.Success when output.Texture != null:
                _acquired = output.Texture;
                return _acquired;
            case SurfaceGetCurrentTextureStatus.Timeout:
                Release(output.Texture);
                return null;
            case SurfaceGetCurrentTextureStatus.Outdated:
            case SurfaceGetCurrentTextureStatus.Lost:
                Release(output.Texture);
                ConfigureSurface(newWidth, newHeight);
                return null;
            default:
                Release(output.Texture);
                throw new InvalidOperationException($"Surface acquisition failed: {output.Status}.");
        }
    }

    internal void Present()
    {
        if (_acquired == null) throw new InvalidOperationException("No surface texture is acquired.");
        try
        {
            Check();
            Api.SurfacePresent(_surface);
            Check();
        }
        finally
        {
            Release(_acquired);
            _acquired = null;
        }
    }

    internal void Poll()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _native.DevicePoll(Device, false, null);
        Check();
    }

    // Pending map callbacks must be delivered before releasing their delegates,
    // even if an uncaptured error has already marked the device as failed.
    internal void Drain()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _native.DevicePoll(Device, true, null);
    }

    internal void Submit(CommandEncoder* encoder)
    {
        Check();
        if (encoder == null) throw new ArgumentNullException(nameof(encoder));
        var descriptor = new CommandBufferDescriptor();
        CommandBuffer* commands = Api.CommandEncoderFinish(encoder, &descriptor);
        try
        {
            Check();
            if (commands == null) throw new InvalidOperationException("Command encoding failed.");
            Api.QueueSubmit(Queue, 1, &commands);
            Check();
        }
        finally
        {
            if (commands != null) Api.CommandBufferRelease(commands);
        }
    }

    internal void Check()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Volatile.Read(ref _failure) is { } failure)
            throw new InvalidOperationException(failure);
    }

    private void Fail(string failure) => Interlocked.CompareExchange(ref _failure, failure, null);

    private static string? Text(byte* value) => Marshal.PtrToStringUTF8((nint)value);

    private void Release(Texture* texture)
    {
        if (texture != null) Api.TextureRelease(texture);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        DetachSurface();
        if (Queue != null) Api.QueueRelease(Queue);
        if (Device != null)
        {
            Api.DeviceDestroy(Device);
            Api.DeviceRelease(Device);
        }
        if (_adapter != null) Api.AdapterRelease(_adapter);
        if (_instance != null) Api.InstanceRelease(_instance);
        _lost.Dispose();
        _errors.Dispose();
        _native.Dispose();
        Api.Dispose();
    }
}
