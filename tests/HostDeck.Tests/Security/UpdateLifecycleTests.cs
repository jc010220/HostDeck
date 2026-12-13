using HostDeck.Desktop;
using HostDeck.Presentation.ViewModels;
using Velopack;
using static HostDeck.Tests.Presentation.MainViewModelTests;

namespace HostDeck.Tests.Security;

public sealed class UpdateLifecycleTests
{
    private sealed class TestClient : IUpdateClient
    {
        public bool IsInstalled => true;
        public string CurrentVersion => "1.0.0";
        public int Downloads, Restarts, Installs;
        public Action? DuringCheck, DuringDownload;
        public Task<UpdateInfo?> CheckForUpdatesAsync()
        {
            DuringCheck?.Invoke();
            return Task.FromResult<UpdateInfo?>(new UpdateInfo(
                new VelopackAsset { Version = SemanticVersion.Parse("2.0.0") }, false, null, []));
        }
        public Task DownloadUpdatesAsync(UpdateInfo info, Action<int> progress, CancellationToken token)
        {
            Downloads++;
            DuringDownload?.Invoke();
            return Task.CompletedTask;
        }
        public void ApplyUpdatesAndRestart(UpdateInfo info) => Restarts++;
        public void ApplyOnExit(UpdateInfo info) => Installs++;
    }

    private static (UpdateService Service, MainViewModel Vm, MemoryStore Store, TestClient Client) Setup()
    {
        var (vm, dialogs, _, store) = Create();
        vm.Settings.AutoUpdate = true;
        vm.Settings.UpdateSource = UpdateService.DefaultSource;
        var client = new TestClient();
        var service = new UpdateService(vm, dialogs, store) { CreateClient = _ => client };
        service.Register();
        return (service, vm, store, client);
    }

    [Theory]
    [InlineData("auto")]
    [InlineData("source")]
    [InlineData("account")]
    public async Task Pending_download_expires_on_configuration_change(string change)
    {
        var (service, vm, store, client) = Setup();
        await service.CheckAsync(interactive: false);
        var oldAction = Assert.Single(vm.AppActions, a => a.Title.StartsWith("Update now")).Run;
        switch (change)
        {
            case "auto": vm.Settings.AutoUpdate = false; break;
            case "source": vm.Settings.UpdateSource = "https://updates.example.org"; break;
            case "account": store.WriteDocument(SettingsViewModel.UpdateTokenDocument, "example-only"); break;
        }
        oldAction();
        service.ApplyOnExit();
        Assert.DoesNotContain(vm.AppActions, a => a.Title.StartsWith("Update now"));
        Assert.Equal(0, client.Restarts + client.Installs);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Changes_during_network_activity_invalidate_the_result(bool duringCheck)
    {
        var (service, vm, _, client) = Setup();
        if (duringCheck) client.DuringCheck = () => vm.Settings.AutoUpdate = false;
        else client.DuringDownload = () => vm.Settings.UpdateSource = null;
        await service.CheckAsync(interactive: false);
        Assert.Equal(duringCheck ? 0 : 1, client.Downloads);
        Assert.DoesNotContain(vm.AppActions, a => a.Title.StartsWith("Update now"));
        service.ApplyOnExit();
        Assert.Equal(0, client.Installs);
    }

    [Fact]
    public async Task Current_automatic_download_is_scheduled_exactly_once_at_exit()
    {
        var (service, _, _, client) = Setup();
        await service.CheckAsync(interactive: false);
        service.ApplyOnExit();
        service.ApplyOnExit();
        Assert.Equal(1, client.Installs);
    }
}
