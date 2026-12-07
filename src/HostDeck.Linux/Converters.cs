using System.Globalization;
using Avalonia.Data.Converters;
using HostDeck.Core.Model;

namespace HostDeck.Linux;

/// <summary>Anzeigenamen für Enums (wie in der Windows-App).</summary>
public sealed class EnumDisplayConverter : IValueConverter
{
    public static readonly EnumDisplayConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        ProtocolKind p => p.DisplayName(),
        HostDeck.Import.MRemoteNG.CredentialExtractionMode.Disabled => "Keep inline on each connection",
        HostDeck.Import.MRemoteNG.CredentialExtractionMode.SharedOnly => "Shared logins become vault entries",
        HostDeck.Import.MRemoteNG.CredentialExtractionMode.All => "All logins become vault entries",
        _ => value?.ToString() ?? "",
    };

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class FileSizeConverter : IValueConverter
{
    public static readonly FileSizeConverter Instance = new();

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        long b when b < 1024 => $"{b} B",
        long b when b < 1024 * 1024 => $"{b / 1024.0:0.#} KB",
        long b when b < 1024L * 1024 * 1024 => $"{b / 1024.0 / 1024:0.#} MB",
        long b => $"{b / 1024.0 / 1024 / 1024:0.##} GB",
        _ => "",
    };

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

/// <summary>Symbol (Unicode) je Protokoll bzw. Ordner – ohne Icon-Font, damit nichts nachgeladen werden muss.</summary>
public sealed class TreeIconConverter : IMultiValueConverter
{
    public static readonly TreeIconConverter Instance = new();

    public object? Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values.Count < 3) return "";
        if (values[0] is HostDeck.Presentation.ViewModels.TreeItemViewModel { IsFolder: true } folder)
            return folder.IsTeam ? "👥" : values[1] is true ? "📂" : "📁";
        return values[2] is ProtocolKind p ? Glyph(p) : "•";
    }

    public static string Glyph(ProtocolKind p) => p switch
    {
        ProtocolKind.Rdp => "🖥",
        ProtocolKind.Vnc => "🖵",
        ProtocolKind.Http or ProtocolKind.Https => "🌐",
        ProtocolKind.Telnet or ProtocolKind.Raw => "⌨",
        ProtocolKind.Serial => "🔌",
        _ => "›_",
    };
}

public sealed class LayoutIs(HostDeck.Presentation.ViewModels.WorkspaceLayout layout) : IValueConverter
{
    public static readonly LayoutIs Single = new(HostDeck.Presentation.ViewModels.WorkspaceLayout.Single);
    public static readonly LayoutIs TwoColumns = new(HostDeck.Presentation.ViewModels.WorkspaceLayout.TwoColumns);
    public static readonly LayoutIs TwoRows = new(HostDeck.Presentation.ViewModels.WorkspaceLayout.TwoRows);
    public static readonly LayoutIs Grid = new(HostDeck.Presentation.ViewModels.WorkspaceLayout.Grid);

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => Equals(value, layout);
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class CountIsPositive : IValueConverter
{
    public static readonly CountIsPositive Instance = new();
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is int i && i > 0;
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class BoolToWeight : IValueConverter
{
    public static readonly BoolToWeight Instance = new();
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? Avalonia.Media.FontWeight.SemiBold : Avalonia.Media.FontWeight.Normal;
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class BoolToGlyph(string yes, string no) : IValueConverter
{
    public static readonly BoolToGlyph FolderOrFile = new("📁", "📄");
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is true ? yes : no;
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}

public sealed class ReachabilityConverter(bool brush) : IValueConverter
{
    public static readonly ReachabilityConverter IsKnown = new(false);
    public static readonly ReachabilityConverter Brush = new(true);
    private static readonly Avalonia.Media.IBrush Online = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#16C60C"));
    private static readonly Avalonia.Media.IBrush Offline = new Avalonia.Media.SolidColorBrush(Avalonia.Media.Color.Parse("#E81123"));

    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value switch
    {
        HostDeck.Presentation.Services.Reachability.Online => brush ? Online : true,
        HostDeck.Presentation.Services.Reachability.Offline => brush ? Offline : true,
        _ => brush ? null : false,
    };
    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) => throw new NotSupportedException();
}
