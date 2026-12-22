using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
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

    private static readonly uint Model = Name("model");
    private static readonly uint Light = Name("light");
    private static readonly uint ColorToLight = Name("coltolsc");
    private static readonly uint Data = Name("data");
    private static readonly uint ArgumentCount = Name("argc");

    private readonly Dictionary<uint, StageModelLight> _models = [];

    private StageModelLights()
    {
    }

    public static StageModelLights Parse(IEnumerable<string> scripts)
    {
        ArgumentNullException.ThrowIfNull(scripts);
        var result = new StageModelLights();
        foreach (var script in scripts)
        {
            result.Add(script);
        }
        return result;
    }

    /// <returns>Null if no command places the model.</returns>
    public StageModelLight? Find(uint model) => _models.GetValueOrDefault(model);

    private void Add(string script)
    {
        // Most models of a stage are in a list, and the command after it has a variable instead of their names.
        IReadOnlyList<string> list = [];
        var width = 1;
        foreach (var command in ScriptCommandReader.Find([script]))
        {
            if (command.Has(Data))
            {
                list = command.ReadWords(Data);
                width = Math.Max(1, (int)command.ReadNumber(ArgumentCount, 1));
            }
            if (command.ReadWords(Model) is not [var word, ..])
            {
                continue;
            }

            var light = new StageModelLight(
                command.Read(Ambient, 3) is { } color ? new Vector3(color[0], color[1], color[2]) / 1000 : Vector3.One,
                command.ReadNumber(ColorToLight, 0) / 1000,
                command.ReadWords(Light) is [var file, ..] ? ScriptCommandReader.GetHash(file) : null);
            if (!word.StartsWith('$'))
            {
                _models.TryAdd(ScriptCommandReader.GetHash(word), light);
            }
            else if (word.StartsWith("$arg", StringComparison.Ordinal) &&
                     int.TryParse(word.AsSpan(4), NumberStyles.None, CultureInfo.InvariantCulture, out var column) &&
                     column >= 1 && column <= width)
            {
                for (var index = column - 1; index < list.Count; index += width)
                {
                    _models.TryAdd(ScriptCommandReader.GetHash(list[index]), light);
                }
            }
        }
    }

    private static uint Name(string name) => Utils.String.HashString(name);
}
