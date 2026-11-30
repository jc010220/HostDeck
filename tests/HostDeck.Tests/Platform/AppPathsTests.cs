using HostDeck.Core.Platform;

namespace HostDeck.Tests.Platform;

public class AppPathsTests
{
    [Fact]
    public void Paths_end_with_app_folder()
    {
        Assert.Equal("HostDeck", Path.GetFileName(AppPaths.ConfigDirectory));
        Assert.Equal("HostDeck", Path.GetFileName(AppPaths.DataDirectory));
        Assert.Equal("HostDeck", Path.GetFileName(AppPaths.StateDirectory));
    }

    [Fact]
    public void Linux_uses_xdg_directories()
    {
        if (OperatingSystem.IsWindows()) return;
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.Equal(Path.Combine(home, "foo"), AppPaths.Xdg("HOSTDECK_TEST_UNSET_VARIABLE", "foo"));
        // Relative Werte sind laut Spezifikation ungültig
        Environment.SetEnvironmentVariable("HOSTDECK_TEST_XDG", "relative/path");
        try { Assert.Equal(Path.Combine(home, "bar"), AppPaths.Xdg("HOSTDECK_TEST_XDG", "bar")); }
        finally { Environment.SetEnvironmentVariable("HOSTDECK_TEST_XDG", null); }
    }

    [Fact]
    public void Reads_xdg_download_dir()
    {
        var dir = Directory.CreateTempSubdirectory("hostdeck-xdg-").FullName;
        try
        {
            var file = Path.Combine(dir, "user-dirs.dirs");
            File.WriteAllText(file, "# comment\nXDG_DOWNLOAD_DIR=\"$HOME/Herunterladen\"\nXDG_DESKTOP_DIR=\"$HOME/\"\n");
            Assert.Equal("/home/u/Herunterladen", AppPaths.ReadXdgUserDir("XDG_DOWNLOAD_DIR", "/home/u", file));
            Assert.Null(AppPaths.ReadXdgUserDir("XDG_DESKTOP_DIR", "/home/u", file)); // $HOME selbst = deaktiviert
            Assert.Null(AppPaths.ReadXdgUserDir("XDG_MUSIC_DIR", "/home/u", file));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Private_directory_is_owner_only_on_linux()
    {
        if (OperatingSystem.IsWindows()) return;
        var parent = Directory.CreateTempSubdirectory("hostdeck-priv-").FullName;
        try
        {
            var created = AppPaths.EnsurePrivateDirectory(Path.Combine(parent, "new"));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(created));

            var existing = Path.Combine(parent, "existing");
            Directory.CreateDirectory(existing);
            File.SetUnixFileMode(existing, (UnixFileMode)0b111_101_101);
            AppPaths.EnsurePrivateDirectory(existing); // bestehende Ordner bleiben ohne Aufforderung unverändert
            Assert.Equal((UnixFileMode)0b111_101_101, File.GetUnixFileMode(existing));
            AppPaths.EnsurePrivateDirectory(existing, tightenExisting: true);
            Assert.Equal((UnixFileMode)0b111_000_000, File.GetUnixFileMode(existing));
        }
        finally { Directory.Delete(parent, true); }
    }
}
