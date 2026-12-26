using System;
using System.Linq;
using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;
using System.Threading.Tasks;
using HavenStudio.Mcp.Tools;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Serilog;

namespace HavenStudio.Mcp;

/// <summary>The tools that agents can use.</summary>
public static class ToolSet
{
    public const string Instructions =
        """
        Edits maps ("stages") of Metal Gear Solid 4, Metal Gear Online 2 and MGAC & MGO2 Native PC (the PC version of Metal Gear Arcade and Metal Gear Online 2) with the editors of Haven Studio.

        Work in this order: open_stage or get_stage, look around with the list_ and find_ tools, edit, save_stage. All edits stay in memory until save_stage.

        - When Haven is open on the user's screen, you work in that window, on the stage that the user has open, and the user sees every edit at once. get_stage tells you what is open and whether there are unsaved changes of the user. undo can take back edits of the user, and save_stage saves them too, so ask before you do either when the last changes are not yours. Pass where = "background" to open_stage to work on a stage without showing it. Without a window everything happens in the background, and edits that are not saved are lost when the server stops.
        - Positions are [x, y, z] with y up, in units of a millimetre: 1000 is one metre. Rotations are [x, y, z] in degrees. Scripts store positions as whole units, in the same order.
        - An object is a model that the script of the stage places. A marker is a named position in the GEOM file, which scripts refer to. Moving a marker moves every object that stands on it.
        - The ids of objects and markers are valid until the stage is opened again. edit_script gives all objects new ids.
        - Before you place something, use find_ground to get the height of the floor there. Afterwards compare the bounds in the answer with those of objects nearby.
        - Hashes are written as 0x and six digits. Every parameter that takes a name also takes a hash.
        - check_map finds mistakes such as missing models and spawns without ground. Use it before save_stage, and compare it with what it says before your edits.
        - save_stage overwrites the files of the stage. Unless open_stage answers that the originals are kept, ask the user to work on a copy, in a folder with the same name.
        - There are special tools for objects, markers, the script, models, textures, collision, lights and navigation. For everything else use export_files, change the files with your own programs, and put them back with write_files. That works for whole .dar, .qar and .dlz archives and for single files in them.
        - Replacing the open script, GEOM, lights or navigation as a whole clears the undo history and gives everything new ids. The answer says so.
        - There are no pictures of the scene. Compare bounds and heights, and ask the user to look when something has to look right.
        """;

    private static readonly Type[] Types =
    [
        typeof(StageTools), typeof(ObjectTools), typeof(MarkerTools), typeof(ModelTools), typeof(ScriptTools),
        typeof(TextureTools), typeof(CollisionTools), typeof(LightTools), typeof(NavigationTools), typeof(FileTools),
        typeof(CheckTools)
    ];

    private static readonly JsonSerializerOptions Json = new(McpJsonUtilities.DefaultOptions)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // Names and scripts are easier to read without escapes, and the text is never part of a web page.
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static McpServerOptions CreateOptions(MapSession session, EditorQueue queue) => new()
    {
        ServerInfo = new Implementation { Name = "haven", Title = "Haven Studio", Version = "1.0.0" },
        ServerInstructions = Instructions,
        ToolCollection = Create(session, queue)
    };

    public static McpServerPrimitiveCollection<McpServerTool> Create(MapSession session, EditorQueue queue)
    {
        var tools = new McpServerPrimitiveCollection<McpServerTool>();
        foreach (var type in Types)
        {
            var target = Activator.CreateInstance(type, session);
            foreach (var method in type.GetMethods().Where(method => method.IsDefined(typeof(McpServerToolAttribute))))
            {
                tools.Add(new EditorTool(
                    McpServerTool.Create(method, target, new McpServerToolCreateOptions { SerializerOptions = Json }),
                    session,
                    queue));
            }
        }
        return tools;
    }

    /// <summary>Runs a tool on the thread of the editors and tells the agent why something was not possible.</summary>
    private sealed class EditorTool(McpServerTool tool, MapSession session, EditorQueue queue) : DelegatingMcpServerTool(tool)
    {
        public override async ValueTask<CallToolResult> InvokeAsync(
            RequestContext<CallToolRequestParams> request,
            CancellationToken cancellationToken = default)
        {
            try
            {
                return await queue.RunAsync(
                    async () =>
                    {
                        session.Connect(request.Server?.ClientInfo);
                        await session.WaitUntilLoadedAsync();
                        try
                        {
                            return await base.InvokeAsync(request, cancellationToken);
                        }
                        finally
                        {
                            session.EndEdit();
                        }
                    },
                    cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                if (exception is not ToolException)
                {
                    Log.Error(exception, "{Tool} failed", ProtocolTool.Name);
                }
                return new CallToolResult { IsError = true, Content = [new TextContentBlock { Text = exception.Message }] };
            }
        }
    }
}

/// <summary>Something that an agent asked for is not possible. The message tells why, and what to do instead.</summary>
public sealed class ToolException(string message) : Exception(message);
