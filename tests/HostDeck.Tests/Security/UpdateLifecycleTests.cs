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
        public Exception? CheckFails;
        public Task<UpdateInfo?> CheckForUpdatesAsync()
        {
            DuringCheck?.Invoke();
            if (CheckFails is not null) return Task.FromException<UpdateInfo?>(CheckFails);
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

    private static HttpRequestException DnsFailure() =>
        new(HttpRequestError.NameResolutionError, "No such host is known. (api.github.com:443)",
            new System.Net.Sockets.SocketException(11001));

    [Fact]
    public async Task A_dns_failure_points_to_the_network_and_not_to_a_missing_token()
    {
        var (vm, dialogs, _, store) = Create();
        vm.Settings.UpdateSource = UpdateService.DefaultSource;   // GitHub, kein Token gespeichert
        var client = new TestClient { CheckFails = DnsFailure() };
        var service = new UpdateService(vm, dialogs, store) { CreateClient = _ => client };
        service.Register();

        await service.CheckAsync(interactive: true);

        var error = Assert.Single(dialogs.Errors);
        Assert.Contains("No such host is known", error);
        Assert.Contains("network connection", error);
        Assert.DoesNotContain("token", error, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_token_hint_appears_only_when_GitHub_refuses_access_without_a_token()
    {
        var notFound = new HttpRequestException("Response status code does not indicate success: 404 (Not Found).", null,
            System.Net.HttpStatusCode.NotFound);
        Assert.Contains("access token", UpdateService.FailureHint(notFound, missingToken: true));
        Assert.Contains("access token", UpdateService.FailureHint(new AggregateException(notFound), missingToken: true));
        Assert.Equal("", UpdateService.FailureHint(notFound, missingToken: false));
        Assert.DoesNotContain("token", UpdateService.FailureHint(DnsFailure(), missingToken: true));
        Assert.Equal("", UpdateService.FailureHint(new InvalidDataException("feed damaged"), missingToken: true));
    }
}
