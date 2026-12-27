using System;
using System.Collections.Generic;
using System.Linq;
using AssetsTools.NET;

namespace ShaderConversion.Unity
{
    public sealed partial class PreviewMonoShaderContract
    {
        // Shared metadata/operand proof only; callers retain topology, selection and renderer admission.
        private static bool NativeProgramInputsAreOwned(byte[] dxbc, AssetTypeValueField record,
            Dictionary<long, string> names, PreviewMonoShaderContract contract, out string rejection,
            Func<Buffer, Field, bool> permitsField = null, bool closedInputs = false, Func<bool> linkedFragmentEye = null,
            CurrentNamedCaptureCameraOccurrence captureEye = null)
        {
            string failure = null;
            bool Reject(string reason) { failure = reason; return false; }
            bool Check()
            {
                var bindings = Items(record, "m_ConstantBufferBindings");
                var known = new Dictionary<int, int>(); var masks = new Dictionary<int, int[]>(); int stereoSlot = -1, captureSlot = -1;
                foreach (var binding in bindings)
                {
                    string name = Name(binding, names); int slot = Number(binding, "m_Index");
                    var metadata = Items(record, "m_ConstantBuffers").SingleOrDefault(buffer => Name(buffer, names) == name);
                    var buffer = contract.Buffers.SingleOrDefault(value => value.Name == name);
                    if (metadata == null || buffer == null || known.ContainsKey(slot)) return Reject("CB metadata/contract binding is absent or ambiguous: " + name + ".");
                    int rows = Number(metadata, "m_Size") / 16; var allowed = new int[rows];
                    var declaredNames = Items(metadata, "m_VectorParams").Concat(Items(metadata, "m_MatrixParams"))
                        .Select(field => Name(field, names)).ToArray();
                    if (declaredNames.Distinct(StringComparer.Ordinal).Count() != declaredNames.Length
                        || declaredNames.Any(name => !buffer.Fields.Any(field => field.Name == name))) return Reject("CB field declarations differ from their typed contract: " + name + ".");
                    foreach (var field in buffer.Fields.Where(field => declaredNames.Contains(field.Name)
                        && (permitsField == null ? !field.UnreadByProgram : permitsField(buffer, field))))
                    {
                        int start = field.Offset / 16, count = field.Rows == 0 ? field.Count : field.Rows * field.Count;
                        int mask = ((1 << field.Components) - 1) << ((field.Offset % 16) / 4);
                        if (start < 0 || count < 1 || start + count > rows || (mask & ~15) != 0) return Reject("CB field extent/mask escapes its exact bank: " + name + "/" + field.Name + ".");
                        for (int row = start; row < start + count; row++) allowed[row] |= mask;
                    }
                    known.Add(slot, rows); masks.Add(slot, allowed);
                    if (captureEye != null && name == captureEye.BindingName)
                    {
                        if (captureSlot != -1 || declaredNames.Length != captureEye.DeclaredFields.Count
                            || !captureEye.DeclaredFields.All(field => declaredNames.Contains(field.Semantic)))
                            return Reject("Capture camera binding differs from the linked stage.");
                        captureSlot = slot;
                    }
                    if (name == "UnityStereoGlobals" || closedInputs && name == "UnityStereoViewBuffer") stereoSlot = slot;
                }
                if (!NativeProgramResourceReads(dxbc, record, names, contract, closedInputs)) return Reject("Texture/sampler declarations or executable resource operands are not owned.");
                // Stock's closed-input certificate also checks a stage with no CB metadata.
                if (closedInputs && !PreviewUnconsumedVaryingProof.NativeSkinnedProgramReads(dxbc, -1, Array.Empty<int>(), Array.Empty<int>(), known))
                    return Reject("A compiled CB declaration/read has no exact metadata binding.");
                foreach (var mask in masks)
                {
                    // This exact SPI occurrence already passed ValidateLink for every paired
                    // selector. Its camera reads can include a symmetric two-eye position sum.
                    if (mask.Key == captureSlot && captureEye != null) continue;
                    // Fixed rows need no eye input. Keep the historical trail route
                    // unchanged; stock uses the eye recipe only for reads not proved direct.
                    bool direct = (closedInputs || mask.Key != stereoSlot)
                        && PreviewUnconsumedVaryingProof.NativeSkinnedProgramReads(dxbc, mask.Key, mask.Value, new int[mask.Value.Length], known);
                    bool owned = mask.Key == stereoSlot ? direct || NativeTrailStereoReads(dxbc, stereoSlot, mask.Value) : direct;
                    if (!owned && closedInputs && mask.Key == stereoSlot && linkedFragmentEye != null)
                    {
                        if (!NativeFragmentStereoReads(dxbc, stereoSlot, mask.Value))
                            return Reject("Fragment stereo reads exceed the bounded rasterizer-eye fields at slot " + mask.Key + ".");
                        if (!linkedFragmentEye())
                            return Reject("Fragment stereo reads lack complete same-cohort replayed vertex-eye links.");
                        owned = true;
                    }
                    if (!owned) return Reject("Executable CB read escapes the proved fields at slot " + mask.Key + ".");
                }
                return true;
            }
            bool result = Check(); rejection = failure; return result;
        }
    }
}
