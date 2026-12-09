using HostDeck.Core.Inheritance;
using HostDeck.Core.Model;
using HostDeck.Import.MRemoteNG;
using HostDeck.Presentation.Services;
using HostDeck.Presentation.ViewModels;

namespace HostDeck.Tests.Presentation;

/// <summary>Regressionstests für die Funde der Fehlersuche (Version 1.2.3).</summary>
public sealed class BugHuntFixTests
{
    [Fact]
    public void Bulk_protocol_change_keeps_the_custom_ports_of_the_other_entries()
    {
        var tree = new ConnectionTree();
        var a = tree.Root.Add(new ConnectionNode("a") { Hostname = "10.0.0.1", Settings = { Protocol = ProtocolKind.Telnet } });
        var b = tree.Root.Add(new ConnectionNode("b") { Hostname = "10.0.0.2", Settings = { Protocol = ProtocolKind.Telnet, Port = 2323 } });

        var editor = new ConnectionEditorViewModel(a, tree.Vault) { BulkCount = 2 };
        editor.Protocol = editor.ProtocolOptions.First(o => o.Value == ProtocolKind.Ssh2); // Port springt bei a automatisch auf 22
        Assert.Equal("22", editor.Port);
        Assert.Null(editor.Apply());

        var target = new ConnectionEditorViewModel(b, tree.Vault);
        editor.CopyChangesTo(target);
        Assert.Null(target.Apply());
        Assert.Equal(ProtocolKind.Ssh2, b.Settings.Protocol);
        Assert.Equal(2323, b.Settings.Port); // eigener Port bleibt
    }

    [Fact]
    public void Bulk_fields_changed_and_changed_back_are_not_copied()
    {
        var tree = new ConnectionTree();
        var a = tree.Root.Add(new ConnectionNode("a") { Hostname = "h1", Settings = { Description = "same" } });
        var b = tree.Root.Add(new ConnectionNode("b") { Hostname = "h2", Settings = { Description = "own text" } });

        var editor = new ConnectionEditorViewModel(a, tree.Vault) { BulkCount = 2 };
        editor.Description = "something";
        editor.Description = "same"; // zurückgestellt
        var target = new ConnectionEditorViewModel(b, tree.Vault);
        editor.CopyChangesTo(target);
        Assert.Null(target.Apply());
        Assert.Equal("own text", b.Settings.Description);
    }

    [Fact]
    public void Credential_reference_missing_from_the_vault_is_kept_on_save()
    {
        var tree = new ConnectionTree();
        var foreign = Guid.NewGuid(); // z. B. Anmeldeprofil eines Kollegen in der Team-Bibliothek
        var conn = tree.Root.Add(new ConnectionNode("srv") { Hostname = "10.0.0.5", Settings = { CredentialId = foreign } });

        var editor = new ConnectionEditorViewModel(conn, tree.Vault) { Description = "edited" };
        Assert.Equal(foreign, editor.Credential.Id);
        Assert.Null(editor.Apply());
        Assert.Equal(foreign, conn.Settings.CredentialId);
    }

    [Fact]
    public void Serial_settings_of_a_child_that_inherits_the_protocol_stay_inherited_after_export()
    {
        var tree = new ConnectionTree();
        var folder = tree.Root.Add(new FolderNode("Consoles") { Settings = { Protocol = ProtocolKind.Serial } });
        folder.Settings.Serial.BaudRate = 9600;
        var child = folder.Add(new ConnectionNode("sw1") { Hostname = "COM4" });
        child.Settings.Serial.BaudRate = 115200; // eigene Baudrate, Protokoll geerbt
        var plain = folder.Add(new ConnectionNode("sw2") { Hostname = "COM5" }); // erbt alles

        var back = new ConfConsImporter().Import(new ConfConsExporter().Export(tree)).Tree;
        var child2 = back.FindByPath("Consoles/sw1")!;
        Assert.Null(child2.Settings.Protocol);                    // weiterhin geerbt
        Assert.Equal(115200, child2.Settings.Serial.BaudRate);
        Assert.Equal(ProtocolKind.Serial, SettingsResolver.Resolve(child2).Protocol);
        var plain2 = back.FindByPath("Consoles/sw2")!;
        Assert.Null(plain2.Settings.Serial.BaudRate);              // nicht als eigener Wert festgeschrieben
        Assert.Equal(9600, SettingsResolver.Resolve(plain2).Serial.BaudRate);
    }

    [Fact]
    public void Session_log_lines_without_newline_are_capped()
    {
        var p = new PrintableText();
        var lines = p.Feed(new string('x', PrintableText.MaxLineLength * 2 + 10)).ToList();
        Assert.Equal(2, lines.Count);
        Assert.All(lines, l => Assert.Equal(PrintableText.MaxLineLength, l.Length));
        Assert.Equal(10, p.Pending.Length);
    }

    [Fact]
    public void Session_log_strips_8bit_control_sequences_and_breaks_on_cursor_positioning()
    {
        var p = new PrintableText();
        var lines = p.Feed("menu\u009b31mred\u009b0m\u009d0;title\u0007\u001b[5;1Hnext\n").ToList();
        Assert.Equal(["menured", "next"], lines);
    }
}
