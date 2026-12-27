using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using ShaderConversion.Core;

namespace ShaderConversion.Unity
{
    // Exact derived-depth role only. An omitted value is not an authentic SH/light provider.
    internal sealed class PreviewOriginalOpaqueDepthUnobservableInput
    {
        private readonly string sourceVertex, derivedVertex, depthPixel, association, layout, fieldHash;
        private readonly int register, offset, bytes, components, rows, array;
        private readonly string semantic;
        private readonly UnityShaderNumericType type;
        private readonly bool read;

        private PreviewOriginalOpaqueDepthUnobservableInput(OriginalSpsSourceBuffer bank, RuntimeBufferParameter field,
            int byteCount, bool actuallyRead, string sourceHash, string derivedHash, string pixelHash, string associationHash)
        {
            sourceVertex = sourceHash; derivedVertex = derivedHash; depthPixel = pixelHash; association = associationHash;
            layout = bank.Layout.LayoutId; register = bank.Register; offset = field.ByteOffset; bytes = byteCount;
            semantic = field.Semantic; components = field.ComponentCount; rows = field.MatrixRows; array = field.ArrayCount;
            type = field.NumericType; fieldHash = FieldHash(field); read = actuallyRead;
        }

        internal int WordCount => bytes / 4;

        internal bool Matches(PreviewOriginalOpaqueDepthPrograms programs, OriginalSpsSourceBuffer bank, RuntimeBufferParameter field)
            => programs != null && sourceVertex == programs.SourceVertexSha256 && derivedVertex == programs.DerivedVertexSha256
                && depthPixel == programs.DepthPixelSha256 && association == programs.SourceAssociationSha256
                && register == bank.Register && layout == bank.Layout.LayoutId && semantic == field.Semantic
                && offset == field.ByteOffset && components == field.ComponentCount && rows == field.MatrixRows
                && array == field.ArrayCount && type == field.NumericType && bytes == ByteCount(field);

        // Invoked only while the existing emitter owns authenticated source bytes, its checked empty-RET
        // projection and the final emitted VS (including an explicitly selected native-stereo adaptation).
        internal static IReadOnlyList<PreviewOriginalOpaqueDepthUnobservableInput> Prepare(byte[] originalVertex,
            byte[] emittedVertex, byte[] emittedDepthPixel, IReadOnlyList<OriginalSpsSourceBuffer> banks,
            string sourceHash, string derivedHash, string pixelHash, string associationHash)
        {
            if (PreviewCameraCaptureArtifact.Hash(originalVertex) != sourceHash
                || PreviewCameraCaptureArtifact.Hash(emittedVertex) != derivedHash
                || PreviewCameraCaptureArtifact.Hash(emittedDepthPixel) != pixelHash)
                throw new InvalidDataException("Depth input liveness lost its exact original/emitted stage association.");
            var result = new List<PreviewOriginalOpaqueDepthUnobservableInput>();
            var vertices = originalVertex.SequenceEqual(emittedVertex) ? new[] { originalVertex } : new[] { originalVertex, emittedVertex };
            var pixels = new[] { emittedDepthPixel };
            foreach (var bank in banks)
            foreach (var member in bank.Layout.Members)
            {
                var field = member.Parameter;
                if (member.IsMaterialProperty || field.NumericType != UnityShaderNumericType.Float32 || field.MatrixRows != 0
                    || field.ComponentCount != 4 || field.ArrayCount < 0 || field.ByteOffset < 0 || field.ByteOffset % 16 != 0)
                    continue;
                int count = ByteCount(field);
                if ((long)field.ByteOffset + count > bank.Layout.ByteSize)
                    throw new InvalidDataException("Depth liveness field leaves its unchanged typed constant bank.");
                bool read = false, eligible = true;
                foreach (var vertex in vertices)
                {
                    var proof = D3D11ProgramRetargeter.ValidateUnobservableVertexField(vertex, pixels,
                        bank.Register, field.ByteOffset, count, out bool stageRead);
                    if (!proof.Success)
                    {
                        if (proof.RejectionKind != ProgramRejectionKind.Unsupported)
                            throw new InvalidDataException("Exact depth input liveness failed: " + string.Join("; ", proof.Diagnostics));
                        eligible = false; break;
                    }
                    read |= stageRead;
                }
                if (eligible) result.Add(new PreviewOriginalOpaqueDepthUnobservableInput(bank, field, count, read,
                    sourceHash, derivedHash, pixelHash, associationHash));
            }
            return result.AsReadOnly();
        }

        private static int ByteCount(RuntimeBufferParameter field)
        {
            long count = 16L * Math.Max(1, field.ArrayCount);
            if (count > 65536) throw new InvalidDataException("Depth vector-array field exceeds the constant-bank bound.");
            return (int)count;
        }

        private static string FieldHash(RuntimeBufferParameter field)
            => PreviewCameraCaptureArtifact.Hash(Encoding.UTF8.GetBytes(string.Join("|", field.Semantic,
                field.ByteOffset.ToString(CultureInfo.InvariantCulture), field.ComponentCount.ToString(CultureInfo.InvariantCulture),
                field.MatrixRows.ToString(CultureInfo.InvariantCulture), field.ArrayCount.ToString(CultureInfo.InvariantCulture),
                ((int)field.NumericType).ToString(CultureInfo.InvariantCulture))));

        internal IReadOnlyDictionary<string, object> Diagnostics() => new Dictionary<string, object> {
            ["SourceVertexSha256"] = sourceVertex, ["DerivedVertexSha256"] = derivedVertex,
            ["DepthPixelSha256"] = depthPixel, ["SourceAssociationSha256"] = association,
            ["BufferRegister"] = register, ["BufferLayoutId"] = layout, ["Field"] = semantic,
            ["FieldMetadataSha256"] = fieldHash, ["ByteOffset"] = offset, ["ByteCount"] = bytes,
            ["ActuallyRead"] = read, ["Proof"] = "Exact original and emitted vertex fields reach no raster system output or consumed empty-RET depth varying",
            ["Storage"] = "Explicit positive-zero private storage only; no source value or authentic forward lighting supplied",
            ["GeneralLightingProvided"] = false, ["NativeGpuDeliveryQualified"] = false
        };
    }
}
