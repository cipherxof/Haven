using System;
using OpenTK.Graphics.OpenGL4;

namespace Avalonia3DControl.Rendering
{
    /// <summary>A picture that is drawn into and read afterwards, not shown on the screen.</summary>
    internal sealed class StageTarget : IDisposable
    {
        private StageTarget(int width, int height, int framebuffer, int color, int depth)
        {
            Width = width;
            Height = height;
            Framebuffer = framebuffer;
            Color = color;
            Depth = depth;
        }

        public int Width { get; }
        public int Height { get; }
        public int Framebuffer { get; }

        /// <summary>The texture with the colors, or 0.</summary>
        public int Color { get; }

        /// <summary>The texture with the depth, or 0.</summary>
        public int Depth { get; }

        /// <returns>Null if the graphics card cannot draw into such a picture.</returns>
        public static StageTarget? Create(int width, int height, PixelInternalFormat? color, bool hasDepth, bool isSmooth = false)
        {
            var framebuffer = GL.GenFramebuffer();
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer);
            var colorTexture = 0;
            if (color is { } format)
            {
                colorTexture = CreateTexture(
                    width,
                    height,
                    format,
                    PixelFormat.Rgba,
                    format == PixelInternalFormat.Rgba8 ? PixelType.UnsignedByte : PixelType.HalfFloat,
                    isSmooth);
                GL.FramebufferTexture2D(
                    FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, TextureTarget.Texture2D, colorTexture, 0);
            }
            else
            {
                GL.DrawBuffers(1, [DrawBuffersEnum.None]);
                GL.ReadBuffer(ReadBufferMode.None);
            }
            var depthTexture = 0;
            if (hasDepth)
            {
                depthTexture = CreateTexture(
                    width, height, PixelInternalFormat.DepthComponent24, PixelFormat.DepthComponent, PixelType.UnsignedInt, false);
                GL.FramebufferTexture2D(
                    FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, TextureTarget.Texture2D, depthTexture, 0);
            }
            var target = new StageTarget(width, height, framebuffer, colorTexture, depthTexture);
            if (GL.CheckFramebufferStatus(FramebufferTarget.Framebuffer) == FramebufferErrorCode.FramebufferComplete)
            {
                return target;
            }
            target.Dispose();
            return null;
        }

        public void Bind()
        {
            GL.BindFramebuffer(FramebufferTarget.Framebuffer, Framebuffer);
            GL.Viewport(0, 0, Width, Height);
        }

        public void Dispose()
        {
            GL.DeleteFramebuffer(Framebuffer);
            GL.DeleteTexture(Color);
            GL.DeleteTexture(Depth);
        }

        private static int CreateTexture(
            int width,
            int height,
            PixelInternalFormat format,
            PixelFormat pixelFormat,
            PixelType pixelType,
            bool isSmooth)
        {
            var texture = GL.GenTexture();
            GL.ActiveTexture(TextureUnit.Texture0);
            GL.BindTexture(TextureTarget.Texture2D, texture);
            GL.TexImage2D(TextureTarget.Texture2D, 0, format, width, height, 0, pixelFormat, pixelType, IntPtr.Zero);
            StageResources.SetFilter(
                TextureTarget.Texture2D,
                isSmooth ? TextureMinFilter.Linear : TextureMinFilter.Nearest,
                isSmooth ? TextureMagFilter.Linear : TextureMagFilter.Nearest);
            StageResources.SetWrap(TextureTarget.Texture2D, TextureWrapMode.ClampToEdge);
            return texture;
        }
    }
}
