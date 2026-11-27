using Microsoft.Extensions.DependencyInjection;
using PcDoctor.Core.Abstractions;
using PcDoctor.Core.Cleanup;
using PcDoctor.Core.Startup;
using PcDoctor.Infrastructure.Startup;
using PcDoctor.Infrastructure.Cleanup;
using PcDoctor.Core.Diagnostics;
using PcDoctor.Infrastructure.Diagnostics;
using PcDoctor.Infrastructure.Persistence;
using PcDoctor.Infrastructure.SystemInfo;

namespace PcDoctor.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services, AppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);

        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IAppPaths>(paths);
        services.AddSingleton(new SqliteConnectionFactory(paths.DatabasePath));
        services.AddSingleton<IDatabaseInitializer, DatabaseMigrator>();
        services.AddSingleton<ISettingsStore, SqliteSettingsStore>();
        services.AddSingleton<IDiagnosticReportRepository, SqliteDiagnosticReportRepository>();
        services.AddSingleton<ISystemOverviewProvider, BasicSystemOverviewProvider>();

        // Мониторинг в реальном времени (только чтение).
        services.AddSingleton<ISystemMetricsReader, Monitoring.WindowsSystemMetricsReader>();

        // Диагностические проверки (только чтение). Порядок регистрации — порядок выполнения:
        // загрузку процессора меряем первой, пока другие проверки не нагружают систему.
        services.AddSingleton<IDiagnosticCheck, CpuLoadCheck>();
        services.AddSingleton<IDiagnosticCheck, MemoryCheck>();
        services.AddSingleton<IDiagnosticCheck, DiskSpaceCheck>();
        services.AddSingleton<IDiagnosticCheck, DriveHealthCheck>();
        services.AddSingleton<IDiagnosticCheck, EventLogCheck>();

        // Очистка: разрешённый каталог мест, политика путей, проверка и удаление файлов.
        services.AddSingleton(sp => KnownFolders.CreatePolicy(sp.GetRequiredService<IAppPaths>()));
        services.AddSingleton<ICleanupTargetCatalog, CleanupTargetCatalog>();
        services.AddSingleton<IFileSystemInspector, WindowsFileSystemInspector>();
        services.AddSingleton<IProcessDetector, RunningProcessDetector>();
        services.AddSingleton<ICleanupScanner, FileSystemCleanupScanner>();
        services.AddSingleton<IFileRemover, RecycleBinFileRemover>();
        services.AddSingleton<IFileRemover, PermanentFileRemover>();
        services.AddSingleton<IRecycleBin, WindowsRecycleBin>();
        // Один экземпляр журнала: запись (IAuditLog) и чтение/очистка (IActionLogStore) — одна таблица audit_log.
        services.AddSingleton<SqliteAuditLog>();
        services.AddSingleton<IAuditLog>(sp => sp.GetRequiredService<SqliteAuditLog>());
        services.AddSingleton<IActionLogStore>(sp => sp.GetRequiredService<SqliteAuditLog>());

        // Автозагрузка: реестр (64-разрядное представление), папки «Автозагрузка», подписи файлов, журнал изменений.
        services.AddSingleton(_ => KnownFolders.CreateStartupFolders());
        services.AddSingleton<IStartupRegistry, WindowsStartupRegistry>();
        services.AddSingleton<IStartupFolderReader, WindowsStartupFolderReader>();
        services.AddSingleton<IExecutableInspector, AuthenticodeInspector>();
        services.AddSingleton<IStartupChangeLog, SqliteStartupChangeLog>();

        // PDF-отчёты.
        services.AddSingleton<PcDoctor.Core.Reports.IPdfReportWriter, Reports.MigraDocPdfReportWriter>();
        return services;
    }
}
