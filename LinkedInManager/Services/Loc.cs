using System.IO;

namespace LinkedInManager.Services;

public static class Loc
{
    private static readonly string PrefPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LinkedInManager",
        "lang.txt");

    public static string Lang { get; private set; } = LoadSavedLang();
    public static bool IsEn => Lang == "en";

    private static string LoadSavedLang()
    {
        try
        {
            if (File.Exists(PrefPath))
            {
                string val = File.ReadAllText(PrefPath).Trim().ToLowerInvariant();
                if (val is "en" or "tr") return val;
            }
        }
        catch { }
        return "tr";
    }

    public static void Toggle()
    {
        Lang = IsEn ? "tr" : "en";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PrefPath)!);
            File.WriteAllText(PrefPath, Lang);
        }
        catch { }
    }

    public static string S(string tr, string en) => IsEn ? en : tr;
    public static string F(string tr, string en, params object[] args) => string.Format(IsEn ? en : tr, args);
}
