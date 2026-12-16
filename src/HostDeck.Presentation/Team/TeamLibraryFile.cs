using System.Security.Cryptography;
using System.Text;
using HostDeck.Core.Model;
using HostDeck.Core.Sync;
using HostDeck.Import.MRemoteNG;

namespace HostDeck.Presentation.Team;

/// <summary>Gelesener Stand der Team-Datei.</summary>
public sealed record TeamSnapshot(
    IReadOnlyList<TreeNode> Children,
    ConfConsFileInfo Info,
    string Hash,
    string? Password,
    bool PasswordWasEntered,
    IReadOnlyList<string> Warnings)
{
    /// <summary>
    /// Gespeicherte Passwörter, die nicht entschlüsselt werden konnten (Eintrag und Feld). Sie sind im gelesenen Baum leer –
    /// ein Zurückschreiben würde sie für alle löschen. Lesen bleibt möglich, Schreiben nicht.
    /// </summary>
    public IReadOnlyList<string> UnreadableSecrets { get; init; } = [];

    /// <summary>Kurzer Hinweis für Status und Dialoge (null = alles lesbar).</summary>
    public string? UnreadableSecretsMessage => UnreadableSecrets.Count == 0 ? null
        : $"{UnreadableSecrets.Count} stored password(s) in the library file could not be decrypted. HostDeck does not save to " +
          "this file until they are fixed (e.g. re-enter them in mRemoteNG), because saving would erase them for everyone:\n\n" +
          string.Join("\n", UnreadableSecrets.Take(10).Select(s => "• " + s)) +
          (UnreadableSecrets.Count > 10 ? $"\n… and {UnreadableSecrets.Count - 10} more" : "");
}

/// <summary>Die Datei wurde zwischen Lesen und Schreiben von jemand anderem geändert ⇒ neu zusammenführen.</summary>
public sealed class TeamFileChangedException() : Exception("The team file has been changed in the meantime.");

/// <summary>
/// HD-17: Die Datei ist so geschützt, dass HostDeck sie nicht gleichwertig zurückschreiben kann (Windows-DPAPI).
/// Sie wird nie stillschweigend mit schwächerem Schutz (öffentlicher mRemoteNG-Standardschlüssel) neu geschrieben.
/// </summary>
public sealed class TeamFileProtectionException(string message) : Exception(message);

/// <summary>Jemand anderes schreibt gerade.</summary>
public sealed class TeamFileLockedException(string holder) : Exception($"The team file is being saved by {holder} right now. Please try again in a moment.")
{
    public string Holder { get; } = holder;
}

/// <summary>
/// Zugriff auf die gemeinsame <c>confCons.xml</c> (Netzlaufwerk oder lokale Kopie auf dem Jumphost).
/// Lesen ohne Sperre; Schreiben mit Sperrdatei, Prüfung auf zwischenzeitliche Änderung, atomarem Ersetzen
/// und lokaler Sicherung des vorherigen Stands. Format und Verschlüsselungsparameter der Datei bleiben erhalten,
/// damit Kollegen mit mRemoteNG sie weiter öffnen können.
/// </summary>
public static class TeamLibraryFile
{
    private static readonly TimeSpan StaleLock = TimeSpan.FromMinutes(2);

    /// <summary>Pfad kann eine Datei oder ein Ordner sein (Ordner ⇒ neueste *.xml darin, z. B. auf dem Jumphost).</summary>
    public static string? Resolve(string? configured)
    {
        if (string.IsNullOrWhiteSpace(configured)) return null;
        var path = configured.Trim();
        if (Directory.Exists(path))
        {
            return new DirectoryInfo(path).EnumerateFiles("*.xml")
                .OrderByDescending(f => f.LastWriteTimeUtc).FirstOrDefault()?.FullName;
        }
        return path;
    }

    /// <summary>Günstige Änderungsprüfung ohne Lesen des Inhalts.</summary>
    public static (DateTime WriteTimeUtc, long Length)? Probe(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? (info.LastWriteTimeUtc, info.Length) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public static TeamSnapshot Read(string path, string? knownPassword, Func<MasterPasswordRequest, string?>? askPassword)
    {
        var bytes = ReadShared(path);
        var content = Encoding.UTF8.GetString(bytes);
        string? entered = null;
        var importer = new ConfConsImporter(new ConfConsImportOptions
        {
            MasterPassword = knownPassword,
            CredentialExtraction = CredentialExtractionMode.Disabled, // Zugangsdaten bleiben 1:1 an den Knoten
            MasterPasswordProvider = askPassword is null ? null : r => entered = askPassword(r),
        });
        var result = importer.Import(content, Path.GetFileName(path));
        var password = entered ?? (result.File.CustomMasterPassword ? knownPassword : null);
        return new TeamSnapshot(result.Tree.Root.Children.ToList(), result.File, HashOf(bytes), password, entered is not null, result.Warnings)
        {
            UnreadableSecrets = UnreadableSecretsOf(result),
        };
    }

    /// <summary>
    /// Schreibt den zusammengeführten Stand. Wirft <see cref="TeamFileChangedException"/>, wenn die Datei
    /// seit dem Lesen (<paramref name="expectedHash"/>) geändert wurde, und <see cref="TeamFileLockedException"/>,
    /// wenn gerade jemand anderes schreibt. Liefert Hash und Inhalt des Geschriebenen (so wie ihn die anderen lesen –
    /// z. B. ergänzt mRemoteNG-Standardwerte für Felder, die eine ältere Datei noch nicht kannte).
    /// </summary>
    public static (string Hash, IReadOnlyList<TreeNode> Written) Write(string path, IEnumerable<TreeNode> children, ConfConsFileInfo format, string? password,
        string expectedHash, Action<byte[]>? backupPrevious, Action? validateRestore = null)
    {
        if (ProtectionProblem(format) is { } problem) throw new TeamFileProtectionException(problem);
        var tree = new ConnectionTree();
        foreach (var child in children) tree.Root.Add(TreeMerge.CopyWithIds(child, includePersonal: false));

        var exporter = new ConfConsExporter(new ConfConsExportOptions
        {
            MasterPassword = password,
            ConfVersion = Math.Clamp(format.ConfVersion, 2.6, ConfConsImporter.MaxKnownConfVersion),
            Engine = format.Engine ?? Import.MRemoteNG.Crypto.ConfConsCipherEngine.AES,
            Mode = format.Mode ?? Import.MRemoteNG.Crypto.ConfConsCipherMode.GCM,
            KdfIterations = format.KdfIterations ?? Import.MRemoteNG.Crypto.ConfConsDefaults.DefaultKdfIterations,
            // HD-17: alte Vollverschlüsselung (vor 2.6) bleibt vollverschlüsselt – nie Klartext-XML daraus machen
            FullFileEncryption = format.FullFileEncryption || format.LegacyFullFileEncryption,
        });
        var xml = exporter.Export(tree);
        var bytes = new UTF8Encoding(false).GetBytes(xml);
        var written = new ConfConsImporter(new ConfConsImportOptions
        {
            MasterPassword = password,
            CredentialExtraction = CredentialExtractionMode.Disabled,
        }).Import(xml).Tree.Root.Children.ToList();

        using var _ = AcquireLock(path);
        var current = File.Exists(path) ? ReadShared(path) : [];
        if (HashOf(current) != expectedHash) throw new TeamFileChangedException();

        if (validateRestore is not null && (backupPrevious is null || current.Length == 0))
            throw new IOException("Restoring requires a backup of the current library.");
        if (current.Length > 0)
        {
            try { backupPrevious?.Invoke(current); }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                if (validateRestore is not null)
                    throw new IOException("The current library could not be backed up.", ex);
                Services.AppLog.Error("Team backup", ex);
            }
        }

        var temp = path + ".hostdeck-tmp";
        try
        {
            File.WriteAllBytes(temp, bytes);
            if (validateRestore is not null)
            {
                // Die Vorsicherung kann Zeit brauchen. Vor dem Ersetzen Quelle und Ziel erneut prüfen.
                validateRestore();
                if (HashOf(ReadShared(path)) != expectedHash) throw new TeamFileChangedException();
            }
            File.Move(temp, path, overwrite: true); // atomar auf demselben Laufwerk/derselben Freigabe
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
        return (HashOf(bytes), written);
    }

    private static IReadOnlyList<string> UnreadableSecretsOf(ConfConsImportResult result)
    {
        if (result.Statistics.SecretsFailed == 0) return [];
        // Warnung des Importers: „Pfad: Feld could not be decrypted (Grund) – field left empty.“ ⇒ nur Pfad und Feld zeigen
        var lines = result.Warnings.Where(w => w.Contains(" could not be decrypted", StringComparison.Ordinal))
            .Select(w => w[..w.IndexOf(" could not be decrypted", StringComparison.Ordinal)]).ToList();
        return lines.Count == result.Statistics.SecretsFailed ? lines
            : [.. lines, .. Enumerable.Repeat("(entry not named)", Math.Max(0, result.Statistics.SecretsFailed - lines.Count))];
    }

    private static void EnsureSecretsReadable(ConfConsImportResult result)
    {
        if (result.Statistics.SecretsFailed > 0)
            throw new ConfConsFormatException("One or more stored secrets could not be decrypted. The file was left unchanged.");
    }

    /// <summary>
    /// HD-18: Inhalt einer Bibliotheksdatei (z. B. Sicherung/Version) mit dem alten Passwort lesen und mit dem neuen
    /// schreiben. Format (Engine, Modus, Vollverschlüsselung) bleibt erhalten, KDF-Iterationen mindestens <paramref name="minKdfIterations"/>.
    /// Wirft <see cref="ConfConsAuthenticationException"/>, wenn das alte Passwort nicht passt.
    /// </summary>
    public static byte[] ReencryptContent(byte[] content, string? oldPassword, string newPassword, int minKdfIterations)
    {
        var result = new ConfConsImporter(new ConfConsImportOptions
        {
            MasterPassword = oldPassword,
            CredentialExtraction = CredentialExtractionMode.Disabled,
        }).Import(Encoding.UTF8.GetString(content));
        EnsureSecretsReadable(result);
        if (ProtectionProblem(result.File) is { } problem) throw new TeamFileProtectionException(problem);
        var tree = new ConnectionTree(result.Tree.Root.Name);
        foreach (var child in result.Tree.Root.Children.ToList()) tree.Root.Add(child);
        var format = result.File;
        var xml = new ConfConsExporter(new ConfConsExportOptions
        {
            MasterPassword = newPassword,
            ConfVersion = Math.Clamp(format.ConfVersion, 2.6, ConfConsImporter.MaxKnownConfVersion),
            Engine = format.Engine ?? Import.MRemoteNG.Crypto.ConfConsCipherEngine.AES,
            Mode = format.Mode ?? Import.MRemoteNG.Crypto.ConfConsCipherMode.GCM,
            KdfIterations = Math.Max(format.KdfIterations ?? 1000, minKdfIterations),
            FullFileEncryption = format.FullFileEncryption || format.LegacyFullFileEncryption,
        }).Export(tree);
        return new UTF8Encoding(false).GetBytes(xml);
    }

    /// <summary>
    /// HD-17: Grund, warum diese Datei nicht geschrieben werden darf, ohne ihren Schutz abzuschwächen – sonst <c>null</c>.
    /// </summary>
    public static string? ProtectionProblem(ConfConsFileInfo format) => format.DpapiProtected
        ? "The library file is protected with Windows DPAPI (bound to one Windows account). HostDeck cannot write it with " +
          "the same protection and never rewrites it with weaker protection, so it is used read-only. To share and edit it, " +
          "set a master password for it in mRemoteNG."
        : null;

    public static string HashOf(byte[] content) => Convert.ToHexString(SHA256.HashData(content));

    /// <summary>Obergrenze: auch sehr große Bestände (50.000 Verbindungen) bleiben deutlich darunter.</summary>
    public const long MaxFileBytes = ConfConsImporter.MaxFileBytes;

    internal static byte[] ReadShared(string path)
    {
        // mRemoteNG/andere HostDeck-Instanzen dürfen die Datei gleichzeitig offen haben
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                // Erst Größe prüfen, dann lesen – und auch beim Lesen nie mehr als die Grenze annehmen (Datei kann wachsen)
                if (stream.Length > MaxFileBytes) throw new ConfConsFormatException($"The team file is too large ({stream.Length / 1024 / 1024} MB, maximum {MaxFileBytes / 1024 / 1024} MB).");
                using var ms = new MemoryStream();
                var buffer = new byte[81920];
                int read;
                while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (ms.Length + read > MaxFileBytes) throw new ConfConsFormatException("The team file is too large.");
                    ms.Write(buffer, 0, read);
                }
                return ms.ToArray();
            }
            catch (IOException) when (attempt < 4 && File.Exists(path))
            {
                Thread.Sleep(200 * (attempt + 1)); // kurz gesperrt (gerade ersetzt)
            }
        }
    }

    internal static IDisposable AcquireLock(string path)
    {
        var lockPath = path + ".hostdeck-lock";
        for (var attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                var stream = new FileStream(lockPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.DeleteOnClose);
                var info = Encoding.UTF8.GetBytes($"{Environment.UserName}@{Environment.MachineName} {DateTime.UtcNow:O}");
                stream.Write(info);
                stream.Flush();
                return stream;
            }
            catch (IOException) when (File.Exists(lockPath))
            {
                var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(lockPath);
                if (age > StaleLock && attempt == 0)
                {
                    TryDelete(lockPath); // verwaist (Absturz/Netzabbruch)
                    continue;
                }
                string holder;
                try { holder = SanitizeHolder(File.ReadAllText(lockPath).Split(' ')[0]); }
                catch (IOException) { holder = "a colleague"; }
                throw new TeamFileLockedException(string.IsNullOrWhiteSpace(holder) ? "a colleague" : holder);
            }
        }
        throw new TeamFileLockedException("a colleague");
    }

    /// <summary>Inhalt der Sperrdatei stammt vom Share ⇒ nur kurze, druckbare „benutzer@rechner“-Angabe anzeigen.</summary>
    internal static string SanitizeHolder(string raw)
    {
        var clean = new string(raw.Where(c => char.IsLetterOrDigit(c) || c is '@' or '.' or '-' or '_' or '\\' or '$').Take(64).ToArray());
        return clean.Length == 0 ? "a colleague" : clean;
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }
}
