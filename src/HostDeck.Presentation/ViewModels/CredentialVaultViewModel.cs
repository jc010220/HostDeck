using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HostDeck.Core.Model;

namespace HostDeck.Presentation.ViewModels;

/// <summary>Credential-Vault verwalten: zentrale Zugangsdaten, die Ordnern/Verbindungen zugewiesen werden.</summary>
public sealed partial class CredentialVaultViewModel : ObservableObject
{
    private readonly ConnectionTree _tree;

    public CredentialVaultViewModel(ConnectionTree tree)
    {
        _tree = tree;
        foreach (var c in tree.Vault.Items.OrderBy(c => c.Name, Order)) Items.Add(c);
        RefreshVisible();
        Selected = Items.FirstOrDefault();
    }

    private static readonly StringComparer Order = StringComparer.CurrentCultureIgnoreCase;

    public ObservableCollection<Credential> Items { get; } = [];

    /// <summary>Nach <see cref="Filter"/> gefilterte Einträge (Anzeige in der Liste).</summary>
    public ObservableCollection<Credential> VisibleItems { get; } = [];

    /// <summary>Suche in Name, Benutzer, Domäne und Notizen (Groß-/Kleinschreibung egal, alle Wörter müssen passen).</summary>
    [ObservableProperty] private string _filter = "";

    partial void OnFilterChanged(string value) => RefreshVisible();

    public static bool Matches(Credential c, string filter)
    {
        var words = filter.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var text = $"{c.Name} {c.Username} {c.Domain} {c.DisplayUser} {c.Notes}";
        return words.All(w => text.Contains(w, StringComparison.OrdinalIgnoreCase));
    }

    private void RefreshVisible()
    {
        var selected = Selected;
        VisibleItems.Clear();
        foreach (var c in Items.Where(c => Matches(c, Filter))) VisibleItems.Add(c);
        if (selected is not null && VisibleItems.Contains(selected)) Selected = selected;
        else if (selected is not null || VisibleItems.Count > 0) Selected = VisibleItems.FirstOrDefault();
    }

    [ObservableProperty] private Credential? _selected;
    [ObservableProperty] private string _name = "";
    [ObservableProperty] private string _username = "";
    [ObservableProperty] private string _domain = "";
    [ObservableProperty] private string _privateKey = "";
    [ObservableProperty] private string _notes = "";
    /// <summary>Neues Passwort/Passphrase aus PasswordBox; <c>null</c> = unverändert.</summary>
    public string? NewPassword { get; set; }
    public string? NewPassphrase { get; set; }

    public bool HasSelection => Selected is not null;
    /// <summary>Kein Eintrag gewählt ⇒ statt des Formulars einen Hinweis zeigen (kein leeres Eingabeformular ohne „New“).</summary>
    public bool HasNoSelection => Selected is null;
    public string EmptyText => Items.Count == 0
        ? "The vault is empty. Click “New” to add credentials."
        : "Select an entry on the left – or click “New” to add credentials.";

    /// <summary>Rückmeldung nach dem Speichern (wird beim Wechsel des Eintrags oder beim Weiterbearbeiten gelöscht).</summary>
    [ObservableProperty] private string _saveStatus = "";
    public string UsageText => Selected is null ? "" : $"Used by {UsageCount(Selected)} folder(s)/connection(s).";

    partial void OnSelectedChanged(Credential? value)
    {
        Name = value?.Name ?? "";
        Username = value?.Username ?? "";
        Domain = value?.Domain ?? "";
        PrivateKey = value?.PrivateKey ?? "";
        Notes = value?.Notes ?? "";
        NewPassword = null;
        NewPassphrase = null;
        SaveStatus = "";
        OnPropertyChanged(nameof(HasSelection));
        OnPropertyChanged(nameof(HasNoSelection));
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(UsageText));
    }

    partial void OnNameChanged(string value) => SaveStatus = "";
    partial void OnUsernameChanged(string value) => SaveStatus = "";
    partial void OnDomainChanged(string value) => SaveStatus = "";
    partial void OnPrivateKeyChanged(string value) => SaveStatus = "";
    partial void OnNotesChanged(string value) => SaveStatus = "";

    /// <summary>Formularwerte in den ausgewählten Eintrag schreiben.</summary>
    [RelayCommand]
    public void Save()
    {
        if (Selected is not { } c) return;
        c.Name = string.IsNullOrWhiteSpace(Name) ? "(unnamed)" : Name.Trim();
        c.Username = Username.Trim();
        c.Domain = Domain.Trim();
        c.PrivateKey = string.IsNullOrWhiteSpace(PrivateKey) ? null : PrivateKey.Trim() + "\n";
        c.Notes = Notes;
        if (!string.IsNullOrEmpty(NewPassword)) c.Password = NewPassword;
        if (!string.IsNullOrEmpty(NewPassphrase)) c.PrivateKeyPassphrase = NewPassphrase;
        // Credential meldet keine Änderungen – dasselbe Objekt an dieselbe Stelle zu setzen, aktualisiert die Liste nicht
        // (WPF/Avalonia behalten die alte Zeile). Darum herausnehmen und sortiert neu einfügen: neue Zeile, neuer Name.
        Reinsert(Items, c);
        if (VisibleItems.Contains(c) || Matches(c, Filter)) Reinsert(VisibleItems, c);
        Selected = c;
        OnSelectedChanged(c); // Formular aus dem gespeicherten Stand, auch wenn die Auswahl gleich blieb
        SaveStatus = $"Saved “{c.Name}”.";
    }

    private static void Reinsert(ObservableCollection<Credential> list, Credential c)
    {
        list.Remove(c);
        var index = 0;
        while (index < list.Count && Order.Compare(list[index].Name, c.Name) <= 0) index++;
        list.Insert(index, c);
    }

    [RelayCommand]
    public void Add()
    {
        var c = _tree.Vault.Add(new Credential { Name = "New credentials" });
        Items.Add(c);
        Filter = ""; // neuen Eintrag sicher anzeigen
        if (!VisibleItems.Contains(c)) VisibleItems.Add(c);
        Selected = c;
    }

    /// <summary>Entfernt den Eintrag; Verweise darauf werden gelöst (Knoten erben dann wieder).</summary>
    public int Remove()
    {
        if (Selected is not { } c) return 0;
        var users = _tree.Root.Descendants().Where(n => n.Settings.CredentialId == c.Id).ToList();
        foreach (var n in users) n.Settings.CredentialId = null;
        _tree.Vault.Remove(c.Id);
        Items.Remove(c);
        VisibleItems.Remove(c);
        Selected = null;
        return users.Count;
    }

    // ---- Doppelte zusammenführen (z. B. nach mRemoteNG-Importen) ----

    private static (string, string, string, string, string) Key(Credential c) =>
        (c.Username.Trim(), c.Domain.Trim().ToUpperInvariant(), c.Password, c.PrivateKey ?? "", c.PrivateKeyPassphrase ?? ""); // Benutzer: SSH unterscheidet Groß/klein

    /// <summary>Gruppen gleicher Zugangsdaten (Benutzer, Domäne, Passwort, Schlüssel) mit mehr als einem Eintrag.</summary>
    public IReadOnlyList<IReadOnlyList<Credential>> DuplicateGroups() =>
        _tree.Vault.Items.GroupBy(Key).Where(g => g.Count() > 1).Select(g => (IReadOnlyList<Credential>)g.ToList()).ToList();

    /// <summary>
    /// Doppelte zusammenführen: je Gruppe bleibt der meistgenutzte Eintrag (bei Gleichstand der kürzeste Name), alle
    /// Verweise zeigen danach auf ihn, die übrigen werden gelöscht. Liefert die Zahl entfernter Einträge.
    /// </summary>
    public int MergeDuplicates()
    {
        var removed = 0;
        var selected = Selected;
        var nodes = _tree.Root.Descendants().Prepend(_tree.Root).ToList();
        foreach (var group in DuplicateGroups())
        {
            var keep = group.OrderByDescending(UsageCount).ThenBy(c => c.Name.Length).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).First();
            foreach (var dup in group.Where(c => c != keep))
            {
                foreach (var n in nodes.Where(n => n.Settings.CredentialId == dup.Id)) n.Settings.CredentialId = keep.Id;
                if (dup.Notes.Trim().Length > 0 && !keep.Notes.Contains(dup.Notes.Trim(), StringComparison.Ordinal))
                    keep.Notes = (keep.Notes.Trim() + Environment.NewLine + dup.Notes.Trim()).Trim();
                _tree.Vault.Remove(dup.Id);
                Items.Remove(dup);
                VisibleItems.Remove(dup);
                if (selected == dup) selected = keep;
                removed++;
            }
        }
        // Gewählten Eintrag behalten (bzw. den, in den er zusammengeführt wurde) – nie ungefragt einen anderen öffnen
        Selected = selected is not null && VisibleItems.Contains(selected) ? selected : null;
        OnPropertyChanged(nameof(EmptyText));
        return removed;
    }

    /// <summary>Einträge, die von keinem Ordner und keiner Verbindung genutzt werden.</summary>
    public IReadOnlyList<Credential> Unused() => _tree.Vault.Items.Where(c => UsageCount(c) == 0).ToList();

    /// <summary>Mehrere Einträge auf einmal entfernen; liefert die Zahl gelöster Verweise.</summary>
    public int RemoveMany(IReadOnlyCollection<Credential> credentials)
    {
        var selected = Selected;
        var ids = credentials.Select(c => c.Id).ToHashSet();
        var users = _tree.Root.Descendants().Prepend(_tree.Root).Where(n => n.Settings.CredentialId is { } id && ids.Contains(id)).ToList();
        foreach (var n in users) n.Settings.CredentialId = null;
        foreach (var c in credentials)
        {
            _tree.Vault.Remove(c.Id);
            Items.Remove(c);
            VisibleItems.Remove(c);
        }
        Selected = selected is not null && !ids.Contains(selected.Id) && VisibleItems.Contains(selected) ? selected : null;
        OnPropertyChanged(nameof(EmptyText));
        return users.Count;
    }

    public int UsageCount(Credential c) => _tree.Root.Descendants().Prepend(_tree.Root).Count(n => n.Settings.CredentialId == c.Id);
}
