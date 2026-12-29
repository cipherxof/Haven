using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia3DControl.Core.Models;
using Avalonia3DControl.Materials;
using Avalonia3DControl.Core;

namespace Avalonia3DControl.Rendering.OpenGL
{
    /// <summary>
    /// 模型渲染器，负责管理模型的VAO/VBO和渲染逻辑
    /// </summary>
    public class ModelRenderer : IDisposable
    {
        #region 私有字段
        private readonly SceneCache<Model3D, ModelRenderData> _modelRenderData;
        private readonly SceneCache<ModelTexture, int> _textures;
        private int _defaultTexture;
        private readonly HashSet<Model3D> _loggedMissingTexture = new();
        #endregion

        #region 内部类
        private class ModelRenderData
        {
            public int VAO { get; set; }
            public int VBO { get; set; }
            public int EBO { get; set; }
            public int LineEBO { get; set; }
            public int LineIndexCount { get; set; }
            public int EdgeVBO { get; set; }
        }
        #endregion

        #region 构造函数
        public ModelRenderer(int defaultTexture)
        {
            _modelRenderData = new SceneCache<Model3D, ModelRenderData>(CreateModelRenderData, Delete);
            _textures = new SceneCache<ModelTexture, int>(UploadTexture, GL.DeleteTexture);
            _defaultTexture = defaultTexture;
        }
        #endregion

        #region 公共方法
        /// <summary>
        /// 渲染模型
        /// </summary>
        /// <param name="model">要渲染的模型</param>
        /// <param name="shaderProgram">着色器程序</param>
        /// <param name="renderMode">渲染模式</param>
        /// <param name="isHiddenPart">Draws only what is behind other things.</param>
        public void RenderModel(Model3D model, int shaderProgram, RenderMode renderMode, bool isHiddenPart = false)
        {
            if (model == null || !model.Visible) 
            {
                return;
            }

            // 确保模型有渲染数据
            var renderData = _modelRenderData.Get(model);
            var texture = model.Texture is { } picture ? _textures.Get(picture) : model.TextureId;

            // 设置模型矩阵
            Matrix4 modelMatrix = isHiddenPart ? model.GetHiddenModelMatrix() : model.GetModelMatrix();
            SetMatrix(shaderProgram, "model", modelMatrix);

            // 设置材质属性
            SetMaterialProperties(shaderProgram, model);
            
            // 设置材质透明度
            var alphaLocation = GL.GetUniformLocation(shaderProgram, "materialAlpha");
            if (alphaLocation != -1)
            {
                // 坐标轴相关模型始终保持完全不透明，不受UI透明度控制影响
                bool isAxesModel2 = model.Name == "MiniAxes" || model.Name == "CoordinateAxes";
                float alpha = isAxesModel2 ? 1.0f : GetEffectiveAlpha(model);
                GL.Uniform1(alphaLocation, isHiddenPart ? alpha * model.HiddenAlpha : alpha);
            }
            
            // 设置点模式相关的uniform变量
            int pointModeLocation = GL.GetUniformLocation(shaderProgram, "uPointMode");
            if (pointModeLocation != -1)
            {
                GL.Uniform1(pointModeLocation, renderMode == RenderMode.Point ? 1 : 0);
            }
            
            int pointSizeLocation = GL.GetUniformLocation(shaderProgram, "uPointSize");
            if (pointSizeLocation != -1)
            {
                GL.Uniform1(pointSizeLocation, 5.0f);
            }

            // 绑定VAO
            GL.BindVertexArray(renderData.VAO);

            int hasTextureLocation = GL.GetUniformLocation(shaderProgram, "hasTexture");
            if (hasTextureLocation != -1)
            {
                GL.Uniform1(hasTextureLocation, texture > 0 ? 1 : 0);
            }

            if (texture <= 0 && !_loggedMissingTexture.Contains(model))
            {
                _loggedMissingTexture.Add(model);
                Console.WriteLine($"[Render] Model '{model.Name}' has no texture; using default texture.");
            }

            // 绑定纹理采样器到纹理单元0（如果着色器需要）
            int textureLocation = GL.GetUniformLocation(shaderProgram, "texture0");
            if (textureLocation != -1)
            {
                GL.Uniform1(textureLocation, 0);
            }

            // Per-packet coverage/alpha-test state (decoded from the MDN packet flag).
            SetBool(shaderProgram, "uUseVertexAlpha", model.UseVertexAlpha);
            SetFloat(shaderProgram, "uAlphaTestRef", model.AlphaTestRef);
            SetBool(shaderProgram, "uForceOpaqueAlpha", model.ForceOpaqueAlpha);
            // A layer that multiplies what is behind it would darken a muted surface a second time.
            SetFloat(shaderProgram, "uMute", model is { BlendEnabled: true, BlendMode: ModelBlendMode.Multiply } ? 0 : model.Mute);

            // In the other modes the edges themselves are drawn, which the outlines would only darken.
            SetBool(shaderProgram, "uEdgeLines",
                renderMode == RenderMode.Fill && model.ShowEdges && renderData.EdgeVBO != 0);

            // 处理纹理
            GL.ActiveTexture(TextureUnit.Texture0);
            GL.BindTexture(TextureTarget.Texture2D, texture > 0 ? texture : _defaultTexture);

            // Check if model has transparency and disable depth writing for transparent objects
            bool isAxesModel = model.Name == "MiniAxes" || model.Name == "CoordinateAxes";
            float modelAlpha = isAxesModel ? 1.0f : GetEffectiveAlpha(model);
            bool uiTransparent = modelAlpha < 0.99f;

            // Depth writes off for blend layers that request it (flag bit 0x200) or when the UI
            // has made the model translucent; the coordinate axes always write.
            bool depthMaskOff = !isAxesModel && (!model.WriteDepth || uiTransparent || isHiddenPart);
            if (depthMaskOff)
            {
                GL.DepthMask(false);
            }

            // Blend layers: composite in the requested mode.
            bool customBlend = model.BlendEnabled && !isAxesModel;
            if (customBlend)
            {
                ApplyBlendMode(model.BlendMode);
            }

            // Blend layers are frequently coplanar with the opaque surface beneath them; use
            // Lequal plus a small polygon offset (the editor analog of the engine's
            // raise_projection depth bias) so the later-drawn layer wins the depth tie.
            bool hasDepthBias = MathF.Abs(model.DepthBias) > 0.0001f;
            bool layerBias = customBlend && !model.WriteDepth;
            bool relaxDepthFunc = hasDepthBias || layerBias;
            bool offsetFilledPolygons = (hasDepthBias || layerBias) && renderMode == RenderMode.Fill;
            if (relaxDepthFunc)
            {
                GL.DepthFunc(DepthFunction.Lequal);
            }
            if (offsetFilledPolygons)
            {
                float bias = hasDepthBias ? model.DepthBias : -1.0f;
                GL.Enable(EnableCap.PolygonOffsetFill);
                GL.PolygonOffset(bias, bias);
            }

            if (isHiddenPart)
            {
                GL.DepthFunc(DepthFunction.Greater);
            }

            // 根据渲染模式绘制
            DrawModel(model, renderData, renderMode);

            if (isHiddenPart)
            {
                GL.DepthFunc(DepthFunction.Less);
            }

            if (offsetFilledPolygons)
            {
                GL.Disable(EnableCap.PolygonOffsetFill);
            }
            if (relaxDepthFunc)
            {
                GL.DepthFunc(DepthFunction.Less);
            }

            if (customBlend)
            {
                // Restore the default alpha-over blend the rest of the scene expects.
                GL.BlendEquation(BlendEquationMode.FuncAdd);
                GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
            }

            if (depthMaskOff)
            {
                GL.DepthMask(true); // Re-enable depth writing
            }

            // Other things are drawn with the same shader and have no edge distances.
            SetBool(shaderProgram, "uEdgeLines", false);

            // 解绑VAO
            GL.BindVertexArray(0);
        }

        /// <summary>
        /// 更新模型顶点缓冲区
        /// </summary>
        /// <param name="model">要更新的模型</param>
        public void UpdateModelVertexBuffer(Model3D model)
        {
            if (!_modelRenderData.TryGet(model, out var renderData))
            {
                _modelRenderData.Get(model);
                return;
            }

            // 检查缓冲区是否有效
            if (!GL.IsBuffer(renderData.VBO))
            {
                Renew(model);
                return;
            }

            try
            {
                GL.BindBuffer(BufferTarget.ArrayBuffer, renderData.VBO);
                var vertices = BuildVertexData(model, out _);
                GL.BufferData(BufferTarget.ArrayBuffer, vertices.Length * sizeof(float), vertices, BufferUsageHint.DynamicDraw);
                GL.BindBuffer(BufferTarget.ArrayBuffer, 0);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine($"更新顶点缓冲区时出错: {ex.Message}");
                // 重新创建渲染数据
                Renew(model);
            }
        }

        private void Renew(Model3D model)
        {
            _modelRenderData.Remove(model);
            _modelRenderData.Get(model);
        }

        /// <summary>
        /// Updates triangle and wireframe index buffers without rebuilding vertex data.
        /// </summary>
        public void UpdateModelIndexBuffer(Model3D model)
        {
            if (!_modelRenderData.TryGet(model, out var renderData))
            {
                _modelRenderData.Get(model);
                return;
            }

            GL.BindVertexArray(renderData.VAO);
            if (renderData.EBO == 0)
            {
                renderData.EBO = GL.GenBuffer();
            }

            GL.BindBuffer(BufferTarget.ElementArrayBuffer, renderData.EBO);
            if (model.Indices.Length > 0)
            {
                GL.BufferData(
                    BufferTarget.ElementArrayBuffer,
                    model.Indices.Length * sizeof(uint),
                    model.Indices,
                    BufferUsageHint.DynamicDraw);
            }
            else
            {
                GL.BufferData(
                    BufferTarget.ElementArrayBuffer,
                    0,
                    IntPtr.Zero,
                    BufferUsageHint.DynamicDraw);
            }

            if (renderData.LineEBO != 0)
            {
                GL.DeleteBuffer(renderData.LineEBO);
                renderData.LineEBO = 0;
                renderData.LineIndexCount = 0;
            }
            CreateLineIndices(model, renderData);
            GL.BindVertexArray(0);
        }

        /// <summary>Frees the memory of all models but these, which are all that can be drawn next.</summary>
        public void Keep(IEnumerable<Model3D> models)
        {
            var used = models.ToHashSet();
            _modelRenderData.Keep(used);
            _textures.Keep(used.Select(model => model.Texture).OfType<ModelTexture>().ToHashSet());
            _loggedMissingTexture.IntersectWith(used);
        }

        /// <summary>
        /// 清理资源
        /// </summary>
        public void Cleanup()
        {
            _modelRenderData.Clear();
            _textures.Clear();
            _loggedMissingTexture.Clear();
        }
        #endregion

        #region 私有方法
        internal static bool IsTransparent(Model3D model)
        {
            // Blend packets (terrain/decal layers) must draw in the second pass, after opaque
            // geometry, so they composite over it in file/packet order.
            return model.BlendEnabled || GetEffectiveAlpha(model) < 0.99f;
        }

        private static float GetEffectiveAlpha(Model3D model)
        {
            return Math.Clamp(model.Alpha * (model.Material?.Alpha ?? 1.0f), 0.0f, 1.0f);
        }

        /// <summary>
        /// 创建模型渲染数据
        /// </summary>
        /// <param name="model">模型</param>
        private ModelRenderData CreateModelRenderData(Model3D model)
        {
            var renderData = new ModelRenderData();

            // 创建VAO
            renderData.VAO = GL.GenVertexArray();
            GL.BindVertexArray(renderData.VAO);

            // 创建VBO
            renderData.VBO = GL.GenBuffer();
            GL.BindBuffer(BufferTarget.ArrayBuffer, renderData.VBO);
            var vertices = BuildVertexData(model, out int stride);
            GL.BufferData(BufferTarget.ArrayBuffer, vertices.Length * sizeof(float), vertices, BufferUsageHint.StaticDraw);

            // 设置顶点属性
            SetupVertexAttributes(stride);

            var vertexCount = vertices.Length / stride;
            if (model.EdgeDistances.Length > 0 && model.EdgeDistances.Length == vertexCount * 4)
            {
                renderData.EdgeVBO = GL.GenBuffer();
                GL.BindBuffer(BufferTarget.ArrayBuffer, renderData.EdgeVBO);
                GL.BufferData(BufferTarget.ArrayBuffer, model.EdgeDistances.Length * sizeof(float), model.EdgeDistances, BufferUsageHint.StaticDraw);
                GL.VertexAttribPointer(3, 4, VertexAttribPointerType.Float, false, 4 * sizeof(float), 0);
                GL.EnableVertexAttribArray(3);
            }

            // 创建EBO（用于三角形）
            if (model.Indices != null && model.Indices.Length > 0)
            {
                renderData.EBO = GL.GenBuffer();
                GL.BindBuffer(BufferTarget.ElementArrayBuffer, renderData.EBO);
                GL.BufferData(BufferTarget.ElementArrayBuffer, model.Indices.Length * sizeof(uint), model.Indices, BufferUsageHint.StaticDraw);
            }

            // 创建线框索引缓冲区
            CreateLineIndices(model, renderData);

            GL.BindVertexArray(0);
            return renderData;
        }

        private static void Delete(ModelRenderData renderData)
        {
            GL.DeleteVertexArray(renderData.VAO);
            GL.DeleteBuffer(renderData.VBO);
            GL.DeleteBuffer(renderData.EBO);
            if (renderData.LineEBO != 0) GL.DeleteBuffer(renderData.LineEBO);
            if (renderData.EdgeVBO != 0) GL.DeleteBuffer(renderData.EdgeVBO);
        }

        private static int UploadTexture(ModelTexture picture)
        {
            var texture = GL.GenTexture();
            GL.BindTexture(TextureTarget.Texture2D, texture);
            if (picture.FourCc == ModelTexture.Rgba)
            {
                GL.TexImage2D(
                    TextureTarget.Texture2D, 0, PixelInternalFormat.Rgba, picture.Width, picture.Height, 0,
                    PixelFormat.Rgba, PixelType.UnsignedByte, picture.Data);
                // They are mostly drawn much smaller than they are.
                GL.GenerateMipmap(GenerateMipmapTarget.Texture2D);
                GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.LinearMipmapLinear);
                GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
                return texture;
            }
            var format = (InternalFormat)(picture.FourCc switch
            {
                10 => All.CompressedRgbaS3tcDxt3Ext,
                11 => All.CompressedRgbaS3tcDxt5Ext,
                _ => All.CompressedRgbS3tcDxt1Ext
            });
            GL.CompressedTexImage2D(
                TextureTarget.Texture2D, 0, format, picture.Width, picture.Height, 0, picture.Data.Length, picture.Data);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMinFilter, (int)TextureMinFilter.Linear);
            GL.TexParameter(TextureTarget.Texture2D, TextureParameterName.TextureMagFilter, (int)TextureMagFilter.Linear);
            return texture;
        }

        /// <summary>
        /// 设置顶点属性
        /// </summary>
        private void SetupVertexAttributes(int stride)
        {
            int strideBytes = stride * sizeof(float);

            // 位置属性 (location = 0) - 3 components
            GL.VertexAttribPointer(0, 3, VertexAttribPointerType.Float, false, strideBytes, 0);
            GL.EnableVertexAttribArray(0);

            // 颜色属性 (location = 1) - 4 components for RGBA
            GL.VertexAttribPointer(1, 4, VertexAttribPointerType.Float, false, strideBytes, 3 * sizeof(float));
            GL.EnableVertexAttribArray(1);

            // 纹理坐标属性 (location = 2) - 2 components
            // Stride >= 9 means: pos(3) + color(4) + uv(2) = 9
            if (stride >= 9)
            {
                GL.VertexAttribPointer(2, 2, VertexAttribPointerType.Float, false, strideBytes, 7 * sizeof(float));
                GL.EnableVertexAttribArray(2);
            }
            else
            {
                GL.DisableVertexAttribArray(2);
            }
        }

        private float[] BuildVertexData(Model3D model, out int stride)
        {
            stride = 7; // Default: pos(3) + color(4)
            if (model.Vertices != null && model.Vertices.Length > 0 && model.Positions.Length == 0)
            {
                if (model.VertexCount > 0)
                {
                    int candidateStride = model.Vertices.Length / model.VertexCount;
                    if (candidateStride >= 9)
                    {
                        stride = 9; // pos(3) + color(4) + uv(2)
                    }
                    else if (candidateStride >= 7)
                    {
                        stride = 7; // pos(3) + color(4)
                    }
                }

                return model.Vertices;
            }

            int vertexCount = model.VertexCount > 0 ? model.VertexCount : model.Positions.Length / 3;
            if (vertexCount <= 0)
            {
                return Array.Empty<float>();
            }

            // Detect if colors are RGBA (4 components) or RGB (3 components)
            bool hasRgbaColors = model.Colors.Length >= vertexCount * 4;
            bool hasRgbColors = !hasRgbaColors && model.Colors.Length >= vertexCount * 3;
            bool hasUvs = model.UVs.Length >= vertexCount * 2;

            // Calculate stride: pos(3) + color(4) + uv(2 if present)
            stride = hasUvs ? 9 : 7;
            var data = new float[vertexCount * stride];

            var fallbackColor = model.Color;
            for (int i = 0; i < vertexCount; i++)
            {
                int dst = i * stride;
                int posSrc = i * 3;

                // Position (3 components)
                if (model.Positions.Length >= posSrc + 3)
                {
                    data[dst] = model.Positions[posSrc];
                    data[dst + 1] = model.Positions[posSrc + 1];
                    data[dst + 2] = model.Positions[posSrc + 2];
                }

                // Color (4 components - RGBA)
                if (hasRgbaColors)
                {
                    int colorSrc = i * 4;
                    data[dst + 3] = model.Colors[colorSrc];     // R
                    data[dst + 4] = model.Colors[colorSrc + 1]; // G
                    data[dst + 5] = model.Colors[colorSrc + 2]; // B
                    data[dst + 6] = model.Colors[colorSrc + 3]; // A
                }
                else if (hasRgbColors)
                {
                    int colorSrc = i * 3;
                    data[dst + 3] = model.Colors[colorSrc];     // R
                    data[dst + 4] = model.Colors[colorSrc + 1]; // G
                    data[dst + 5] = model.Colors[colorSrc + 2]; // B
                    data[dst + 6] = 1.0f;                       // A (default opaque)
                }
                else
                {
                    // Fallback color (opaque)
                    data[dst + 3] = fallbackColor.X; // R
                    data[dst + 4] = fallbackColor.Y; // G
                    data[dst + 5] = fallbackColor.Z; // B
                    data[dst + 6] = 1.0f;            // A
                }

                // Texture coordinates (2 components)
                if (hasUvs)
                {
                    int uvSrc = i * 2;
                    data[dst + 7] = model.UVs[uvSrc];
                    data[dst + 8] = model.UVs[uvSrc + 1];
                }
            }

            return data;
        }

        /// <summary>
        /// 创建线框索引
        /// </summary>
        /// <param name="model">模型</param>
        /// <param name="renderData">渲染数据</param>
        private void CreateLineIndices(Model3D model, ModelRenderData renderData)
        {
            if (model.Indices == null || model.Indices.Length == 0) return;

            var lineIndices = new List<uint>();
            for (int i = 0; i < model.Indices.Length; i += 3)
            {
                if (i + 2 < model.Indices.Length)
                {
                    uint i0 = model.Indices[i];
                    uint i1 = model.Indices[i + 1];
                    uint i2 = model.Indices[i + 2];

                    // 添加三角形的三条边
                    lineIndices.Add(i0); lineIndices.Add(i1);
                    lineIndices.Add(i1); lineIndices.Add(i2);
                    lineIndices.Add(i2); lineIndices.Add(i0);
                }
            }

            if (lineIndices.Count > 0)
            {
                renderData.LineEBO = GL.GenBuffer();
                renderData.LineIndexCount = lineIndices.Count;
                GL.BindBuffer(BufferTarget.ElementArrayBuffer, renderData.LineEBO);
                GL.BufferData(BufferTarget.ElementArrayBuffer, lineIndices.Count * sizeof(uint), lineIndices.ToArray(), BufferUsageHint.StaticDraw);
            }
        }

        /// <summary>
        /// 设置材质属性
        /// </summary>
        /// <param name="shaderProgram">着色器程序</param>
        /// <param name="model">模型</param>
        private void SetMaterialProperties(int shaderProgram, Model3D model)
        {
            // 设置透明度
            int alphaLocation = GL.GetUniformLocation(shaderProgram, "alpha");
            if (alphaLocation != -1)
            {
                GL.Uniform1(alphaLocation, model.Alpha);
            }

            // 设置材质属性
            if (model.Material != null)
            {
                SetMaterial(shaderProgram, model.Material);
            }
        }

        /// <summary>
        /// 设置材质
        /// </summary>
        /// <param name="shaderProgram">着色器程序</param>
        /// <param name="material">材质</param>
        private void SetMaterial(int shaderProgram, Material material)
        {
            int ambientLocation = GL.GetUniformLocation(shaderProgram, "materialAmbient");
            if (ambientLocation != -1)
            {
                GL.Uniform3(ambientLocation, material.Ambient);
            }

            int diffuseLocation = GL.GetUniformLocation(shaderProgram, "materialDiffuse");
            if (diffuseLocation != -1)
            {
                GL.Uniform3(diffuseLocation, material.Diffuse);
            }

            int specularLocation = GL.GetUniformLocation(shaderProgram, "materialSpecular");
            if (specularLocation != -1)
            {
                GL.Uniform3(specularLocation, material.Specular);
            }

            int shininessLocation = GL.GetUniformLocation(shaderProgram, "materialShininess");
            if (shininessLocation != -1)
            {
                GL.Uniform1(shininessLocation, material.Shininess);
            }

            int alphaLocation = GL.GetUniformLocation(shaderProgram, "materialAlpha");
            if (alphaLocation != -1)
            {
                GL.Uniform1(alphaLocation, material.Alpha);
            }
        }

        /// <summary>
        /// 绘制模型
        /// </summary>
        /// <param name="model">模型</param>
        /// <param name="renderData">渲染数据</param>
        /// <param name="renderMode">渲染模式</param>
        private void DrawModel(Model3D model, ModelRenderData renderData, RenderMode renderMode)
        {
            switch (renderMode)
            {
                case RenderMode.Line:
                    if (renderData.LineEBO != 0)
                    {
                        GL.BindBuffer(BufferTarget.ElementArrayBuffer, renderData.LineEBO);
                        GL.DrawElements(PrimitiveType.Lines, renderData.LineIndexCount, DrawElementsType.UnsignedInt, 0);
                    }
                    break;

                case RenderMode.Point:
                    if (model.Indices != null && model.Indices.Length > 0)
                    {
                        GL.BindBuffer(BufferTarget.ElementArrayBuffer, renderData.EBO);
                        GL.DrawElements(PrimitiveType.Points, model.Indices.Length, DrawElementsType.UnsignedInt, 0);
                    }
                    break;

                case RenderMode.Fill:
                default:
                    if (model.Indices != null && model.Indices.Length > 0)
                    {
                        GL.BindBuffer(BufferTarget.ElementArrayBuffer, renderData.EBO);
                        GL.DrawElements(PrimitiveType.Triangles, model.Indices.Length, DrawElementsType.UnsignedInt, 0);
                    }
                    break;
            }
        }

        /// <summary>
        /// 设置矩阵
        /// </summary>
        /// <param name="shaderProgram">着色器程序</param>
        /// <param name="name">uniform名称</param>
        /// <param name="matrix">矩阵</param>
        private void SetMatrix(int shaderProgram, string name, Matrix4 matrix)
        {
            int location = GL.GetUniformLocation(shaderProgram, name);
            if (location != -1)
            {
                GL.UniformMatrix4(location, false, ref matrix);
            }
        }

        private static void SetBool(int shaderProgram, string name, bool value)
        {
            int location = GL.GetUniformLocation(shaderProgram, name);
            if (location != -1)
            {
                GL.Uniform1(location, value ? 1 : 0);
            }
        }

        private static void SetFloat(int shaderProgram, string name, float value)
        {
            int location = GL.GetUniformLocation(shaderProgram, name);
            if (location != -1)
            {
                GL.Uniform1(location, value);
            }
        }

        /// <summary>
        /// Maps an MDN packet blend-mode index to GL blend state. Mirrors DG_SetBlendMode.
        /// </summary>
        private static void ApplyBlendMode(ModelBlendMode mode)
        {
            switch (mode)
            {
                case ModelBlendMode.Additive:
                    GL.BlendEquation(BlendEquationMode.FuncAdd);
                    GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.One);
                    break;
                case ModelBlendMode.ReverseSubtract:
                    GL.BlendEquation(BlendEquationMode.FuncReverseSubtract);
                    GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.One);
                    break;
                case ModelBlendMode.Multiply:
                    GL.BlendEquation(BlendEquationMode.FuncAdd);
                    GL.BlendFunc(BlendingFactor.DstColor, BlendingFactor.Zero);
                    break;
                case ModelBlendMode.Alpha:
                default:
                    GL.BlendEquation(BlendEquationMode.FuncAdd);
                    GL.BlendFunc(BlendingFactor.SrcAlpha, BlendingFactor.OneMinusSrcAlpha);
                    break;
            }
        }
        #endregion

        #region IDisposable实现
        public void Dispose()
        {
            Cleanup();
        }
        #endregion
    }
}
