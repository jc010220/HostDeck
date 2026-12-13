using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using HostDeck.Core.Model;
using HostDeck.Linux.Services;
using HostDeck.Presentation.ViewModels;

namespace HostDeck.Linux.Views;

/// <summary>Inhalt eines Tabs: je nach Protokoll Terminal, RDP, VNC oder Web – sonst die Übersicht der Verbindung.</summary>
public sealed class SessionView : ContentControl, IDisposable
{
    private readonly SessionTabViewModel _tab;
    private Control? _engineView;
    private object? _engine;

    public SessionView(SessionTabViewModel tab)
    {
        _tab = tab;
        DataContext = tab;
        Margin = new Thickness(0, 2, 0, 0);
        tab.PropertyChanged += OnTabPropertyChanged;
        Update();
    }

    private void OnTabPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SessionTabViewModel.Terminal) or nameof(SessionTabViewModel.Rdp)
            or nameof(SessionTabViewModel.Vnc) or nameof(SessionTabViewModel.Web)) Update();
    }

    private void Update()
    {
        object? engine = (object?)_tab.Terminal ?? (object?)_tab.Rdp ?? (object?)_tab.Vnc ?? _tab.Web;
        if (engine is not null && ReferenceEquals(engine, _engine)) return;
        (_engineView as IDisposable)?.Dispose();
        _engine = engine;
        _engineView = engine switch
        {
            TerminalSessionViewModel => new Controls.TerminalView(_tab),
            RdpSessionViewModel rdp => new Controls.RdpView(rdp),
            VncSessionViewModel vnc => new Controls.VncView(vnc),
            WebSessionViewModel web => WebPlaceholder(web),
            _ => Placeholder(),
        };
        Content = _engineView;
    }

    private Control Placeholder()
    {
        var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Spacing = 6 };
        panel.Children.Add(new TextBlock { Text = _tab.Title, FontSize = 20, FontWeight = Avalonia.Media.FontWeight.SemiBold });
        panel.Children.Add(new TextBlock { Text = _tab.Connection.Path, Opacity = 0.7 });
        panel.Children.Add(new TextBlock { Text = $"{_tab.Protocol.DisplayName()} → {_tab.Endpoint}", Opacity = 0.7 });
        panel.Children.Add(new TextBlock { Text = _tab.PlaceholderMessage, Opacity = 0.7, Margin = new Avalonia.Thickness(0, 12, 0, 0), TextWrapping = Avalonia.Media.TextWrapping.Wrap, MaxWidth = 460 });
        return panel;
    }

    /// <summary>
    /// Web-Tabs: unter Linux im Standardbrowser (kein eingebetteter Browser). Gespeicherte Zugangsdaten werden dabei
    /// bewusst NICHT übergeben – der Browser erhält nur die Adresse.
    /// </summary>
    private Control WebPlaceholder(WebSessionViewModel web)
    {
        var url = web.StartUri.AbsoluteUri;
        var panel = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Spacing = 10, MaxWidth = 520 };
        panel.Children.Add(new TextBlock { Text = _tab.Title, FontSize = 20, FontWeight = Avalonia.Media.FontWeight.SemiBold });
        panel.Children.Add(new SelectableTextBlock { Text = url, FontFamily = new Avalonia.Media.FontFamily("monospace") });
        panel.Children.Add(new TextBlock
        {
            Text = "Web pages open in your default browser on Linux. Stored credentials are not passed to the browser.",
            TextWrapping = Avalonia.Media.TextWrapping.Wrap, Opacity = 0.7,
        });
        var open = new Button { Content = "Open in browser", HorizontalAlignment = HorizontalAlignment.Left };
        open.Classes.Add("accent");
        open.Click += (_, _) => DesktopIntegration.OpenUrl(url);
        panel.Children.Add(open);
        return panel;
    }

    public void Dispose()
    {
        _tab.PropertyChanged -= OnTabPropertyChanged;
        (_engineView as IDisposable)?.Dispose();
    }
}
