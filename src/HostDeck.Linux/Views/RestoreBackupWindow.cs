using Avalonia.Controls;
using Avalonia.Controls.Templates;
using HostDeck.Linux.Services;
using HostDeck.Presentation.Services;

namespace HostDeck.Linux.Views;

/// <summary>Auswahl der wiederherzustellenden Sicherung (Liste aus dem Sicherungsordner oder beliebige Datei).</summary>
public sealed class RestoreBackupWindow : DialogWindow
{
    private readonly ListBox _list;

    public RestoreBackupWindow(IReadOnlyList<BackupInfo> backups) : base("Restore personal backup", 560)
    {
        Body.Children.Add(Text("Choose a backup. The current state is saved first; HostDeck then restarts."));
        _list = new ListBox
        {
            ItemsSource = backups, Height = 280,
            ItemTemplate = new FuncDataTemplate<BackupInfo>((b, _) => new TextBlock { Text = b is null ? "" : $"{b.Time:yyyy-MM-dd HH:mm}   {System.IO.Path.GetFileName(b.Path)}" }),
        };
        if (backups.Count == 0) Body.Children.Add(Text("No backups found in the backup folder.", 0.7));
        else _list.SelectedIndex = 0;
        _list.DoubleTapped += (_, _) => Restore();
        Body.Children.Add(_list);
        var browse = new Button { Content = "Other file …" };
        browse.Click += (_, _) => Browse();
        Buttons.Children.Add(browse);
        AddButton("Restore …", Restore, isDefault: true, accent: true);
        AddButton("Cancel", () => Close(false), isCancel: true);
    }

    /// <summary>Gewählte Sicherung (*.hdk; die *.hdk.key liegt daneben).</summary>
    public string? SelectedFile { get; private set; }

    private void Restore()
    {
        if (_list.SelectedItem is not BackupInfo backup) return;
        SelectedFile = backup.Path;
        Close(true);
    }

    private void Browse()
    {
        if (new LinuxDialogService().OpenFile("Choose personal HostDeck backup", "HostDeck personal backup (*.hdk)|*.hdk") is not { } file) return;
        if (!File.Exists(file + ".key"))
        {
            new MessageDialog("Restore backup", $"The matching key file is missing:\n{file}.key\n\nBoth files belong together.", isError: true).ShowModal(this);
            return;
        }
        SelectedFile = file;
        Close(true);
    }
}
