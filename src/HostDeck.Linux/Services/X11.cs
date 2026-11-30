using System.Runtime.InteropServices;

namespace HostDeck.Linux.Services;

/// <summary>Minimale Xlib-Anbindung für eingebettete FreeRDP-Fenster (eigene Display-Verbindung).</summary>
internal static partial class X11
{
    private const string Lib = "libX11.so.6";

    [LibraryImport(Lib)] private static partial IntPtr XOpenDisplay(IntPtr name);
    [LibraryImport(Lib)] private static partial IntPtr XCreateSimpleWindow(IntPtr display, IntPtr parent, int x, int y, uint width, uint height, uint borderWidth, ulong border, ulong background);
    [LibraryImport(Lib)] private static partial int XMapWindow(IntPtr display, IntPtr window);
    [LibraryImport(Lib)] private static partial int XResizeWindow(IntPtr display, IntPtr window, uint width, uint height);
    [LibraryImport(Lib)] private static partial int XDestroyWindow(IntPtr display, IntPtr window);
    [LibraryImport(Lib)] private static partial int XFlush(IntPtr display);
    [LibraryImport(Lib)] private static partial int XSync(IntPtr display, [MarshalAs(UnmanagedType.Bool)] bool discard);
    [LibraryImport(Lib)] private static partial int XFree(IntPtr data);
    [LibraryImport(Lib)] private static partial int XSetInputFocus(IntPtr display, IntPtr window, int revertTo, IntPtr time);
    [LibraryImport(Lib)] private static partial int XGetInputFocus(IntPtr display, out IntPtr window, out int revertTo);
    [LibraryImport(Lib)] private static partial int XQueryTree(IntPtr display, IntPtr window, out IntPtr root, out IntPtr parent, out IntPtr children, out uint count);
    [LibraryImport(Lib)] private static partial IntPtr XSetErrorHandler(IntPtr handler);

    private static readonly Lock Gate = new();
    private static IntPtr _display;

    /// <summary>Eigene Verbindung zum X-Server (unter Wayland: XWayland). Fehler (z. B. Fenster schon weg) werden ignoriert.</summary>
    private static IntPtr Display
    {
        get
        {
            if (_display != IntPtr.Zero) return _display;
            _display = XOpenDisplay(IntPtr.Zero);
            if (_display == IntPtr.Zero) throw new InvalidOperationException("Cannot open the X11 display (is XWayland available?).");
            unsafe { XSetErrorHandler((IntPtr)(delegate* unmanaged<IntPtr, IntPtr, int>)&IgnoreError); }
            return _display;
        }
    }

    [UnmanagedCallersOnly]
    private static int IgnoreError(IntPtr display, IntPtr errorEvent) => 0;

    public static bool Available
    {
        get
        {
            try { lock (Gate) return Display != IntPtr.Zero; }
            catch (Exception ex) when (ex is InvalidOperationException or DllNotFoundException) { return false; }
        }
    }

    public static IntPtr CreateChild(IntPtr parent, int width, int height)
    {
        lock (Gate)
        {
            var window = XCreateSimpleWindow(Display, parent, 0, 0, (uint)Math.Max(1, width), (uint)Math.Max(1, height), 0, 0, 0);
            XMapWindow(Display, window);
            XSync(Display, false);
            return window;
        }
    }

    public static void Destroy(IntPtr window)
    {
        lock (Gate)
        {
            if (_display == IntPtr.Zero || window == IntPtr.Zero) return;
            XDestroyWindow(_display, window);
            XFlush(_display);
        }
    }

    /// <summary>Kindfenster (von FreeRDP) auf die neue Größe bringen – mit /dynamic-resolution folgt die Sitzung.</summary>
    public static void ResizeChildren(IntPtr window, int width, int height)
    {
        lock (Gate)
        {
            if (_display == IntPtr.Zero || window == IntPtr.Zero) return;
            XResizeWindow(_display, window, (uint)Math.Max(1, width), (uint)Math.Max(1, height));
            foreach (var child in Children(window)) XResizeWindow(_display, child, (uint)Math.Max(1, width), (uint)Math.Max(1, height));
            XFlush(_display);
        }
    }

    public static bool HasChildren(IntPtr window)
    {
        lock (Gate) return _display != IntPtr.Zero && Children(window).Count > 0;
    }

    /// <summary>Tastatur in das FreeRDP-Fenster (bzw. zurück an HostDeck).</summary>
    public static void FocusFirstChild(IntPtr window)
    {
        lock (Gate)
        {
            if (_display == IntPtr.Zero) return;
            var target = Children(window).FirstOrDefault(window);
            XSetInputFocus(_display, target, 2 /* RevertToParent */, IntPtr.Zero);
            XFlush(_display);
        }
    }

    public static void Focus(IntPtr window)
    {
        lock (Gate)
        {
            if (_display == IntPtr.Zero || window == IntPtr.Zero) return;
            XSetInputFocus(_display, window, 2, IntPtr.Zero);
            XFlush(_display);
        }
    }

    /// <summary>Liegt der X-Tastaturfokus in (einem Kind von) <paramref name="window"/>?</summary>
    public static bool FocusIsInside(IntPtr window)
    {
        lock (Gate)
        {
            if (_display == IntPtr.Zero || window == IntPtr.Zero) return false;
            XGetInputFocus(_display, out var focus, out _);
            return focus == window || Children(window).Contains(focus);
        }
    }

    private static List<IntPtr> Children(IntPtr window)
    {
        var result = new List<IntPtr>();
        if (XQueryTree(_display, window, out _, out _, out var children, out var count) == 0) return result;
        for (var i = 0; i < count; i++) result.Add(Marshal.ReadIntPtr(children, i * IntPtr.Size));
        if (children != IntPtr.Zero) XFree(children);
        return result;
    }
}
