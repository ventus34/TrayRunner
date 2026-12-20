using System;
using System.Globalization;
using System.IO;
using System.Text;

internal static class Language
{
    private static readonly string SettingsPath = Path.Combine(Runner.DirectoryPath, "language.txt");

    internal static string Code { get; private set; }

    static Language()
    {
        Code = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "pl" ? "pl" : "en";
        try
        {
            if (File.Exists(SettingsPath))
            {
                string saved = File.ReadAllText(SettingsPath, Encoding.UTF8).Trim().ToLowerInvariant();
                if (saved == "pl" || saved == "en")
                    Code = saved;
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    internal static string Text(string english, string polish)
    {
        return Code == "pl" ? polish : english;
    }

    internal static void Change(string code)
    {
        string normalized = code == null ? "" : code.Trim().ToLowerInvariant();
        if (normalized != "en" && normalized != "pl")
            throw new ArgumentException("Unsupported language code.", "code");

        string temporary = SettingsPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, normalized, new UTF8Encoding(false));
            if (File.Exists(SettingsPath))
                File.Replace(temporary, SettingsPath, null);
            else
                File.Move(temporary, SettingsPath);
            Code = normalized;
        }
        finally
        {
            try { if (File.Exists(temporary)) File.Delete(temporary); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
