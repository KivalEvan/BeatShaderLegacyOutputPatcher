using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace ShaderConversion.Unity
{
    internal enum PreparedParticleColorRole { TrailOnly, BodyOnly }

    // This excludes only one actual non-drawing body occurrence, never a Material or Shader family.
    internal sealed class PreparedNonDrawingParticleBody
    {
        internal readonly GameObject Root;
        internal readonly ParticleSystemRenderer Renderer;
        internal readonly ParticleSystem System;
        internal readonly Material[] OriginalSlots;
        private readonly Material body;
        private readonly Shader bodyShader;
        private readonly List<Material> current = new List<Material>();
        internal PreparedNonDrawingParticleBody(GameObject root, ParticleSystemRenderer renderer, bool requireScene)
        {
            Root = root; Renderer = renderer;
            if (!root || !renderer || root.scene.IsValid() != requireScene
                || renderer.gameObject != root && !renderer.transform.IsChildOf(root.transform))
                throw new NotSupportedException("A non-drawing particle body needs its actual complete owned root occurrence.");
            System = renderer.GetComponent<ParticleSystem>(); OriginalSlots = renderer.sharedMaterials;
            if (!HasTrailOnlyRole(renderer, System, OriginalSlots))
                throw new NotSupportedException("Native particle admission needs one actual ParticleSystemRenderer with complete body0/trail1 slots.");
            body = OriginalSlots[0]; bodyShader = body ? body.shader : null;
            Validate(OriginalSlots);
        }
        internal static bool HasTrailOnlyRole(ParticleSystemRenderer renderer, ParticleSystem system, IReadOnlyList<Material> slots)
            => renderer && system && renderer.GetType() == typeof(ParticleSystemRenderer)
                && renderer.renderMode == ParticleSystemRenderMode.None && system.trails.enabled
                && slots.Count == 2 && slots[1];

        internal void Validate(IReadOnlyList<Material> expected)
        {
            if (!Root || !Renderer || !System || Renderer.renderMode != ParticleSystemRenderMode.None || !System.trails.enabled
                || Renderer.gameObject != Root && !Renderer.transform.IsChildOf(Root.transform))
                throw new NotSupportedException("Particle body0 participates or left its owned root; retire before drawing the changed renderer.");
            Renderer.GetSharedMaterials(current);
            if (current.Count != 2 || expected.Count != 2 || !ReferenceEquals(current[0], body)
                || !ReferenceEquals(current[1], expected[1]) || !ReferenceEquals(body, null) && (!body || body.shader != bodyShader)
                || !ReferenceEquals(bodyShader, null) && !bodyShader)
                throw new NotSupportedException("Particle publication lost its unchanged current body0 Material/Shader getter or exact trail1 owner.");
        }
        internal bool Matches(Renderer renderer, int slot) => ReferenceEquals(renderer, Renderer) && slot == 0;
    }

    internal sealed class PreparedDrawingParticleBody
    {
        internal readonly GameObject Root;
        internal readonly ParticleSystemRenderer Renderer;
        internal readonly ParticleSystem System;
        internal readonly Material[] OriginalSlots;
        private readonly Material body, dormantTrail;
        private readonly Shader bodyShader, dormantTrailShader;
        private readonly ParticleSystemRenderMode originalMode;
        private readonly List<Material> current = new List<Material>();
        internal PreparedDrawingParticleBody(GameObject root, ParticleSystemRenderer renderer, bool requireScene)
            : this(root, renderer, requireScene, null, null) { }
        internal PreparedDrawingParticleBody(GameObject root, ParticleSystemRenderer renderer, bool requireScene,
            Material[] originalSlots, IReadOnlyList<Material> expected)
            : this(root, renderer, requireScene, originalSlots, expected, false) { }
        internal PreparedDrawingParticleBody(GameObject root, ParticleSystemRenderer renderer, bool requireScene,
            Material[] originalSlots, IReadOnlyList<Material> expected, bool allowOrdinaryModes, bool allowCameraBillboardModes = false)
        {
            Root = root; Renderer = renderer;
            if (!root || !renderer || root.scene.IsValid() != requireScene
                || renderer.gameObject != root && !renderer.transform.IsChildOf(root.transform))
                throw new NotSupportedException("A drawing particle body needs its actual complete owned root occurrence.");
            System = renderer.GetComponent<ParticleSystem>(); originalMode = renderer.renderMode;
            OriginalSlots = originalSlots == null ? renderer.sharedMaterials : (Material[])originalSlots.Clone();
            bool bodyMode = allowCameraBillboardModes ? PreviewNativeParticleProfiles.IsCameraBodyBillboardMode(originalMode)
                : allowOrdinaryModes ? PreviewNativeParticleProfiles.IsOrdinaryBodyMode(originalMode)
                : originalMode == ParticleSystemRenderMode.Billboard;
            if (!System || renderer.GetType() != typeof(ParticleSystemRenderer) || OriginalSlots.Length < 1 || OriginalSlots.Length > 2
                || !OriginalSlots[0] || !bodyMode
                || OriginalSlots.Length == 2 && !(allowOrdinaryModes || allowCameraBillboardModes
                    ? PreviewNativeParticleProfiles.HasDormantOrdinaryBodyTrail(renderer, System, OriginalSlots, allowCameraBillboardModes)
                    : PreviewNativeParticleProfiles.HasDormantBillboardTrail(renderer, System, OriginalSlots)))
                throw new NotSupportedException(allowCameraBillboardModes
                    ? "Prepared particle ownership needs an unchanged camera billboard body0 and at most one preserved disabled trail1 input."
                    : allowOrdinaryModes
                    ? "Native body-only admission needs an unchanged Billboard/Stretch/Mesh body0 and at most one preserved disabled trail1 input."
                    : "Native body-only admission needs body0 and at most one preserved disabled Billboard trail1 input.");
            body = OriginalSlots[0]; bodyShader = body.shader;
            dormantTrail = OriginalSlots.Length == 2 ? OriginalSlots[1] : null;
            dormantTrailShader = dormantTrail ? dormantTrail.shader : null;
            Validate(expected ?? OriginalSlots);
        }
        internal bool IsDormantSlot(Renderer renderer, int slot)
            => ReferenceEquals(renderer, Renderer) && slot == 1 && OriginalSlots.Length == 2;
        internal void Validate(IReadOnlyList<Material> expected) => Validate(expected, permitNativeOmission: true);
        internal void Validate(IReadOnlyList<Material> expected, bool permitNativeOmission)
        {
            if (!Renderer) throw new NotSupportedException("Particle body0 or its retained dormant trail input changed; retire before selecting the new role.");
            Renderer.GetSharedMaterials(current);
            if (!permitNativeOmission && current.Count != expected.Count)
                throw new NotSupportedException("A retained source/projection particle body must preserve its complete original Material array.");
            Validate(expected, current);
        }
        internal void Validate(IReadOnlyList<Material> expected, IReadOnlyList<Material> actual)
        {
            ValidateRole();
            bool omittedDormantTrail = OriginalSlots.Length == 2 && actual.Count == 1;
            if (expected.Count != OriginalSlots.Length || actual.Count < 1 || actual.Count != expected.Count && !omittedDormantTrail
                || !PreviewNativeParticleProfiles.MatchesMaterialSlot(actual[0], expected[0])
                || !PreviewNativeParticleProfiles.MatchesMaterialSlot(Renderer.sharedMaterial, expected[0])
                || expected.Count == 2 && (!ReferenceEquals(expected[1], dormantTrail)
                    || actual.Count == 2 && !ReferenceEquals(actual[1], expected[1])))
                throw new NotSupportedException("Particle body0 publication lost its exact active slot or preserved dormant trail identity.");
            // Never read the instancing trailMaterial getter while trails are disabled.
        }
        internal void ValidateRole()
        {
            if (!Root || !Renderer || !System || Renderer.renderMode != originalMode || System.trails.enabled
                || Renderer.gameObject != Root && !Renderer.transform.IsChildOf(Root.transform))
                throw new NotSupportedException("Particle body0 or its retained dormant trail input changed; retire before selecting the new role.");
            ValidateBorrowedInputs();
        }
        internal void ValidateBorrowedInputs()
        {
            if (!body || !bodyShader || body.shader != bodyShader
                || !ReferenceEquals(dormantTrail, null) && (!dormantTrail || dormantTrail.shader != dormantTrailShader)
                || !ReferenceEquals(dormantTrailShader, null) && !dormantTrailShader)
                throw new NotSupportedException("Particle body0 or its retained dormant trail input changed; retire before selecting the new role.");
        }
        internal bool MatchesPublication(Material[] actual, Material[] expected)
        {
            try { Validate(expected, actual); return true; }
            catch (NotSupportedException) { return false; }
        }
    }

    internal sealed class PreparedDrawingParticleBodyAndTrail
    {
        internal readonly GameObject Root;
        internal readonly ParticleSystemRenderer Renderer;
        internal readonly ParticleSystem System;
        internal readonly Material[] OriginalSlots;
        private readonly Shader[] shaders;
        private readonly List<Material> current = new List<Material>();

        internal PreparedDrawingParticleBodyAndTrail(GameObject root, ParticleSystemRenderer renderer, bool requireScene)
        {
            Root = root; Renderer = renderer;
            if (!root || !renderer || root.scene.IsValid() != requireScene
                || renderer.gameObject != root && !renderer.transform.IsChildOf(root.transform))
                throw new NotSupportedException("A drawing particle pair needs its actual complete owned root occurrence.");
            System = renderer.GetComponent<ParticleSystem>(); OriginalSlots = renderer.sharedMaterials;
            if (!System || renderer.GetType() != typeof(ParticleSystemRenderer) || OriginalSlots.Length != 2
                || !OriginalSlots[0] || !OriginalSlots[1])
                throw new NotSupportedException("A drawing particle pair needs exactly two actual body0/trail1 Materials.");
            shaders = new[] { OriginalSlots[0].shader, OriginalSlots[1].shader };
            Validate(OriginalSlots);
        }
        internal void Validate(IReadOnlyList<Material> expected)
        {
            if (!Root || !Renderer || !System || Renderer.renderMode != ParticleSystemRenderMode.Billboard || !System.trails.enabled
                || Renderer.gameObject != Root && !Renderer.transform.IsChildOf(Root.transform))
                throw new NotSupportedException("The drawing particle pair changed its exact Billboard/enabled-trail role or owned root.");
            Renderer.GetSharedMaterials(current);
            if (!MatchesPublication(current, expected))
                throw new NotSupportedException("The drawing particle pair lost its complete exact body0/trail1 publication.");
            for (int slot = 0; slot < OriginalSlots.Length; slot++)
                if (!OriginalSlots[slot] || !shaders[slot] || OriginalSlots[slot].shader != shaders[slot])
                    throw new NotSupportedException("The drawing particle pair lost an original Material or Shader identity.");
        }
        internal bool MatchesPublication(IReadOnlyList<Material> actual, IReadOnlyList<Material> expected)
            => actual.Count == 2 && expected.Count == 2
                && ReferenceEquals(actual[0], expected[0]) && ReferenceEquals(actual[1], expected[1]);
    }

    internal sealed class PreparedParticleColorSlot
    {
        internal readonly PreparedParticleTrailInputs Inputs;
        internal readonly ParticleTrailMaterialAssociation CopyAssociation;
        internal readonly NativeAuthoredCameraMaterialAssociation NativeCopyAssociation;
        internal int Slot => Inputs.Role == PreparedParticleColorRole.TrailOnly ? 1 : 0;
        internal PreparedParticleColorSlot(PreparedParticleTrailInputs inputs, ParticleTrailMaterialAssociation association,
            NativeAuthoredCameraMaterialAssociation nativeCopy)
        { Inputs = inputs; CopyAssociation = association; NativeCopyAssociation = nativeCopy; }
        internal void Validate()
        { Inputs.ValidateLive(); CopyAssociation?.Validate(); NativeCopyAssociation?.Validate(); }
    }

    // One renderer claim owns all active native roles and publishes its complete array once.
    internal sealed class PreparedParticleTrailPlan
    {
        internal readonly PreparedNonDrawingParticleBody Body;
        internal readonly PreparedDrawingParticleBody DrawingBody;
        internal readonly PreparedDrawingParticleBodyAndTrail DrawingPair;
        internal readonly PreparedParticleColorSlot[] Slots;
        internal readonly PreparedParticleColorSlot[] Materials;
        internal readonly int[] MaterialIndices;
        internal readonly RuntimeBufferPlan[] Plans;
        internal ParticleSystemRenderer Renderer => Body?.Renderer ?? DrawingBody?.Renderer ?? DrawingPair.Renderer;
        internal ParticleSystem System => Body?.System ?? DrawingBody?.System ?? DrawingPair.System;
        internal Material[] OriginalSlots => Body?.OriginalSlots ?? DrawingBody?.OriginalSlots ?? DrawingPair.OriginalSlots;
        internal bool HasBody => DrawingBody != null || DrawingPair != null;
        internal bool HasTrail => Body != null || DrawingPair != null;

        internal PreparedParticleTrailPlan(PreparedNonDrawingParticleBody body, PreparedParticleColorSlot slot)
            : this(body, null, null, new[] { slot }) { }
        internal PreparedParticleTrailPlan(PreparedDrawingParticleBody body, PreparedParticleColorSlot slot)
            : this(null, body, null, new[] { slot })
        { PreviewMonoShaderRegistration.ValidateRetainedStockParticleBody(Renderer, System, OriginalSlots, slot.Inputs.Contract); }
        internal PreparedParticleTrailPlan(PreparedDrawingParticleBodyAndTrail pair,
            PreparedParticleColorSlot body, PreparedParticleColorSlot trail)
            : this(null, null, pair, new[] { body, trail })
        { PreviewMonoShaderRegistration.ValidateRetainedStockParticleBodyAndTrail(Renderer, System, OriginalSlots,
            body.Inputs.Contract, trail.Inputs.Contract); }
        private PreparedParticleTrailPlan(PreparedNonDrawingParticleBody body, PreparedDrawingParticleBody drawingBody,
            PreparedDrawingParticleBodyAndTrail drawingPair, PreparedParticleColorSlot[] slots)
        {
            Body = body; DrawingBody = drawingBody; DrawingPair = drawingPair; Slots = slots;
            var materials = new List<PreparedParticleColorSlot>();
            MaterialIndices = Enumerable.Repeat(-1, OriginalSlots.Length).ToArray();
            foreach (var slot in slots)
            {
                int index = materials.FindIndex(material => ReferenceEquals(material.Inputs.Use.Source, slot.Inputs.Use.Source));
                if (index < 0) { index = materials.Count; materials.Add(slot); }
                else
                {
                    var existing = materials[index];
                    existing.Inputs.RequireSamePrivateRecipe(slot.Inputs);
                    if (!ReferenceEquals(existing.CopyAssociation, slot.CopyAssociation)
                        || !ReferenceEquals(existing.NativeCopyAssociation, slot.NativeCopyAssociation))
                        throw new NotSupportedException("Aliased particle slots need one exact source-copy association and compatible private recipe.");
                }
                MaterialIndices[slot.Slot] = index;
            }
            Materials = materials.ToArray(); Plans = slots.SelectMany(slot => slot.Inputs.Plans).ToArray();
            ValidateOriginal();
        }
        internal void ValidatePublication(IReadOnlyList<Material> expected)
        {
            if (Body != null) Body.Validate(expected);
            else if (DrawingBody != null) DrawingBody.Validate(expected);
            else DrawingPair.Validate(expected);
        }
        internal bool MatchesPublication(Material[] current, Material[] expected)
            => DrawingBody != null ? DrawingBody.MatchesPublication(current, expected)
                : DrawingPair != null ? DrawingPair.MatchesPublication(current, expected)
                : PreviewNativeParticleProfiles.MatchesMaterialSlots(current, expected, trailsEnabled: true);
        internal void ValidateOriginal()
        {
            ValidatePublication(OriginalSlots);
            foreach (var slot in Slots)
            {
                if (!ReferenceEquals(OriginalSlots[slot.Slot], slot.Inputs.Use.Source)
                    || slot.Inputs.Role == PreparedParticleColorRole.BodyOnly && !HasBody
                    || slot.Inputs.Role == PreparedParticleColorRole.TrailOnly && !HasTrail)
                    throw new NotSupportedException("A retained particle slot lost its exact active role and source Material authority.");
                slot.Validate();
            }
        }
    }

    public sealed partial class PreparedCurrentUrpForwardBundle
    {
        // Source-only evidence follows the exact prepared archive across native loads.
        private Dictionary<(ShaderConversionReport Report, string ShaderHash), PreviewMonoShaderContract.PreparedParticleShaderEvidence> particleShaderEvidence;

        internal PreviewMonoShaderContract.PreparedParticleShaderEvidence GetParticleShaderEvidence(ShaderConversionReport report, string shaderHash)
        {
            var key = (report, shaderHash);
            if (particleShaderEvidence != null && particleShaderEvidence.TryGetValue(key, out var prior)) return prior;
            var evidence = new PreviewMonoShaderContract.PreparedParticleShaderEvidence(NativeArchive, report, shaderHash);
            using (PreparedStorageGrowth.Begin(this))
            {
                if (particleShaderEvidence == null)
                    particleShaderEvidence = new Dictionary<(ShaderConversionReport, string), PreviewMonoShaderContract.PreparedParticleShaderEvidence>();
                particleShaderEvidence.Add(key, evidence);
            }
            return evidence;
        }
    }

    public sealed partial class LoadedCurrentUrpForwardBundle
    {
        internal PreparedParticleTrailPlan CreateParticleTrailPlan(PreparedNonDrawingParticleBody body)
        {
            CheckOwnerThread(); body.Validate(body.OriginalSlots);
            var inputs = CreateParticleColorInputs(body.OriginalSlots[1], PreparedParticleColorRole.TrailOnly, out var copy, out var nativeCopy, trailOnly: true);
            return new PreparedParticleTrailPlan(body, new PreparedParticleColorSlot(inputs, copy, nativeCopy));
        }
        internal PreparedParticleTrailPlan CreateParticleBodyPlan(PreparedDrawingParticleBody body)
        {
            CheckOwnerThread(); body.Validate(body.OriginalSlots);
            var inputs = CreateParticleColorInputs(body.OriginalSlots[0], PreparedParticleColorRole.BodyOnly, out var copy, out var nativeCopy);
            return new PreparedParticleTrailPlan(body, new PreparedParticleColorSlot(inputs, copy, nativeCopy));
        }
        internal PreparedParticleTrailPlan CreateParticleBodyAndTrailPlan(PreparedDrawingParticleBodyAndTrail pair)
        {
            CheckOwnerThread(); pair.Validate(pair.OriginalSlots);
            var body = CreateParticleColorInputs(pair.OriginalSlots[0], PreparedParticleColorRole.BodyOnly, out var bodyCopy, out var nativeBodyCopy);
            var trail = CreateParticleColorInputs(pair.OriginalSlots[1], PreparedParticleColorRole.TrailOnly, out var trailCopy, out var nativeTrailCopy);
            return new PreparedParticleTrailPlan(pair, new PreparedParticleColorSlot(body, bodyCopy, nativeBodyCopy),
                new PreparedParticleColorSlot(trail, trailCopy, nativeTrailCopy));
        }
        private PreparedParticleTrailInputs CreateParticleColorInputs(Material source, PreparedParticleColorRole role,
            out ParticleTrailMaterialAssociation copy, out NativeAuthoredCameraMaterialAssociation nativeCopy, bool trailOnly = false)
        {
            if (!TryGetRetainedStockCameraShader(source.shader, out var shader))
                throw new NotSupportedException("The actual active particle slot has no complete prepared stock-camera Shader role.");
            if (shader.PreparedShader.TextureOnlyReflection != null)
                throw new NotSupportedException("The texture-only stock reflection companion requires a static MeshRenderer.");
            RetainedCameraMaterialUse retained = null; copy = null; nativeCopy = null;
            if (trailOnly && role == PreparedParticleColorRole.TrailOnly && shader.PreparedShader.NativeRole?.MaterialCamera is { } artifact)
            {
                if (!nativeAuthoredOwners.TryGetValue(source, out var owner))
                {
                    if (!nativeAuthoredCopies.TryGetValue(source, out nativeCopy))
                        throw new NotSupportedException("The native-authored trail needs its exact addressed Material or caller-copy receipt.");
                    owner = nativeCopy.Owner;
                }
                if (!ReferenceEquals(owner.Prepared.Report, shader.Report)
                    || !ReferenceEquals(owner.Prepared.CameraArtifact, artifact) || owner.Prepared.CurrentMonoLineDepth != null)
                    throw new NotSupportedException("The native-authored trail belongs to another prepared execution owner.");
                var contract = owner.Resolve(source, nativeCopy).Contracts.Single();
                var nativeUse = new RetainedStockMaterialUse(source, shader, null, contract, nativeCopy);
                return PreparedParticleTrailInputs.ReadAuthoredTrail(nativeUse, artifact);
            }
            Material original; long materialId; string member;
            if (shader.PreparedShader.Role == RetainedStockCameraShaderRole.RetainedCamera)
            {
                LoadedRetainedCameraMaterial owner;
                if (retainedOwners.TryGetValue(source, out owner)) retained = new RetainedCameraMaterialUse(owner, source, null);
                else if (retainedCopies.TryGetValue(source, out var association))
                { owner = association.Owner; retained = new RetainedCameraMaterialUse(owner, source, association); }
                else throw new NotSupportedException("The active particle slot needs its exact original retained Material or actual creation-boundary tint-copy receipt.");
                original = owner.Source; materialId = owner.Owner.MaterialPathId; member = owner.Owner.SerializedFile;
                if (!ReferenceEquals(owner.Owner.Report, shader.Report)
                    || owner.Owner.Artifact.Proof.SourceShaderSha256 != shader.PreparedShader.RetainedRole.SourceShaderSha256)
                    throw new NotSupportedException("The active retained particle Material and stock projection have different exact source proofs.");
            }
            else if (shader.PreparedShader.Role == RetainedStockCameraShaderRole.OrdinaryCamera
                || trailOnly && shader.PreparedShader.IsNativeCameraCompanion
                || role == PreparedParticleColorRole.BodyOnly && shader.PreparedShader.CurrentMonoParticleBody != null
                || role == PreparedParticleColorRole.TrailOnly && shader.PreparedShader.Role == RetainedStockCameraShaderRole.StaticMonoParticleTrail)
            {
                PreparedParticleTrailMaterial owner;
                if (particleTrailMaterials.TryGetValue(source, out owner)) original = source;
                else if (particleTrailCopies.TryGetValue(source, out copy))
                { copy.Validate(); original = copy.Original; owner = copy.Owner; }
                else if (nativeAuthoredCopies.TryGetValue(source, out nativeCopy)
                    && particleTrailMaterials.TryGetValue(nativeCopy.Owner.Source, out owner))
                { nativeCopy.Validate(); original = nativeCopy.Owner.Source; }
                else throw new NotSupportedException("An ordinary active particle slot needs its exact addressed original or actual Material-copy creation receipt; same-Shader aliases are insufficient.");
                materialId = owner.MaterialId; member = owner.Member;
                if (!ReferenceEquals(owner.Report, shader.Report)) throw new NotSupportedException("The active particle source and Shader reports disagree.");
            }
            else throw new NotSupportedException("The active particle slot still requires its separate native camera, capture or other input owner.");
            var use = new RetainedStockMaterialUse(source, shader, retained);
            Func<long, UnityEngine.Object> getter = id => Get(member, id);
            if (trailOnly && shader.PreparedShader.IsNativeCameraCompanion)
                return PreparedParticleTrailInputs.ReadNativeTrail(use, original, materialId, getter);
            if (shader.PreparedShader.PlayerTrailRole is { } player)
            {
                if (!nativeAuthoredOwners.TryGetValue(original, out var native) || !ReferenceEquals(native.Prepared.CameraArtifact, player)
                    || native.Prepared.MaterialPathId != materialId || native.Prepared.MaterialMemberId != member || !trailOnly)
                    throw new NotSupportedException("The active player trail lost its addressed native camera Material.");
                var resolved = native.Resolve(source, nativeCopy).Contracts.Single();
                return PreparedParticleTrailInputs.ReadPlayer(use, resolved, original, materialId, getter);
            }
            var witness = copy?.Witness;
            if (nativeCopy != null) witness = original.HasProperty("_Color") ? PreviewMaterialColorCopy.Borrow(original, source)
                : PreviewMaterialColorCopy.BorrowUnchanged(original, source);
            var evidence = Prepared.GetParticleShaderEvidence(shader.Report, shader.PreparedShader.SourceShaderSha256);
            return PreparedParticleTrailInputs.Read(evidence, use, materialId, original, getter, witness, role);
        }
    }
}
