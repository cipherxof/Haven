using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace Avalonia3DControl.Rendering
{
    /// <summary>A shader program for the look of the game or for outlines. It remembers where its values are.</summary>
    internal sealed class StageProgram : IDisposable
    {
        private readonly int _program;
        private readonly Dictionary<string, int> _locations = [];

        public StageProgram(string vertexShader, string fragmentShader)
        {
            var vertex = Compile(ShaderType.VertexShader, vertexShader);
            var fragment = 0;
            try
            {
                fragment = Compile(ShaderType.FragmentShader, fragmentShader);
                _program = GL.CreateProgram();
                GL.AttachShader(_program, vertex);
                GL.AttachShader(_program, fragment);
                GL.LinkProgram(_program);
                GL.GetProgram(_program, GetProgramParameterName.LinkStatus, out var linked);
                if (linked == 0)
                {
                    var log = GL.GetProgramInfoLog(_program);
                    GL.DeleteProgram(_program);
                    throw new InvalidOperationException($"Shader {fragmentShader} does not link: {log}");
                }
            }
            finally
            {
                GL.DeleteShader(vertex);
                GL.DeleteShader(fragment);
            }
        }

        /// <summary>For code that sets the values itself.</summary>
        public int Id => _program;

        public void Use() => GL.UseProgram(_program);

        public void Set(string name, int value) => GL.Uniform1(Find(name), value);

        public void Set(string name, bool value) => GL.Uniform1(Find(name), value ? 1 : 0);

        public void Set(string name, float value) => GL.Uniform1(Find(name), value);

        public void Set(string name, Vector2 value) => GL.Uniform2(Find(name), value.X, value.Y);

        public void Set(string name, Vector3 value) => GL.Uniform3(Find(name), value.X, value.Y, value.Z);

        public void Set(string name, Vector4 value) => GL.Uniform4(Find(name), value.X, value.Y, value.Z, value.W);

        public void Set(string name, Matrix4 value) => GL.UniformMatrix4(Find(name), false, ref value);

        public void Set(string name, float[] values) => GL.Uniform1(Find(name), values.Length, values);

        public void Dispose() => GL.DeleteProgram(_program);

        private int Find(string name)
        {
            if (!_locations.TryGetValue(name, out var location))
            {
                _locations[name] = location = GL.GetUniformLocation(_program, name);
            }
            return location;
        }

        private static int Compile(ShaderType type, string name)
        {
            // The same shaders are for OpenGL and OpenGL ES. Only the first lines differ.
            var header = RuntimeInformation.IsOSPlatform(OSPlatform.OSX)
                ? "#version 330 core\n"
                : "#version 300 es\nprecision highp float;\nprecision highp int;\nprecision highp sampler2D;\nprecision highp samplerCube;\n";
            var shader = GL.CreateShader(type);
            GL.ShaderSource(shader, header + ShaderLoader.LoadShader($"Stage/{name}.glsl"));
            GL.CompileShader(shader);
            GL.GetShader(shader, ShaderParameter.CompileStatus, out var compiled);
            if (compiled == 0)
            {
                var log = GL.GetShaderInfoLog(shader);
                GL.DeleteShader(shader);
                throw new InvalidOperationException($"Shader {name} does not compile: {log}");
            }
            return shader;
        }
    }
}
