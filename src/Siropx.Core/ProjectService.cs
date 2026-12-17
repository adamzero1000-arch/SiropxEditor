namespace Siropx.Core;

public static class ProjectService
{
    public const string Extension = ".sxproj";

    public static string AppDataDir
    {
        get
        {
            var d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "SiropxEditor");
            Directory.CreateDirectory(d);
            return d;
        }
    }

    public static string CacheDir
    {
        get
        {
            var d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SiropxEditor", "cache");
            Directory.CreateDirectory(d);
            return d;
        }
    }

    public static string AutosavePath => Path.Combine(AppDataDir, "autosave" + Extension);

    public static void Save(Project p, string path)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, ProjectSerializer.Serialize(p));
        File.Move(tmp, path, true);
    }

    public static Project Load(string path) => ProjectSerializer.Deserialize(File.ReadAllText(path));

    public static void Autosave(Project p)
    {
        try { Save(p, AutosavePath); } catch { /* autosave must never crash the app */ }
    }

    public static bool HasRecovery() => File.Exists(AutosavePath);

    public static void ClearAutosave()
    {
        try { if (File.Exists(AutosavePath)) File.Delete(AutosavePath); } catch { }
    }

    /// <summary>Searches <paramref name="folder"/> recursively for missing media by file name.</summary>
    public static int Relink(Project p, string folder)
    {
        int fixedCount = 0;
        foreach (var m in p.Media.Where(m => m.Missing))
        {
            var found = Directory.EnumerateFiles(folder, m.Name, SearchOption.AllDirectories).FirstOrDefault();
            if (found != null) { m.Path = found; fixedCount++; }
        }
        return fixedCount;
    }
}
