using System;
using OpenTK.Mathematics;

namespace Avalonia3DControl.Core.Models
{
    /// <summary>
    /// Vertex data that only the look of the game needs. All models that are made from one mesh share it.
    /// </summary>
    public sealed class StageMesh
    {
        public const int TextureCoordinateSets = 4;

        /// <summary>Four colors of four bytes: ambient, and the light from three directions.</summary>
        public const int LightBytesPerVertex = 16;

        public required int VertexCount { get; init; }

        /// <summary>Three values per vertex.</summary>
        public required float[] Positions { get; init; }

        /// <summary>Three values per vertex, or empty.</summary>
        public float[] Normals { get; init; } = [];

        /// <summary>Three values per vertex, or empty.</summary>
        public float[] Tangents { get; init; } = [];

        /// <summary>Two values per vertex. A set that the mesh does not have is empty.</summary>
        public float[][] TextureCoordinates { get; init; } = [];

        /// <summary>The colors as they are in the file, four bytes per vertex, or empty.</summary>
        public byte[] Colors { get; init; } = [];

        /// <summary>The game lights this mesh with the lights of the stage.</summary>
        public bool TakesStageLights { get; init; }

        public bool ThrowsShadow { get; init; } = true;

        /// <summary>The mesh is not in the picture. It only throws a shadow, such as a lid over a cellar.</summary>
        public bool IsOnlyShadow { get; init; }

        public Vector3 BoundsMin { get; init; }
        public Vector3 BoundsMax { get; init; }

        /// <summary>The light on every vertex, or null while the mesh has only its own colors.</summary>
        public byte[]? Light { get; private set; }

        /// <summary>Changes with <see cref="Light"/>, so that the renderer knows when to send it again.</summary>
        public int LightVersion { get; private set; }

        public bool CanTakeStageLights =>
            TakesStageLights &&
            Normals.Length >= VertexCount * 3 &&
            Tangents.Length >= VertexCount * 3;

        public void SetLight(byte[]? light)
        {
            if (light != null && light.Length != VertexCount * LightBytesPerVertex)
            {
                throw new ArgumentException("The light does not fit the number of vertices.", nameof(light));
            }
            if (light == null && Light == null)
            {
                return;
            }
            Light = light;
            LightVersion++;
        }
    }
}
