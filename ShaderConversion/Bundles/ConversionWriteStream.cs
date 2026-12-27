using System;
using System.IO;

namespace ShaderConversion
{
    // Only the internal producer opts into this stream. Public standalone conversion keeps its existing write path.
    internal sealed class ConversionWriteStream : MemoryStream
    {
        private readonly int maximum;
        private readonly string stage;
        internal ConversionWriteStream(int maximum, string stage)
        {
            if (maximum <= 0) throw new ArgumentOutOfRangeException(nameof(maximum));
            this.maximum = maximum; this.stage = stage;
        }
        public override int Capacity
        {
            get => base.Capacity;
            set { Check(value); base.Capacity = value; }
        }
        private void Check(long required)
        {
            if (required < 0 || required > maximum)
                throw new ConversionOutputLimitException(stage + " output exceeds its configured " + maximum + "-byte write limit.");
        }
        private void Reserve(long required)
        {
            Check(required);
            if (required > Capacity)
                Capacity = (int)Math.Min(maximum, Math.Max(required, Math.Max(256L, Capacity * 2L)));
        }
        public override void Write(byte[] buffer, int offset, int count)
        {
            if (buffer == null) throw new ArgumentNullException(nameof(buffer));
            if (offset < 0 || count < 0 || offset > buffer.Length - count) throw new ArgumentOutOfRangeException(nameof(count));
            Reserve(Position + count); base.Write(buffer, offset, count);
        }
        public override void WriteByte(byte value) { Reserve(Position + 1); base.WriteByte(value); }
        public override void SetLength(long value) { Reserve(value); base.SetLength(value); }
    }

    internal sealed class ConversionOutputLimitException : IOException
    {
        internal ConversionOutputLimitException(string message) : base(message) { }
    }
}
