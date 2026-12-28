using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using HostDeck.Core.Inheritance;
using HostDeck.Core.Model;
using HostDeck.Protocols.Ssh;

namespace HostDeck.Presentation.ViewModels;

/// <summary>Auswahl in einer Liste; <c>Value == null</c> bedeutet „erben“.</summary>
public sealed record Option<T>(T? Value, string Label) where T : struct
{
    public override string ToString() => Label;
}

public sealed record CredentialOption(Guid? Id, string Label)
{
    public override string ToString() => Label;
}

/// <summary>
/// Eigenschaften eines Ordners oder einer Verbindung bearbeiten. Leeres Feld / „(geerbt …)“ / dritter
/// Checkbox-Zustand = vom Elternordner erben. Änderungen werden erst mit <see cref="Apply"/> übernommen.
/// </summary>
public sealed partial class ConnectionEditorViewModel : ObservableObject
{
    private readonly TreeNode _node;
    private readonly ConnectionSettings _inherited; // effektive Werte des Elternknotens

    public ConnectionEditorViewModel(TreeNode node, CredentialVault vault)
    {
        _node = node;
        Vault = vault;
        _inherited = node.Parent is { } parent ? SettingsResolver.Resolve(parent) : SettingsResolver.Resolve(new FolderNode("_"));
        InheritedFrom = node.Parent is { Parent: not null } p ? p.Name : "Defaults";

        var s = node.Settings;
        _name = node.Name;
        _hostname = (node as ConnectionNode)?.Hostname ?? "";
        // Nur Protokolle zur Auswahl, die HostDeck wirklich verbindet (aus mRemoteNG übernommene andere bleiben sichtbar,
        // solange der Eintrag sie nutzt). SSH1 ist veraltet und unsicher – HostDeck verbindet es ohnehin per SSH (Version 2).
        // SSH1-Einträge aus mRemoteNG werden als „SSH“ angezeigt (HostDeck verbindet sie ohnehin per SSH2); der gespeicherte
        // Wert bleibt SSH1, solange man das Protokoll nicht ändert – so sieht die Team-Datei für mRemoteNG-Kollegen gleich aus.
        _keepSsh1 = s.Protocol == ProtocolKind.Ssh1;
        ProtocolOptions = Options(_inherited.Protocol)
            .Where(o => o.Value is null || SupportedProtocols.Contains(o.Value.Value) || (o.Value == s.Protocol && o.Value != ProtocolKind.Ssh1))
            .ToList();
        _protocol = Find(ProtocolOptions, _keepSsh1 ? ProtocolKind.Ssh2 : s.Protocol);
        _port = s.Port?.ToString(CultureInfo.InvariantCulture) ?? "";
        _description = s.Description ?? "";
        _tags = s.EnvironmentTags ?? "";
        _favorite = s.Favorite;

        List<CredentialOption> credentials = [new CredentialOption(null, "(none – username/password below or inherited)"),
            .. vault.Items.OrderBy(c => c.Name).Select(c => new CredentialOption(c.Id, $"{c.Name}  ({c.DisplayUser})"))];
        // Verweis auf ein Anmeldeprofil, das in diesem Tresor fehlt (z. B. Team-Eintrag eines Kollegen): behalten statt
        // beim Speichern stillschweigend zu löschen
        if (s.CredentialId is { } unknownId && credentials.All(o => o.Id != unknownId))
            credentials.Add(new CredentialOption(unknownId, "(saved credential – not in this vault, kept)"));
        CredentialOptions = credentials;
        _credential = CredentialOptions.FirstOrDefault(o => o.Id == s.CredentialId) ?? CredentialOptions[0];
        _username = s.Username ?? "";
        _domain = s.Domain ?? "";
        HasOwnPassword = s.Password is { Length: > 0 };
        _inheritPassword = s.Password is null;

        var r = s.Rdp;
        _resolution = Find(ResolutionOptions = Options(_inherited.Rdp.ResolutionMode), r.ResolutionMode);
        _colorDepth = Find(ColorOptions = Options(_inherited.Rdp.ColorDepth), r.ColorDepth);
        _authLevel = Find(AuthLevelOptions = Options(_inherited.Rdp.AuthenticationLevel), r.AuthenticationLevel);
        _sound = Find(SoundOptions = Options(_inherited.Rdp.RedirectSound), r.RedirectSound);
        _drives = Find(DriveOptions = Options(_inherited.Rdp.RedirectDiskDrives), r.RedirectDiskDrives);
        _driveLetters = r.RedirectDiskDrivesCustom ?? "";
        _gatewayUsage = Find(GatewayUsageOptions = Options(_inherited.Rdp.Gateway.Usage), r.Gateway.Usage);
        _gatewayHost = r.Gateway.Hostname ?? "";
        var serial = s.Serial;
        var inheritedSerial = _inherited.Serial;
        _baudRate = serial.BaudRate?.ToString(CultureInfo.InvariantCulture) ?? "";
        DataBitsOptions = [new Option<int>(null, $"(inherited: {inheritedSerial.DataBits})"), .. new[] { 8, 7, 6, 5 }.Select(b => new Option<int>(b, b.ToString(CultureInfo.InvariantCulture)))];
        _dataBits = DataBitsOptions.FirstOrDefault(o => o.Value == serial.DataBits) ?? DataBitsOptions[0];
        _parity = Find(ParityOptions = Options(inheritedSerial.Parity), serial.Parity);
        _stopBits = Find(StopBitsOptions = Options(inheritedSerial.StopBits), serial.StopBits);
        _flowControl = Find(FlowControlOptions = Options(inheritedSerial.FlowControl), serial.FlowControl);
        _useCredSsp = r.UseCredSsp;
        _redirectClipboard = r.RedirectClipboard;
        _redirectPrinters = r.RedirectPrinters;
        _redirectKeys = r.RedirectKeys;
        _consoleSession = r.UseConsoleSession;
        _restrictedAdmin = r.UseRestrictedAdmin;

        // Ab hier: Änderungen des Benutzers merken (für das gleichzeitige Bearbeiten mehrerer Einträge)
        foreach (var name in CopyOrder)
            _initial[name] = typeof(ConnectionEditorViewModel).GetProperty(name)!.GetValue(this);
        PropertyChanged += (_, e) =>
        {
            // Automatisch nachgezogene Werte (Port ⇄ Protokoll) zählen nicht als Änderung des Benutzers: Das Ziel zieht
            // sie selbst nach – und behält dabei seinen eigenen Port.
            if (_syncing) return;
            if (e.PropertyName is { } name && !_touched.Contains(name)) _touched.Add(name);
        };
    }

    // ---- Mehrere Einträge gleichzeitig ----------------------------------------------------------------
    private readonly List<string> _touched = [];
    private readonly Dictionary<string, object?> _initial = [];

    /// <summary>Bearbeitet mehrere markierte Einträge: Name und Adresse sind ausgeblendet, nur Geändertes wird übernommen.</summary>
    public int BulkCount { get; init; } = 1;
    public bool IsBulk => BulkCount > 1;
    public bool ShowNameAndHost => !IsBulk;
    public bool ShowHost => IsConnection && !IsBulk;

    /// <summary>Werte, die vererbt bzw. per Auswahl gewählt werden (Option-Listen gehören je Eintrag zum eigenen Editor).</summary>
    private static readonly Dictionary<string, string> OptionLists = new()
    {
        [nameof(Protocol)] = nameof(ProtocolOptions), [nameof(Resolution)] = nameof(ResolutionOptions),
        [nameof(ColorDepth)] = nameof(ColorOptions), [nameof(AuthLevel)] = nameof(AuthLevelOptions),
        [nameof(Sound)] = nameof(SoundOptions), [nameof(Drives)] = nameof(DriveOptions),
        [nameof(GatewayUsage)] = nameof(GatewayUsageOptions), [nameof(Credential)] = nameof(CredentialOptions),
        [nameof(DataBits)] = nameof(DataBitsOptions), [nameof(Parity)] = nameof(ParityOptions),
        [nameof(StopBits)] = nameof(StopBitsOptions), [nameof(FlowControl)] = nameof(FlowControlOptions),
    };

    private static readonly string[] CopyOrder =
    [
        // Ja/Nein-Optionen über ihren wirksamen Wert (IsXyz): Das Ziel speichert dann nur eine Abweichung von SEINEM Ordner.
        nameof(Protocol), nameof(Port), nameof(Description), nameof(Tags), nameof(IsFavorite),
        nameof(Credential), nameof(Username), nameof(Domain), nameof(InheritPassword), nameof(ClearPassword),
        nameof(Resolution), nameof(ColorDepth), nameof(AuthLevel), nameof(Sound), nameof(Drives), nameof(DriveLetters), nameof(GatewayUsage), nameof(GatewayHost),
        nameof(IsCredSsp), nameof(IsRedirectClipboard), nameof(IsRedirectPrinters), nameof(IsRedirectKeys), nameof(IsConsoleSession), nameof(IsRestrictedAdmin),
        nameof(BaudRate), nameof(DataBits), nameof(Parity), nameof(StopBits), nameof(FlowControl),
    ];

    /// <summary>
    /// Nur die hier vom Benutzer geänderten Felder in den Editor eines anderen Eintrags übernehmen (dessen übrige Werte
    /// bleiben). Danach <see cref="Apply"/> am Ziel aufrufen.
    /// </summary>
    public void CopyChangesTo(ConnectionEditorViewModel target)
    {
        foreach (var name in CopyOrder.Where(_touched.Contains))
        {
            // Durch die Vault-Wahl automatisch geleerte Felder nicht übertragen: Das Ziel entscheidet selbst (Team-Einträge
            // behalten ihre gemeinsamen Felder) – übernommen wird nur, was der Benutzer danach selbst eingetragen hat.
            if (_beforeVault is not null && name is nameof(Username) or nameof(Domain) or nameof(InheritPassword) or nameof(ClearPassword)
                && Equals(typeof(ConnectionEditorViewModel).GetProperty(name)!.GetValue(this), name switch
                {
                    nameof(InheritPassword) => (object)true,
                    nameof(ClearPassword) => false,
                    _ => "",
                }))
                continue;
            var property = typeof(ConnectionEditorViewModel).GetProperty(name)!;
            var value = property.GetValue(this);
            if (Equals(value, _initial[name])) continue; // geändert und wieder zurückgestellt ⇒ nichts übernehmen
            if (OptionLists.TryGetValue(name, out var listName))
            {
                // Option des Ziels mit gleichem Wert (Beschriftung „geerbt: …“ unterscheidet sich je Eintrag)
                var key = value?.GetType().GetProperty("Value")?.GetValue(value) ?? value?.GetType().GetProperty("Id")?.GetValue(value);
                var list = (System.Collections.IEnumerable)typeof(ConnectionEditorViewModel).GetProperty(listName)!.GetValue(target)!;
                value = list.Cast<object>().FirstOrDefault(o => Equals(o.GetType().GetProperty("Value")?.GetValue(o) ?? o.GetType().GetProperty("Id")?.GetValue(o), key));
                if (value is null) continue; // z. B. Protokoll steht beim Ziel nicht zur Wahl
            }
            property.SetValue(target, value);
        }
        if (!string.IsNullOrEmpty(NewPassword)) target.NewPassword = NewPassword;
    }

    public CredentialVault Vault { get; }
    public bool IsConnection => _node is ConnectionNode;
    public bool IsFolder => _node is FolderNode;
    public string InheritedFrom { get; }
    public string Title => IsBulk ? $"{BulkCount} connections selected – only changed fields are applied to all"
        : IsFolder ? $"Folder “{_node.Name}” – defaults for all entries inside" : $"Connection “{_node.Name}”";

    // ---- Allgemein --------------------------------------------------------------------------------
    [ObservableProperty] private string _name;
    [ObservableProperty] private string _hostname;
    [ObservableProperty] private Option<ProtocolKind> _protocol;
    [ObservableProperty] private string _port;
    [ObservableProperty] private string _description;
    [ObservableProperty] private string _tags;
    [ObservableProperty] private bool? _favorite;

    public IReadOnlyList<Option<ProtocolKind>> ProtocolOptions { get; }

    private readonly bool _keepSsh1;

    private static readonly HashSet<ProtocolKind> SupportedProtocols =
        [ProtocolKind.Rdp, ProtocolKind.Ssh2, ProtocolKind.Telnet, ProtocolKind.Raw, ProtocolKind.Serial, ProtocolKind.Vnc, ProtocolKind.Http, ProtocolKind.Https];
    public string PortPlaceholder => _inherited.Port is { } p && IsInheritedProtocolPort && Protocol.Value is null ? $"inherited: {p}" : $"default: {ProtocolDefaults.DefaultPort(EffectiveProtocol)}";
    private ProtocolKind EffectiveProtocol => Protocol.Value ?? _inherited.Protocol ?? ProtocolKind.Rdp;

    /// <summary>RDP-Reiter nur bei RDP-Verbindungen; Ordner zeigen ihn immer (Vorgaben für die Einträge darin).</summary>
    public bool ShowRdpTab => IsFolder || EffectiveProtocol == ProtocolKind.Rdp;

    // ---- Seriell (COM-Port statt Hostname, keine Portnummer) ------------------------------------------
    public bool IsSerial => IsConnection && EffectiveProtocol == ProtocolKind.Serial;
    public bool ShowNetworkHost => ShowHost && !IsSerial;
    public bool ShowSerialPort => ShowHost && IsSerial;
    public bool ShowPort => !IsSerial;
    /// <summary>COM-Ports dieses PCs als Vorschlag (eingeben lässt sich jeder Name, z. B. für ein später eingestecktes Kabel).</summary>
    public IReadOnlyList<string> SerialPorts { get; } = IsSerialCapable() ? SerialSession.AvailablePorts() : [];
    public IReadOnlyList<string> BaudRates { get; } = ["1200", "2400", "4800", "9600", "19200", "38400", "57600", "115200", "230400", "460800", "921600"];
    public IReadOnlyList<Option<int>> DataBitsOptions { get; }
    public IReadOnlyList<Option<SerialParity>> ParityOptions { get; }
    public IReadOnlyList<Option<SerialStopBits>> StopBitsOptions { get; }
    public IReadOnlyList<Option<SerialFlowControl>> FlowControlOptions { get; }
    [ObservableProperty] private string _baudRate;
    [ObservableProperty] private Option<int> _dataBits;
    [ObservableProperty] private Option<SerialParity> _parity;
    [ObservableProperty] private Option<SerialStopBits> _stopBits;
    [ObservableProperty] private Option<SerialFlowControl> _flowControl;
    public string BaudRatePlaceholder => $"inherited: {_inherited.Serial.BaudRate}";

    private static bool IsSerialCapable() => OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS();
    private bool IsInheritedProtocolPort => _node.Parent is not null && SettingsResolver.FindOrigin(_node.Parent, x => x.Port) is not null;
    public string DescriptionPlaceholder => Hint(_inherited.Description);
    public string TagsPlaceholder => Hint(_inherited.EnvironmentTags);

    // ---- Protokoll ⇄ Port ----
    // Protokoll gewählt ⇒ dessen Standardport eintragen (nur wenn das Feld leer ist oder den Standardport des bisherigen
    // Protokolls enthält – eigene Ports bleiben). Bekannter Port eines anderen Protokolls eingetippt (22, 3389 …) ⇒ Protokoll
    // passend umstellen; tippt man weiter („22“ → „2200“), wird die automatische Umstellung wieder zurückgenommen.
    private bool _syncing;
    private Option<ProtocolKind>? _autoSwitchedFrom;

    private static readonly Dictionary<int, ProtocolKind> WellKnownPorts = new()
    {
        [22] = ProtocolKind.Ssh2, [23] = ProtocolKind.Telnet, [80] = ProtocolKind.Http, [443] = ProtocolKind.Https,
        [3389] = ProtocolKind.Rdp, [5900] = ProtocolKind.Vnc,
    };

    partial void OnProtocolChanged(Option<ProtocolKind>? oldValue, Option<ProtocolKind> newValue)
    {
        OnPropertyChanged(nameof(PortPlaceholder));
        OnPropertyChanged(nameof(ShowRdpTab));
        OnPropertyChanged(nameof(IsSerial));
        OnPropertyChanged(nameof(ShowNetworkHost));
        OnPropertyChanged(nameof(ShowSerialPort));
        OnPropertyChanged(nameof(ShowPort));
        if (_syncing || oldValue is null) return;
        _autoSwitchedFrom = null; // bewusst gewählt
        var oldProtocol = oldValue.Value ?? _inherited.Protocol ?? ProtocolKind.Rdp;
        var newProtocol = EffectiveProtocol;
        if (oldProtocol == newProtocol) return;
        var current = Port.Trim();
        if (current.Length > 0 && current != ProtocolDefaults.DefaultPort(oldProtocol).ToString(CultureInfo.InvariantCulture)) return;
        var port = ProtocolDefaults.DefaultPort(newProtocol);
        _syncing = true;
        // Protokoll wieder auf „geerbt“ ⇒ auch den Port erben; sonst Standardport sichtbar eintragen
        try { Port = newValue.Value is null || port == 0 ? "" : port.ToString(CultureInfo.InvariantCulture); }
        finally { _syncing = false; }
    }

    partial void OnPortChanged(string value)
    {
        if (_syncing) return;
        var known = int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port)
                    && WellKnownPorts.TryGetValue(port, out var p) ? p : (ProtocolKind?)null;
        _syncing = true;
        try
        {
            if (known is { } protocol && protocol != EffectiveProtocol
                && !(protocol == ProtocolKind.Ssh2 && EffectiveProtocol == ProtocolKind.Ssh1))
            {
                _autoSwitchedFrom ??= Protocol;
                Protocol = ProtocolOptions.FirstOrDefault(o => o.Value == protocol) ?? Protocol;
            }
            else if (known is null && _autoSwitchedFrom is { } previous)
            {
                // „22“ war nur der Anfang von „2200“ ⇒ wieder das vorherige Protokoll
                Protocol = previous;
                _autoSwitchedFrom = null;
            }
        }
        finally { _syncing = false; }
    }

    // ---- Anmeldung --------------------------------------------------------------------------------
    public IReadOnlyList<CredentialOption> CredentialOptions { get; }
    [ObservableProperty] private CredentialOption _credential;
    [ObservableProperty] private string _username;
    [ObservableProperty] private string _domain;
    /// <summary>Neues Passwort (aus der PasswordBox); <c>null</c> = unverändert.</summary>
    public string? NewPassword { get; set; }
    public bool HasOwnPassword { get; }
    [ObservableProperty] private bool _inheritPassword;
    /// <summary>
    /// Eintrag einer Team-Bibliothek: Benutzer/Passwort stehen in der gemeinsamen Datei, die Vault-Zuordnung ist persönlich.
    /// Dann werden eigene Felder bei der Wahl eines Vault-Eintrags nicht geleert – sonst wäre das Login für alle weg.
    /// </summary>
    public bool IsSharedLibraryEntry { get; init; }

    /// <summary>Team-Eintrag: welche RDP-Einstellungen nur für einen selbst gelten (siehe Core.Sync.PersonalFields).</summary>
    public string? PersonalRdpNotice => IsSharedLibraryEntry
        ? "Only for you: display, audio, clipboard, printers, Windows keys and drives are personal settings – they are not saved to the shared library."
        : null;

    /// <summary>Hinweis nach der Wahl eines Vault-Eintrags (was mit den eigenen Feldern passiert ist).</summary>
    [ObservableProperty] private string? _credentialNotice;
    public bool HasCredentialNotice => CredentialNotice is not null;
    partial void OnCredentialNoticeChanged(string? value) => OnPropertyChanged(nameof(HasCredentialNotice));

    private (string Username, string Domain, bool InheritPassword, bool ClearPassword, string? NewPassword)? _beforeVault;

    /// <summary>
    /// Vault-Eintrag gewählt ⇒ eigene Felder am selben Eintrag wären ohnehin wirkungslos (der Vault hat Vorrang): leeren,
    /// damit kein altes Passwort liegen bleibt. Zurück auf „(none)“ vor dem Speichern stellt sie wieder her.
    /// </summary>
    partial void OnCredentialChanged(CredentialOption value)
    {
        if (value.Id is null)
        {
            if (_beforeVault is { } before)
            {
                (Username, Domain, InheritPassword, ClearPassword, NewPassword) = before;
                _beforeVault = null;
            }
            CredentialNotice = null;
            return;
        }
        var hasOwn = Username.Trim().Length > 0 || Domain.Trim().Length > 0 || (!InheritPassword && HasOwnPassword)
                     || !string.IsNullOrEmpty(NewPassword) || _beforeVault is not null;
        if (!hasOwn) { CredentialNotice = null; return; }
        if (IsSharedLibraryEntry)
        {
            CredentialNotice = "Your vault entry is used for you. The username/password stored in the shared library stay for the others.";
            return;
        }
        _beforeVault ??= (Username, Domain, InheritPassword, ClearPassword, NewPassword);
        Username = "";
        Domain = "";
        InheritPassword = true;
        ClearPassword = false;
        NewPassword = null;
        CredentialNotice = "The username, domain and password of this entry were removed – the vault entry is used instead. " +
                           "Select “(none)” again to get them back.";
    }

    public string CredentialHint => IsFolder
        ? "Applies to all connections in this folder that have no login of their own (e.g. your RADIUS login for all switches). Without a login, HostDeck asks when connecting."
        : "A vault entry takes precedence over the fields below. Without any login, HostDeck asks when connecting.";
    /// <summary>Gespeichertes Passwort löschen (danach: kein Passwort, beim Verbinden wird gefragt).</summary>
    [ObservableProperty] private bool _clearPassword;
    public bool CanClearPassword => HasOwnPassword && !InheritPassword;
    partial void OnInheritPasswordChanged(bool value) { OnPropertyChanged(nameof(CanClearPassword)); OnPropertyChanged(nameof(PasswordHint)); }
    partial void OnClearPasswordChanged(bool value) => OnPropertyChanged(nameof(PasswordHint));

    public string UsernamePlaceholder => Hint(InheritedCredentials.Username);
    public string DomainPlaceholder => Hint(InheritedCredentials.Domain);
    public string PasswordHint => ClearPassword && CanClearPassword ? "The stored password will be deleted – you will be asked for it when connecting."
        : HasOwnPassword ? "A password is stored – leave empty to keep it."
        : InheritPassword && InheritedCredentials.Password.Length > 0 ? $"Password is inherited from “{InheritedFrom}”." : "No password stored.";
    private ResolvedCredentials InheritedCredentials => _node.Parent is { } parent ? CredentialResolver.Resolve(parent, Vault)
        : new ResolvedCredentials("", "", "", null, null);

    // ---- RDP --------------------------------------------------------------------------------------
    public IReadOnlyList<Option<RdpResolutionMode>> ResolutionOptions { get; }
    public IReadOnlyList<Option<RdpColorDepth>> ColorOptions { get; }
    public IReadOnlyList<Option<RdpAuthenticationLevel>> AuthLevelOptions { get; }
    public IReadOnlyList<Option<RdpSoundRedirection>> SoundOptions { get; }
    public IReadOnlyList<Option<RdpDiskDrives>> DriveOptions { get; }
    public IReadOnlyList<Option<RdGatewayUsage>> GatewayUsageOptions { get; }
    [ObservableProperty] private Option<RdpResolutionMode> _resolution;
    [ObservableProperty] private Option<RdpColorDepth> _colorDepth;
    [ObservableProperty] private Option<RdpAuthenticationLevel> _authLevel;
    [ObservableProperty] private Option<RdpSoundRedirection> _sound;
    [ObservableProperty] private Option<RdpDiskDrives> _drives;
    [ObservableProperty] private Option<RdGatewayUsage> _gatewayUsage;
    [ObservableProperty] private string _gatewayHost;
    [ObservableProperty] private bool? _useCredSsp;
    [ObservableProperty] private bool? _redirectClipboard;
    [ObservableProperty] private bool? _redirectPrinters;
    [ObservableProperty] private bool? _redirectKeys;
    [ObservableProperty] private bool? _consoleSession;
    [ObservableProperty] private bool? _restrictedAdmin;
    public string GatewayHostPlaceholder => Hint(_inherited.Rdp.Gateway.Hostname);

    // ---- Laufwerke (wie „Local devices and resources → Drives“ in mstsc) ---------------------------
    /// <summary>Laufwerksbuchstaben für „Selected drives“ (mRemoteNG: RedirectDiskDrivesCustom), z. B. „C, D“.</summary>
    [ObservableProperty] private string _driveLetters;
    /// <summary>Hinweise passend zur Plattform des Clients (Windows-Laufwerke bzw. Linux-Benutzerordner). Für Tests setzbar.</summary>
    public bool IsWindowsClient { get; init; } = OperatingSystem.IsWindows();
    /// <summary>Laufwerke dieses Computers für den Hinweis (z. B. „C:“, „E: (USB)“); null = ermitteln.</summary>
    public IReadOnlyList<string>? LocalDrives { get; init; }

    private RdpDiskDrives EffectiveDrives => Drives.Value ?? _inherited.Rdp.RedirectDiskDrives ?? RdpDiskDrives.None;
    public bool ShowDriveLetters => EffectiveDrives == RdpDiskDrives.Custom;
    public string DriveLettersPlaceholder => string.IsNullOrEmpty(_inherited.Rdp.RedirectDiskDrivesCustom)
        ? "Drive letters, e.g. C, D" : Hint(_inherited.Rdp.RedirectDiskDrivesCustom);

    /// <summary>Was die gewählte Laufwerksfreigabe bedeutet – auf dem Gerät, auf dem HostDeck läuft.</summary>
    public string? DriveHint => IsSharedLibraryEntry
        ? (DriveMeaning is { } meaning ? meaning + " " : "") + "Only for you – drive sharing is personal and not saved to the shared library."
        : DriveMeaning;

    private string? DriveMeaning => EffectiveDrives switch
    {
        RdpDiskDrives.None => null,
        RdpDiskDrives.Custom when !IsWindowsClient => "Single drive letters only apply on Windows – on Linux no folder is shared for this connection.",
        _ when !IsWindowsClient => "On Linux, HostDeck asks when connecting whether to share your home folder for that session.",
        RdpDiskDrives.Local => "The remote computer sees this PC's local hard drives (fixed drives) – not network drives or USB sticks.",
        RdpDiskDrives.All => "The remote computer sees all drives of this PC – including network drives, USB sticks and drives plugged in later.",
        _ when ShowDriveChoices => "Tick the drives to share. Letters of drives that are not connected right now (e.g. a USB stick) can be typed below.",
        _ => "Drive letters separated by commas, e.g. C, D.",
    };

    // ---- Auswahl wie in mstsc: Laufwerke dieses PCs zum Ankreuzen ------------------------------------
    private IReadOnlyList<DriveChoice>? _driveChoices;

    /// <summary>
    /// Laufwerke dieses PCs (Windows) zum Ankreuzen – plus bereits gewählte Buchstaben, die es hier gerade nicht gibt
    /// (z. B. aus der Team-Datei eines Kollegen). Ankreuzen pflegt <see cref="DriveLetters"/>.
    /// </summary>
    public IReadOnlyList<DriveChoice> DriveChoices => _driveChoices ??= BuildDriveChoices();
    public bool ShowDriveChoices => ShowDriveLetters && IsWindowsClient && DriveChoices.Count > 0;

    private List<DriveChoice> BuildDriveChoices()
    {
        if (!IsWindowsClient) return [];
        var choices = LocalDriveLabels()
            .Where(l => l.Length >= 1 && char.IsAsciiLetter(l[0]))
            .Select(l => new DriveChoice(this, char.ToUpperInvariant(l[0]).ToString(), l))
            .DistinctBy(c => c.Letter).ToList();
        foreach (var letter in HostDeck.Protocols.Rdp.RdpPlanBuilder.ParseDriveLetters(DriveLetters))
            if (choices.All(c => c.Letter != letter)) choices.Add(new DriveChoice(this, letter, $"{letter}: (not on this PC)"));
        return choices.OrderBy(c => c.Letter, StringComparer.Ordinal).ToList();
    }

    private IReadOnlyList<string> LocalDriveLabels()
    {
        if (LocalDrives is { } given) return given;
        try
        {
            return DriveInfo.GetDrives().Where(d => d.Name.Length >= 2 && d.Name[1] == ':')
                .Select(d => d.Name[..2].ToUpperInvariant() + d.DriveType switch
                {
                    DriveType.Fixed => " (local disk)", DriveType.Removable => " (USB)", DriveType.Network => " (network)",
                    DriveType.CDRom => " (CD/DVD)", _ => "",
                }).ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    internal bool HasDriveLetter(string letter) => HostDeck.Protocols.Rdp.RdpPlanBuilder.ParseDriveLetters(DriveLetters).Contains(letter);

    /// <summary>Buchstaben an-/abwählen; Eingaben, die keine Laufwerksbuchstaben sind, bleiben stehen (die Prüfung meldet sie).</summary>
    internal void SetDriveLetter(string letter, bool selected)
    {
        if (HasDriveLetter(letter) == selected) return;
        var tokens = DriveLetters.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries)
            .Where(t => !string.Equals(t.Trim().TrimEnd(':', '\\'), letter, StringComparison.OrdinalIgnoreCase)).ToList();
        if (selected) tokens.Add(letter);
        var letters = tokens.Where(t => t.Trim().TrimEnd(':', '\\') is { Length: 1 } l && char.IsAsciiLetter(l[0]))
            .Select(t => t.Trim().TrimEnd(':', '\\').ToUpperInvariant()).Distinct().OrderBy(l => l, StringComparer.Ordinal);
        var other = tokens.Where(t => t.Trim().TrimEnd(':', '\\') is not { Length: 1 } l || !char.IsAsciiLetter(l[0]));
        DriveLetters = string.Join(", ", letters.Concat(other));
    }

    partial void OnDriveLettersChanged(string value)
    {
        if (_driveChoices is null) return;
        foreach (var choice in _driveChoices) choice.Refresh();
    }

    partial void OnDrivesChanged(Option<RdpDiskDrives> value)
    {
        OnPropertyChanged(nameof(ShowDriveLetters));
        OnPropertyChanged(nameof(ShowDriveChoices));
        OnPropertyChanged(nameof(DriveHint));
    }

    /// <summary>Eingabe prüfen und als „C,D“ speichern (mRemoteNG sucht die Buchstaben im Text). null = gültig.</summary>
    internal static string? CheckDriveLetters(string text, out IReadOnlyList<string> letters)
    {
        var tokens = text.Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries);
        var invalid = tokens.Where(t => t.Trim().TrimEnd(':', '\\') is not { Length: 1 } l || !char.IsAsciiLetter(l[0])).ToList();
        letters = HostDeck.Protocols.Rdp.RdpPlanBuilder.ParseDriveLetters(text);
        return invalid.Count > 0 ? $"Not a drive letter: {string.Join(", ", invalid)} – enter letters like C or C, D." : null;
    }

    /// <summary>Warnung bei unsicherer Einstellung (z. B. Zertifikat nicht prüfen).</summary>
    public string? SecurityWarning => (AuthLevel.Value ?? _inherited.Rdp.AuthenticationLevel) == RdpAuthenticationLevel.NoAuth
        ? "Insecure: the server certificate is not verified (vulnerable to man-in-the-middle). Recommended: “Warn”."
        : (UseCredSsp ?? _inherited.Rdp.UseCredSsp) == false ? "Insecure: NLA/CredSSP is disabled." : null;

    partial void OnAuthLevelChanged(Option<RdpAuthenticationLevel> value) => OnPropertyChanged(nameof(SecurityWarning));
    partial void OnUseCredSspChanged(bool? value) { OnPropertyChanged(nameof(SecurityWarning)); OnPropertyChanged(nameof(IsCredSsp)); }

    // ---- Ordner: nur sinnvolle Vorgaben -----------------------------------------------------------
    // Ein Ordner gibt nur noch weiter, was viele Einträge wirklich gemeinsam haben: Login aus dem Vault (z. B. RADIUS
    // für alle Switches), RD Gateway, Auflösung, Zertifikatsprüfung und Laufwerke. Weitere Werte (Protokoll, Port,
    // Benutzer/Passwort direkt, Farbtiefe …) stammen meist aus mRemoteNG – sie werden angezeigt und lassen sich entfernen.

    /// <summary>Weitere Werte, die dieser Ordner (meist aus mRemoteNG) an seine Einträge weitergibt; null = keine.</summary>
    public string? HiddenFolderValues
    {
        get
        {
            if (!IsFolder) return null;
            var list = new List<string>();
            if (Protocol.Value is { } p) list.Add($"protocol {p.DisplayName()}");
            if (Port.Trim().Length > 0) list.Add($"port {Port.Trim()}");
            if (Username.Trim().Length > 0) list.Add($"username {Username.Trim()}");
            if (Domain.Trim().Length > 0) list.Add($"domain {Domain.Trim()}");
            if (!InheritPassword && HasOwnPassword) list.Add("password");
            if (ColorDepth.Value is not null) list.Add("color depth");
            if (Sound.Value is not null) list.Add("audio");
            if (UseCredSsp == false) list.Add("NLA off");
            if (RedirectClipboard is not null) list.Add("clipboard");
            if (RedirectPrinters is not null) list.Add("printers");
            if (RedirectKeys is not null) list.Add("Windows keys");
            if (ConsoleSession is not null) list.Add("console session");
            if (RestrictedAdmin == false) list.Add("Restricted Admin off");
            return list.Count == 0 ? null : "This folder also passes on: " + string.Join(", ", list) + ".";
        }
    }

    /// <summary>Diese weiteren Werte entfernen (Einträge nutzen dann ihre eigenen bzw. die Standardwerte).</summary>
    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void ClearHiddenFolderValues()
    {
        Protocol = ProtocolOptions[0];
        Port = "";
        Username = "";
        Domain = "";
        InheritPassword = true;
        ColorDepth = ColorOptions[0];
        Sound = SoundOptions[0];
        if (UseCredSsp == false) UseCredSsp = null;          // Schutz (NLA an, Restricted Admin an) bleibt erhalten
        RedirectClipboard = null;
        RedirectPrinters = null;
        RedirectKeys = null;
        ConsoleSession = null;
        if (RestrictedAdmin == false) RestrictedAdmin = null;
        OnPropertyChanged(nameof(HiddenFolderValues));
    }

    // ---- Ja/Nein-Optionen ohne dritten Zustand --------------------------------------------------------
    // Ein Häkchen zeigt immer den wirksamen Wert (eigener oder geerbter). Gespeichert wird nur eine Abweichung vom
    // geerbten Wert – stimmt die Wahl mit dem Ordner überein, erbt der Eintrag wieder. So gibt es kein unklares „■“ mehr.

    private static bool? Own(bool value, bool inherited) => value == inherited ? null : value;

    partial void OnFavoriteChanged(bool? value) => OnPropertyChanged(nameof(IsFavorite));
    partial void OnRestrictedAdminChanged(bool? value) => OnPropertyChanged(nameof(IsRestrictedAdmin));
    partial void OnConsoleSessionChanged(bool? value) => OnPropertyChanged(nameof(IsConsoleSession));
    partial void OnRedirectClipboardChanged(bool? value) => OnPropertyChanged(nameof(IsRedirectClipboard));
    partial void OnRedirectPrintersChanged(bool? value) => OnPropertyChanged(nameof(IsRedirectPrinters));
    partial void OnRedirectKeysChanged(bool? value) => OnPropertyChanged(nameof(IsRedirectKeys));

    public bool IsFavorite
    {
        get => Favorite ?? _inherited.Favorite ?? false;
        set { Favorite = Own(value, _inherited.Favorite ?? false); OnPropertyChanged(); }
    }

    public bool IsCredSsp
    {
        get => UseCredSsp ?? _inherited.Rdp.UseCredSsp ?? true;
        set { UseCredSsp = Own(value, _inherited.Rdp.UseCredSsp ?? true); OnPropertyChanged(); }
    }

    public bool IsRestrictedAdmin
    {
        get => RestrictedAdmin ?? _inherited.Rdp.UseRestrictedAdmin ?? false;
        set { RestrictedAdmin = Own(value, _inherited.Rdp.UseRestrictedAdmin ?? false); OnPropertyChanged(); }
    }

    public bool IsConsoleSession
    {
        get => ConsoleSession ?? _inherited.Rdp.UseConsoleSession ?? false;
        set { ConsoleSession = Own(value, _inherited.Rdp.UseConsoleSession ?? false); OnPropertyChanged(); }
    }

    public bool IsRedirectClipboard
    {
        get => RedirectClipboard ?? _inherited.Rdp.RedirectClipboard ?? true;
        set { RedirectClipboard = Own(value, _inherited.Rdp.RedirectClipboard ?? true); OnPropertyChanged(); }
    }

    public bool IsRedirectPrinters
    {
        get => RedirectPrinters ?? _inherited.Rdp.RedirectPrinters ?? false;
        set { RedirectPrinters = Own(value, _inherited.Rdp.RedirectPrinters ?? false); OnPropertyChanged(); }
    }

    public bool IsRedirectKeys
    {
        get => RedirectKeys ?? _inherited.Rdp.RedirectKeys ?? false;
        set { RedirectKeys = Own(value, _inherited.Rdp.RedirectKeys ?? false); OnPropertyChanged(); }
    }

    // ---- Übernehmen -------------------------------------------------------------------------------

    /// <summary>Prüft und schreibt zurück. Liefert eine Fehlermeldung oder <c>null</c>.</summary>
    public string? Apply()
    {
        if (string.IsNullOrWhiteSpace(Name)) return "Please enter a name.";
        int? port = null;
        if (Port.Trim().Length > 0)
        {
            if (!int.TryParse(Port.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var p) || p is < 1 or > 65535)
                return "The port must be a number between 1 and 65535.";
            port = p;
        }
        int? baud = null;
        if (BaudRate.Trim().Length > 0)
        {
            if (!int.TryParse(BaudRate.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var b) || b is < 50 or > 4_000_000)
                return "The baud rate must be a number like 9600 or 115200.";
            baud = b;
        }

        // Nur prüfen, wenn das Feld sichtbar ist – ein unbekannter Wert aus mRemoteNG soll anderes Speichern nicht blockieren
        if (CheckDriveLetters(DriveLetters, out var letters) is { } driveError && ShowDriveLetters) return driveError;
        if (Drives.Value == RdpDiskDrives.Custom && letters.Count == 0
            && HostDeck.Protocols.Rdp.RdpPlanBuilder.ParseDriveLetters(_inherited.Rdp.RedirectDiskDrivesCustom).Count == 0)
            return "Selected drives: enter at least one drive letter (e.g. C or C, D).";

        _node.Name = Name.Trim();
        if (_node is ConnectionNode c) c.Hostname = Hostname.Trim();

        var s = _node.Settings;
        s.Protocol = _keepSsh1 && Protocol.Value == ProtocolKind.Ssh2 ? ProtocolKind.Ssh1 : Protocol.Value;
        s.Port = port;
        s.Description = Edited(s.Description, Description);
        s.EnvironmentTags = Edited(s.EnvironmentTags, Tags);
        s.Favorite = Favorite;

        s.CredentialId = Credential.Id;
        s.Username = Edited(s.Username, Username);
        s.Domain = Edited(s.Domain, Domain);
        if (InheritPassword) s.Password = null;
        else if (!string.IsNullOrEmpty(NewPassword)) s.Password = NewPassword;
        else if (ClearPassword) s.Password = "";                      // gelöscht, nicht erben
        else if (s.Password is null) s.Password = ""; // „nicht erben“ ohne neues Passwort ⇒ explizit leer

        var r = s.Rdp;
        r.ResolutionMode = Resolution.Value;
        r.ColorDepth = ColorDepth.Value;
        r.AuthenticationLevel = AuthLevel.Value;
        r.RedirectSound = Sound.Value;
        r.RedirectDiskDrives = Drives.Value;
        // Nur bei Änderung neu schreiben – sonst bliebe ein aus mRemoteNG übernommener Wert („C:\\,D:\\“) nicht unverändert
        if (DriveLetters.Trim() != (r.RedirectDiskDrivesCustom ?? "").Trim())
            r.RedirectDiskDrivesCustom = letters.Count > 0 ? string.Join(",", letters) : null;
        r.Gateway.Usage = GatewayUsage.Value;
        r.Gateway.Hostname = Edited(r.Gateway.Hostname, GatewayHost);
        r.UseCredSsp = UseCredSsp;
        r.RedirectClipboard = RedirectClipboard;
        r.RedirectPrinters = RedirectPrinters;
        r.RedirectKeys = RedirectKeys;
        r.UseConsoleSession = ConsoleSession;
        r.UseRestrictedAdmin = RestrictedAdmin;

        var serial = s.Serial;
        serial.BaudRate = baud;
        serial.DataBits = DataBits.Value;
        serial.Parity = Parity.Value;
        serial.StopBits = StopBits.Value;
        serial.FlowControl = FlowControl.Value;
        return null;
    }

    private static string? NullIfEmpty(string value) => value.Trim().Length == 0 ? null : value.Trim();

    /// <summary>
    /// Unveränderter Text ⇒ gespeicherten Wert behalten. Wichtig für Dateien aus mRemoteNG: ausdrücklich leer
    /// (Username="" ohne Vererbung) ist etwas anderes als „erben“ (null) – OK ohne Änderung darf daraus keine Team-Änderung
    /// machen. Geänderter Text wie bisher: leer ⇒ erben.
    /// </summary>
    private static string? Edited(string? stored, string text) =>
        text.Trim() == (stored ?? "").Trim() ? stored : NullIfEmpty(text);
    private string Hint(string? inherited) => string.IsNullOrEmpty(inherited) ? "" : $"inherited from {InheritedFrom}: {inherited}";

    private static IReadOnlyList<Option<T>> Options<T>(T? inherited) where T : struct, Enum =>
        [new Option<T>(null, $"(inherited: {Label(inherited)})"), .. Enum.GetValues<T>().Select(v => new Option<T>(v, Label<T>(v)))];

    private static Option<T> Find<T>(IReadOnlyList<Option<T>> options, T? value) where T : struct =>
        options.First(o => EqualityComparer<T?>.Default.Equals(o.Value, value));

    /// <summary>Deutsche Bezeichnungen für Enum-Werte.</summary>
    internal static string Label<T>(T? value) where T : struct, Enum => value switch
    {
        null => "–",
        RdpResolutionMode m => m switch { RdpResolutionMode.FitToWindow => "Fit to window (dynamic)", RdpResolutionMode.SmartSize => "Scale (smart sizing)", RdpResolutionMode.Fullscreen => "Full screen", _ => "Fixed resolution" },
        RdpColorDepth d => $"{(int)d} Bit",
        RdpAuthenticationLevel a => a switch { RdpAuthenticationLevel.NoAuth => "Don't verify (insecure)", RdpAuthenticationLevel.AuthRequired => "Verify, abort on error", _ => "Verify, warn on error" },
        RdpSoundRedirection snd => snd switch { RdpSoundRedirection.BringToThisComputer => "On this PC", RdpSoundRedirection.LeaveAtRemoteComputer => "On the server", _ => "Don't play" },
        RdpDiskDrives dd => dd switch { RdpDiskDrives.None => "Don't share", RdpDiskDrives.Local => "Local hard drives", RdpDiskDrives.All => "All drives (incl. network, USB, plugged in later)", _ => "Selected drives …" },
        RdGatewayUsage g => g switch { RdGatewayUsage.Never => "Never", RdGatewayUsage.Always => "Always", _ => "Detect automatically" },
        ProtocolKind p => p.DisplayName(),
        SerialStopBits sb => sb switch { SerialStopBits.OnePointFive => "1.5", SerialStopBits.Two => "2", _ => "1" },
        SerialFlowControl f => f switch { SerialFlowControl.XonXoff => "XON/XOFF (software)", SerialFlowControl.RtsCts => "RTS/CTS (hardware)", _ => "None" },
        _ => value.ToString()!,
    };
}

/// <summary>Ein Laufwerk dieses PCs im Editor (Häkchen wie in mstsc „Local devices and resources → Drives“).</summary>
public sealed class DriveChoice(ConnectionEditorViewModel owner, string letter, string label) : ObservableObject
{
    public string Letter { get; } = letter;
    public string Label { get; } = label;

    public bool IsChecked
    {
        get => owner.HasDriveLetter(Letter);
        set { owner.SetDriveLetter(Letter, value); OnPropertyChanged(); }
    }

    internal void Refresh() => OnPropertyChanged(nameof(IsChecked));
}
