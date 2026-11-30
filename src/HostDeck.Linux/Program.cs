using Avalonia;
namespace HostDeck.Linux;
internal static class Program
{
    [STAThread]
    public static int Main(string[] args) => BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect();
}
public class App : Application
{
    public override void Initialize() { Styles.Add(new Avalonia.Themes.Fluent.FluentTheme()); }
}
