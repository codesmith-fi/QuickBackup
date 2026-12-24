using Avalonia;
using System;

namespace QuickBackup;

class Program
{
    // Initialization code. Don't use any Avalonia, third-party APIs or any
    // SynchronizationContext-reliant code before AppMain is called: things aren't initialized
    // yet and stuff might break.
    [STAThread]
    public static void Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--run-tests")
        {
            int exitCode = QuickBackup.Services.EngineTestRunner.RunAllTestsAsync().GetAwaiter().GetResult();
            Environment.Exit(exitCode);
            return;
        }

        // Background modes never initialize Avalonia, so they work without a display
        if (args.Length > 0 && args[0] is "--run-due" or "--daemon")
        {
            Environment.Exit(QuickBackup.Controllers.BackgroundRunner.RunAsync(args[0] == "--daemon").GetAwaiter().GetResult());
            return;
        }

        BuildAvaloniaApp()
            .StartWithClassicDesktopLifetime(args);
    }

    // Avalonia configuration, don't remove; also used by visual designer.
    public static AppBuilder BuildAvaloniaApp()
        => AppBuilder.Configure<App>()
            .UsePlatformDetect()
#if DEBUG
            .WithDeveloperTools()
#endif
            .WithInterFont()
            .LogToTrace();
}
