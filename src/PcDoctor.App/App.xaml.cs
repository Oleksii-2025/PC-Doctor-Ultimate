using System.Globalization;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using PcDoctor.App.Diagnostics;
using PcDoctor.App.Localization;
using PcDoctor.App.Services;
using PcDoctor.App.ViewModels;
using PcDoctor.Application;
using PcDoctor.Core.Abstractions;
using PcDoctor.Infrastructure;
using Serilog;

namespace PcDoctor.App;

/// <summary>
/// Точка входа: логирование → DI-контейнер → база данных → настройки → главное окно.
/// </summary>
[System.Diagnostics.CodeAnalysis.SuppressMessage(
    "Design",
    "CA1001:Types that own disposable fields should be disposable",
    Justification = "WPF Application lives for the whole process; the mutex is released in OnExit.")]
public partial class App
{
    private IHost? _host;

    /// <summary>Логгер с контекстом App; берётся на момент вызова, т.к. Log.Logger настраивается в OnStartup.</summary>
    private static Serilog.ILogger Logger => Log.ForContext<App>();

    private AppPaths? _paths;

    /// <summary>Защита от каскада окон ошибок при повторяющихся исключениях интерфейса.</summary>
    private readonly UnhandledErrorGate _errorGate = new(TimeProvider.System);

    /// <summary>Признак «программа запущена» для установщика; освобождается при выходе.</summary>
    private Mutex? _runningMutex;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _runningMutex = new Mutex(initiallyOwned: false, AppInfo.RunningMutexName);

        _paths = AppPaths.CreateDefault();
        _paths.EnsureCreated();
        ConfigureLogging(_paths);
        RegisterGlobalExceptionHandlers();

        try
        {
            Logger.Information("PC Doctor Ultimate is starting. Data folder: {DataFolder}", _paths.RootDirectory);

            _host = BuildHost(_paths);
            await _host.StartAsync().ConfigureAwait(true);

            var database = _host.Services.GetRequiredService<IDatabaseInitializer>();
            var schemaVersion = await database.InitializeAsync().ConfigureAwait(true);
            Logger.Information("Database ready, schema version {Version}", schemaVersion);

            await _host.Services.GetRequiredService<PreferencesService>().LoadAndApplyAsync().ConfigureAwait(true);

            var window = _host.Services.GetRequiredService<MainWindow>();
            MainWindow = window;
            window.Show();
            _host.Services.GetRequiredService<MainViewModel>().Initialize();

            if (database.RecoveredBackupPath is { } backup)
            {
                // Повреждённая база не удалена — пользователь знает, где её копия.
                MessageBox.Show(
                    window,
                    Localizer.Instance.Format("Error_DatabaseRecovered", Environment.NewLine, backup),
                    Localizer.Instance["App_Title"],
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
        catch (DatabaseBackupException ex)
        {
            // Без проверенной копии база не мигрирована и не изменена — работать с ней дальше нельзя.
            Logger.Fatal(ex, "Database backup before migration failed; the database was not changed");
            ShowError(Localizer.Instance.Format("Error_DatabaseBackupFailed", Environment.NewLine, ex.BackupDirectory ?? string.Empty));
            Shutdown(1);
        }
        catch (DatabaseVersionTooNewException ex)
        {
            Logger.Fatal(ex, "Database was created by a newer version of the program; it was not changed");
            ShowError(Localizer.Instance.Format("Error_DatabaseTooNew", Environment.NewLine, ex.DatabaseVersion, ex.SupportedVersion));
            Shutdown(1);
        }
#pragma warning disable CA1031 // Любая ошибка запуска: сообщить пользователю и корректно завершиться.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            Logger.Fatal(ex, "Startup failed");
            ShowError(Localizer.Instance["Error_Startup"]);
            Shutdown(1);
        }
    }

    /// <summary>
    /// Синхронное завершение: WPF не ждёт async void, поэтому хост, соединения SQLite и журнал
    /// закрываются до выхода из метода.
    /// </summary>
    protected override void OnExit(ExitEventArgs e)
    {
        if (_host is not null)
        {
            try
            {
                // StopAsync выполняется вне потока интерфейса — без риска взаимоблокировки.
                Task.Run(() => _host.StopAsync(TimeSpan.FromSeconds(3))).Wait(TimeSpan.FromSeconds(5));
            }
#pragma warning disable CA1031 // Ошибка остановки не должна мешать закрытию приложения.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                Logger.Warning(ex, "Host did not stop cleanly");
            }
            finally
            {
                _host.Dispose();
            }
        }

        PcDoctor.Infrastructure.Persistence.SqliteConnectionFactory.ReleasePooledConnections();
        Logger.Information("PC Doctor Ultimate exited with code {ExitCode}", e.ApplicationExitCode);
        Log.CloseAndFlush();
        _runningMutex?.Dispose();
        base.OnExit(e);
    }

    private static IHost BuildHost(AppPaths paths)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            DisableDefaults = true,
            ApplicationName = "PcDoctorUltimate",
            ContentRootPath = AppContext.BaseDirectory,
        });

        builder.Services.AddSerilog();

        builder.Services
            .AddApplication()
            .AddInfrastructure(paths);

        // Оболочка WPF
        builder.Services.AddSingleton(Localizer.Instance);
        builder.Services.AddSingleton<ThemeService>();
        builder.Services.AddSingleton<PreferencesService>();
        builder.Services.AddSingleton<IUiDispatcher, WpfUiDispatcher>();
        builder.Services.AddSingleton<CheckResultFormatter>();
        builder.Services.AddSingleton<MainViewModel>();
        builder.Services.AddSingleton<INavigator>(sp => sp.GetRequiredService<MainViewModel>());
        builder.Services.AddSingleton<MainWindow>();

        // Страницы
        builder.Services.AddSingleton<DiagnosticsSessionViewModel>();
        builder.Services.AddSingleton<DashboardViewModel>();
        builder.Services.AddSingleton<DiagnosticsViewModel>();
        builder.Services.AddSingleton<MonitoringViewModel>();
        builder.Services.AddSingleton<CleanupViewModel>();
        builder.Services.AddSingleton<StartupViewModel>();
        builder.Services.AddSingleton<HistoryViewModel>();
        builder.Services.AddSingleton<PcDoctor.App.ActionLog.ActionLogTextFormatter>();
        builder.Services.AddSingleton<ActionLogViewModel>();

        // История и PDF-отчёты
        builder.Services.AddSingleton<PcDoctor.Core.Reports.IReportContentBuilder, PcDoctor.App.Reports.ReportContentBuilder>();
        builder.Services.AddSingleton<IFileDialogService, WpfFileDialogService>();
        builder.Services.AddSingleton<IFileLauncher, ShellFileLauncher>();
        builder.Services.AddSingleton<SettingsViewModel>();

        return builder.Build();
    }

    private static void ConfigureLogging(AppPaths paths)
    {
        Log.Logger = new LoggerConfiguration()
#if DEBUG
            .MinimumLevel.Debug()
#else
            .MinimumLevel.Information()
#endif
            .Enrich.FromLogContext()
            .WriteTo.File(
                Path.Combine(paths.LogsDirectory, "pcdoctor-.log"),
                rollingInterval: RollingInterval.Day,
                retainedFileCountLimit: 14,
                formatProvider: CultureInfo.InvariantCulture,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}")
            .CreateLogger();
    }

    private void RegisterGlobalExceptionHandlers()
    {
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
            Logger.Fatal(args.ExceptionObject as Exception, "Unhandled exception (terminating: {IsTerminating})", args.IsTerminating);
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            Logger.Error(args.Exception, "Unobserved task exception");
            args.SetObserved();
        };
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        // Помечаем обработанной сразу: даже если окно ниже не будет показано, ошибка не должна уронить приложение.
        e.Handled = true;

        var decision = _errorGate.OnError(e.Exception);
        if (decision.LogDetails)
        {
            Logger.Error(e.Exception, "Unhandled UI exception ({Suppressed} identical errors were not logged since the last entry)", decision.SuppressedSinceLastLog);
        }

        // Окно ошибки запускает вложенный цикл сообщений; повторные ошибки в нём (например, при отрисовке)
        // не открывают новые окна — иначе цепочка окон приводит к переполнению стека.
        if (!decision.ShowDialog)
        {
            return;
        }

        // Ошибка может произойти посреди отрисовки или разметки, когда обработка диспетчера приостановлена:
        // модальное окно, открытое прямо здесь, не получает сообщения и не закрывается. Поэтому окно показывается
        // после завершения текущего прохода отрисовки.
        Dispatcher.BeginInvoke(DispatcherPriority.Background, () =>
        {
            try
            {
                ShowError(Localizer.Instance["Error_Unhandled"]);
            }
            finally
            {
                _errorGate.DialogClosed();
            }
        });
    }

    private void ShowError(string message)
    {
        var logs = _paths?.LogsDirectory ?? string.Empty;
        MessageBox.Show(
            $"{message}{Environment.NewLine}{logs}",
            Localizer.Instance["Error_Title"],
            MessageBoxButton.OK,
            MessageBoxImage.Error);
    }
}
