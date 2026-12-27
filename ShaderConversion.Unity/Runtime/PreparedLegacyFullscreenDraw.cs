using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity.Experimental.OriginalDependencies
{
    /// <summary>Owns one prepared fullscreen Material and records per-eye or single-pass draws into a consumer's URP pass.</summary>
    /// <remarks>Create on the Unity thread. Keep source textures alive through submission. Stop scheduling this owner
    /// before disposing it. After a draw, submit the command buffer and pump retirement until it completes.</remarks>
    public sealed class PreparedLegacyFullscreenDraw : IDisposable
    {
        private static readonly int SceneColorId = Shader.PropertyToID("_MainTex");
        private static readonly int SceneTransformId = Shader.PropertyToID("_MainTex_ST");
        private static readonly int StereoImageId = Shader.PropertyToID(PreparedLegacyGraphicsPasses.StereoImage);
        private static readonly int SceneDepthId = Shader.PropertyToID("_CameraDepthTexture");
        private static readonly int AudioId = Shader.PropertyToID("_AudioTexture");

        private readonly Bank[] banks;
        private readonly int monoBankCount;
        private readonly (int Id, TextureDimension Dimension)[] materialTextures;
        private readonly int[] externalTextures;
        private readonly (int Id, int? Transform)[] implicitTextures;
        private readonly (int Texture, int Scalar)[] zeroWeightTextures;
        private readonly (int Texture, int Transform)[] textureTransforms;
        private readonly Dictionary<int, int> texelSizes;
        private readonly bool usesDepth, usesAudio;
        private readonly bool usesCameraProjection;
        private readonly bool blitSourceTransform;
        private readonly Material selectorSource;
        private readonly Shader selectorShader;
        private readonly Selector[] selectors;
        private readonly MaterialPropertyBlock properties = new MaterialPropertyBlock();
        private readonly IDisposable borrow;
        private readonly Mesh quad;
        private readonly Texture2D silentAudio;
        private readonly Texture2D fallbackTexture;
        private readonly Shader privateShader;
        private GraphicsFence lastFence;
        private bool submitted, closing, destroying, released;
        private long submissionCount;

        private readonly struct Selector
        {
            internal readonly LocalKeyword Local;
            internal readonly string GlobalName;
            internal readonly bool Enabled;

            internal Selector(LocalKeyword local, string globalName, bool enabled)
            {
                Local = local;
                GlobalName = globalName;
                Enabled = enabled;
            }
        }

        private sealed class Bank
        {
            internal int Id;
            internal GraphicsBuffer Buffer;
            internal int WordCount;
            internal NativeArray<Vector4> Words;
            internal Field[] Fields;
        }

        private readonly struct Field
        {
            internal readonly int Word;
            internal readonly Value Value;
            internal Field(int word, Value value) { Word = word; Value = value; }
        }

        private enum Value
        {
            Time, SinTime, CosTime, DeltaTime, CameraPosition, Projection, Screen, Depth, Ortho, View,
            ViewProjection, StereoViewProjection, ObjectToWorld, CameraProjection, CameraInverseProjection, CameraToWorld, StereoEyeIndex
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct ScalarWord
        {
            [FieldOffset(0)] internal int Integer;
            [FieldOffset(0)] internal float Float;
        }

        /// <summary>The private Material that receives the consumer's authored property changes.</summary>
        public Material Material { get; }
        /// <summary>Whether to declare and supply a current-camera sampled depth input.</summary>
        public bool RequiresDepth => usesDepth;
        /// <summary>Whether the pass writes to a private, cleared depth attachment.</summary>
        public bool RequiresPrivateDepthAttachment { get; }
        /// <summary>Whether the consumer must supply a packed legacy view-normal and linear-depth texture per eye.</summary>
        public bool RequiresLegacyDepthNormals { get; }
        /// <summary>Whether the selected Material also has an original stereo color-only pass.</summary>
        public bool SupportsStereo { get; }
        /// <summary>Number of recorded eye draws. This count does not imply GPU completion.</summary>
        public long SubmissionCount => submissionCount;
        /// <summary>Whether a compatible borrowed AudioLink texture was supplied on the last draw.</summary>
        public bool LastDrawUsedAudioProducer { get; private set; }
        /// <summary>Whether any implicit 2D input used the unbound sampler default on the most recently recorded draw.</summary>
        public bool LastDrawUsedDefaultTexture { get; private set; }
        /// <summary>Number of undeclared 2D samplers without an explicit consumer binding.</summary>
        public int ImplicitTextureCount => implicitTextures.Length;

        /// <summary>Creates an owner for one exact prepared pass and source Material.</summary>
        /// <param name="plan">Prepared mono fullscreen pass.</param>
        /// <param name="lease">Exact shader lease used by the prepared plan.</param>
        /// <param name="source">Source of authored material properties.</param>
        /// <param name="allowSilentAudio">Allow a silent 128 × 64 AudioLink texture for the qualified named audio input.</param>
        public PreparedLegacyFullscreenDraw(PreparedLegacyGraphicsPasses plan, OriginalContentLease lease, Material source,
            bool allowSilentAudio = false)
            : this(plan, lease, source, allowSilentAudio, null) { }

        /// <summary>Prepares named pixel textures from authored Material properties or explicit caller-owned producers.</summary>
        /// <param name="plan">Prepared mono fullscreen pass.</param>
        /// <param name="lease">Exact shader lease used by the prepared plan.</param>
        /// <param name="source">Source of authored material properties.</param>
        /// <param name="allowSilentAudio">Allow a silent texture for the qualified named AudioLink input.</param>
        /// <param name="externalTextureNames">Exact shader binding names for the consumer to resolve per eye when recording.</param>
        /// <remarks>An otherwise unowned texture with a compiled zero-weight proof uses finite clear pixels
        /// only while its exact private Material scalar remains positive zero. Declared providers take precedence.</remarks>
        public PreparedLegacyFullscreenDraw(PreparedLegacyGraphicsPasses plan, OriginalContentLease lease, Material source,
            bool allowSilentAudio, IReadOnlyCollection<string> externalTextureNames)
        {
            if (plan == null || !plan.IsFullscreen || !source || !source.shader)
                throw new ArgumentException("Supply a prepared fullscreen pass and a live source Material.");
            if (!plan.SupportsFullscreenQuad)
                throw new NotSupportedException("The pass needs a different fullscreen mesh.");
            if (!plan.SupportsColorOnlyFullscreenTarget && !plan.SupportsPrivateFullscreenDepth)
                throw new NotSupportedException("The pass needs unsupported fullscreen depth/stencil state.");
            RequiresPrivateDepthAttachment = plan.SupportsPrivateFullscreenDepth;
            if (SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D11 || !SystemInfo.supportsGraphicsFence)
                throw new NotSupportedException("The legacy fullscreen draw requires Direct3D11 and GPU fence support.");
            PinnedUrpContract.Validate();
            selectorSource = source;
            selectorShader = source.shader;
            selectors = plan.FullscreenAuthoredKeywordStates.Count == 0
                ? Array.Empty<Selector>() : new Selector[plan.FullscreenAuthoredKeywordStates.Count];
            int selectorIndex = 0;
            foreach (var pair in plan.FullscreenAuthoredKeywordStates)
            {
                var keyword = selectorShader.keywordSpace.FindKeyword(pair.Key);
                if (!keyword.isValid)
                    throw new NotSupportedException("The fullscreen Material lost its authored selector: " + pair.Key);
                selectors[selectorIndex++] = new Selector(keyword, keyword.isOverridable ? pair.Key : null, pair.Value);
            }
            var shader = plan.GetPrivateShader(lease);
            privateShader = shader;
            var externalNames = externalTextureNames == null ? null : new HashSet<string>(externalTextureNames, StringComparer.Ordinal);
            var localTextures = new List<(int, TextureDimension)>();
            var externalIds = new List<int>();
            List<(int, int?)> globals = null;
            var zeroWeightBindings = new List<(int, int)>();
            foreach (var texture in plan.FullscreenTextures)
            {
                switch (texture.BindingName)
                {
                    case "_MainTex": break;
                    case "_CameraDepthTexture": usesDepth = true; break;
                    case "_AudioTexture": usesAudio = true; break;
                    default:
                        string name = texture.BindingName;
                        RequiresLegacyDepthNormals |= name == "_CameraDepthNormalsTexture";
                        int id = Shader.PropertyToID(name);
                        int index = shader.FindPropertyIndex(name);
                        var dimension = (TextureDimension)texture.UnityDimension;
                        if (externalNames?.Contains(name) == true)
                        {
                            if (dimension != TextureDimension.Tex2D)
                                throw new NotSupportedException("The fullscreen external producer requires a 2D view: " + name + ".");
                            externalIds.Add(id);
                        }
                        else if (plan.TryGetFullscreenZeroWeightGuard(name, out string scalar))
                        {
                            int scalarIndex = shader.FindPropertyIndex(scalar);
                            if (dimension != TextureDimension.Tex2D || index < 0
                                || shader.GetPropertyType(index) != ShaderPropertyType.Texture
                                || shader.GetPropertyTextureDimension(index) != dimension || scalarIndex < 0
                                || (shader.GetPropertyType(scalarIndex) != ShaderPropertyType.Float
                                    && shader.GetPropertyType(scalarIndex) != ShaderPropertyType.Range))
                                throw new NotSupportedException("The fullscreen zero-weight binding lost its prepared shader properties: " + name + ".");
                            zeroWeightBindings.Add((id, Shader.PropertyToID(scalar)));
                        }
                        else if (index >= 0 && shader.GetPropertyType(index) == ShaderPropertyType.Texture
                            && shader.GetPropertyTextureDimension(index) == dimension)
                        {
                            if (plan.IsImplicitTexture(name))
                            {
                                if (globals == null) globals = new List<(int, int?)>();
                                globals.Add((id, plan.HasImplicitTransform(name) ? (int?)Shader.PropertyToID(name + "_ST") : null));
                            }
                            else localTextures.Add((id, dimension));
                        }
                        else throw new NotSupportedException("The fullscreen route has no provider for " + name + ".");
                        break;
                }
            }
            materialTextures = localTextures.ToArray();
            externalTextures = externalIds.ToArray();
            implicitTextures = globals?.ToArray() ?? Array.Empty<(int, int?)>();
            zeroWeightTextures = zeroWeightBindings.ToArray();
            if (plan.FullscreenTexelSizeTextures.Count != 0)
            {
                texelSizes = new Dictionary<int, int>(plan.FullscreenTexelSizeTextures.Count);
                foreach (string name in plan.FullscreenTexelSizeTextures)
                    texelSizes.Add(Shader.PropertyToID(name), Shader.PropertyToID(name + "_TexelSize"));
            }
            blitSourceTransform = plan.UseBlitSourceTransform;
            int transformCount = plan.FullscreenTransformTextures.Count - (blitSourceTransform ? 1 : 0);
            textureTransforms = transformCount == 0 ? Array.Empty<(int, int)>() : new (int, int)[transformCount];
            int transformIndex = 0;
            foreach (string name in plan.FullscreenTransformTextures)
            {
                int id = Shader.PropertyToID(name);
                int index = shader.FindPropertyIndex(name);
                if (index < 0 || shader.GetPropertyType(index) != ShaderPropertyType.Texture
                    || shader.GetPropertyTextureDimension(index) != TextureDimension.Tex2D)
                    throw new NotSupportedException("The fullscreen texture transform lost its authored Texture2D property: " + name + ".");
                if (blitSourceTransform && name == "_MainTex") continue;
                textureTransforms[transformIndex++] = (id, Shader.PropertyToID(name + "_ST"));
            }
            SupportsStereo = plan.SupportsStereoFullscreen;
            monoBankCount = plan.FullscreenBuffers.Count;
            var layout = new Bank[monoBankCount + plan.StereoFullscreenBuffers.Count];
            int bankIndex = 0;
            bool hasCameraProjection = false;
            AddBanks(plan.FullscreenBuffers);
            if (SupportsStereo)
            {
                int image = shader.FindPropertyIndex(PreparedLegacyGraphicsPasses.StereoImage);
                if (image < 0 || shader.GetPropertyType(image) != ShaderPropertyType.Texture
                    || shader.GetPropertyTextureDimension(image) != TextureDimension.Tex2DArray)
                    throw new NotSupportedException("The private stereo pass lost its scene array binding.");
                AddBanks(plan.StereoFullscreenBuffers);
            }
            usesCameraProjection = hasCameraProjection;

            void AddBanks(IReadOnlyDictionary<string, RuntimeNativeBufferPlan> buffers)
            {
                foreach (var pair in buffers)
                {
                    var members = pair.Value.Members;
                    var fields = new Field[members.Count];
                    for (int index = 0; index < members.Count; index++)
                    {
                        var parameter = members[index].Parameter;
                        if ((parameter.ByteOffset & 15) != 0)
                            throw new NotSupportedException("A fullscreen camera field must start at a vector boundary.");
                        var value = Classify(parameter.Semantic);
                        hasCameraProjection |= value == Value.CameraProjection || value == Value.CameraInverseProjection;
                        fields[index] = new Field(parameter.ByteOffset / 16, value);
                    }
                    layout[bankIndex++] = new Bank {
                        Id = Shader.PropertyToID(pair.Key), WordCount = pair.Value.ByteSize / 16, Fields = fields };
                }
            }

            borrow = lease.BorrowLegacyGraphicsObjects(plan);
            banks = layout;
            try
            {
                foreach (var bank in banks)
                {
                    bank.Words = new NativeArray<Vector4>(bank.WordCount, Allocator.Persistent);
                    bank.Buffer = new GraphicsBuffer(GraphicsBuffer.Target.Constant, bank.WordCount, 16);
                }
                quad = new Mesh { name = "Prepared legacy fullscreen quad", hideFlags = HideFlags.HideAndDontSave };
                quad.vertices = new[] { new Vector3(-1, -1, 0), new Vector3(1, -1, 0), new Vector3(1, 1, 0), new Vector3(-1, 1, 0) };
                quad.uv = new[] { new Vector2(0, 1), new Vector2(1, 1), new Vector2(1, 0), new Vector2(0, 0) };
                quad.triangles = plan.FullscreenCull == CullMode.Front
                    ? new[] { 0, 2, 1, 0, 3, 2 } : new[] { 0, 1, 2, 0, 2, 3 };
                quad.UploadMeshData(true);
                if (usesAudio && allowSilentAudio)
                {
                    silentAudio = new Texture2D(128, 64, TextureFormat.RGBAFloat, false, true) {
                        name = "Silent AudioLink", hideFlags = HideFlags.HideAndDontSave,
                        filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                    silentAudio.SetPixelData(new Color[128 * 64], 0);
                    silentAudio.Apply(false, true);
                }
                if (zeroWeightTextures.Length != 0 || implicitTextures.Length != 0)
                {
                    // The two policies are mutually exclusive. An unbound sampler on this player
                    // reads sRGB 128/255. Texture2D.grayTexture uses 127/255, which changes dithering.
                    bool strict = zeroWeightTextures.Length != 0;
                    fallbackTexture = new Texture2D(1, 1, TextureFormat.RGBA32, false, strict) {
                        name = "Fullscreen fallback input", hideFlags = HideFlags.HideAndDontSave,
                        filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp };
                    fallbackTexture.SetPixel(0, 0, strict ? Color.clear : (Color)new Color32(128, 128, 128, 128));
                    fallbackTexture.Apply(false, true);
                }
                // Copying all properties onto the extended shader would replace its native texture
                // table with the shorter source table. Switch shaders after cloning the original.
                Material = new Material(source) { hideFlags = HideFlags.HideAndDontSave };
                Material.shader = shader;
                Material.renderQueue = source.rawRenderQueue;
                if (plan.RecoveredFloats.Count != 0)
                    foreach (var value in plan.RecoveredFloats) Material.SetFloat(value.Key, value.Value);
                Material.shaderKeywords = Array.Empty<string>();
                Material.enableInstancing = false;
            }
            catch
            {
                foreach (var bank in banks)
                {
                    bank.Buffer?.Dispose();
                    if (bank.Words.IsCreated) bank.Words.Dispose();
                }
                if (quad) Object.Destroy(quad);
                if (silentAudio) Object.Destroy(silentAudio);
                if (fallbackTexture) Object.Destroy(fallbackTexture);
                if (Material) Object.Destroy(Material);
                borrow.Dispose();
                throw;
            }
        }

        /// <summary>Records one eye draw from distinct resolved 2D textures. The consumer owns scheduling and copy-back.</summary>
        /// <remarks>Supply full-sized top-left color/depth views matching the current camera and eye. The destination
        /// has no depth attachment. The pass reads the provided depth through its texture binding.
        /// Inside URP's active XR scope, surround mono draws with the current XR pass's StopSinglePass and StartSinglePass commands.</remarks>
        public bool TryRecord(CommandBuffer command, UniversalCameraData camera, int eye, bool projectionFlipped,
            RenderTexture color, Texture depth, RenderTexture destination)
            => TryRecord(command, camera, eye, projectionFlipped, color, depth, destination, null);

        /// <summary>Records one eye with caller-owned producers for the prepared external texture bindings.</summary>
        /// <remarks>The resolver takes a shader property ID and eye index. Return a live resolved 2D view or null.
        /// A missing or invalid external texture skips the draw. Keep producer textures alive through GPU completion.
        /// Inside URP's active XR scope, surround mono draws with the current XR pass's StopSinglePass and StartSinglePass commands.</remarks>
        public bool TryRecord(CommandBuffer command, UniversalCameraData camera, int eye, bool projectionFlipped,
            RenderTexture color, Texture depth, RenderTexture destination, Func<int, int, Texture> resolveTexture)
        {
            if (closing) throw new ObjectDisposedException(nameof(PreparedLegacyFullscreenDraw));
            if (!color || !destination || color.width != destination.width || color.height != destination.height) return false;
            return Record(command, camera, eye, projectionFlipped, color, depth, destination, resolveTexture, color.width, color.height);
        }

        /// <summary>Records one eye draw between distinct resolved 2D targets that may have different sizes.</summary>
        /// <remarks>Camera dimensions describe the unscaled per-eye camera target and its depth input.
        /// The source supplies texture dimensions and the destination supplies the draw viewport.
        /// Initialize the destination if the pass reads it through blending or preserves some of its pixels.</remarks>
        public bool TryRecordResampled(CommandBuffer command, UniversalCameraData camera, int eye, bool projectionFlipped,
            RenderTexture color, Texture depth, RenderTexture destination, Func<int, int, Texture> resolveTexture,
            int cameraWidth, int cameraHeight)
            => Record(command, camera, eye, projectionFlipped, color, depth, destination, resolveTexture, cameraWidth, cameraHeight);

        /// <summary>Records one eye with a caller-owned scratch depth attachment for a depth-writing pass.</summary>
        /// <remarks>The attachment must be distinct, single-sample, depth-only and the size of the color destination.
        /// The draw clears it to far depth and discards its contents. Sampled camera depth remains a separate input.</remarks>
        public bool TryRecordResampled(CommandBuffer command, UniversalCameraData camera, int eye, bool projectionFlipped,
            RenderTexture color, Texture depth, RenderTexture destination, Func<int, int, Texture> resolveTexture,
            int cameraWidth, int cameraHeight, RenderTexture privateDepthAttachment)
            => Record(command, camera, eye, projectionFlipped, color, depth, destination, resolveTexture, cameraWidth, cameraHeight, privateDepthAttachment);

        /// <summary>Checks whether both physical views cover the two corresponding array layers.</summary>
        public static bool CanRecordStereo(UniversalCameraData camera, int width, int height)
        {
            if (camera == null || !camera.xr.enabled || camera.xr.viewCount != 2 || !camera.xr.singlePassEnabled
                || camera.xr.supportsFoveatedRendering || camera.xr.GetTextureArraySlice(0) != 0
                || camera.xr.GetTextureArraySlice(1) != 1 || width <= 0 || height <= 0) return false;
            var viewport = new Rect(0, 0, width, height);
            return camera.xr.GetViewport(0) == viewport && camera.xr.GetViewport(1) == viewport;
        }

        /// <summary>Records the original array variant in an active URP single-pass instanced scope.</summary>
        /// <remarks>Supply distinct, resolved, equally sized two-layer arrays with the scene in the color input.
        /// Initialize the destination to preserve blending and masked pixels. No XR or camera state is replaced.</remarks>
        public bool TryRecordStereo(CommandBuffer command, UniversalCameraData camera, RenderTexture color, RenderTexture destination)
        {
            if (closing) throw new ObjectDisposedException(nameof(PreparedLegacyFullscreenDraw));
            if (!SupportsStereo || !color || !destination || color.width != destination.width || color.height != destination.height
                || color.volumeDepth != 2 || destination.volumeDepth != 2 || color.useDynamicScale || destination.useDynamicScale
                || !CanRecordStereo(camera, color.width, color.height)) return false;
            return Record(command, camera, 0, false, color, null, destination, null, color.width, color.height, stereo: true);
        }

        private bool MatchesSourceSelection()
        {
            if (!selectorSource || !selectorShader || selectorSource.shader != selectorShader) return false;
            foreach (var selector in selectors)
            {
                // An enabled global overrides the local state of an overridable keyword.
                bool enabled = selectorSource.IsKeywordEnabled(in selector.Local)
                    || selector.GlobalName != null && Shader.IsKeywordEnabled(selector.GlobalName);
                if (enabled != selector.Enabled) return false;
            }
            return true;
        }

        private bool Record(CommandBuffer command, UniversalCameraData camera, int eye, bool projectionFlipped,
            RenderTexture color, Texture depth, RenderTexture destination, Func<int, int, Texture> resolveTexture,
            int cameraWidth, int cameraHeight, RenderTexture privateDepthAttachment = null, bool stereo = false)
        {
            if (closing) throw new ObjectDisposedException(nameof(PreparedLegacyFullscreenDraw));
            if (selectors.Length != 0 && !MatchesSourceSelection()) return false;
            var dimension = stereo ? TextureDimension.Tex2DArray : TextureDimension.Tex2D;
            if (!color || !destination || color == destination || destination.depthStencilFormat != GraphicsFormat.None
                || color.dimension != dimension || destination.dimension != dimension || color.antiAliasing != 1 || destination.antiAliasing != 1
                || cameraWidth <= 0 || cameraHeight <= 0
                || usesDepth && (!depth || depth.dimension != TextureDimension.Tex2D
                    || depth.width != cameraWidth || depth.height != cameraHeight || depth == destination))
                return false;

            if (RequiresPrivateDepthAttachment && (!privateDepthAttachment || !privateDepthAttachment.IsCreated()
                || privateDepthAttachment == depth || privateDepthAttachment.dimension != TextureDimension.Tex2D
                || privateDepthAttachment.antiAliasing != 1 || privateDepthAttachment.graphicsFormat != GraphicsFormat.None
                || !GraphicsFormatUtility.IsDepthFormat(privateDepthAttachment.depthStencilFormat)
                || privateDepthAttachment.width != destination.width || privateDepthAttachment.height != destination.height))
                return false;

            Texture audio = null;
            if (usesAudio)
            {
                audio = Shader.GetGlobalTexture(AudioId);
                LastDrawUsedAudioProducer = audio && audio.dimension == TextureDimension.Tex2D
                    && audio.width >= 128 && audio.height >= 64 && GraphicsFormatUtility.IsFloatFormat(audio.graphicsFormat)
                    && (!(audio is RenderTexture render) || render.IsCreated() && render.antiAliasing == 1);
                if (!LastDrawUsedAudioProducer) audio = silentAudio;
                if (!audio) return false;
            }
            Matrix4x4 view = default, inverseView = default, cameraProjection = default, viewProjection, objectToWorld;
            if (stereo)
            {
                // The quad is already in clip XY. Both original VP slots map its Z to the middle of the clip volume.
                objectToWorld = Matrix4x4.identity;
                viewProjection = Matrix4x4.identity;
                viewProjection.m23 = 0.5f;
            }
            else
            {
                view = camera.GetViewMatrix(eye);
                inverseView = view.inverse;
                // The legacy camera projection is in Unity's camera convention. The
                // GPU projection below is used only for the draw's clip transforms.
                cameraProjection = usesCameraProjection ? camera.GetProjectionMatrix(eye) : default;
                viewProjection = PinnedUrpContract.Projection(camera, projectionFlipped, eye) * view;
                var inverseProjection = viewProjection.inverse;
                var center = inverseProjection.GetColumn(3) + inverseProjection.GetColumn(2) * 0.5f;
                if (center.w == 0 || float.IsNaN(center.w) || float.IsInfinity(center.w)) return false;
                objectToWorld = inverseProjection;
                objectToWorld.SetColumn(3, center);
                for (int index = 0; index < 4; index++)
                    objectToWorld.SetColumn(index, objectToWorld.GetColumn(index) / center.w);
            }

            float time = Time.time, near = camera.camera.nearClipPlane, far = camera.camera.farClipPlane;
            if (!(near > 0 && far > near && far < float.PositiveInfinity)) return false;
            if ((zeroWeightTextures.Length != 0 || implicitTextures.Length != 0)
                && (!Material || Material.shader != privateShader || !IsSampleableTexture(fallbackTexture, destination))) return false;
            if (zeroWeightTextures.Length != 0)
            {
                foreach (var binding in zeroWeightTextures)
                    if (new ScalarWord { Float = Material.GetFloat(binding.Scalar) }.Integer != 0) return false;
                foreach (var binding in zeroWeightTextures)
                {
                    properties.SetTexture(binding.Texture, fallbackTexture);
                    // Snapshot the value checked above for the queued draw, even if the
                    // consumer writes the Material again before GPU execution.
                    properties.SetFloat(binding.Scalar, 0);
                }
            }
            foreach (var binding in materialTextures)
            {
                var texture = Material.GetTexture(binding.Id);
                if (!texture && binding.Dimension == TextureDimension.Tex2D) continue;
                if (!IsSampleableTexture(texture, destination, binding.Dimension)
                    || RequiresPrivateDepthAttachment && texture == privateDepthAttachment)
                {
                    properties.Clear();
                    return false;
                }
                SetTexelSize(binding.Id, texture);
            }
            bool usedDefault = false;
            foreach (var binding in implicitTextures)
            {
                int id = binding.Id;
                Texture texture = Material.GetTexture(id);
                if (!texture) texture = Shader.GetGlobalTexture(id);
                if (!texture)
                {
                    usedDefault = true;
                    properties.SetTexture(id, fallbackTexture);
                    // An unbound sampler does not publish the dimensions or tiling of our private pixel.
                    if (texelSizes != null && texelSizes.TryGetValue(id, out int size))
                        properties.SetVector(size, Shader.GetGlobalVector(size));
                    if (binding.Transform is int transform)
                        properties.SetVector(transform, Shader.GetGlobalVector(transform));
                    continue;
                }
                if (!IsSampleableTexture(texture, destination) || RequiresPrivateDepthAttachment && texture == privateDepthAttachment)
                {
                    properties.Clear();
                    return false;
                }
                properties.SetTexture(id, texture);
                SetTexelSize(id, texture);
            }
            foreach (int id in externalTextures)
            {
                var texture = resolveTexture?.Invoke(id, eye);
                if (!IsSampleableTexture(texture, destination) || RequiresPrivateDepthAttachment && texture == privateDepthAttachment)
                {
                    properties.Clear();
                    return false;
                }
                properties.SetTexture(id, texture);
                SetTexelSize(id, texture);
            }
            // A full-source Unity Blit supplies its own UV rectangle. DrawMesh uses the material tiling instead.
            if (blitSourceTransform) properties.SetVector(SceneTransformId, new Vector4(1, 1, 0, 0));
            foreach (var transform in textureTransforms)
            {
                var scale = Material.GetTextureScale(transform.Texture);
                var offset = Material.GetTextureOffset(transform.Texture);
                if (!Finite(scale.x) || !Finite(scale.y) || !Finite(offset.x) || !Finite(offset.y))
                {
                    properties.Clear();
                    return false;
                }
                properties.SetVector(transform.Transform, new Vector4(scale.x, scale.y, offset.x, offset.y));
            }
            float deltaTime = Time.deltaTime, smoothDeltaTime = Time.smoothDeltaTime;
            var cameraPosition = inverseView.GetColumn(3);
            cameraPosition.w = 0;
            float z = 1 - far / near, w = far / near;
            if (SystemInfo.usesReversedZBuffer) { z = -z; w = 1; }
            int first = stereo ? monoBankCount : 0, end = stereo ? banks.Length : monoBankCount;
            for (int i = first; i < end; i++)
            {
                var bank = banks[i];
                foreach (var field in bank.Fields)
                {
                    int word = field.Word;
                    switch (field.Value)
                    {
                        case Value.View: WriteMatrix(bank.Words, word, view); break;
                        case Value.StereoViewProjection:
                            WriteMatrix(bank.Words, word, viewProjection);
                            WriteMatrix(bank.Words, word + 4, viewProjection);
                            break;
                        case Value.ViewProjection: WriteMatrix(bank.Words, word, viewProjection); break;
                        case Value.ObjectToWorld: WriteMatrix(bank.Words, word, objectToWorld); break;
                        case Value.CameraProjection: WriteMatrix(bank.Words, word, cameraProjection); break;
                        case Value.CameraInverseProjection: WriteMatrix(bank.Words, word, cameraProjection.inverse); break;
                        case Value.CameraToWorld:
                            var cameraToWorld = inverseView;
                            cameraToWorld.SetColumn(2, -cameraToWorld.GetColumn(2));
                            WriteMatrix(bank.Words, word, cameraToWorld);
                            break;
                        case Value.StereoEyeIndex:
                            var eyeWord = bank.Words[word];
                            eyeWord.x = new ScalarWord { Integer = eye }.Float;
                            bank.Words[word] = eyeWord;
                            break;
                        case Value.Time: bank.Words[word] = new Vector4(time / 20, time, time * 2, time * 3); break;
                        case Value.SinTime: bank.Words[word] = new Vector4(Mathf.Sin(time / 8), Mathf.Sin(time / 4), Mathf.Sin(time / 2), Mathf.Sin(time)); break;
                        case Value.CosTime: bank.Words[word] = new Vector4(Mathf.Cos(time / 8), Mathf.Cos(time / 4), Mathf.Cos(time / 2), Mathf.Cos(time)); break;
                        case Value.DeltaTime: bank.Words[word] = new Vector4(deltaTime, deltaTime > 0 ? 1 / deltaTime : 0,
                            smoothDeltaTime, smoothDeltaTime > 0 ? 1 / smoothDeltaTime : 0); break;
                        case Value.CameraPosition: bank.Words[word] = cameraPosition; break;
                        case Value.Projection: bank.Words[word] = new Vector4(-1, near, far, 1 / far); break;
                        case Value.Screen: bank.Words[word] = new Vector4(cameraWidth, cameraHeight, 1 + 1f / cameraWidth, 1 + 1f / cameraHeight); break;
                        case Value.Depth: bank.Words[word] = new Vector4(z, w, z / far, w / far); break;
                        case Value.Ortho:
                            float extent = camera.camera.orthographicSize;
                            bank.Words[word] = new Vector4(extent * camera.camera.aspect, extent, 0, camera.camera.orthographic ? 1 : 0);
                            break;
                    }
                }
                command.SetBufferData(bank.Buffer, bank.Words);
                command.SetGlobalConstantBuffer(bank.Buffer, bank.Id, 0, bank.WordCount * 16);
            }
            properties.SetTexture(stereo ? StereoImageId : SceneColorId, color);
            SetTexelSize(SceneColorId, color);
            if (usesDepth)
            {
                properties.SetTexture(SceneDepthId, depth);
                SetTexelSize(SceneDepthId, depth);
            }
            if (usesAudio)
            {
                properties.SetTexture(AudioId, audio);
                SetTexelSize(AudioId, audio);
            }
            if (RequiresPrivateDepthAttachment)
            {
                command.SetRenderTarget(destination, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store,
                    privateDepthAttachment, RenderBufferLoadAction.DontCare, RenderBufferStoreAction.DontCare);
                command.ClearRenderTarget(true, false, Color.clear);
            }
            else if (stereo) command.SetRenderTarget(destination, 0, CubemapFace.Unknown, -1);
            else command.SetRenderTarget(destination, RenderBufferLoadAction.Load, RenderBufferStoreAction.Store);
            command.SetViewport(new Rect(0, 0, destination.width, destination.height));
            command.DrawMesh(quad, Matrix4x4.identity, Material, 0, stereo ? 1 : 0, properties);
            for (int i = first; i < end; i++)
                command.SetGlobalConstantBuffer((GraphicsBuffer)null, banks[i].Id, 0, 0);
            properties.Clear();
            lastFence = command.CreateGraphicsFence(GraphicsFenceType.CPUSynchronisation, SynchronisationStageFlags.AllGPUOperations);
            LastDrawUsedDefaultTexture = usedDefault;
            submitted = true;
            submissionCount += stereo ? 2 : 1;
            return true;
        }

        private static bool IsSampleableTexture(Texture texture, RenderTexture destination,
            TextureDimension dimension = TextureDimension.Tex2D)
            => texture && texture != destination && texture.dimension == dimension
                && (!(texture is RenderTexture target) || target.IsCreated() && target.antiAliasing == 1);

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private void SetTexelSize(int id, Texture texture)
        {
            if (texelSizes == null || !texelSizes.TryGetValue(id, out int property)) return;
            int width = texture.width, height = texture.height;
            properties.SetVector(property, new Vector4(1f / width, 1f / height, width, height));
        }

        private static Value Classify(string semantic)
        {
            switch (semantic)
            {
                case "_Time": return Value.Time;
                case "_SinTime": return Value.SinTime;
                case "_CosTime": return Value.CosTime;
                case "unity_DeltaTime": return Value.DeltaTime;
                case "_WorldSpaceCameraPos": return Value.CameraPosition;
                case "_ProjectionParams": return Value.Projection;
                case "_ScreenParams": return Value.Screen;
                case "_ZBufferParams": return Value.Depth;
                case "unity_OrthoParams": return Value.Ortho;
                case "unity_MatrixV": return Value.View;
                case "unity_StereoMatrixVP": return Value.StereoViewProjection;
                case "unity_MatrixVP": return Value.ViewProjection;
                case "unity_ObjectToWorld": return Value.ObjectToWorld;
                case "unity_CameraProjection": return Value.CameraProjection;
                case "unity_CameraInvProjection": return Value.CameraInverseProjection;
                case "unity_CameraToWorld": return Value.CameraToWorld;
                case "unity_StereoEyeIndex": return Value.StereoEyeIndex;
                default: throw new NotSupportedException("The fullscreen route has no producer for " + semantic + ".");
            }
        }

        private static void WriteMatrix(NativeArray<Vector4> words, int offset, Matrix4x4 value)
        {
            for (int column = 0; column < 4; column++) words[offset + column] = value.GetColumn(column);
        }

        /// <summary>Stops recording. Continue calling <see cref="TryRelease"/> after render submission.</summary>
        public void Dispose() => closing = true;

        /// <summary>Destroys owned resources after the last draw passes its GPU fence and releases the content borrow.</summary>
        public bool TryRelease()
        {
            if (released) return true;
            if (!closing) return false;
            if (!destroying)
            {
                if (submitted && !lastFence.passed) return false;
                foreach (var bank in banks)
                {
                    bank.Buffer.Dispose();
                    bank.Words.Dispose();
                }
                Object.Destroy(Material);
                Object.Destroy(quad);
                if (silentAudio) Object.Destroy(silentAudio);
                if (fallbackTexture) Object.Destroy(fallbackTexture);
                destroying = true;
            }
            if (Material || quad || silentAudio || fallbackTexture) return false;
            borrow.Dispose();
            released = true;
            return true;
        }
    }
}
