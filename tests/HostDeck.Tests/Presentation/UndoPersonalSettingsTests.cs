using HostDeck.Core.Model;
using HostDeck.Core.Sync;
using HostDeck.Presentation.ViewModels;
using static HostDeck.Tests.Presentation.MainViewModelTests;

namespace HostDeck.Tests.Presentation;

/// <summary>
/// Persönliche Einstellungen (Favorit, Laufwerke, Anzeige, Audio …) zählen nicht als Team-Änderung, sind aber eigene
/// Schritte für Strg+Z. Sonst nähme Strg+Z stattdessen die Änderung davor zurück.
/// </summary>
public sealed class UndoPersonalSettingsTests
{
    public static TheoryData<string> Settings =>
        ["favorite", "drives", "resolution", "colors", "sound", "microphone", "clipboard", "printers", "keys"];

    private static void Change(string setting, ConnectionSettings s)
    {
        switch (setting)
        {
            case "favorite": s.Favorite = true; break;
            case "drives": s.Rdp.RedirectDiskDrives = RdpDiskDrives.Local; break;
            case "resolution": s.Rdp.ResolutionMode = RdpResolutionMode.Fullscreen; break;
            case "colors": s.Rdp.ColorDepth = RdpColorDepth.Colors32Bit; break;
            case "sound": s.Rdp.RedirectSound = RdpSoundRedirection.BringToThisComputer; break;
            case "microphone": s.Rdp.RedirectAudioCapture = true; break;
            case "clipboard": s.Rdp.RedirectClipboard = false; break;
            case "printers": s.Rdp.RedirectPrinters = true; break;
            case "keys": s.Rdp.RedirectKeys = true; break;
            default: throw new ArgumentOutOfRangeException(nameof(setting));
        }
    }

    [Theory, MemberData(nameof(Settings))]
    public void Ctrl_z_undoes_the_personal_setting_and_not_the_step_before(string setting)
    {
        var (vm, _, _, _) = Create();
        var id = vm.SessionTree.Tree.Root.Add(new ConnectionNode("old") { Hostname = "192.0.2.1", Settings = { Protocol = ProtocolKind.Rdp } }).Id;
        ConnectionNode Node() => vm.SessionTree.Tree.Connections.Single(c => c.Id == id);
        string Personal() => PersonalFields.Of(Node().Settings).Key;
        vm.Persist();

        Node().Name = "new";                          // Schritt 1: umbenennen
        vm.Persist();
        var before = Personal();
        Change(setting, Node().Settings);             // Schritt 2: nur Persönliches
        vm.Persist();
        var after = Personal();
        Assert.NotEqual(before, after);

        vm.UndoCommand.Execute(null);
        Assert.Equal(("new", before), (Node().Name, Personal()));   // nur Schritt 2 zurück
        vm.RedoCommand.Execute(null);
        Assert.Equal(("new", after), (Node().Name, Personal()));
        vm.UndoCommand.Execute(null);
        vm.UndoCommand.Execute(null);
        Assert.Equal(("old", before), (Node().Name, Personal()));   // jetzt auch Schritt 1
    }
}
