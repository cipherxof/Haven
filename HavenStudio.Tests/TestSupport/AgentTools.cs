using HavenStudio.Mcp;
using HavenStudio.Mcp.Tools;
using HavenStudio.Services.Game;

namespace HavenStudio.Tests.TestSupport;

/// <summary>The tools of an agent that has a stage open.</summary>
internal sealed record AgentTools(MapSession Session, string Folder)
{
    public StageTools Stage { get; } = new(Session);
    public ObjectTools Objects { get; } = new(Session);
    public MarkerTools Markers { get; } = new(Session);
    public ModelTools Models { get; } = new(Session);
    public ScriptTools Script { get; } = new(Session);
    public FileTools Files { get; } = new(Session);
    public TextureTools Textures { get; } = new(Session);
    public CollisionTools Collision { get; } = new(Session);
    public LightTools Lights { get; } = new(Session);
    public NavigationTools Navigation { get; } = new(Session);
    public CheckTools Checks { get; } = new(Session);

    /// <param name="root">The folder of the game, if the test needs one.</param>
    /// <param name="game">Decides the byte order: "mgs4" or "arcade". The default is what is set already.</param>
    public static void Run(string folder, Func<AgentTools, Task> test, string? root = null, string? game = null)
    {
        var before = SettingsStore.Current.SelectedGame;
        try
        {
            SingleThreadPump.Run(async () =>
            {
                using var temp = new TempDirectory();
                using var library = new GameLibrary(temp.GetPath("index"), temp.GetPath("backups"));
                using var session = new MapSession(library, () => root);
                var tools = new AgentTools(session, folder);
                await MapFixture.Pump(RunAsync());

                async Task RunAsync()
                {
                    await tools.Stage.OpenStage(folder, game);
                    await test(tools);
                }
            });
        }
        finally
        {
            SettingsStore.Current.SelectedGame = before;
        }
    }

    public static async Task Fails(Func<Task> action, string reason) =>
        Assert.Contains(reason, (await Assert.ThrowsAsync<ToolException>(action)).Message);
}
