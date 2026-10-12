namespace Bridgeless;

/// <summary>Settings stored in %LocalAppData%\Bridgeless as one small file per setting, holding its value.</summary>
static class Settings
{
    static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Bridgeless");

    public static string? Read(string name)
    {
        var path = Path.Combine(Dir, name);
        return File.Exists(path) ? File.ReadAllText(path) : null;
    }

    /// <param name="value">null removes the setting.</param>
    public static void Write(string name, string? value)
    {
        var path = Path.Combine(Dir, name);
        if (value == null)
        {
            File.Delete(path);
            return;
        }
        Directory.CreateDirectory(Dir);
        File.WriteAllText(path, value);
    }

    /// <summary>An on/off setting is on when its file exists.</summary>
    public static bool Get(string name) => Read(name) != null;

    public static void Set(string name, bool on) => Write(name, on ? "" : null);
}
