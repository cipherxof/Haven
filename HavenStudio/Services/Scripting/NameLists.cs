using System.Linq;
using HavenStudio.Utils;

namespace HavenStudio.Services.Scripting;

/// <summary>Fills the editor's name lookups from the user's own lists and from the GCL language data.</summary>
public static class NameLists
{
    public static void Load(GclLanguageStore store, string dictionaryFile, string aliasFile, string commandsFile)
    {
        DictionaryFile.Load(dictionaryFile, aliasFile);
        CommandFile.Load(commandsFile);
        store.AddNames(DictionaryFile.Lookup.Values.ToArray(), CommandFile.Commands.ToArray());
        AddLanguageNames(store);
        store.Changed += () => AddLanguageNames(store);
    }

    /// <summary>The user's own names stay in place where both have one.</summary>
    private static void AddLanguageNames(GclLanguageStore store)
    {
        foreach (var word in store.Data.Words)
        {
            DictionaryFile.Lookup.TryAdd(Utils.String.HashString(word), word);
        }
        foreach (var (hash, name) in store.Data.Labels)
        {
            CommandFile.Commands.TryAdd(hash, name);
        }
    }
}
