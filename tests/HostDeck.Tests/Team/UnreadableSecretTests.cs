using System.Xml.Linq;
using HostDeck.Core.Model;
using HostDeck.Import.MRemoteNG;
using HostDeck.Import.MRemoteNG.Crypto;
using HostDeck.Presentation.ViewModels;
using static HostDeck.Tests.Presentation.MainViewModelTests;

namespace HostDeck.Tests.Team;

/// <summary>
/// Ein einzelnes nicht entschlüsselbares Passwort in der Team-Datei sperrt nicht die ganze Bibliothek: Lesen und Verbinden
/// funktionieren weiter, Speichern nicht – sonst wäre das Passwort nach dem Zurückschreiben für alle gelöscht.
/// </summary>
public sealed class UnreadableSecretTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("hostdeck-unreadable-").FullName;
    private string TeamFile => Path.Combine(_dir, "confCons.xml");
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private string? _original;

    private void WriteTeamFile()
    {
        var tree = new ConnectionTree();
        tree.Root.Add(new ConnectionNode("ok") { Hostname = "192.0.2.1", Settings = { Password = "synthetic-1" } });
        tree.Root.Add(new ConnectionNode("broken") { Hostname = "192.0.2.2", Settings = { Password = "synthetic-2" } });
        new ConfConsExporter().ExportFile(tree, TeamFile);
    }

    /// <summary>Wert der Verbindung „broken“ ersetzen: mit anderem Schlüssel verschlüsselt (z. B. aus einer anderen Datei kopiert) bzw. zurück.</summary>
    private void SetBrokenPassword(bool broken)
    {
        var doc = XDocument.Load(TeamFile);
        var node = doc.Descendants().Single(e => (string?)e.Attribute("Name") == "broken");
        _original ??= (string?)node.Attribute("Password");
        node.SetAttributeValue("Password", broken ? new AeadConfConsCipher().Encrypt("x", "another-synthetic-key") : _original);
        doc.Save(TeamFile);
    }

    private static ConnectionNode Conn(MainViewModel vm, string name) =>
        vm.TeamContainer!.Descendants().OfType<ConnectionNode>().Single(c => c.Name == name);

    [Fact]
    public async Task Library_stays_readable_but_is_not_saved_until_the_password_is_fixed()
    {
        WriteTeamFile();
        SetBrokenPassword(broken: true);
        var (vm, dialogs, _, store) = Create();
        store.Location = Path.Combine(_dir, "alice", "hostdeck.db");

        Assert.True(await vm.ConnectTeamLibraryAsync(TeamFile, false));
        Assert.Contains(dialogs.Infos, m => m.Contains("could not be decrypted") && m.Contains("broken"));
        Assert.Equal("synthetic-1", Conn(vm, "ok").Settings.Password);

        var before = File.ReadAllBytes(TeamFile);
        Conn(vm, "ok").Hostname = "192.0.2.10";
        vm.Persist();
        Assert.True(await vm.SyncTeamAsync(write: true, interactive: true));
        Assert.Equal(before, File.ReadAllBytes(TeamFile));                  // nichts zurückgeschrieben
        Assert.Contains(dialogs.Errors, m => m.Contains("broken"));
        Assert.Equal("192.0.2.10", Conn(vm, "ok").Hostname);                // lokale Änderung bleibt
        Assert.Contains("unreadable password", vm.StatusText);

        // Datei korrigiert (z. B. in mRemoteNG neu eingegeben) ⇒ Speichern geht wieder, nichts ist verloren
        SetBrokenPassword(broken: false);
        Assert.True(await vm.SyncTeamAsync(write: true, interactive: false));
        var file = new ConfConsImporter().ImportFile(TeamFile).Tree;
        Assert.Equal("192.0.2.10", file.Connections.Single(c => c.Name == "ok").Hostname);
        Assert.Equal("synthetic-2", file.Connections.Single(c => c.Name == "broken").Settings.Password);
    }

    [Fact]
    public async Task A_version_with_unreadable_passwords_is_not_restored()
    {
        WriteTeamFile();
        var (vm, dialogs, _, store) = Create();
        store.Location = Path.Combine(_dir, "alice", "hostdeck.db");
        Assert.True(await vm.ConnectTeamLibraryAsync(TeamFile, false));
        var before = File.ReadAllBytes(TeamFile);

        var version = Path.Combine(_dir, "old.xml");
        File.Copy(TeamFile, version);
        var doc = XDocument.Load(version);
        doc.Descendants().Single(e => (string?)e.Attribute("Name") == "broken")
            .SetAttributeValue("Password", new AeadConfConsCipher().Encrypt("x", "another-synthetic-key"));
        doc.Save(version);

        dialogs.FileToOpen = version;
        dialogs.ConfirmAnswer = true;
        await vm.RestoreLibraryVersionCommand.ExecuteAsync(null);

        Assert.Equal(before, File.ReadAllBytes(TeamFile));
        Assert.Contains(dialogs.Errors, m => m.Contains("could not be decrypted"));
        Assert.Equal("synthetic-2", Conn(vm, "broken").Settings.Password);
    }
}
