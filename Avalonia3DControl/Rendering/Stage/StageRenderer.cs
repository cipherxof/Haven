using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia3DControl.Core.Cameras;
using Avalonia3DControl.Core.ErrorHandling;
using Avalonia3DControl.Core.Models;
using Avalonia3DControl.Materials;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;

namespace Avalonia3DControl.Rendering
{
    /// <summary>
    /// Draws the models of a stage as the game does. The result has the depth of the models, so everything of the
    /// editor can be drawn over it as usual.
    /// </summary>
    internal sealed class StageRenderer : IDisposable
    {
        private const int ShadowSize = 2048;

        /// <summary>The shadow map is a square of 2 x 2 parts. Every part shows more of the stage than the one before.</summary>
        private const int ShadowColumns = 2;
        private const int ShadowParts = ShadowColumns * ShadowColumns;

        /// <summary>
        /// The parts end here, as shares of the distance where the shadows of the game end. In the editor the camera is
        /// often farther away than a player would be, so the last part has the whole stage.
        /// </summary>
        private static readonly float[] ShadowShares = [0.2f, 1, 4];

        private const int ShadowUnit = 7;

        private static readonly (StageTextureSlot Slot, string Name)[] Samplers =
        [
            (StageTextureSlot.Base, "uBase"),
            (StageTextureSlot.Normal, "uNormalMap"),
            (StageTextureSlot.Specular, "uSpecularMap"),
            (StageTextureSlot.Layer, "uLayerMap"),
            (StageTextureSlot.SecondLayer, "uSecondLayerMap"),
            (StageTextureSlot.DetailNormal, "uDetailMap"),
            (StageTextureSlot.Reflection, "uReflectionMap")
        ];

        private static readonly StageTextureSlot[] CoordinateSlots =
        [
            StageTextureSlot.Base,
            StageTextureSlot.Normal,
            StageTextureSlot.Specular,
            StageTextureSlot.Layer,
            StageTextureSlot.SecondLayer
        ];

        private static readonly string[] CoordinateSetNames =
            Enumerable.Range(0, CoordinateSlots.Length).Select(index => $"uUvSet[{index}]").ToArray();

        private static readonly string[] CoordinateAreaNames =
            Enumerable.Range(0, CoordinateSlots.Length).Select(index => $"uUvArea[{index}]").ToArray();

        private StageProgram? _surface;
        private StageProgram? _shadow;
        private StageResources? _resources;
        private StagePicture? _picture;
        private StageTarget? _scene;
        private StageTarget? _shadowMap;
        private bool _hasFloats;
        private bool _hasFailed;
        private Matrix4 _lastView;
        private Matrix4 _lastProjection;
        private StageHemisphere? _hemisphere;

        /// <summary>The next picture will look different although nothing moves.</summary>
        public bool IsChanging { get; private set; }

        public static bool CanDraw(Model3D model, RenderMode renderMode) =>
            model is { Visible: true, StageMesh: not null, StageMaterial: not null } &&
            (model.RenderModeOverride ?? renderMode) == RenderMode.Fill;

        /// <returns>False if the graphics card cannot do it. Then the models have to be drawn without this look.</returns>
        public bool Draw(
            Camera camera,
            IReadOnlyCollection<Model3D> models,
            RenderMode renderMode,
            StageLook look,
            bool lockExposure)
        {
            IsChanging = false;
            if (_hasFailed)
            {
                return false;
            }
            GL.GetInteger(GetPName.FramebufferBinding, out int framebuffer);
            var viewport = new int[4];
            GL.GetInteger(GetPName.Viewport, viewport);
            try
            {
                Prepare(viewport[2], viewport[3]);
                Draw(
                    camera,
                    models.Where(model => CanDraw(model, renderMode)).ToArray(),
                    look,
                    lockExposure,
                    framebuffer,
                    new Vector4i(viewport[0], viewport[1], viewport[2], viewport[3]));
                return true;
            }
            catch (Exception exception)
            {
                _hasFailed = true;
                ErrorHandler.HandleRenderingException(exception, "The look of the game");
                return false;
            }
            finally
            {
                GL.BindFramebuffer(FramebufferTarget.Framebuffer, framebuffer);
                GL.Viewport(viewport[0], viewport[1], viewport[2], viewport[3]);
                GL.BindVertexArray(0);
                GL.ActiveTexture(TextureUnit.Texture0);
                GL.DepthMask(true);
                GL.DepthFunc(DepthFunction.Less);
                GL.Enable(EnableCap.DepthTest);
                GL.Disable(EnableCap.PolygonOffsetFill);
                GL.Disable(EnableCap.CullFace);
                GL.FrontFace(FrontFaceDirection.Ccw);
                GL.Enable(EnableCap.Blend);
                GL.BlendEquation(BlendEquationMode.FuncAdd);
                GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
            }
        }

        /// <summary>Frees the memory of all models but these, also while they are drawn without the look of the game.</summary>
        public void Keep(IReadOnlyCollection<Model3D> models) => _resources?.Clean(models);

        public void Dispose()
        {
            _surface?.Dispose();
            _shadow?.Dispose();
            _resources?.Dispose();
            _picture?.Dispose();
            _scene?.Dispose();
            _shadowMap?.Dispose();
        }

        private void Prepare(int width, int height)
        {
            if (_surface == null)
            {
                _surface = new StageProgram("surface_vertex", "surface_fragment");
                _shadow = new StageProgram("shadow_vertex", "shadow_fragment");
                _resources = new StageResources();
                _shadowMap = StageTarget.Create(
                    ShadowSize * ShadowColumns, ShadowSize * ShadowColumns, color: null, hasDepth: true);
                using var test = StageTarget.Create(4, 4, PixelInternalFormat.Rgba16f, hasDepth: false);
                _hasFloats = test != null;
                _picture = new StagePicture(_hasFloats);
            }
            if (_scene == null || _scene.Width != width || _scene.Height != height)
            {
                _scene?.Dispose();
                _scene = StageTarget.Create(
                    width, height, _hasFloats ? PixelInternalFormat.Rgba16f : PixelInternalFormat.Rgba8, hasDepth: true)
                    ?? throw new NotSupportedException("The graphics card cannot draw into a picture with depth.");
            }
        }

        private void Draw(
            Camera camera,
            IReadOnlyList<Model3D> models,
            StageLook look,
            bool lockExposure,
            int framebuffer,
            Vector4i viewport)
        {
            var parts = models
                .Select(model => new Part(model, model.GetModelMatrix()))
                .ToArray();
            var fits = _shadowMap == null || !look.HasLight ? [] : DrawShadows(camera, parts, look.Sun);

            _scene!.Bind();
            GL.ClearColor(0, 0, 0, 0);
            GL.DepthMask(true);
            GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
            GL.Enable(EnableCap.DepthTest);
            GL.DepthFunc(DepthFunction.Less);

            var view = camera.GetViewMatrix();
            var projection = camera.GetProjectionMatrix();
            SetSceneValues(camera, view, projection, look, fits);
            var planes = GetPlanes(view * projection);
            var visible = parts
                .Where(part => IsInPicture(part.Model) && IsInside(planes, part.Min, part.Max))
                .Where(part => !part.Model.IsSky || OpenGL.SceneRenderer.IsUnderSky(part.Min, part.Max, camera.Position))
                .Where(part => look.HasLight || !ChangesLight(part.Model))
                .ToArray();
            StageMaterial? material = null;
            GL.CullFace(TriangleFace.Back);
            GL.FrontFace(FrontFaceDirection.Cw);
            GL.Disable(EnableCap.Blend);
            foreach (var part in visible.Where(part => !IsTransparent(part.Model)))
            {
                DrawPart(part, look, ref material);
            }
            GL.Enable(EnableCap.Blend);
            foreach (var part in visible.Where(part => IsTransparent(part.Model)))
            {
                DrawPart(part, look, ref material);
            }
            GL.Disable(EnableCap.PolygonOffsetFill);
            GL.Disable(EnableCap.CullFace);

            _picture!.Finish(_scene, look, _hasFloats, lockExposure, framebuffer, viewport);
            // The brightness that counts is always that of the picture before.
            IsChanging = _hasFloats && look.HasLight && !lockExposure &&
                (_picture.IsChanging || view != _lastView || projection != _lastProjection);
            _lastView = view;
            _lastProjection = projection;
        }

        private void SetSceneValues(
            Camera camera,
            Matrix4 view,
            Matrix4 projection,
            StageLook look,
            IReadOnlyList<StageShadowFit> fits)
        {
            var isPerspective = camera.Mode == ProjectionMode.Perspective;
            _surface!.Use();
            foreach (var (slot, name) in Samplers)
            {
                _surface.Set(name, (int)slot);
            }
            _surface.Set("uShadowMap", ShadowUnit);
            GL.ActiveTexture(TextureUnit.Texture0 + ShadowUnit);
            GL.BindTexture(TextureTarget.Texture2D, _shadowMap?.Depth ?? 0);

            _surface.Set("uView", view);
            _surface.Set("uProjection", projection);
            _surface.Set("uShown", (int)look.View);
            _surface.Set("uCamera", camera.Position);
            _surface.Set("uSunDirection", Vector3.Normalize(look.Sun.Direction));
            _surface.Set("uSunColor", look.Sun.Color);
            _surface.Set("uObjectSunColor", look.Sun.ObjectColor);

            // Seen from above the camera is far over the stage, where the fog would hide everything.
            var fog = isPerspective && look.View == StageView.Game ? look.Fog : null;
            var range = fog == null ? 1 : fog.Far - fog.Near;
            _surface.Set("uFogColor", fog?.Color ?? Vector3.Zero);
            _surface.Set("uFog", fog == null || range == 0
                ? Vector4.Zero
                : new Vector4(1 / range, -fog.Near / range, fog.LeastCover, fog.MostCover));

            _surface.Set("uHasShadow", fits.Count > 0);
            if (fits.Count == 0)
            {
                return;
            }
            var toTexture = Matrix4.CreateScale(0.5f) * Matrix4.CreateTranslation(0.5f, 0.5f, 0.5f);
            for (var index = 0; index < ShadowParts; index++)
            {
                var fit = fits[Math.Min(index, fits.Count - 1)];
                _surface.Set($"uShadowMatrix[{index}]", fit.Matrix * toTexture);
                _surface.Set($"uShadowTexel[{index}]", fit.TexelSize);
                _surface.Set(
                    $"uShadowEnd[{index}]",
                    index < fits.Count - 1 ? look.Sun.ShadowDistance * ShadowShares[index] : float.MaxValue);
            }
        }

        private void DrawPart(Part part, StageLook look, ref StageMaterial? lastMaterial)
        {
            var model = part.Model;
            var material = model.StageMaterial!;
            if (!ReferenceEquals(material, lastMaterial))
            {
                SetMaterial(material, look.Sky);
                lastMaterial = material;
            }
            SetHemisphere(model.Hemisphere ?? look.Hemisphere);
            var program = _surface!;
            program.Set("uModel", part.Matrix);
            program.Set("uAlphaTest", model.AlphaTestRef);
            program.Set("uAlpha", GetOpacity(model));
            // The texture of a beam of light says in its alpha where the beam is.
            var isLight = model is { BlendEnabled: true, BlendMode: ModelBlendMode.Additive };
            program.Set("uIsOpaque", material.IsOpaque && !isLight);
            // A layer that multiplies what is behind it would darken a muted surface a second time.
            program.Set("uMute", model is { BlendEnabled: true, BlendMode: ModelBlendMode.Multiply } ? 0 : model.Mute);

            if (IsTransparent(model))
            {
                SetBlendMode(model.BlendEnabled ? model.BlendMode : ModelBlendMode.Alpha);
            }
            GL.DepthMask(model.WriteDepth && GetOpacity(model) >= 0.99f);

            // A layer lies in the surface under it, so it has to win when both have the same depth.
            var isLayer = model.BlendEnabled && !model.WriteDepth;
            var bias = MathF.Abs(model.DepthBias) > 0.0001f ? model.DepthBias : isLayer ? -1 : 0;
            GL.DepthFunc(bias != 0 ? DepthFunction.Lequal : DepthFunction.Less);
            if (bias != 0)
            {
                GL.Enable(EnableCap.PolygonOffsetFill);
                GL.PolygonOffset(bias, bias);
            }
            else
            {
                GL.Disable(EnableCap.PolygonOffsetFill);
            }

            if (model.HasTwoSides)
            {
                GL.Disable(EnableCap.CullFace);
            }
            else
            {
                GL.Enable(EnableCap.CullFace);
            }
            _resources!.Bind(model);
            GL.DrawElements(PrimitiveType.Triangles, model.Indices.Length, DrawElementsType.UnsignedInt, 0);
        }

        private void SetHemisphere(StageHemisphere light)
        {
            if (ReferenceEquals(light, _hemisphere))
            {
                return;
            }
            _surface!.Set("uHemisphereDirection", light.Direction);
            _surface.Set("uHemisphereFront", light.FrontColor);
            _surface.Set("uHemisphereBack", light.BackColor);
            _hemisphere = light;
        }

        private void SetMaterial(StageMaterial material, StageSky sky)
        {
            var program = _surface!;
            foreach (var (slot, _) in Samplers)
            {
                _resources!.BindTexture(material, slot, (int)slot);
            }
            for (var index = 0; index < CoordinateSlots.Length; index++)
            {
                var use = material[CoordinateSlots[index]];
                program.Set(CoordinateSetNames[index], use?.CoordinateSet ?? 0);
                program.Set(CoordinateAreaNames[index], use?.Texture.Area ?? new Vector4(1, 1, 0, 0));
            }
            program.Set("uShader", (int)material.Shader);
            program.Set("uLayer", material[StageTextureSlot.Layer] == null ? 0 : (int)material.Layer);
            program.Set("uReflectsThroughLayer", material.ReflectsThroughLayer);
            program.Set("uHasNormal", material[StageTextureSlot.Normal] != null);
            program.Set("uHasDetail", material[StageTextureSlot.DetailNormal] != null);
            program.Set("uHasReflection", material[StageTextureSlot.Reflection] != null);
            program.Set("uHasSecondLayer", material[StageTextureSlot.SecondLayer] != null);
            var isSky = material.Shader == StageShader.Sky;
            program.Set("uColor", isSky ? material.Color * new Vector4(sky.Color, 1) : material.Color);
            program.Set("uSpecularColor", material.SpecularColor);
            program.Set("uAmbientColor", material.AmbientColor);
            program.Set("uDetail", material.Detail);
            program.Set("uGlow", isSky ? sky.FogCover ?? material.Glow : material.Glow);
        }

        private IReadOnlyList<StageShadowFit> DrawShadows(Camera camera, IReadOnlyList<Part> parts, StageSun sun)
        {
            var casters = parts.Where(part => ThrowsShadow(part.Model)).ToArray();
            if (casters.Length == 0 || sun.Direction.LengthSquared < 1e-6f)
            {
                return [];
            }
            var boxes = casters.Select(part => (part.Min, part.Max)).ToArray();
            var fits = GetShadowSpheres(camera, boxes, sun.ShadowDistance)
                .Select(sphere => StageShadowFit.Create(sphere.Center, sphere.Radius, sun.Direction, ShadowSize, boxes))
                .ToArray();

            _shadowMap!.Bind();
            GL.Enable(EnableCap.DepthTest);
            GL.DepthFunc(DepthFunction.Less);
            GL.DepthMask(true);
            GL.Disable(EnableCap.Blend);
            GL.Disable(EnableCap.CullFace);
            GL.Clear(ClearBufferMask.DepthBufferBit);
            GL.Enable(EnableCap.PolygonOffsetFill);
            GL.PolygonOffset(1.5f, 2f);
            _shadow!.Use();
            _shadow.Set("uBase", 0);
            for (var index = 0; index < fits.Length; index++)
            {
                GL.Viewport(
                    index % ShadowColumns * ShadowSize, index / ShadowColumns * ShadowSize, ShadowSize, ShadowSize);
                _shadow.Set("uShadow", fits[index].Matrix);
                foreach (var part in casters)
                {
                    var (min, max) = StageShadowFit.Transform(part.Min, part.Max, fits[index].Matrix);
                    if (max.X < -1 || min.X > 1 || max.Y < -1 || min.Y > 1 || max.Z < -1 || min.Z > 1)
                    {
                        continue;
                    }
                    var isCutOut = part.Model.AlphaTestRef > 0.1f;
                    _shadow.Set("uModel", part.Matrix);
                    _shadow.Set("uIsCutOut", isCutOut);
                    if (isCutOut)
                    {
                        var material = part.Model.StageMaterial!;
                        _shadow.Set("uUvArea", material[StageTextureSlot.Base]?.Texture.Area ?? new Vector4(1, 1, 0, 0));
                        _resources!.BindTexture(material, StageTextureSlot.Base, 0);
                    }
                    _resources!.Bind(part.Model);
                    GL.DrawElements(PrimitiveType.Triangles, part.Model.Indices.Length, DrawElementsType.UnsignedInt, 0);
                }
            }
            GL.Disable(EnableCap.PolygonOffsetFill);
            return fits;
        }

        internal static IEnumerable<(Vector3 Center, float Radius)> GetShadowSpheres(
            Camera camera,
            IReadOnlyList<(Vector3 Min, Vector3 Max)> casters,
            float distance)
        {
            var min = casters.Aggregate(new Vector3(float.MaxValue), (value, box) => Vector3.ComponentMin(value, box.Min));
            var max = casters.Aggregate(new Vector3(float.MinValue), (value, box) => Vector3.ComponentMax(value, box.Max));
            var stage = (Center: (min + max) * 0.5f, Radius: (max - min).Length * 0.5f);

            // Seen from above there is no distance.
            if (camera.Mode == ProjectionMode.Perspective)
            {
                var near = camera.NearPlane;
                foreach (var share in ShadowShares)
                {
                    var view = StageShadowFit.GetViewSphere(camera, near, distance * share);
                    if (view.Radius >= stage.Radius)
                    {
                        break;
                    }
                    yield return view;
                    near = distance * share;
                }
            }
            yield return stage;
        }

        /// <summary>Some models are only there for their shadow. This is only for models that have the look of the game.</summary>
        public static bool IsInPicture(Model3D model) =>
            model.StageMaterial!.Shader != StageShader.Hidden && !model.StageMesh!.IsOnlyShadow;

        private static bool ThrowsShadow(Model3D model) =>
            model.StageMesh!.ThrowsShadow && !IsTransparent(model) &&
            model.StageMaterial!.Shader is StageShader.Surface or StageShader.Plain or StageShader.Object or StageShader.Hidden;

        private static bool IsTransparent(Model3D model) => model.BlendEnabled || GetOpacity(model) < 0.99f;

        /// <summary>Beams of light and painted shadows only make what is behind them brighter or darker.</summary>
        private static bool ChangesLight(Model3D model) => model is { BlendEnabled: true, BlendMode: not ModelBlendMode.Alpha };

        private static float GetOpacity(Model3D model) =>
            Math.Clamp(model.Alpha * (model.Material?.Alpha ?? 1), 0, 1);

        private static void SetBlendMode(ModelBlendMode mode)
        {
            GL.BlendEquation(mode == ModelBlendMode.ReverseSubtract
                ? BlendEquationMode.FuncReverseSubtract
                : BlendEquationMode.FuncAdd);
            var (source, target) = mode switch
            {
                ModelBlendMode.Additive or ModelBlendMode.ReverseSubtract => (BlendingFactor.SrcAlpha, BlendingFactor.One),
                ModelBlendMode.Multiply => (BlendingFactor.DstColor, BlendingFactor.Zero),
                _ => (BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha)
            };
            GL.BlendFunc(source, target);
        }

        /// <summary>The sides of what the camera sees. A point is inside if it is in front of all of them.</summary>
        private static Vector4[] GetPlanes(Matrix4 matrix)
        {
            var (x, y, z, w) = (matrix.Column0, matrix.Column1, matrix.Column2, matrix.Column3);
            return [w + x, w - x, w + y, w - y, w + z, w - z];
        }

        private static bool IsInside(Vector4[] planes, Vector3 min, Vector3 max)
        {
            foreach (var plane in planes)
            {
                var farthest = new Vector3(
                    plane.X >= 0 ? max.X : min.X,
                    plane.Y >= 0 ? max.Y : min.Y,
                    plane.Z >= 0 ? max.Z : min.Z);
                if (Vector3.Dot(plane.Xyz, farthest) + plane.W < 0)
                {
                    return false;
                }
            }
            return true;
        }

        private readonly struct Part
        {
            public Part(Model3D model, Matrix4 matrix)
            {
                Model = model;
                Matrix = matrix;
                (Min, Max) = StageShadowFit.Transform(model.StageMesh!.BoundsMin, model.StageMesh.BoundsMax, matrix);
            }

            public Model3D Model { get; }
            public Matrix4 Matrix { get; }
            public Vector3 Min { get; }
            public Vector3 Max { get; }
        }
    }
}
