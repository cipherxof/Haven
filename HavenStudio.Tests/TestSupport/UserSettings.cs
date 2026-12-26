using System.Runtime.CompilerServices;

namespace HavenStudio.Tests.TestSupport;

internal static class UserSettings
{
    /// <summary>Tests run with the settings of the person who starts them, and must not change them.</summary>
    [ModuleInitializer]
    internal static void KeepUnchanged() => SettingsStore.Current.IsTemporary = true;
}
