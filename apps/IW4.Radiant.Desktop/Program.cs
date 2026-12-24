using Avalonia;
using IW4.Radiant.Desktop.MapCommands;

namespace IW4.Radiant.Desktop;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args is [MapCommandProcess.CommandLineSwitch, .. var linkerArguments])
        {
            Environment.ExitCode = MapCommandLine.Run(linkerArguments);
            return;
        }
        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            Rendering.SceneModelPreview.Shutdown();
        }
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        return AppBuilder.Configure<App>().UsePlatformDetect();
    }
}
