using System;
using System.IO;

namespace HavenStudio.Services;

/// <summary>Where the editor keeps its own files.</summary>
public static class AppPaths
{
    public static string DataDirectory { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HavenStudio");

    public static string Settings => Path.Combine(DataDirectory, "settings.json");
    public static string LanguageData => Path.Combine(DataDirectory, "gcl");
    public static string GameIndex => Path.Combine(DataDirectory, "index");
    public static string Thumbnails => Path.Combine(DataDirectory, "thumbnails");
    public static string Backups => Path.Combine(DataDirectory, "backups");
    public static string Recovery => Path.Combine(DataDirectory, "recovery");
}
