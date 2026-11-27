using Microsoft.Extensions.Logging.Abstractions;
using PcDoctor.App.Localization;
using PcDoctor.App.ViewModels;
using PcDoctor.Application.Startup;
using PcDoctor.Core.Startup;

namespace PcDoctor.App.Tests.Startup;

/// <summary>Кнопка «Обновить список» в Автозагрузке: только перечитывает список и убирает устаревшее сообщение.</summary>
[Collection(LocalizerTestGroup.Name)]
public class StartupViewModelRefreshTests
{
    private sealed class FakeStartupService : IStartupService
    {
        public int Scans { get; private set; }

        public int Changes { get; private set; }

        public bool FailScan { get; set; }

        public Task<StartupScanResult> ScanAsync(CancellationToken cancellationToken = default)
        {
            Scans++;
            if (FailScan)
            {
                throw new UnauthorizedAccessException("registry unavailable");
            }

            StartupEntry entry = new(StartupSource.RunUser, "Demo", "demo.exe", null, ExecutableInfo.Missing,
                StartupState.Enabled, null, null, StartupProtection.None, []);
            return Task.FromResult(new StartupScanResult([entry], [], DateTimeOffset.UtcNow));
        }

        public Task<StartupChangeResult> SetEnabledAsync(StartupEntry confirmedEntry, bool enable, CancellationToken cancellationToken = default)
        {
            Changes++;
            return Task.FromResult(new StartupChangeResult(StartupChangeStatus.Success, confirmedEntry));
        }
    }

    private static (StartupViewModel Vm, FakeStartupService Service) Create()
    {
        var service = new FakeStartupService();
        return (new StartupViewModel(service, Localizer.Instance, NullLogger<StartupViewModel>.Instance), service);
    }

    [Fact]
    public void ResultOfAChange_SurvivesTheAutomaticReload_ManualRefreshClearsIt()
    {
        UiThread.Run(async () =>
        {
            var (vm, service) = Create();
            await vm.OnNavigatedToAsync();
            vm.RequestChangeCommand.Execute(vm.Entries.Single());
            await vm.ConfirmChangeCommand.ExecuteAsync(null);

            // После изменения список перечитан автоматически, сообщение о результате осталось.
            Assert.Equal(2, service.Scans);
            Assert.True(vm.HasMessage);
            Assert.True(vm.MessageIsSuccess);

            await vm.RefreshCommand.ExecuteAsync(null);

            Assert.False(vm.HasMessage);
            Assert.Equal(3, service.Scans);
            Assert.Equal(1, service.Changes); // кнопка ничего не меняет
        });
    }

    [Fact]
    public void ManualRefresh_AfterLoadError_ClearsTheErrorWhenListIsRead()
    {
        UiThread.Run(async () =>
        {
            var (vm, service) = Create();
            service.FailScan = true;
            await vm.OnNavigatedToAsync();
            Assert.Equal(Localizer.Instance["Startup_Error"], vm.MessageText);

            service.FailScan = false;
            await vm.RefreshCommand.ExecuteAsync(null);

            Assert.False(vm.HasMessage);
            Assert.Single(vm.Entries);
            Assert.Equal(0, service.Changes);
        });
    }

    [Fact]
    public void ManualRefresh_ThatFails_ShowsOnlyTheNewError()
    {
        UiThread.Run(async () =>
        {
            var (vm, service) = Create();
            await vm.OnNavigatedToAsync();
            vm.RequestChangeCommand.Execute(vm.Entries.Single());
            await vm.ConfirmChangeCommand.ExecuteAsync(null);
            service.FailScan = true;

            await vm.RefreshCommand.ExecuteAsync(null);

            Assert.False(vm.MessageIsSuccess);
            Assert.Equal(Localizer.Instance["Startup_Error"], vm.MessageText);
        });
    }
}
