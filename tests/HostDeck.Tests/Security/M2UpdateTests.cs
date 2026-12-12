using HostDeck.Desktop;
using HostDeck.Presentation.ViewModels;
using static HostDeck.Tests.Presentation.MainViewModelTests;

namespace HostDeck.Tests.Security;

/// <summary>HD-13: „Automatische Updates aus“ heißt: keine Hintergrundprüfung, kein Download ohne Rückfrage.</summary>
public sealed class M2UpdateTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("hostdeck-hd13-").FullName;
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Theory]
    [InlineData(false, false, UpdateService.CheckMode.None)]
    [InlineData(false, true, UpdateService.CheckMode.CheckAndAskBeforeDownload)]
    [InlineData(true, false, UpdateService.CheckMode.CheckAndDownload)]
    [InlineData(true, true, UpdateService.CheckMode.CheckAndDownload)]
    public void HD13_check_mode(bool autoUpdate, bool interactive, UpdateService.CheckMode expected) =>
        Assert.Equal(expected, UpdateService.Decide(autoUpdate, interactive));

    [Fact]
    public async Task HD13_saving_settings_with_auto_update_off_contacts_no_update_source()
    {
        var (vm, d, settings, store) = Create();
        settings.Stored.AutoUpdate = false;
        settings.Stored.UpdateSource = _dir;                // synthetischer lokaler Ordner, nie das Netz
        settings.Stored.UpdateSourceDefaulted = true;
        var updates = new UpdateService(vm, d, store);
        updates.Register();

        vm.OpenSettingsCommand.Execute(null);               // FakeDialogs.EditSettings bestätigt ⇒ SettingsApplied
        await vm.LibrarySettingsTask;
        await updates.CheckAsync(interactive: false);       // auch ein direkter Hintergrundaufruf
        Assert.False(updates.SourceTouched);
    }
}
