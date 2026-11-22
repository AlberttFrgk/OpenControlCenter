using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using OpenControlCenter.App.Startup;
using OpenControlCenter.Utility;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;

namespace OpenControlCenter.App;

public static class Program
{
    private const int ErrorCancelled = 1223;

    [STAThread]
    private static int Main(string[] args)
    {
        AppLogger.AppFolderName = "OpenControlCenter";
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
        {
            if (e.ExceptionObject is Exception ex)
            {
                AppLogger.Log("AppDomain.UnhandledException", ex);
            }
        };
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            AppLogger.Log("TaskScheduler.UnobservedTaskException", e.Exception);
        };

        NativeMethods.HardenDllSearchOrder();
        LaunchOptions options = LaunchOptions.Parse(args);

        if (options.Uninstall)
        {
            try
            {
                StartupManager.SetRunAtStartup(false);
                AcpiDriverInstaller.UninstallDriver();
            }
            catch (Exception ex)
            {
                AppLogger.Log("Program.Uninstall", ex);
            }
            return 0;
        }

        // If an instance is already running (e.g. launched elevated via Task Scheduler at startup),
        // wake the existing instance and exit immediately. Never prompt for UAC admin elevation if already running!
        if (SingleInstance.IsAlreadyRunning(options.Simulate))
        {
            SingleInstance.WakeExisting(options.Simulate);
            return 0;
        }

        if (!options.Simulate && !IsAdministrator() && TryRelaunchElevated(options))
        {
            return 0;
        }

        using SingleInstance? instance = SingleInstance.TryClaim(options.Simulate, out bool alreadyRunning);
        if (alreadyRunning || instance is null)
        {
            return 0;
        }

        LocalizationManager.Initialize(options.Lang ?? string.Empty, saveToRegistry: !options.Simulate);

        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(initParams =>
        {
            SynchronizationContext.SetSynchronizationContext(
                new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
            _ = new App(options, instance);
        });

        return 0;
    }

    public static bool IsAdministrator()
    {
        try
        {
            using WindowsIdentity identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    public static bool TryRelaunchElevated(LaunchOptions options)
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe))
            {
                return false;
            }

            Process.Start(new ProcessStartInfo(exe, options.ToArguments())
            {
                UseShellExecute = true,
                Verb = "runas"
            })?.Dispose();
            return true;
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
        {
            return false;
        }
        catch (Exception ex)
        {
            AppLogger.Log("Program.TryRelaunchElevated", ex);
            return false;
        }
    }
}
