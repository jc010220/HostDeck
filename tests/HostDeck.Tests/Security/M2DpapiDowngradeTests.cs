using HostDeck.Core.Model;
using HostDeck.Import.MRemoteNG;
using HostDeck.Import.MRemoteNG.Crypto;
using HostDeck.Presentation.Team;

namespace HostDeck.Tests.Security;

/// <summary>HD-17: geschützte mRemoteNG-Dateien werden nie stillschweigend mit schwächerem Schutz zurückgeschrieben.</summary>
public sealed class M2DpapiDowngradeTests : IDisposable
{
    private const string Password = "Synthetic-Library-Pass-1";
    private readonly string _dir = Directory.CreateTempSubdirectory("hostdeck-hd17-").FullName;
    private string File1 => Path.Combine(_dir, "confCons.xml");
    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static List<TreeNode> Nodes()
    {
        var tree = new ConnectionTree();
        tree.Root.Add(new ConnectionNode("sw01") { Hostname = "192.0.2.77" });
        return tree.Root.Children.ToList();
    }

    [Fact]
    public void HD17_a_dpapi_protected_file_is_never_rewritten()
    {
        // Synthetische DPAPI-Datei (Inhalt hier egal – unter Linux nicht entschlüsselbar); Formatinfo wie beim Einlesen
        const string original = "<Connections KeyProtection=\"Dpapi\" />";
        File.WriteAllText(File1, original);
        var hash = TeamLibraryFile.HashOf(File.ReadAllBytes(File1));
        var format = new ConfConsFileInfo { ConfVersion = 2.8, CipherDescription = "DPAPI", DpapiProtected = true };

        var ex = Assert.Throws<TeamFileProtectionException>(() => TeamLibraryFile.Write(File1, Nodes(), format, null, hash, null));
        Assert.Contains("DPAPI", ex.Message);
        Assert.Equal(original, File.ReadAllText(File1));
        Assert.False(File.Exists(File1 + ".hostdeck-tmp"));
    }

    [Fact]
    public void HD17_protection_problem_is_reported_only_for_dpapi()
    {
        Assert.NotNull(TeamLibraryFile.ProtectionProblem(new ConfConsFileInfo { ConfVersion = 2.8, CipherDescription = "", DpapiProtected = true }));
        Assert.Null(TeamLibraryFile.ProtectionProblem(new ConfConsFileInfo { ConfVersion = 2.8, CipherDescription = "", CustomMasterPassword = true }));
    }

    [Fact]
    public void HD17_a_legacy_fully_encrypted_file_stays_fully_encrypted_when_written()
    {
        // Altes Format (vor 2.6): die komplette Datei ist mit dem Master-Passwort verschlüsselt – Hostnamen nicht lesbar
        const string xml = "<?xml version=\"1.0\" encoding=\"utf-8\"?><Connections Name=\"Connections\" ConfVersion=\"2.5\">" +
                           "<Node Name=\"sw01\" Type=\"Connection\" Hostname=\"192.0.2.77\" Protocol=\"SSH2\" Port=\"22\" /></Connections>";
        File.WriteAllText(File1, new LegacyRijndaelConfConsCipher().Encrypt(xml, Password));
        var snapshot = TeamLibraryFile.Read(File1, Password, null);
        Assert.True(snapshot.Info.LegacyFullFileEncryption);
        Assert.Equal("192.0.2.77", Assert.IsType<ConnectionNode>(Assert.Single(snapshot.Children)).Hostname);

        var children = snapshot.Children.ToList();
        ((ConnectionNode)children[0]).Settings.Description = "changed";
        TeamLibraryFile.Write(File1, children, snapshot.Info, snapshot.Password, snapshot.Hash, null);

        var written = File.ReadAllText(File1);
        Assert.DoesNotContain("192.0.2.77", written);
        Assert.DoesNotContain("sw01", written);
        Assert.Contains("FullFileEncryption=\"true\"", written);
        var again = TeamLibraryFile.Read(File1, Password, null);
        Assert.Equal("changed", Assert.IsType<ConnectionNode>(Assert.Single(again.Children)).Settings.Description);
    }
}
