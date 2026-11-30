using Avalonia.Controls;
using Avalonia.Layout;
using HostDeck.Presentation.ViewModels;

namespace HostDeck.Linux.Controls;

// Vorläufige Ansichten – werden in den Meilensteinen M2 (Terminal), M4 (VNC) und M5 (RDP) ersetzt.

public sealed class TerminalControl : Control;

public sealed class TerminalView : TextBlock
{
    public TerminalView(SessionTabViewModel tab)
    {
        Text = $"Terminal for {tab.Title} – coming in the next milestone.";
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
    }
}

public sealed class RdpView : TextBlock
{
    public RdpView(RdpSessionViewModel rdp)
    {
        Text = $"RDP to {rdp.Tab.Connection.Hostname} – coming in a later milestone (FreeRDP).";
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
    }
}

public sealed class VncView : TextBlock
{
    public VncView(VncSessionViewModel vnc)
    {
        Text = $"VNC to {vnc.Tab.Connection.Hostname} – coming in a later milestone.";
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
    }
}
