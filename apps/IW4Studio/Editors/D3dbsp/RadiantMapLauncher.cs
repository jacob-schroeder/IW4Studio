using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace IW4.Studio.Desktop.Editors.D3dbsp;

internal static partial class RadiantMapLauncher
{
    private const string ObjectiveC = "/usr/lib/libobjc.A.dylib";
    private const string RadiantBundle = "io.github.jacob-schroeder.iw4radiant";
    private const string LocalRadiantBundle = "io.github.jacob-schroeder.iw4radiant.local";

    internal static bool IsInstalled() => FindApplication() is not null;

    internal static async Task OpenAsync(string fastFile, string assetName)
    {
        string application = FindApplication() ??
            throw new InvalidOperationException("Install IW4 Radiant to open this map.");
        if (!await SupportsMapRecoveryAsync(application))
        {
            string? local = OperatingSystem.IsMacOS() ? FindMacApplication(LocalRadiantBundle) : null;
            if (local is null || local == application || !await SupportsMapRecoveryAsync(local))
                throw new InvalidOperationException("Update IW4 Radiant to open fastfile maps from Studio.");
            application = local;
        }
        var start = new ProcessStartInfo("/usr/bin/open")
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            ArgumentList = { "-n", "-a", application, "--args", "--recover-map", fastFile, assetName }
        };
        using Process process = Process.Start(start) ??
            throw new InvalidOperationException("IW4 Radiant could not start.");
        Task<string> error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        string diagnostic = (await error).Trim();
        if (process.ExitCode != 0)
            throw new InvalidOperationException(diagnostic.Length == 0
                ? "IW4 Radiant could not start."
                : $"IW4 Radiant could not start. {diagnostic}");
    }

    private static async Task<bool> SupportsMapRecoveryAsync(string application)
    {
        var start = new ProcessStartInfo(Path.Combine(application, "Contents", "MacOS", "IW4.Radiant.Desktop"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            ArgumentList = { "--d3dbsp-linker" }
        };
        using Process process = Process.Start(start) ??
            throw new InvalidOperationException("IW4 Radiant could not check its map recovery support.");
        Task<string> usage = process.StandardError.ReadToEndAsync();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            await process.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            if (!process.HasExited) process.Kill();
            await process.WaitForExitAsync();
            throw new InvalidOperationException("IW4 Radiant did not respond to its map command. Update or reinstall IW4 Radiant.");
        }
        return process.ExitCode == 2 &&
            (await usage).Contains("--d3dbsp-linker recover-map ", StringComparison.Ordinal);
    }

    private static string? FindApplication() => OperatingSystem.IsMacOS()
        ? FindMacApplication(RadiantBundle) ?? FindMacApplication(LocalRadiantBundle)
        : null;

    [SupportedOSPlatform("macos")]
    private static string? FindMacApplication(string identifier)
    {
        // Avalonia has initialized AppKit before the workbench creates an editor.
        nint workspace = Send(objc_getClass("NSWorkspace"), sel_registerName("sharedWorkspace"));
        nint bundleId = SendUtf8(objc_getClass("NSString"), sel_registerName("stringWithUTF8String:"), identifier);
        nint url = SendArgument(workspace, sel_registerName("URLForApplicationWithBundleIdentifier:"), bundleId);
        nint path = Send(url, sel_registerName("path"));
        string? directory = Marshal.PtrToStringUTF8(Send(path, sel_registerName("UTF8String")));
        return Directory.Exists(directory) ? directory : null;
    }

    [LibraryImport(ObjectiveC, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint objc_getClass(string name);

    [LibraryImport(ObjectiveC, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint sel_registerName(string name);

    [LibraryImport(ObjectiveC, EntryPoint = "objc_msgSend")]
    private static partial nint Send(nint receiver, nint selector);

    [LibraryImport(ObjectiveC, EntryPoint = "objc_msgSend")]
    private static partial nint SendArgument(nint receiver, nint selector, nint argument);

    [LibraryImport(ObjectiveC, EntryPoint = "objc_msgSend", StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint SendUtf8(nint receiver, nint selector, string argument);
}
