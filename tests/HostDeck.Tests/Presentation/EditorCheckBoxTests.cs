using System.Text.RegularExpressions;
using System.Xml.Linq;
using HostDeck.Presentation.ViewModels;

namespace HostDeck.Tests.Presentation;

/// <summary>
/// Checkboxen im Verbindungs-Editor: drei Zustände („–“ = geerbt) nur, wenn der gebundene Wert auch „geerbt“ (null) sein
/// kann. Sonst zeigt ein Klick „–“, während der Wert unverändert „an“ bleibt.
/// </summary>
public sealed partial class EditorCheckBoxTests
{
    private static string RepoFile(string relative)
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, relative))) return Path.Combine(dir.FullName, relative);
        throw new FileNotFoundException(relative);
    }

    [GeneratedRegex(@"\{Binding\s+(?:Path=)?(\w+)")]
    private static partial Regex Binding();

    [Theory]
    [InlineData("src/HostDeck.App/Views/ConnectionEditorWindow.xaml")]
    [InlineData("src/HostDeck.Linux/Views/ConnectionEditorWindow.axaml")]
    public void Only_checkboxes_bound_to_an_inheritable_value_have_three_states(string file)
    {
        var doc = XDocument.Load(RepoFile(file));
        var styles = doc.Descendants().Where(e => e.Name.LocalName == "Style").ToList();
        // Stil für alle Checkboxen (ohne Schlüssel/Klasse) darf keinen dritten Zustand setzen
        var global = styles.Where(s => (string?)s.Attribute("TargetType") is "CheckBox" && s.Attribute(XName.Get("Key", "http://schemas.microsoft.com/winfx/2006/xaml")) is null);
        Assert.DoesNotContain(global.SelectMany(s => s.Elements()), e => (string?)e.Attribute("Property") == "IsThreeState" && (string?)e.Attribute("Value") == "True");
        var threeStateClasses = styles
            .Where(s => (string?)s.Attribute("Selector") is { } sel && sel.StartsWith("CheckBox.", StringComparison.Ordinal)
                        && s.Elements().Any(e => (string?)e.Attribute("Property") == "IsThreeState" && (string?)e.Attribute("Value") == "True"))
            .Select(s => ((string)s.Attribute("Selector")!)["CheckBox.".Length..]).ToHashSet();

        var checkBoxes = doc.Descendants().Where(e => e.Name.LocalName == "CheckBox").ToList();
        Assert.NotEmpty(checkBoxes);
        foreach (var box in checkBoxes)
        {
            var threeState = (string?)box.Attribute("IsThreeState") == "True"
                             || ((string?)box.Attribute("Classes") ?? "").Split(' ').Any(threeStateClasses.Contains);
            if (!threeState) continue;
            var name = Binding().Match((string?)box.Attribute("IsChecked") ?? "").Groups[1].Value;
            var type = typeof(ConnectionEditorViewModel).GetProperty(name)?.PropertyType;
            Assert.True(type == typeof(bool?), $"{file}: „{box.Attribute("Content")?.Value}“ has three states but is bound to {name} ({type?.Name ?? "?"})");
        }
    }
}
