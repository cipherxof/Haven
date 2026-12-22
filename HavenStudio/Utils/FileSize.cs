namespace HavenStudio.Utils;

public static class FileSize
{
    public static string Format(long length) => length switch
    {
        < 1024 => $"{length} B",
        < 1024 * 1024 => $"{length / 1024.0:N0} KB",
        _ => $"{length / (1024.0 * 1024):N1} MB"
    };
}
