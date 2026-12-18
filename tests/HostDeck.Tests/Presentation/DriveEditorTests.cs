using HostDeck.Core.Model;
using HostDeck.Presentation.ViewModels;

namespace HostDeck.Tests.Presentation;

/// <summary>Verbindungs-Editor: Laufwerke freigeben – inkl. Eingabe der Buchstaben bei „Selected drives“.</summary>
public sealed class DriveEditorTests
{
    private static (ConnectionTree Tree, FolderNode Folder, ConnectionNode Conn) Setup()
    {
        var tree = new ConnectionTree();
        var folder = tree.Root.Add(new FolderNode("servers"));
        var conn = folder.Add(new ConnectionNode("ts01") { Hostname = "192.0.2.5" });
        conn.Settings.Protocol = ProtocolKind.Rdp;
        return (tree, folder, conn);
    }

    private static ConnectionEditorViewModel Editor(ConnectionNode conn, ConnectionTree tree, bool windows = true) =>
        new(conn, tree.Vault) { IsWindowsClient = windows, LocalDrives = ["C:", "D:", "E: (USB)"] };

    private static Option<RdpDiskDrives> Pick(ConnectionEditorViewModel e, RdpDiskDrives? value) => e.DriveOptions.Single(o => o.Value == value);

    [Fact]
    public void Selected_drives_shows_the_letter_field_and_saves_normalised_letters()
    {
        var (tree, _, conn) = Setup();
        var e = Editor(conn, tree);
        Assert.False(e.ShowDriveLetters);

        e.Drives = Pick(e, RdpDiskDrives.Custom);
        Assert.True(e.ShowDriveLetters);
        Assert.Contains("This PC: C:, D:, E: (USB)", e.DriveHint);

        e.DriveLetters = "c: d";
        Assert.Null(e.Apply());
        Assert.Equal(RdpDiskDrives.Custom, conn.Settings.Rdp.RedirectDiskDrives);
        Assert.Equal("C,D", conn.Settings.Rdp.RedirectDiskDrivesCustom);   // mRemoteNG sucht die Buchstaben im Text
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Selected_drives_without_a_letter_is_refused(string letters)
    {
        var (tree, _, conn) = Setup();
        var e = Editor(conn, tree);
        e.Drives = Pick(e, RdpDiskDrives.Custom);
        e.DriveLetters = letters;
        Assert.Contains("at least one drive letter", e.Apply());
        Assert.Null(conn.Settings.Rdp.RedirectDiskDrives);                 // nichts gespeichert
    }

    [Theory]
    [InlineData("CD")]
    [InlineData("C, data")]
    [InlineData("1")]
    public void Something_that_is_not_a_drive_letter_is_refused(string letters)
    {
        var (tree, _, conn) = Setup();
        var e = Editor(conn, tree);
        e.Drives = Pick(e, RdpDiskDrives.Custom);
        e.DriveLetters = letters;
        Assert.Contains("Not a drive letter", e.Apply());
    }

    [Fact]
    public void Letters_inherited_from_the_folder_are_enough()
    {
        var (tree, folder, conn) = Setup();
        folder.Settings.Rdp.RedirectDiskDrivesCustom = "D";
        var e = Editor(conn, tree);
        e.Drives = Pick(e, RdpDiskDrives.Custom);
        Assert.Contains("D", e.DriveLettersPlaceholder);
        Assert.Null(e.Apply());
        Assert.Null(conn.Settings.Rdp.RedirectDiskDrivesCustom);
    }

    [Fact]
    public void An_unchanged_imported_value_is_kept_as_it_is()
    {
        var (tree, _, conn) = Setup();
        conn.Settings.Rdp.RedirectDiskDrives = RdpDiskDrives.Local;
        conn.Settings.Rdp.RedirectDiskDrivesCustom = "C:\\;D:\\";            // z. B. aus mRemoteNG
        var e = Editor(conn, tree);
        e.Description = "changed";
        Assert.Null(e.Apply());
        Assert.Equal("C:\\;D:\\", conn.Settings.Rdp.RedirectDiskDrivesCustom);
    }

    [Theory]
    [InlineData(RdpDiskDrives.None, true, null)]
    [InlineData(RdpDiskDrives.Local, true, "not network drives or USB sticks")]
    [InlineData(RdpDiskDrives.All, true, "drives plugged in later")]
    [InlineData(RdpDiskDrives.Local, false, "home folder")]
    [InlineData(RdpDiskDrives.All, false, "home folder")]
    [InlineData(RdpDiskDrives.Custom, false, "only apply on Windows")]
    public void The_hint_explains_what_is_shared_on_this_platform(RdpDiskDrives drives, bool windows, string? expected)
    {
        var (tree, _, conn) = Setup();
        var e = Editor(conn, tree, windows);
        e.Drives = Pick(e, drives);
        if (expected is null) Assert.Null(e.DriveHint);
        else Assert.Contains(expected, e.DriveHint);
    }

    [Fact]
    public void Bulk_editing_copies_the_drive_selection()
    {
        var (tree, folder, conn) = Setup();
        var other = folder.Add(new ConnectionNode("ts02") { Hostname = "192.0.2.6" });
        other.Settings.Protocol = ProtocolKind.Rdp;
        var first = Editor(conn, tree);
        first.Drives = Pick(first, RdpDiskDrives.Custom);
        first.DriveLetters = "E";
        var target = Editor(other, tree);
        first.CopyChangesTo(target);
        Assert.Null(target.Apply());
        Assert.Equal((RdpDiskDrives.Custom, "E"), (other.Settings.Rdp.RedirectDiskDrives!.Value, other.Settings.Rdp.RedirectDiskDrivesCustom));
    }
}
