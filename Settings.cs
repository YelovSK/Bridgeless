namespace PhilipsBT;

/// <summary>On/off settings, each stored as an empty file in %LocalAppData%\PhilipsBT that exists when the setting is on.</summary>
static class Settings
{
    static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PhilipsBT");

    public static bool Get(string name) => File.Exists(Path.Combine(Dir, name));

    public static void Set(string name, bool on)
    {
        var path = Path.Combine(Dir, name);
        if (on)
        {
            Directory.CreateDirectory(Dir);
            File.Create(path).Dispose();
        }
        else
            File.Delete(path);
    }
}
