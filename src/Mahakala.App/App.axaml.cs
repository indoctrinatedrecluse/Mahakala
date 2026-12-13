using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;
using Mahakala.Core;
using Mahakala.ExtensionHost;

namespace Mahakala.App;

public partial class App : Application
{
    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        var logger = new AppLogger();
        var notifications = new NotificationService();
        RegisterGlobalExceptionHandlers(logger, notifications);

        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var processRunner = new ProcessRunner();
            var compilerResolver = new CompilerResolver(processRunner);
            var extensions = new ExtensionManager(
                Path.Combine(AppContext.BaseDirectory, "extensions"),
                compilerResolver,
                processRunner,
                logger);

            try
            {
                extensions.RefreshAsync().GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                logger.Log(LogLevel.Error, "Startup", $"Extension refresh failed: {ex.Message}");
                notifications.Notify(NotificationSeverity.Error, "Extension Host Error", ex.Message, "ExtensionHost");
            }

            var commands = new CommandRegistry();
            var gitService = new GitService(processRunner, logger);
            var gitHubService = new GitHubService(processRunner, logger);
            var licenseService = new LicenseService(logger);
            var updateService = new UpdateService(logger);
            var solutionService = new SolutionWorkspaceService();
            var settingsService = new SettingsService();
            updateService.CleanupOldInstallers();

            var mainWindow = new MainWindow(extensions, commands, gitService, gitHubService, licenseService, updateService,
                notifications, solutionService, settingsService, processRunner, compilerResolver, logger);
            desktop.MainWindow = mainWindow;
            desktop.Exit += async (_, _) =>
            {
                try
                {
                    await extensions.DisposeAsync();
                }
                catch (Exception ex)
                {
                    logger.Log(LogLevel.Warning, "Shutdown", $"Extension disposal warning: {ex.Message}");
                }
                logger.Dispose();
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static void RegisterGlobalExceptionHandlers(AppLogger logger, NotificationService notifications)
    {
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
            {
                logger.Log(LogLevel.Error, "AppDomain", $"Unhandled exception: {ex}");
                notifications.Notify(NotificationSeverity.Error, "Unexpected Error", ex.Message, "AppDomain");
            }
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            logger.Log(LogLevel.Error, "TaskScheduler", $"Unobserved task exception: {args.Exception}");
            args.SetObserved();
        };

        Dispatcher.UIThread.UnhandledException += (_, args) =>
        {
            logger.Log(LogLevel.Error, "UIThread", $"Unhandled UI exception: {args.Exception}");
            notifications.Notify(NotificationSeverity.Error, "UI Error Recovered", args.Exception.Message, "UI");
            args.Handled = true;
        };
    }
}
