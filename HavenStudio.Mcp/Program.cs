using HavenStudio;
using HavenStudio.Mcp;
using HavenStudio.Services.Game;
using HavenStudio.Services.Scripting;
using HavenStudio.Utils;
using ModelContextProtocol.Server;
using Serilog;
using Serilog.Events;

// The standard output belongs to the protocol. A single other line there breaks the connection.
Console.SetOut(Console.Error);
Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Warning()
    .WriteTo.Console(standardErrorFromLevel: LogEventLevel.Verbose)
    .CreateLogger();

// Haven can be open at the same time, and its settings belong to the user.
SettingsStore.Current.IsTemporary = true;
SettingsStore.Current.LoadSceneFromGcx = true;

NameLists.Load(
    GclLanguageStore.Current,
    Path.Combine(AppContext.BaseDirectory, "dictionary.txt"),
    Path.Combine(AppContext.BaseDirectory, "dictionary-aliases.txt"),
    Path.Combine(AppContext.BaseDirectory, "commands.txt"));

using var thread = EditorThread.Start();
using var library = new GameLibrary();
using var session = new MapSession(library, () => SettingsStore.Current.GameDirectory);
MessageDialog.IsHidden = true;

await using var router = new WindowRouter();
var options = ToolSet.CreateOptions(session, new EditorQueue());
options.ToolCollection = router.Route(options.ToolCollection!);
await using var server = McpServer.Create(new StdioServerTransport(options), options);
await server.RunAsync();
