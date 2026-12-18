using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HostDeck.Core.Model;

namespace HostDeck.Core.Sync;

/// <summary>
/// Zustand eines Knotens zum Zeitpunkt der letzten Synchronisation (ohne Inhalt, nur Prüfsumme).
/// <paramref name="Position"/> = Stelle im Elternordner; <c>null</c> bei älteren gespeicherten Ständen (Reihenfolge unbekannt).
/// </summary>
public sealed record BaseEntry(Guid? ParentId, string Fingerprint, int? Position = null);

public enum MergeConflictResolution { KeepMine, TakeTheirs }

/// <summary>Beide Seiten haben denselben Eintrag verschieden geändert.</summary>
public sealed record MergeConflict(Guid Id, string Path, string Description);

public sealed class MergeResult
{
    /// <summary>Zusammengeführte Kinder (Kopien) – ersetzen den Inhalt des Team-Ordners.</summary>
    public required List<TreeNode> Children { get; init; }
    /// <summary>Neue Basis für die nächste Synchronisation.</summary>
    public required Dictionary<Guid, BaseEntry> NewBase { get; init; }
    public required IReadOnlyList<MergeConflict> Conflicts { get; init; }
    /// <summary>Lokale Änderungen, die noch nicht in der Datei stehen (0 ⇒ nichts zu schreiben).</summary>
    public required int LocalChanges { get; init; }
    /// <summary>Änderungen aus der Datei, die lokal übernommen wurden.</summary>
    public required int RemoteChanges { get; init; }
    public required IReadOnlyList<string> Notes { get; init; }
}

/// <summary>
/// Drei-Wege-Zusammenführung eines Team-Teilbaums (wie KeePass „Synchronisieren“):
/// <c>Basis</c> = Stand der letzten Synchronisation, <c>Mine</c> = lokaler Stand, <c>Theirs</c> = aktuelle Datei.
/// Pro Eintrag (Id) gilt: nur eine Seite geändert ⇒ diese gewinnt; beide gleich geändert ⇒ unkritisch;
/// beide verschieden ⇒ Konflikt, auch bei Löschung gegen Bearbeitung. Bei gelöschten Ordnern
/// gilt die Entscheidung für den Teilbaum. Persönliche Zuordnungen (<see cref="ConnectionSettings.CredentialId"/>,
/// Vault-Einträge) werden nie synchronisiert und bleiben lokal erhalten.
/// </summary>
public static class TreeMerge
{
    private static readonly JsonSerializerOptions FingerprintJson = new() { WriteIndented = false };

    /// <summary>
    /// Prüfsumme über alle synchronisierten Felder – ohne UI-Zustand und Persönliches (<see cref="PersonalFields"/>).
    /// </summary>
    public static string Fingerprint(TreeNode node) => Fingerprint(node, LegacyFavorite.None, legacyDrives: null);

    // Stände älterer Versionen: bis 1.2.10 waren alle persönlichen RDP-Felder (Anzeige, Audio, Zwischenablage, Drucker,
    // Tastenkürzel, Laufwerke) Teil der Prüfsumme, bis 1.2.7 auch der Favorit. Die Vault-Zuordnung war es nie.

    /// <summary>Favorit in einer alten Prüfsumme (bis 1.2.7 mitgerechnet): nicht enthalten bzw. mit diesem Wert.</summary>
    private readonly record struct LegacyFavorite(bool Included, bool? Value)
    {
        public static readonly LegacyFavorite None = new(false, null);
    }

    /// <summary>
    /// Stimmt der Inhalt von <paramref name="node"/> mit einer gespeicherten Prüfsumme überein? Ältere Versionen haben
    /// Persönliches mitgerechnet: bis 1.2.7 den Favoriten, bis 1.2.10 die Laufwerksfreigabe. Solche Stände gelten als
    /// gleich, wenn der Inhalt ohne Persönliches übereinstimmt: die eigenen persönlichen Werte (unverändert seit dem alten
    /// Stand), bei den Laufwerken auch jeder andere Modus und beim Favoriten jeder Wert.
    /// </summary>
    public static bool SameContent(TreeNode node, string fingerprint, string stored)
    {
        if (fingerprint == stored) return true;
        var own = PersonalFields.Of(node.Settings).Key;
        if (LegacyMatches.Count > 10_000) LegacyMatches.Clear();
        return LegacyMatches.GetOrAdd((fingerprint, stored, own), _ => MatchesLegacy(node, stored, node.Settings.Rdp.RedirectDiskDrivesCustom));
    }

    /// <summary>Ergebnis je (aktuelle Prüfsumme, gespeicherte Prüfsumme, eigene persönliche Werte) – die Suche ist teurer.</summary>
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<(string, string, string), bool> LegacyMatches = new();
    private static readonly RdpDiskDrives?[] DriveModes = [null, .. Enum.GetValues<RdpDiskDrives>().Select(v => (RdpDiskDrives?)v)];

    private static bool MatchesLegacy(TreeNode node, string stored, string? letters)
    {
        // Der alte Stand kann andere (jetzt persönliche) Werte enthalten: jeden Laufwerksmodus, die eigenen oder keine
        // Buchstaben (Import liefert "" statt null) und – bis 1.2.7 – jeden Favoriten
        LegacyFavorite[] favorites = [LegacyFavorite.None, new(true, null), new(true, true), new(true, false)];
        string?[] letterOptions = letters is null or "" ? [null, ""] : [letters, null, ""];
        foreach (var mode in DriveModes)
            foreach (var l in letterOptions)
                foreach (var f in favorites)
                    if (Fingerprint(node, f, (mode, l)) == stored) return true;
        return false;
    }

    /// <summary>Prüfsumme, wie ältere Versionen sie gespeichert haben (für Tests der Übernahme alter Stände).</summary>
    /// <param name="favorite">Bis 1.2.7: Favorit mitgerechnet (mit dem damaligen Wert); null = nicht mitgerechnet.</param>
    /// <param name="withDrives">Bis 1.2.10: persönliche RDP-Felder (inkl. Laufwerke) mit den aktuellen Werten mitgerechnet.</param>
    internal static string LegacyFingerprint(TreeNode node, (bool? Value, bool Included) favorite, bool withDrives) =>
        Fingerprint(node, new LegacyFavorite(favorite.Included, favorite.Value),
            withDrives ? (node.Settings.Rdp.RedirectDiskDrives, node.Settings.Rdp.RedirectDiskDrivesCustom) : null);

    /// <param name="legacyDrives">null = aktuelle Prüfsumme (ohne Persönliches); sonst wie bis 1.2.10 mit den persönlichen
    /// RDP-Feldern des Eintrags, die Laufwerke mit diesen Werten.</param>
    private static string Fingerprint(TreeNode node, LegacyFavorite favorite, (RdpDiskDrives? Mode, string? Letters)? legacyDrives)
    {
        var settings = node.Settings.Clone();
        // persönlich: nie Teil des gemeinsamen Stands (alte Prüfsummen siehe SameContent)
        PersonalFields.Clear(settings);
        if (legacyDrives is { } d)
        {
            PersonalFields.Of(node.Settings).ApplyTo(settings);
            settings.CredentialId = null;
            settings.Favorite = null;
            (settings.Rdp.RedirectDiskDrives, settings.Rdp.RedirectDiskDrivesCustom) = d;
        }
        if (favorite.Included) settings.Favorite = favorite.Value;
        var sb = new StringBuilder();
        sb.Append(node is FolderNode ? 'F' : 'C').Append('\u001f')
          .Append(node.Name).Append('\u001f')
          .Append(node is ConnectionNode c ? c.Hostname : "").Append('\u001f')
          .Append(JsonSerializer.Serialize(settings, FingerprintJson)).Append('\u001f');
        foreach (var (k, v) in node.Extensions.OrderBy(e => e.Key, StringComparer.Ordinal))
            sb.Append(k).Append('=').Append(v).Append('\u001e');
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    /// <summary>Basis aus einem Teilbaum (Kinder von <paramref name="container"/>) berechnen.</summary>
    public static Dictionary<Guid, BaseEntry> Snapshot(IEnumerable<TreeNode> topLevel) =>
        Index(topLevel).ToDictionary(kv => kv.Key, kv => kv.Value.Base);

    /// <summary>Anzahl lokaler Änderungen gegenüber der Basis (für die Anzeige „N nicht synchronisiert“).</summary>
    public static int CountChanges(IEnumerable<TreeNode> mine, IReadOnlyDictionary<Guid, BaseEntry> baseline)
    {
        var index = Index(mine);
        var current = index.ToDictionary(kv => kv.Key, kv => kv.Value.Base);
        return Changes(current, baseline, index.ToDictionary(kv => kv.Key, kv => kv.Value.Node)).Count
               + baseline.Keys.Count(id => !current.ContainsKey(id));
    }

    public enum ChangeKind { New, Changed, Moved }

    /// <summary>
    /// Neue, geänderte (Inhalt oder Ordner) und umsortierte Einträge gegenüber der Basis; gelöschte sind die Basis-Ids,
    /// die in <paramref name="current"/> fehlen. Umsortiert = innerhalb desselben Ordners gegen andere Einträge verschoben.
    /// </summary>
    public static Dictionary<Guid, ChangeKind> Changes(IReadOnlyDictionary<Guid, BaseEntry> current, IReadOnlyDictionary<Guid, BaseEntry> baseline,
        IReadOnlyDictionary<Guid, TreeNode>? nodes = null)
    {
        var result = new Dictionary<Guid, ChangeKind>();
        foreach (var (id, entry) in current)
        {
            if (!baseline.TryGetValue(id, out var b)) result[id] = ChangeKind.New;
            else if (b.ParentId != entry.ParentId) result[id] = ChangeKind.Changed;
            else if (b.Fingerprint != entry.Fingerprint
                     && (nodes?.GetValueOrDefault(id) is not { } node || !SameContent(node, entry.Fingerprint, b.Fingerprint)))
                result[id] = ChangeKind.Changed;
        }
        foreach (var id in Reordered(baseline, current)) result.TryAdd(id, ChangeKind.Moved);
        return result;
    }

    /// <summary>
    /// Einträge, deren Reihenfolge im selben Ordner sich gegenüber <paramref name="before"/> geändert hat. Verglichen werden
    /// nur Einträge, die auf beiden Seiten im selben Ordner liegen (neue/gelöschte zählen nicht als Verschiebung); als
    /// verschoben gilt, was nicht zur längsten gleich gebliebenen Folge gehört – ein verschobener Eintrag zählt einmal.
    /// </summary>
    public static HashSet<Guid> Reordered(IReadOnlyDictionary<Guid, BaseEntry> before, IReadOnlyDictionary<Guid, BaseEntry> after)
    {
        var moved = new HashSet<Guid>();
        var groups = after.Where(kv => kv.Value.Position is not null
                                       && before.TryGetValue(kv.Key, out var b) && b.Position is not null && b.ParentId == kv.Value.ParentId)
                          .GroupBy(kv => kv.Value.ParentId);
        foreach (var group in groups)
        {
            // In der neuen Reihenfolge die alten Positionen lesen: was nicht in der längsten steigenden Folge liegt, wurde verschoben
            var items = group.OrderBy(kv => kv.Value.Position).Select(kv => (Id: kv.Key, Old: before[kv.Key].Position!.Value)).ToList();
            var keep = LongestIncreasing(items.Select(i => i.Old).ToList());
            for (var i = 0; i < items.Count; i++)
                if (!keep.Contains(i)) moved.Add(items[i].Id);
        }
        return moved;
    }

    /// <summary>Indizes einer längsten streng steigenden Teilfolge (O(n log n)).</summary>
    private static HashSet<int> LongestIncreasing(IReadOnlyList<int> values)
    {
        var tails = new List<int>();            // Index des kleinsten Endwerts je Länge
        var previous = new int[values.Count];
        foreach (var i in Enumerable.Range(0, values.Count))
        {
            int lo = 0, hi = tails.Count;
            while (lo < hi)
            {
                var mid = (lo + hi) / 2;
                if (values[tails[mid]] < values[i]) lo = mid + 1; else hi = mid;
            }
            previous[i] = lo > 0 ? tails[lo - 1] : -1;
            if (lo == tails.Count) tails.Add(i); else tails[lo] = i;
        }
        var result = new HashSet<int>();
        for (var k = tails.Count > 0 ? tails[^1] : -1; k >= 0; k = previous[k]) result.Add(k);
        return result;
    }

    public static MergeResult Merge(
        IReadOnlyDictionary<Guid, BaseEntry> baseline,
        IEnumerable<TreeNode> mine,
        IEnumerable<TreeNode> theirs,
        MergeConflictResolution resolution = MergeConflictResolution.KeepMine)
    {
        var local = Index(mine);
        var remote = Index(theirs);
        var conflicts = new List<MergeConflict>();
        var notes = new List<string>();
        var chosen = new Dictionary<Guid, Pick>();
        var unresolved = new Dictionary<Guid, BaseEntry?>();
        int localChanges = 0, remoteChanges = 0;
        var countedLocal = new HashSet<Guid>();

        // Geänderte oder neu eingefügte Kinder machen das Löschen des ganzen Ordners
        // zum Konflikt. Die Entscheidung umfasst auch seinen Pfad und unveränderte Geschwister.
        var folderConflicts = new HashSet<Guid>();
        FindDeletedFolders(local, remote, "deleted in the file, folder or contents changed locally");
        FindDeletedFolders(remote, local, "deleted locally, folder or contents changed in the file");

        foreach (var id in local.Keys.Union(remote.Keys).Union(baseline.Keys))
        {
            local.TryGetValue(id, out var l);
            remote.TryGetValue(id, out var r);
            baseline.TryGetValue(id, out var b);
            if (l is null && r is null) continue;

            if (!folderConflicts.Contains(id))
            {
                if (l is not null && r is not null && l.Fingerprint == r.Fingerprint && l.ParentId == r.ParentId)
                {
                    chosen[id] = new(r, l);
                    continue;
                }
                if (Matches(l, b))
                {
                    if (r is not null) chosen[id] = new(r, l);
                    remoteChanges++;
                    continue;
                }
                if (Matches(r, b))
                {
                    if (l is not null) chosen[id] = new(l, l);
                    localChanges++;
                    countedLocal.Add(id);
                    continue;
                }

                conflicts.Add(new MergeConflict(id, (l ?? r!).Path,
                    l is null ? "deleted locally, changed in the file" :
                    r is null ? "changed locally, deleted in the file" :
                    "changed differently by you and in the file"));
            }

            // Beim Hintergrundabgleich bleiben der lokale Stand (auch eine Löschung)
            // und die alte Basis erhalten. Erst die bestätigte Übernahme löst den Konflikt.
            if (resolution == MergeConflictResolution.KeepMine)
            {
                if (l is not null) chosen[id] = new(l, l);
                localChanges++;
                countedLocal.Add(id);
                unresolved[id] = b;
            }
            else
            {
                if (r is not null) chosen[id] = new(r, l);
                remoteChanges++;
            }
        }

        static bool Matches(Entry? entry, BaseEntry? original) => entry is null
            ? original is null
            : original is not null && entry.ParentId == original.ParentId && SameContent(entry.Node, entry.Fingerprint, original.Fingerprint);

        void FindDeletedFolders(Dictionary<Guid, Entry> side, Dictionary<Guid, Entry> other, string description)
        {
            bool Deleted(Guid id) => baseline.ContainsKey(id) && !other.ContainsKey(id);
            foreach (var root in side.Values)
            {
                if (root.Node is not FolderNode folder || !Deleted(root.Id)) continue;
                // Ein gelöschter Vorfahr umfasst den gesamten Teilbaum bereits.
                if ((root.ParentId is { } parent && Deleted(parent)) || folderConflicts.Contains(root.Id)) continue;
                if (Matches(root, baseline[root.Id]) &&
                    !folder.Descendants().Any(n => !Matches(side[n.Id], baseline.GetValueOrDefault(n.Id)))) continue;

                folderConflicts.Add(root.Id);
                conflicts.Add(new MergeConflict(root.Id, root.Path, description));
                foreach (var child in folder.Descendants())
                {
                    // Auf der löschenden Seite herausverschobene Einträge unabhängig übernehmen.
                    if (other.ContainsKey(child.Id) && Matches(side[child.Id], baseline.GetValueOrDefault(child.Id))) continue;
                    folderConflicts.Add(child.Id);
                }
            }
        }

        // Elternordner müssen existieren und Ordner sein; Zyklen (gegenläufige Verschiebungen) auflösen.
        Guid? ParentOf(Guid id) => chosen[id].Source.ParentId;
        foreach (var id in chosen.Keys.ToList())
        {
            var parent = ParentOf(id);
            if (parent is { } p && (!chosen.TryGetValue(p, out var pp) || pp.Source.Node is not FolderNode))
            {
                // Ordner wurde gelöscht, Inhalt aber geändert ⇒ Ordner mit behalten, sonst nach oben
                var restore = local.GetValueOrDefault(p) ?? remote.GetValueOrDefault(p);
                if (restore is { Node: FolderNode } && !chosen.ContainsKey(p))
                {
                    RestoreChain(p);
                }
                else
                {
                    chosen[id] = chosen[id] with { Source = chosen[id].Source with { ParentId = null } };
                    notes.Add($"“{chosen[id].Source.Path}” was in a deleted folder and was moved to the top level.");
                }
            }
        }

        void RestoreChain(Guid folderId)
        {
            for (Guid? cur = folderId; cur is { } c && !chosen.ContainsKey(c);)
            {
                var entry = local.GetValueOrDefault(c) ?? remote.GetValueOrDefault(c);
                if (entry is null) break;
                chosen[c] = new(entry, local.GetValueOrDefault(c));
                notes.Add($"Folder “{entry.Path}” was kept because it still contains changes.");
                cur = entry.ParentId;
            }
        }

        foreach (var id in chosen.Keys.ToList())
        {
            var seen = new HashSet<Guid> { id };
            for (var p = ParentOf(id); p is { } pid; p = ParentOf(pid))
            {
                if (!chosen.ContainsKey(pid)) break;
                if (!seen.Add(pid))
                {
                    // Zyklus ⇒ Stand aus der Datei gilt
                    var fallback = remote.GetValueOrDefault(id)?.ParentId;
                    chosen[id] = chosen[id] with { Source = chosen[id].Source with { ParentId = fallback is { } f && chosen.ContainsKey(f) ? f : null } };
                    break;
                }
            }
        }

        // Reihenfolge je Ordner: lokal umsortiert und in der Datei nicht ⇒ lokale Reihenfolge (eine lokale Änderung);
        // sonst Datei-Reihenfolge. Beide umsortiert ⇒ die Datei gilt (Hinweis), kein Konflikt-Dialog nur wegen der Reihenfolge.
        var baseMap = (IReadOnlyDictionary<Guid, BaseEntry>)baseline;
        var localMoved = Reordered(baseMap, local.ToDictionary(kv => kv.Key, kv => kv.Value.Base));
        var remoteMoved = Reordered(baseMap, remote.ToDictionary(kv => kv.Key, kv => kv.Value.Base));
        var localOrder = new HashSet<Guid?>();
        foreach (var parent in localMoved.Select(id => local[id].ParentId).Distinct())
        {
            if (remoteMoved.Any(id => remote[id].ParentId == parent))
            {
                var where = parent is { } p && (local.GetValueOrDefault(p) ?? remote.GetValueOrDefault(p)) is { } folder ? $"“{folder.Path}”" : "the top level";
                notes.Add($"The order in {where} was changed in the file and locally – the order from the file was kept.");
                continue;
            }
            localOrder.Add(parent);
            foreach (var id in localMoved.Where(id => local[id].ParentId == parent && chosen.ContainsKey(id) && ParentOf(id) == parent))
                if (countedLocal.Add(id)) localChanges++;
        }

        // Kopien aufbauen, Reihenfolge: führende Seite (meist die Datei), Einträge der anderen Seite hinter ihrem Vorgänger dort.
        var copies = chosen.ToDictionary(kv => kv.Key, kv => CopyNode(kv.Value));
        var topLevel = new List<TreeNode>();
        List<Guid> OrderedChildren(Guid? parent)
        {
            var (lead, other) = localOrder.Contains(parent) ? (local, remote) : (remote, local);
            var list = lead.Values.Where(e => e.ParentId == parent && chosen.ContainsKey(e.Id) && ParentOf(e.Id) == parent)
                                  .OrderBy(e => e.Order).Select(e => e.Id).ToList();
            var otherSiblings = other.Values.Where(e => e.ParentId == parent).OrderBy(e => e.Order).Select(e => e.Id).ToList();
            for (var i = 0; i < otherSiblings.Count; i++)
            {
                var id = otherSiblings[i];
                if (list.Contains(id) || !chosen.ContainsKey(id) || ParentOf(id) != parent) continue;
                var predecessor = otherSiblings.Take(i).LastOrDefault(list.Contains);
                list.Insert(predecessor == Guid.Empty ? 0 : list.IndexOf(predecessor) + 1, id);
            }
            // alles Übrige (z. B. nach oben verschobene Waisen) hinten anhängen
            list.AddRange(chosen.Keys.Where(id => ParentOf(id) == parent && !list.Contains(id)));
            return list;
        }
        void Build(Guid? parent, Action<TreeNode> add)
        {
            foreach (var id in OrderedChildren(parent))
            {
                var node = copies[id];
                add(node);
                if (node is FolderNode folder) Build(id, child => folder.Add(child));
            }
        }
        Build(null, topLevel.Add);

        var newBase = remote.ToDictionary(kv => kv.Key, kv => kv.Value.Base);
        foreach (var (id, oldBase) in unresolved)
        {
            if (oldBase is null) newBase.Remove(id);
            else newBase[id] = oldBase;
        }

        return new MergeResult
        {
            Children = topLevel,
            NewBase = newBase,
            Conflicts = conflicts,
            LocalChanges = localChanges,
            RemoteChanges = remoteChanges,
            Notes = notes,
        };
    }

    /// <summary>Persönliches (Zugangsdaten-Zuordnung, Aufklapp-Zustand) per Id von <paramref name="source"/> übernehmen.</summary>
    public static List<TreeNode> WithPersonalFrom(IEnumerable<TreeNode> target, IEnumerable<TreeNode> source)
    {
        var byId = Index(source);
        var result = target.ToList();
        foreach (var (node, _) in Flatten(result))
        {
            if (!byId.TryGetValue(node.Id, out var s)) continue;
            PersonalFields.Of(s.Node.Settings).ApplyTo(node.Settings);
            if (node is FolderNode f && s.Node is FolderNode sf) f.IsExpanded = sf.IsExpanded;
        }
        return result;
    }

    /// <summary>
    /// Stand zum Schreiben in die gemeinsame Datei: Kopien von <paramref name="merged"/>, aber Favorit und Laufwerksfreigabe
    /// (und die übrigen <see cref="PersonalFields"/>) sind persönlich und bleiben so, wie sie in der Datei stehen (<paramref name="file"/>); neue Einträge bekommen keine (erben).
    /// Die Vault-Zuordnung schreibt <c>TeamLibraryFile</c> ohnehin nie.
    /// </summary>
    public static List<TreeNode> ForFile(IEnumerable<TreeNode> merged, IEnumerable<TreeNode> file)
    {
        var inFile = Index(file);
        var result = merged.Select(n => CopyWithIds(n, includePersonal: true)).ToList();
        foreach (var (node, _) in Flatten(result))
        {
            var credential = node.Settings.CredentialId;
            (inFile.TryGetValue(node.Id, out var f) ? PersonalFields.Of(f.Node.Settings) : PersonalFields.Empty).ApplyTo(node.Settings);
            node.Settings.CredentialId = credential;
        }
        return result;
    }

    /// <summary>Tiefe Kopie mit gleichen Ids (für den Export eines Teilbaums in einen eigenen Baum).</summary>
    public static TreeNode CopyWithIds(TreeNode node, bool includePersonal)
    {
        var copy = CopyShallow(node);
        if (!includePersonal) copy.Settings.CredentialId = null;
        if (node is FolderNode f)
            foreach (var child in f.Children)
                ((FolderNode)copy).Add(CopyWithIds(child, includePersonal));
        return copy;
    }

    private static TreeNode CopyShallow(TreeNode node)
    {
        TreeNode copy = node switch
        {
            FolderNode f => new FolderNode(f.Name, f.Id) { IsExpanded = f.IsExpanded },
            ConnectionNode c => new ConnectionNode(c.Name, c.Id) { Hostname = c.Hostname },
            _ => throw new NotSupportedException(node.GetType().Name),
        };
        copy.Settings = node.Settings.Clone();
        foreach (var (k, v) in node.Extensions) copy.Extensions[k] = v;
        return copy;
    }

    private static TreeNode CopyNode(Pick pick)
    {
        var copy = CopyShallow(pick.Source.Node);
        // Persönliches bleibt lokal: Zugangsdaten-Zuordnung, Favorit, Laufwerke und Aufklapp-Zustand
        // (neue Einträge: Favorit und Laufwerke aus der Datei, keine Zuordnung)
        if (pick.Local is { } local) PersonalFields.Of(local.Node.Settings).ApplyTo(copy.Settings);
        else copy.Settings.CredentialId = null;
        if (copy is FolderNode f && pick.Local?.Node is FolderNode lf) f.IsExpanded = lf.IsExpanded;
        return copy;
    }

    private sealed record Entry(Guid Id, Guid? ParentId, int Order, int Position, string Fingerprint, TreeNode Node, string Path)
    {
        public BaseEntry Base => new(ParentId, Fingerprint, Position);
    }
    private sealed record Pick(Entry Source, Entry? Local);

    private static Dictionary<Guid, Entry> Index(IEnumerable<TreeNode> topLevel)
    {
        var result = new Dictionary<Guid, Entry>();
        var order = 0;
        var positions = new Dictionary<Guid, int>();   // nächste freie Stelle je Elternordner (Guid.Empty = oberste Ebene)
        foreach (var (node, parent) in Flatten(topLevel))
        {
            // Auch die vom Bibliothekscontainer abgelöste lokale Kopie braucht den vollen relativen Pfad.
            var path = parent is { } p ? $"{result[p].Path}/{node.Name}" : node.Name;
            var key = parent ?? Guid.Empty;
            var position = positions.GetValueOrDefault(key);
            positions[key] = position + 1;
            result.TryAdd(node.Id, new Entry(node.Id, parent, order++, position, Fingerprint(node), node, path));
        }
        return result;
    }

    /// <summary>Markiert den lokalen Ordner, der die Team-Bibliothek enthält.</summary>
    public const string TeamContainerKey = "hostdeck:team";

    private static IEnumerable<(TreeNode Node, Guid? Parent)> Flatten(IEnumerable<TreeNode> topLevel)
    {
        foreach (var node in topLevel)
        {
            yield return (node, null);
            if (node is FolderNode folder)
                foreach (var item in FlattenChildren(folder))
                    yield return item;
        }
    }

    private static IEnumerable<(TreeNode Node, Guid? Parent)> FlattenChildren(FolderNode folder)
    {
        foreach (var child in folder.Children)
        {
            yield return (child, folder.Id);
            if (child is FolderNode sub)
                foreach (var item in FlattenChildren(sub))
                    yield return item;
        }
    }
}

/// <summary>
/// Persönliche Felder eines Eintrags: in Team-Bibliotheken nur lokal, nie Teil des gemeinsamen Stands. Was vom eigenen PC
/// abhängt, entscheidet jeder selbst: Vault-Zuordnung, Favorit und bei RDP Laufwerke, Anzeige (Modus, feste Auflösung,
/// automatische Größe, Farbtiefe), Audio (Wiedergabe, Qualität, Mikrofon), Zwischenablage, Drucker und Tastenkürzel.
/// </summary>
public sealed class PersonalFields
{
    private static readonly (string Name, Func<ConnectionSettings, object?> Get, Action<ConnectionSettings, object?> Set)[] Fields =
    [
        (nameof(ConnectionSettings.CredentialId), s => s.CredentialId, (s, v) => s.CredentialId = (Guid?)v),
        (nameof(ConnectionSettings.Favorite), s => s.Favorite, (s, v) => s.Favorite = (bool?)v),
        (nameof(RdpSettings.RedirectDiskDrives), s => s.Rdp.RedirectDiskDrives, (s, v) => s.Rdp.RedirectDiskDrives = (RdpDiskDrives?)v),
        (nameof(RdpSettings.RedirectDiskDrivesCustom), s => s.Rdp.RedirectDiskDrivesCustom, (s, v) => s.Rdp.RedirectDiskDrivesCustom = (string?)v),
        (nameof(RdpSettings.ResolutionMode), s => s.Rdp.ResolutionMode, (s, v) => s.Rdp.ResolutionMode = (RdpResolutionMode?)v),
        (nameof(RdpSettings.DesktopWidth), s => s.Rdp.DesktopWidth, (s, v) => s.Rdp.DesktopWidth = (int?)v),
        (nameof(RdpSettings.DesktopHeight), s => s.Rdp.DesktopHeight, (s, v) => s.Rdp.DesktopHeight = (int?)v),
        (nameof(RdpSettings.AutomaticResize), s => s.Rdp.AutomaticResize, (s, v) => s.Rdp.AutomaticResize = (bool?)v),
        (nameof(RdpSettings.ColorDepth), s => s.Rdp.ColorDepth, (s, v) => s.Rdp.ColorDepth = (RdpColorDepth?)v),
        (nameof(RdpSettings.RedirectSound), s => s.Rdp.RedirectSound, (s, v) => s.Rdp.RedirectSound = (RdpSoundRedirection?)v),
        (nameof(RdpSettings.SoundQuality), s => s.Rdp.SoundQuality, (s, v) => s.Rdp.SoundQuality = (RdpSoundQuality?)v),
        (nameof(RdpSettings.RedirectAudioCapture), s => s.Rdp.RedirectAudioCapture, (s, v) => s.Rdp.RedirectAudioCapture = (bool?)v),
        (nameof(RdpSettings.RedirectClipboard), s => s.Rdp.RedirectClipboard, (s, v) => s.Rdp.RedirectClipboard = (bool?)v),
        (nameof(RdpSettings.RedirectPrinters), s => s.Rdp.RedirectPrinters, (s, v) => s.Rdp.RedirectPrinters = (bool?)v),
        (nameof(RdpSettings.RedirectKeys), s => s.Rdp.RedirectKeys, (s, v) => s.Rdp.RedirectKeys = (bool?)v),
    ];

    /// <summary>Namen der persönlichen Felder (z. B. für Hinweise und Tests).</summary>
    public static IReadOnlyList<string> Names { get; } = Fields.Select(f => f.Name).ToList();

    private readonly object?[] _values;
    private PersonalFields(object?[] values) => _values = values;

    /// <summary>Alles leer (= erben).</summary>
    public static PersonalFields Empty { get; } = new(new object?[Fields.Length]);

    public static PersonalFields Of(ConnectionSettings s) => new(Fields.Select(f => f.Get(s)).ToArray());

    public void ApplyTo(ConnectionSettings s)
    {
        for (var i = 0; i < Fields.Length; i++) Fields[i].Set(s, _values[i]);
    }

    public static void Clear(ConnectionSettings s) => Empty.ApplyTo(s);

    /// <summary>Vergleichbare Darstellung der Werte (Cache-Schlüssel).</summary>
    public string Key => string.Join("\u001f", _values.Select(v => v?.ToString() ?? "\u0000"));
}
