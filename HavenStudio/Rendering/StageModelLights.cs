using System;
using System.Collections.Generic;
using System.Linq;
using HavenStudio.Editors.GcxEditing;
using OpenTK.Mathematics;

namespace HavenStudio.Rendering;

/// <param name="Ambient">Multiplies the ambient color of the stage.</param>
/// <param name="ColorToLight">How much the painted colors of the vertices count as light too.</param>
/// <param name="LightFile">The name of the file with the lights, or null if the lights do not reach the model.</param>
public sealed record StageModelLight(Vector3 Ambient, float ColorToLight, uint? LightFile);

/// <summary>The light values that the commands of a stage give to the models that they place.</summary>
public sealed class StageModelLights
{
    private const uint Ambient = 0xC7932A;

    private static readonly uint[] Models = [Name("model"), Name("frame"), Name("glass")];
    private static readonly uint Light = Name("light");
    private static readonly uint ColorToLight = Name("coltolsc");

    private readonly Dictionary<uint, StageModelLight> _models = [];

    private StageModelLights()
    {
    }

    public static StageModelLights Parse(IEnumerable<ScriptCommand> commands)
    {
        ArgumentNullException.ThrowIfNull(commands);
        var result = new StageModelLights();
        foreach (var command in commands)
        {
            var models = Models.SelectMany(command.ReadNames).ToArray();
            if (models.Length == 0)
            {
                continue;
            }
            var light = new StageModelLight(
                command.ReadNumbers(Ambient, 3) is { } color ? new Vector3(color[0], color[1], color[2]) / 1000 : Vector3.One,
                command.ReadNumber(ColorToLight, 0) / 1000,
                command.ReadNames(Light).Cast<uint?>().FirstOrDefault());
            foreach (var model in models)
            {
                result._models.TryAdd(model, light);
            }
        }
        return result;
    }

    /// <returns>Null if no command places the model.</returns>
    public StageModelLight? Find(uint model) => _models.GetValueOrDefault(model);

    private static uint Name(string name) => Utils.String.HashString(name);
}
