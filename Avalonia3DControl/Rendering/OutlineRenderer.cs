using System;
using System.Collections.Generic;
using Avalonia3DControl.Core.Cameras;
using Avalonia3DControl.Core.ErrorHandling;
using Avalonia3DControl.Core.Models;
using OpenTK.Graphics.OpenGL4;

namespace Avalonia3DControl.Rendering
{
    /// <summary>
    /// Draws one line of constant width around everything that has an outline. The line lies over the picture, so walls
    /// do not hide it.
    /// </summary>
    internal sealed class OutlineRenderer : IDisposable
    {
        private const float LineWidth = 2;

        /// <summary>A dark line around the bright one, which keeps it visible on a bright stage.</summary>
        private const float BorderWidth = 1;

        /// <summary>
        /// The line goes around a wider shape and keeps this distance to its edge. Gaps that are narrower than twice as
        /// much close in that shape. Otherwise the line would fill the gaps between the leaves of a tree and hide them.
        /// </summary>
        private const float Margin = 6;

        private StageProgram? _mask;
        private StageProgram? _rows;
        private StageProgram? _columns;
        private StageTarget? _marks;
        private StageTarget? _distances;
        private int _noVertices;
        private bool _hasFailed;

        /// <param name="scale">How many pixels of the picture a pixel of the window has.</param>
        /// <param name="drawModel">Draws a model with the shader program that is given.</param>
        public void Draw(Camera camera, IReadOnlyCollection<Model3D> models, float scale, Action<Model3D, int> drawModel)
        {
            if (models.Count == 0 || _hasFailed)
            {
                return;
            }
            GL.GetInteger(GetPName.FramebufferBinding, out int framebuffer);
            var viewport = new int[4];
            GL.GetInteger(GetPName.Viewport, viewport);
            try
            {
                Prepare(viewport[2], viewport[3]);
                GL.Disable(EnableCap.DepthTest);
                GL.Disable(EnableCap.Blend);

                _marks!.Bind();
                GL.ClearColor(0, 0, 0, 0);
                GL.Clear(ClearBufferMask.ColorBufferBit);
                _mask!.Use();
                _mask.Set("view", camera.GetViewMatrix());
                _mask.Set("projection", camera.GetProjectionMatrix());
                foreach (var model in models)
                {
                    drawModel(model, _mask.Id);
                }

                GL.BindVertexArray(_noVertices);
                GL.ActiveTexture(TextureUnit.Texture0);
                var reach = (int)MathF.Ceiling(Margin * scale);
                MeasureRows(reach);
                // Marks what is outside of the wider shape.
                _marks.Bind();
                MeasureColumns(reach, scale, isLine: false);
                MeasureRows(reach);

                GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer);
                GL.Viewport(viewport[0], viewport[1], viewport[2], viewport[3]);
                GL.Enable(EnableCap.Blend);
                GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
                MeasureColumns(reach, scale, isLine: true);
            }
            catch (Exception exception)
            {
                _hasFailed = true;
                ErrorHandler.HandleRenderingException(exception, "The outline of the selection");
            }
            finally
            {
                GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer);
                GL.Viewport(viewport[0], viewport[1], viewport[2], viewport[3]);
                GL.BindVertexArray(0);
                GL.BindTexture(TextureTarget.Texture2D, 0);
                GL.Enable(EnableCap.DepthTest);
                GL.Enable(EnableCap.Blend);
            }
        }

        public void Dispose()
        {
            _mask?.Dispose();
            _rows?.Dispose();
            _columns?.Dispose();
            _marks?.Dispose();
            _distances?.Dispose();
            if (_noVertices != 0)
            {
                GL.DeleteVertexArray(_noVertices);
            }
        }

        private void Prepare(int width, int height)
        {
            _mask ??= new StageProgram("outline_mask_vertex", "outline_mask_fragment");
            _rows ??= new StageProgram("screen_vertex", "outline_rows_fragment");
            _columns ??= new StageProgram("screen_vertex", "outline_columns_fragment");
            if (_noVertices == 0)
            {
                _noVertices = GL.GenVertexArray();
            }
            if (_marks == null || _marks.Width != width || _marks.Height != height)
            {
                _marks?.Dispose();
                _distances?.Dispose();
                _marks = CreatePicture(width, height);
                _distances = CreatePicture(width, height);
            }
        }

        /// <summary>
        /// Measures how far the nearest marked pixel is, along the rows first and along the columns after that. This
        /// takes far fewer steps than to look at all pixels around.
        /// </summary>
        private void MeasureRows(int reach)
        {
            _distances!.Bind();
            _rows!.Use();
            _rows.Set("uMarks", 0);
            _rows.Set("uReach", reach);
            DrawScreen(_marks!);
        }

        /// <param name="isLine">Draws the line. Otherwise the pixels are marked that are out of reach.</param>
        private void MeasureColumns(int reach, float scale, bool isLine)
        {
            _columns!.Use();
            _columns.Set("uDistances", 0);
            _columns.Set("uReach", reach);
            _columns.Set("uIsLine", isLine);
            _columns.Set("uLine", LineWidth * scale);
            _columns.Set("uBorder", BorderWidth * scale);
            DrawScreen(_distances!);
        }

        private static StageTarget CreatePicture(int width, int height) =>
            StageTarget.Create(width, height, PixelInternalFormat.Rgba8, hasDepth: false)
            ?? throw new NotSupportedException("The graphics card cannot draw into a picture.");

        private static void DrawScreen(StageTarget source)
        {
            GL.BindTexture(TextureTarget.Texture2D, source.Color);
            GL.DrawArrays(PrimitiveType.Triangles, 0, 3);
        }
    }
}
