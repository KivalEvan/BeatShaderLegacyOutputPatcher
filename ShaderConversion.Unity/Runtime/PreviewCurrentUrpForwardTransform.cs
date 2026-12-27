using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using UnityEngine;
using Object = UnityEngine.Object;

namespace ShaderConversion.Unity
{
    // Shared owned roots inherit the exact native source transform through one identity child.
    // Other callers retain the original outside-hierarchy mirror and strict comparison.
    internal sealed class PreviewCurrentUrpForwardTransform
    {
        private readonly Transform[] source, copy;
        private readonly NodeSnapshot[] sourceSnapshots;
        private readonly Transform ownedRoot;
        private readonly bool movingRoot;
        private Transform[] ancestors = new Transform[0];
        private NodeSnapshot[] ancestorSnapshots = new NodeSnapshot[0];
        private readonly List<Transform> ancestorScratch = new List<Transform>();
        private GameObject root;
        private bool retired;
        private int synchronizedFrame = -1, synchronizationCount;
        private PreparedRegistrationValidation preparedValidation;
        private bool RequiresStructuralValidation => preparedValidation?.RequiresStructuralValidation ?? true;
        internal void SetPreparedValidationState(PreparedRegistrationValidation state)
        {
            if (state == null) throw new ArgumentNullException(nameof(state));
            if (preparedValidation != null && !ReferenceEquals(preparedValidation, state))
                throw new InvalidOperationException("A transform helper cannot change its prepared approval owner.");
            preparedValidation = state;
        }
        internal GameObject Leaf => copy[copy.Length - 1] ? copy[copy.Length - 1].gameObject : null;
        internal bool IsReleased => !root && copy.All(node => !node);
        internal PreviewCurrentUrpForwardTransform(Transform leaf, Transform ownedRoot = null)
        {
            this.ownedRoot = ownedRoot; movingRoot = !ReferenceEquals(ownedRoot, null);
            var chain = ReadChain(leaf);
            int boundary = movingRoot ? chain.IndexOf(ownedRoot) : 0;
            if (movingRoot && (!ownedRoot || boundary < 0))
                throw new NotSupportedException("Current forward source is outside its exact shared owned-root boundary.");
            source = chain.Skip(boundary).ToArray(); copy = new Transform[movingRoot ? 1 : source.Length];
            sourceSnapshots = new NodeSnapshot[source.Length];
            if (source.Length == 0) throw new ArgumentNullException(nameof(leaf));
            try
            {
                if (movingRoot)
                {
                    root = NewNode(); root.SetActive(false); copy[0] = root.transform;
                    copy[0].SetParent(leaf, false);
                    // A prewarmed source inherits the live transform on activation.
                    // Validate ownership now and take the camera snapshot before its first draw.
                    if (leaf.gameObject.activeInHierarchy) Synchronize();
                    else ValidateSourceBoundary();
                    return;
                }
                for (int index = 0; index < source.Length; index++)
                {
                    var node = NewNode(); copy[index] = node.transform;
                    if (index == 0) { root = node; root.SetActive(false); }
                    else copy[index].SetParent(copy[index - 1], false);
                }
                Synchronize();
            }
            catch { Retire(); throw; }
        }
        private static GameObject NewNode() => new GameObject("Owned current-forward transform") { hideFlags = HideFlags.HideAndDontSave };
        private static List<Transform> ReadChain(Transform leaf)
        {
            var chain = new List<Transform>();
            for (var at = leaf; at; at = at.parent)
            {
                if (chain.Count >= 128) throw new NotSupportedException("Current forward transform ancestry exceeds its complete mirror bound.");
                chain.Add(at);
            }
            chain.Reverse(); return chain;
        }
        internal void ValidateSourceBoundary()
        {
            if (!RequiresStructuralValidation) return;
            if (!movingRoot) return;
            if (retired || !root || !ownedRoot || source.Length == 0 || source[0] != ownedRoot)
                throw new NotSupportedException("Current forward shared owned-root transform owner was released.");
            for (int index = 0; index < source.Length; index++)
                if (!source[index] || index > 0 && source[index].parent != source[index - 1])
                    throw new NotSupportedException("Current forward source/copy hierarchy inside the owned root changed; drain and register again.");
            ValidateInheritedLeaf();
        }
        internal void ValidateInheritedLeaf()
        {
            if (!RequiresStructuralValidation) return;
            if (!movingRoot || retired || !root || !copy[0] || copy[0].gameObject != root
                || !source[source.Length - 1] || copy[0].parent != source[source.Length - 1]
                || !copy[0].localPosition.Equals(Vector3.zero) || !copy[0].localRotation.Equals(Quaternion.identity)
                || !copy[0].localScale.Equals(Vector3.one))
                throw new NotSupportedException("The exact inherited current-forward helper lost its source parent or identity-local transform.");
        }
        private void SynchronizeAncestors()
        {
            ValidateSourceBoundary();
            ancestorScratch.Clear();
            for (var at = ownedRoot.parent; at; at = at.parent)
            {
                if (ancestorScratch.Count + source.Length >= 128)
                    throw new NotSupportedException("Current forward complete moving-root ancestry exceeds its mirror bound.");
                ancestorScratch.Add(at);
            }
            ancestorScratch.Reverse();
            if (!ancestorScratch.SequenceEqual(ancestors))
            {
                ancestors = ancestorScratch.ToArray(); ancestorSnapshots = new NodeSnapshot[ancestors.Length];
            }
            for (int index = 0; index < ancestors.Length; index++) ancestorSnapshots[index] = new NodeSnapshot(ancestors[index]);
        }
        internal void Activate() { if (retired || !root) throw new ObjectDisposedException(nameof(PreviewCurrentUrpForwardTransform)); root.SetActive(true); }
        internal void Synchronize()
        {
            if (retired || !root) throw new ObjectDisposedException(nameof(PreviewCurrentUrpForwardTransform));
            if (movingRoot && !RequiresStructuralValidation)
            {
                synchronizedFrame = Time.frameCount; synchronizationCount++; return;
            }
            if (movingRoot) SynchronizeAncestors();
            for (int index = 0; index < source.Length; index++)
            {
                if (RequiresStructuralValidation && (!source[index] || !source[index].gameObject.activeInHierarchy
                    || source[index].parent != SourceParent(index)))
                    throw new NotSupportedException("Current forward source transform ancestry or activation changed.");
                sourceSnapshots[index] = movingRoot ? new NodeSnapshot(source[index]) : CopyLocal(source[index], copy[index]);
            }
            synchronizedFrame = Time.frameCount; synchronizationCount++;
        }
        private static NodeSnapshot CopyLocal(Transform original, Transform target)
        {
            var snapshot = new NodeSnapshot(original);
            target.localPosition = snapshot.Position; target.localRotation = snapshot.Rotation; target.localScale = snapshot.Scale;
            return snapshot;
        }
        private Transform SourceParent(int index) => index != 0 ? source[index - 1]
            : movingRoot && ancestors.Length != 0 ? ancestors[ancestors.Length - 1] : null;
        private Transform CopyParent(int index) => index != 0 ? copy[index - 1] : null;
        internal void Validate()
        {
            if (!RequiresStructuralValidation) return;
            if (retired || !root || !root.activeSelf) throw new NotSupportedException("Current forward transform mirror is not live.");
            if (movingRoot)
            {
                ValidateSourceBoundary();
                for (int index = 0; index < ancestors.Length; index++)
                    ValidateInheritedSource(ancestors[index], index == 0 ? null : ancestors[index - 1], ancestorSnapshots[index], "ancestor", index);
                for (int index = 0; index < source.Length; index++)
                    ValidateInheritedSource(source[index], SourceParent(index), sourceSnapshots[index], "source", index);
                if (!copy[0].localToWorldMatrix.Equals(source[source.Length - 1].localToWorldMatrix))
                    throw new NotSupportedException("The identity child did not inherit the exact native current-forward source matrix. "
                        + DescribeMismatch(source[source.Length - 1], copy[0], SourceParent(source.Length - 1), source[source.Length - 1], sourceSnapshots[source.Length - 1], "inherited", source.Length - 1));
                return;
            }
            for (int index = 0; index < source.Length; index++)
                ValidateNode(source[index], copy[index], SourceParent(index), CopyParent(index), sourceSnapshots[index], "source", index);
        }
        private void ValidateInheritedSource(Transform original, Transform parent, NodeSnapshot snapshot, string chain, int index)
        {
            if (!original || !original.gameObject.activeInHierarchy || original.parent != parent
                || !snapshot.SameLocal(original) || !snapshot.World.Equals(original.localToWorldMatrix))
                throw new NotSupportedException("Current-forward inherited source changed after its exact camera synchronization. "
                    + DescribeMismatch(original, null, parent, null, snapshot, chain, index));
        }
        private void ValidateNode(Transform original, Transform mirrored, Transform originalParent, Transform mirroredParent,
            NodeSnapshot snapshot, string chain, int index)
        {
            if (!original || !mirrored || !original.gameObject.activeInHierarchy || !mirrored.gameObject.activeSelf
                || original.parent != originalParent || mirrored.parent != mirroredParent
                || !original.localPosition.Equals(mirrored.localPosition) || !original.localRotation.Equals(mirrored.localRotation)
                || !original.localScale.Equals(mirrored.localScale) || !original.localToWorldMatrix.Equals(mirrored.localToWorldMatrix))
                throw new NotSupportedException("Current forward source/copy transform mirror mismatch. "
                    + DescribeMismatch(original, mirrored, originalParent, mirroredParent, snapshot, chain, index));
        }
        private readonly struct NodeSnapshot
        {
            internal readonly Vector3 Position, Scale;
            internal readonly Quaternion Rotation;
            internal readonly Matrix4x4 World;
            internal NodeSnapshot(Transform node)
            { Position = node.localPosition; Rotation = node.localRotation; Scale = node.localScale; World = node.localToWorldMatrix; }
            internal bool SameLocal(Transform node) => Position.Equals(node.localPosition) && Rotation.Equals(node.localRotation) && Scale.Equals(node.localScale);
        }
        // Failure-only numeric evidence; equality stays exact for both delivery paths.
        private string DescribeMismatch(Transform original, Transform mirrored, Transform originalParent, Transform mirroredParent,
            NodeSnapshot snapshot, string chain, int index)
        {
            int Id(Transform node) => node ? node.GetInstanceID() : 0;
            string F(float value) => value.ToString("R", CultureInfo.InvariantCulture);
            string V(Vector3 value) => "[" + F(value.x) + "," + F(value.y) + "," + F(value.z) + "]";
            string Q(Quaternion value) => "[" + F(value.x) + "," + F(value.y) + "," + F(value.z) + "," + F(value.w) + "]";
            string Matrix(Matrix4x4 value) => "[" + string.Join(",", Enumerable.Range(0, 16).Select(at => F(value[at]))) + "]";
            var text = new StringBuilder();
            text.Append("chain=").Append(chain).Append('[').Append(index).Append("], frame=").Append(Time.frameCount)
                .Append(", synchronizedFrame=").Append(synchronizedFrame).Append(", synchronizationCount=").Append(synchronizationCount)
                .Append(", sourceId=").Append(Id(original)).Append(", copyId=").Append(Id(mirrored))
                .Append(", expectedSourceParentId=").Append(Id(originalParent)).Append(", expectedCopyParentId=").Append(Id(mirroredParent));
            if (original)
                text.Append(", sourceParentId=").Append(Id(original.parent)).Append(", sourceActive=").Append(original.gameObject.activeInHierarchy)
                    .Append(", sourceLocalUnchangedSinceSync=").Append(snapshot.SameLocal(original))
                    .Append(", sourceWorldUnchangedSinceSync=").Append(snapshot.World.Equals(original.localToWorldMatrix))
                    .Append(", sourcePosition=").Append(V(original.localPosition)).Append(", sourceRotation=").Append(Q(original.localRotation))
                    .Append(", sourceScale=").Append(V(original.localScale)).Append(", sourceWorldColumnMajor=").Append(Matrix(original.localToWorldMatrix));
            if (mirrored)
                text.Append(", copyParentId=").Append(Id(mirrored.parent)).Append(", copyActiveSelf=").Append(mirrored.gameObject.activeSelf)
                    .Append(", copyPosition=").Append(V(mirrored.localPosition)).Append(", copyRotation=").Append(Q(mirrored.localRotation))
                    .Append(", copyScale=").Append(V(mirrored.localScale)).Append(", copyWorldColumnMajor=").Append(Matrix(mirrored.localToWorldMatrix));
            if (original && mirrored)
                text.Append(", localPositionEqual=").Append(original.localPosition.Equals(mirrored.localPosition))
                    .Append(", localRotationEqual=").Append(original.localRotation.Equals(mirrored.localRotation))
                    .Append(", localScaleEqual=").Append(original.localScale.Equals(mirrored.localScale))
                    .Append(", worldMatrixEqual=").Append(original.localToWorldMatrix.Equals(mirrored.localToWorldMatrix));
            text.Append(", synchronizedSourcePosition=").Append(V(snapshot.Position)).Append(", synchronizedSourceRotation=").Append(Q(snapshot.Rotation))
                .Append(", synchronizedSourceScale=").Append(V(snapshot.Scale)).Append(", synchronizedSourceWorldColumnMajor=").Append(Matrix(snapshot.World));
            return text.ToString();
        }
        internal void Retire()
        {
            if (retired) return; retired = true;
            // Retain and retire every owned identity even if an invalid private reparent detached it.
            var lifetime = root ? root.transform : null;
            foreach (var node in copy)
                if (node && (!lifetime || !node.IsChildOf(lifetime))) { node.gameObject.SetActive(false); Object.Destroy(node.gameObject); }
            if (root) { root.SetActive(false); Object.Destroy(root); }
        }
    }
}
