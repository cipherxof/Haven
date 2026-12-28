using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace Avalonia3DControl.Rendering
{
    /// <summary>
    /// Turns the light of a stage into the picture on the screen: the exposure that follows the brightness, the glow,
    /// and the colors of the stage.
    /// </summary>
    internal sealed class StagePicture : IDisposable
    {
        private const int MeasureSize = 32;
        private const int GlowSize = 128;
        private const float WidestBlur = 7.5f;

        /// <summary>A wide glow is only cut off after the blur, so a small bright lamp glows as much as a large pale one.</summary>
        private const float BrightestGlow = 65504f;

        private const float LongestStep = 0.1f;

        /// <summary>How much every size of the glow counts, from the largest picture to the smallest.</summary>
        private static readonly float[] SizeWeights = [1 / 12f, 1 / 12f, 1 / 9f, 5 / 36f, 1 / 6f, 7 / 36f, 2 / 9f];

        private readonly StageProgram _half = new("screen_vertex", "half_fragment");
        private readonly StageProgram _measure = new("screen_vertex", "measure_fragment");
        private readonly StageProgram _bright = new("screen_vertex", "bright_fragment");
        private readonly StageProgram _blur = new("screen_vertex", "blur_fragment");
        private readonly StageProgram _reduce = new("screen_vertex", "reduce_fragment");
        private readonly StageProgram _copy = new("screen_vertex", "copy_fragment");
        private readonly StageProgram _finish = new("screen_vertex", "finish_fragment");
        private readonly int _noVertices = GL.GenVertexArray();
        private readonly StageExposureMeter _meter = new();
        private readonly Stopwatch _clock = new();
        private readonly float[] _measured = new float[MeasureSize * MeasureSize * 4];
        private readonly StageTarget[] _measures;
        private readonly Dictionary<(int Size, int Use), StageTarget> _glow = [];
        private StageTarget? _halfPicture;
        private StageExposure? _measuredFor;
        private int _pictures;

        /// <param name="hasExposure">Whether the graphics card can draw into pictures with values brighter than white.</param>
        public StagePicture(bool hasExposure)
        {
            _measures = Enumerable.Range(0, hasExposure ? 2 : 0)
                .Select(_ => Create(MeasureSize, isSmooth: false))
                .ToArray();
        }

        /// <summary>The picture will still change although nothing moves.</summary>
        public bool IsChanging { get; private set; }

        /// <summary>Draws the picture into the framebuffer that is given.</summary>
        /// <param name="hasExposure">
        /// Whether the picture has values brighter than white. A picture without light is shown as it is.
        /// </param>
        public void Finish(
            StageTarget source,
            StageLook look,
            bool hasExposure,
            bool lockExposure,
            int framebuffer,
            Vector4i viewport)
        {
            GL.BindVertexArray(_noVertices);
            GL.Disable(EnableCap.Blend);
            GL.Disable(EnableCap.DepthTest);
            GL.DepthMask(false);
            var curve = Vector2.UnitX;
            var glow = 0;
            IsChanging = false;
            hasExposure &= look.HasLight;
            if (hasExposure)
            {
                var half = ShrinkToHalf(source);
                Measure(half, look.Exposure, lockExposure);
                curve = _meter.GetCurve(look.Exposure);
                glow = MakeGlow(half, look, curve, viewport.Z / (float)viewport.W);
            }

            GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer);
            GL.Viewport(viewport.X, viewport.Y, viewport.Z, viewport.W);
            GL.Enable(EnableCap.DepthTest);
            GL.DepthFunc(DepthFunction.Always);
            GL.DepthMask(true);
            _finish.Use();
            BindTexture(source.Color, 0);
            BindTexture(source.Depth, 1);
            BindTexture(glow, 2);
            _finish.Set("uPicture", 0);
            _finish.Set("uDepth", 1);
            _finish.Set("uGlow", 2);
            _finish.Set("uHasExposure", hasExposure);
            _finish.Set("uExposure", curve);
            var filter = look.HasLight ? look.ColorFilter : new StageColorFilter();
            _finish.Set("uScaleGray", new Vector4(filter.Scale, filter.Gray));
            _finish.Set("uContrastBrightness", new Vector2(GetContrast(filter.Contrast), filter.Brightness));
            _finish.Set("uDarkest", filter.Darkest);
            _finish.Set("uBrightest", filter.Brightest);
            DrawScreen();
            GL.DepthFunc(DepthFunction.Less);
        }

        public void Dispose()
        {
            foreach (var program in new[] { _half, _measure, _bright, _blur, _reduce, _copy, _finish })
            {
                program.Dispose();
            }
            foreach (var target in _measures.Concat(_glow.Values))
            {
                target.Dispose();
            }
            _halfPicture?.Dispose();
            GL.DeleteVertexArray(_noVertices);
        }

        /// <summary>The slope that the game makes from the contrast of a script.</summary>
        internal static float GetContrast(float contrast) =>
            MathF.Tan((contrast * 127 / 128 + 1) * MathF.PI / 4);

        /// <summary>The weights of a blur with samples at 0, 1.5, 3.5 and so on to 13.5.</summary>
        internal static float[] GetBlurWeights(float width)
        {
            var weights = Enumerable.Range(0, 8)
                .Select(index => index == 0 ? 0 : index * 2 - 0.5f)
                .Select(distance => MathF.Exp(-distance * distance / (2 * width * width)))
                .ToArray();
            var sum = weights[0] + 2 * weights.Skip(1).Sum();
            return weights.Select(weight => weight / sum).ToArray();
        }

        private StageTarget ShrinkToHalf(StageTarget source)
        {
            var (width, height) = (Math.Max(1, source.Width / 2), Math.Max(1, source.Height / 2));
            if (_halfPicture == null || _halfPicture.Width != width || _halfPicture.Height != height)
            {
                _halfPicture?.Dispose();
                _halfPicture = Create(width, height, isSmooth: true);
            }
            _halfPicture.Bind();
            _half.Use();
            BindTexture(source.Color, 0);
            BindTexture(source.Depth, 1);
            _half.Set("uPicture", 0);
            _half.Set("uDepth", 1);
            DrawScreen();
            return _halfPicture;
        }

        private void Measure(StageTarget half, StageExposure exposure, bool isLocked)
        {
            if (exposure != _measuredFor)
            {
                // Another stage starts with its own brightness.
                _meter.Reset();
                _measuredFor = exposure;
                _pictures = 0;
            }
            if (isLocked && _meter.HasValue)
            {
                return;
            }

            var current = _measures[_pictures % 2];
            current.Bind();
            _measure.Use();
            BindTexture(half.Color, 0);
            _measure.Set("uPicture", 0);
            DrawScreen();

            // Reading what was just drawn would wait for the graphics card, so the picture before it is read.
            if (_pictures > 0)
            {
                GL.BindFramebuffer(FramebufferTarget.Framebuffer, _measures[(_pictures + 1) % 2].Framebuffer);
            }
            _pictures = _pictures == int.MaxValue ? 1 : _pictures + 1;
            GL.ReadPixels(0, 0, MeasureSize, MeasureSize, PixelFormat.Rgba, PixelType.Float, _measured);
            var (sum, covered, largest) = (0f, 0f, 0f);
            for (var index = 0; index < _measured.Length; index += 4)
            {
                sum += _measured[index];
                covered += _measured[index + 1];
                largest = MathF.Max(largest, _measured[index + 2]);
            }
            var seconds = MathF.Min((float)_clock.Elapsed.TotalSeconds, LongestStep);
            _clock.Restart();
            if (covered > 0.5f)
            {
                _meter.Measure(sum / covered, largest, exposure, seconds);
                IsChanging = !_meter.IsSettled;
            }
        }

        private int MakeGlow(StageTarget half, StageLook look, Vector2 curve, float aspectRatio)
        {
            var (bloom, glare) = (look.Bloom, look.Glare);
            var limit = MathF.Max(bloom.Limit, 1e-4f);
            _bright.Use();
            _bright.Set("uPicture", 0);
            _bright.Set("uExposure", curve);
            _bright.Set("uBloom", new Vector3(1 / limit, bloom.Threshold / limit, bloom.Scale * limit));
            _bright.Set("uGlare", new Vector4(
                glare.Color * (glare.Strength / MathF.Max(glare.Full - glare.Threshold, 1e-4f)),
                glare.Threshold));
            _bright.Set("uBrightest", bloom.Width == null ? 1f : BrightestGlow);
            return bloom.Width is { } width ? MakeWideGlow(half, width, aspectRatio) : MakeGlowInSizes(half);
        }

        private int MakeGlowInSizes(StageTarget half)
        {
            var sizes = new List<StageTarget> { FindGlow(GlowSize * 2, 0) };
            Draw(_bright, half.Color, sizes[0]);
            _reduce.Use();
            _reduce.Set("uPicture", 0);
            for (var size = GlowSize; sizes.Count < SizeWeights.Length; size /= 2)
            {
                var target = FindGlow(size, 0);
                _reduce.Set("uStep", new Vector2(1f / size));
                Draw(_reduce, sizes[^1].Color, target);
                sizes.Add(target);
            }

            var result = FindGlow(GlowSize, 1);
            result.Bind();
            GL.ClearColor(0, 0, 0, 1);
            GL.Clear(ClearBufferMask.ColorBufferBit);
            GL.Enable(EnableCap.Blend);
            GL.BlendEquation(BlendEquationMode.FuncAdd);
            GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.One);
            for (var index = 0; index < sizes.Count; index++)
            {
                Mix(sizes[index], result, SizeWeights[index]);
            }
            GL.Disable(EnableCap.Blend);
            return result.Color;
        }

        private int MakeWideGlow(StageTarget half, float width, float aspectRatio)
        {
            // The glow is square, so a wide picture needs shorter steps to the side to keep it round.
            var step = new Vector2(MathF.Min(1, 1 / aspectRatio), MathF.Min(1, aspectRatio));
            var bright = FindGlow(GlowSize, 2);
            Draw(_bright, half.Color, bright);
            var first = Blur(bright, GlowSize, MathF.Min(width, WidestBlur), step / GlowSize);
            if (width <= WidestBlur)
            {
                return first.Color;
            }
            var second = Blur(first, GlowSize / 2, width / 4, step / (GlowSize / 4));
            GL.Enable(EnableCap.Blend);
            GL.BlendEquation(BlendEquationMode.FuncAdd);
            GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
            Mix(second, first, MathF.Min(width - WidestBlur, 1));
            GL.Disable(EnableCap.Blend);
            return first.Color;
        }

        private StageTarget Blur(StageTarget source, int size, float width, Vector2 step)
        {
            var (sideways, result) = (FindGlow(size, 3), FindGlow(size, 4));
            _blur.Use();
            _blur.Set("uPicture", 0);
            _blur.Set("uWeights", GetBlurWeights(MathF.Max(width, 0.1f)));
            _blur.Set("uStep", new Vector2(step.X, 0));
            Draw(_blur, source.Color, sideways);
            _blur.Set("uStep", new Vector2(0, step.Y));
            Draw(_blur, sideways.Color, result);
            return result;
        }

        private void Mix(StageTarget source, StageTarget target, float weight)
        {
            _copy.Use();
            _copy.Set("uPicture", 0);
            _copy.Set("uWeight", weight);
            Draw(_copy, source.Color, target);
        }

        private void Draw(StageProgram program, int source, StageTarget target)
        {
            target.Bind();
            program.Use();
            BindTexture(source, 0);
            DrawScreen();
        }

        private StageTarget FindGlow(int size, int use)
        {
            if (!_glow.TryGetValue((size, use), out var target))
            {
                _glow[(size, use)] = target = Create(size, isSmooth: true);
            }
            return target;
        }

        private static StageTarget Create(int size, bool isSmooth) => Create(size, size, isSmooth);

        private static StageTarget Create(int width, int height, bool isSmooth) =>
            StageTarget.Create(width, height, PixelInternalFormat.Rgba16f, hasDepth: false, isSmooth)
            ?? throw new NotSupportedException("The graphics card cannot draw into pictures with values brighter than white.");

        private static void BindTexture(int texture, int unit)
        {
            GL.ActiveTexture(TextureUnit.Texture0 + unit);
            GL.BindTexture(TextureTarget.Texture2D, texture);
        }

        private static void DrawScreen() => GL.DrawArrays(PrimitiveType.Triangles, 0, 3);
    }
}
