using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using HostDeck.Core.Model;

namespace HostDeck.Core.Sync;

/// <summary>Zustand eines Knotens zum Zeitpunkt der letzten Synchronisation (ohne Inhalt, nur Prüfsumme).</summary>
public sealed record BaseEntry(Guid? ParentId, string Fingerprint);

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

    /// <summary>Prüfsumme über alle synchronisierten Felder (ohne UI-Zustand und persönliche Zuordnungen).</summary>
    public static string Fingerprint(TreeNode node)
    {
        var settings = node.Settings.Clone();
        settings.CredentialId = null;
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
    public static Dictionary<Guid, BaseEntry> Snapshot(IEnumerable<TreeNode> topLevel)
    {
        var result = new Dictionary<Guid, BaseEntry>();
        foreach (var (node, parent) in Flatten(topLevel))
            result[node.Id] = new BaseEntry(parent, Fingerprint(node));
        return result;
    }

    /// <summary>Anzahl lokaler Änderungen gegenüber der Basis (für die Anzeige „N nicht synchronisiert“).</summary>
    public static int CountChanges(IEnumerable<TreeNode> mine, IReadOnlyDictionary<Guid, BaseEntry> baseline)
    {
        var current = Snapshot(mine);
        var changed = current.Count(kv => !baseline.TryGetValue(kv.Key, out var b) || b != kv.Value);
        changed += baseline.Keys.Count(id => !current.ContainsKey(id));
        return changed;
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
            : original is not null && entry.Fingerprint == original.Fingerprint && entry.ParentId == original.ParentId;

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

        // Kopien aufbauen, Reihenfolge: Datei-Reihenfolge, lokal neue/verschobene hinter ihrem lokalen Vorgänger.
        var copies = chosen.ToDictionary(kv => kv.Key, kv => CopyNode(kv.Value));
        var topLevel = new List<TreeNode>();
        List<Guid> OrderedChildren(Guid? parent)
        {
            var list = remote.Values.Where(e => e.ParentId == parent && chosen.ContainsKey(e.Id) && ParentOf(e.Id) == parent)
                                    .OrderBy(e => e.Order).Select(e => e.Id).ToList();
            var localSiblings = local.Values.Where(e => e.ParentId == parent).OrderBy(e => e.Order).Select(e => e.Id).ToList();
            for (var i = 0; i < localSiblings.Count; i++)
            {
                var id = localSiblings[i];
                if (list.Contains(id) || !chosen.ContainsKey(id) || ParentOf(id) != parent) continue;
                var predecessor = localSiblings.Take(i).LastOrDefault(list.Contains);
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

        var newBase = remote.ToDictionary(kv => kv.Key, kv => new BaseEntry(kv.Value.ParentId, kv.Value.Fingerprint));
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
            node.Settings.CredentialId = s.Node.Settings.CredentialId;
            if (node is FolderNode f && s.Node is FolderNode sf) f.IsExpanded = sf.IsExpanded;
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
        // Persönliches bleibt lokal: Zugangsdaten-Zuordnung und Aufklapp-Zustand
        copy.Settings.CredentialId = pick.Local?.Node.Settings.CredentialId;
        if (copy is FolderNode f && pick.Local?.Node is FolderNode lf) f.IsExpanded = lf.IsExpanded;
        return copy;
    }

    private sealed record Entry(Guid Id, Guid? ParentId, int Order, string Fingerprint, TreeNode Node, string Path);
    private sealed record Pick(Entry Source, Entry? Local);

    private static Dictionary<Guid, Entry> Index(IEnumerable<TreeNode> topLevel)
    {
        var result = new Dictionary<Guid, Entry>();
        var order = 0;
        foreach (var (node, parent) in Flatten(topLevel))
        {
            // Auch die vom Bibliothekscontainer abgelöste lokale Kopie braucht den vollen relativen Pfad.
            var path = parent is { } p ? $"{result[p].Path}/{node.Name}" : node.Name;
            result.TryAdd(node.Id, new Entry(node.Id, parent, order++, Fingerprint(node), node, path));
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
