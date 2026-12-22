using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia3DControl.Core.Models;
using Avalonia3DControl.Materials;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace Avalonia3DControl.Rendering
{
    /// <summary>
    /// The meshes and textures of a stage on the graphics card. Models share both, and what no model of the scene uses
    /// any more is deleted.
    /// </summary>
    internal sealed class StageResources : IDisposable
    {
        private const int FloatsPerVertex = 17;
        private const int MaxAnisotropy = 0x84FE;

        private readonly Dictionary<StageMesh, MeshBuffers> _meshes = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<Model3D, int> _indices = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<StageTexture, int> _textures = new(ReferenceEqualityComparer.Instance);
        private readonly bool _hasAnisotropy;
        private int _white;
        private int _flat;
        private int _blackCube;

        public StageResources()
        {
            _hasAnisotropy = HasExtension("GL_EXT_texture_filter_anisotropic");
            _white = CreateSinglePixel([255, 255, 255, 255]);
            _flat = CreateSinglePixel([128, 128, 255, 128]);
            _blackCube = CreateBlackCube();
        }

        public static bool HasExtension(string name)
        {
            GL.GetInteger(GetPName.NumExtensions, out var count);
            return Enumerable.Range(0, count).Any(index => GL.GetString(StringNameIndexed.Extensions, index) == name);
        }

        /// <summary>Makes a mesh ready to draw.</summary>
        public void Bind(Model3D model)
        {
            var mesh = model.StageMesh!;
            if (!_meshes.TryGetValue(mesh, out var buffers))
            {
                _meshes[mesh] = buffers = CreateMesh(mesh);
            }
            if (buffers.LightVersion != mesh.LightVersion)
            {
                UploadLight(mesh, buffers);
            }
            if (!_indices.TryGetValue(model, out var indices))
            {
                _indices[model] = indices = GL.GenBuffer();
                GL.BindVertexArray(buffers.VertexArray);
                GL.BindBuffer(BufferTarget.ElementArrayBuffer, indices);
                GL.BufferData(
                    BufferTarget.ElementArrayBuffer, model.Indices.Length * sizeof(uint), model.Indices, BufferUsageHint.StaticDraw);
                return;
            }
            GL.BindVertexArray(buffers.VertexArray);
            GL.BindBuffer(BufferTarget.ElementArrayBuffer, indices);
        }

        public void BindTexture(StageMaterial material, StageTextureSlot slot, int unit)
        {
            var isCube = slot == StageTextureSlot.Reflection;
            var texture = material[slot] is { } use
                ? Find(use.Texture)
                : isCube ? _blackCube : slot is StageTextureSlot.Normal or StageTextureSlot.DetailNormal ? _flat : _white;
            GL.ActiveTexture(TextureUnit.Texture0 + unit);
            GL.BindTexture(isCube ? TextureTarget.TextureCubeMap : TextureTarget.Texture2D, texture);
        }

        /// <summary>Deletes what belongs to models that are not in the scene any more.</summary>
        public void Clean(IReadOnlyCollection<Model3D> models)
        {
            if (_indices.Count == 0)
            {
                return;
            }
            var used = models.Where(model => model.StageMesh != null).ToHashSet<Model3D>(ReferenceEqualityComparer.Instance);
            if (_indices.Keys.All(used.Contains))
            {
                return;
            }
            Remove(_indices, used.Contains, GL.DeleteBuffer);
            var meshes = used.Select(model => model.StageMesh!).ToHashSet<StageMesh>(ReferenceEqualityComparer.Instance);
            Remove(_meshes, meshes.Contains, buffers => buffers.Delete());
            var textures = used
                .Where(model => model.StageMaterial != null)
                .SelectMany(model => model.StageMaterial!.Textures)
                .OfType<StageTextureUse>()
                .Select(use => use.Texture)
                .ToHashSet<StageTexture>(ReferenceEqualityComparer.Instance);
            Remove(_textures, textures.Contains, GL.DeleteTexture);
        }

        public void Dispose()
        {
            Remove(_indices, _ => false, GL.DeleteBuffer);
            Remove(_meshes, _ => false, buffers => buffers.Delete());
            Remove(_textures, _ => false, GL.DeleteTexture);
            GL.DeleteTexture(_white);
            GL.DeleteTexture(_flat);
            GL.DeleteTexture(_blackCube);
            _white = _flat = _blackCube = 0;
        }

        private static void Remove<TKey, TValue>(Dictionary<TKey, TValue> all, Func<TKey, bool> isUsed, Action<TValue> delete)
            where TKey : class
        {
            foreach (var (key, value) in all.Where(entry => !isUsed(entry.Key)).ToArray())
            {
                delete(value);
                all.Remove(key);
            }
        }

        private static MeshBuffers CreateMesh(StageMesh mesh)
        {
            var vertices = new float[mesh.VertexCount * FloatsPerVertex];
            Copy(mesh.Positions, 3, 0);
            Copy(mesh.Normals, 3, 3);
            Copy(mesh.Tangents, 3, 6);
            for (var set = 0; set < Math.Min(mesh.TextureCoordinates.Length, StageMesh.TextureCoordinateSets); set++)
            {
                Copy(mesh.TextureCoordinates[set], 2, 9 + set * 2);
            }

            var buffers = new MeshBuffers(GL.GenVertexArray(), GL.GenBuffer(), GL.GenBuffer());
            GL.BindVertexArray(buffers.VertexArray);
            GL.BindBuffer(BufferTarget.ArrayBuffer, buffers.Vertices);
            GL.BufferData(BufferTarget.ArrayBuffer, vertices.Length * sizeof(float), vertices, BufferUsageHint.StaticDraw);
            var offset = 0;
            foreach (var (location, size) in new[] { (0, 3), (1, 3), (2, 3), (3, 4), (4, 4) })
            {
                GL.EnableVertexAttribArray(location);
                GL.VertexAttribPointer(
                    location, size, VertexAttribPointerType.Float, false, FloatsPerVertex * sizeof(float), offset * sizeof(float));
                offset += size;
            }
            GL.BindBuffer(BufferTarget.ArrayBuffer, buffers.Light);
            for (var index = 0; index < 4; index++)
            {
                GL.EnableVertexAttribArray(5 + index);
                GL.VertexAttribPointer(
                    5 + index, 4, VertexAttribPointerType.UnsignedByte, true, StageMesh.LightBytesPerVertex, index * 4);
            }
            UploadLight(mesh, buffers);
            return buffers;

            void Copy(float[] source, int size, int at)
            {
                if (source.Length < mesh.VertexCount * size)
                {
                    return;
                }
                for (var vertex = 0; vertex < mesh.VertexCount; vertex++)
                {
                    source.AsSpan(vertex * size, size).CopyTo(vertices.AsSpan(vertex * FloatsPerVertex + at));
                }
            }
        }

        private static void UploadLight(StageMesh mesh, MeshBuffers buffers)
        {
            var light = mesh.Light ?? GetOwnColors(mesh);
            GL.BindBuffer(BufferTarget.ArrayBuffer, buffers.Light);
            GL.BufferData(BufferTarget.ArrayBuffer, light.Length, light, BufferUsageHint.StaticDraw);
            buffers.LightVersion = mesh.LightVersion;
        }

        /// <summary>A mesh without baked light has only its colors. 128 is a brightness of one.</summary>
        private static byte[] GetOwnColors(StageMesh mesh)
        {
            var light = new byte[mesh.VertexCount * StageMesh.LightBytesPerVertex];
            for (var vertex = 0; vertex < mesh.VertexCount; vertex++)
            {
                var target = light.AsSpan(vertex * StageMesh.LightBytesPerVertex, StageMesh.LightBytesPerVertex);
                if (mesh.Colors.Length >= (vertex + 1) * 4)
                {
                    mesh.Colors.AsSpan(vertex * 4, 4).CopyTo(target);
                }
                else
                {
                    target[..3].Fill(128);
                    target[3] = 255;
                }
                target[7] = target[11] = target[15] = 255;
            }
            return light;
        }

        private int Find(StageTexture texture)
        {
            if (!_textures.TryGetValue(texture, out var id))
            {
                _textures[texture] = id = Upload(texture);
            }
            return id;
        }

        private int Upload(StageTexture texture)
        {
            var target = texture.IsCube ? TextureTarget.TextureCubeMap : TextureTarget.Texture2D;
            var format = texture.FourCc switch
            {
                11 => (InternalFormat)All.CompressedRgbaS3tcDxt5Ext,
                10 => (InternalFormat)All.CompressedRgbaS3tcDxt3Ext,
                _ => (InternalFormat)All.CompressedRgbaS3tcDxt1Ext
            };
            var id = GL.GenTexture();
            GL.ActiveTexture(TextureUnit.Texture0);
            GL.BindTexture(target, id);
            for (var face = 0; face < texture.Faces.Count; face++)
            {
                var side = texture.IsCube ? TextureTarget.TextureCubeMapPositiveX + face : TextureTarget.Texture2D;
                var sizes = texture.Faces[face];
                for (var level = 0; level < sizes.Length; level++)
                {
                    GL.CompressedTexImage2D(
                        side,
                        level,
                        format,
                        Math.Max(1, texture.Width >> level),
                        Math.Max(1, texture.Height >> level),
                        0,
                        sizes[level].Length,
                        ref MemoryMarshal.GetReference(sizes[level].Span));
                }
            }
            var last = texture.Faces.Min(sizes => sizes.Length) - 1;
            GL.TexParameter(target, TextureParameterName.TextureMaxLevel, last);
            SetFilter(target, last > 0 ? TextureMinFilter.LinearMipmapLinear : TextureMinFilter.Linear, TextureMagFilter.Linear);
            SetWrap(target, texture is { Repeats: true, IsCube: false } ? TextureWrapMode.Repeat : TextureWrapMode.ClampToEdge);
            if (_hasAnisotropy && last > 0)
            {
                GL.TexParameter(target, (TextureParameterName)MaxAnisotropy, 8f);
            }
            return id;
        }

        private static int CreateSinglePixel(byte[] color)
        {
            var id = GL.GenTexture();
            GL.BindTexture(TextureTarget.Texture2D, id);
            GL.TexImage2D(
                TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba8, 1, 1, 0, PixelFormat.Rgba, PixelType.UnsignedByte, color);
            SetFilter(TextureTarget.Texture2D, TextureMinFilter.Nearest, TextureMagFilter.Nearest);
            return id;
        }

        private static int CreateBlackCube()
        {
            var id = GL.GenTexture();
            GL.BindTexture(TextureTarget.TextureCubeMap, id);
            for (var face = 0; face < 6; face++)
            {
                GL.TexImage2D(
                    TextureTarget.TextureCubeMapPositiveX + face,
                    0,
                    PixelInternalFormat.Rgba8,
                    1,
                    1,
                    0,
                    PixelFormat.Rgba,
                    PixelType.UnsignedByte,
                    new byte[4]);
            }
            SetFilter(TextureTarget.TextureCubeMap, TextureMinFilter.Nearest, TextureMagFilter.Nearest);
            return id;
        }

        internal static void SetFilter(TextureTarget target, TextureMinFilter small, TextureMagFilter large)
        {
            GL.TexParameter(target, TextureParameterName.TextureMinFilter, (int)small);
            GL.TexParameter(target, TextureParameterName.TextureMagFilter, (int)large);
        }

        internal static void SetWrap(TextureTarget target, TextureWrapMode mode)
        {
            GL.TexParameter(target, TextureParameterName.TextureWrapS, (int)mode);
            GL.TexParameter(target, TextureParameterName.TextureWrapT, (int)mode);
        }

        private sealed record MeshBuffers(int VertexArray, int Vertices, int Light)
        {
            public int LightVersion { get; set; }

            public void Delete()
            {
                GL.DeleteVertexArray(VertexArray);
                GL.DeleteBuffer(Vertices);
                GL.DeleteBuffer(Light);
            }
        }
    }
}
