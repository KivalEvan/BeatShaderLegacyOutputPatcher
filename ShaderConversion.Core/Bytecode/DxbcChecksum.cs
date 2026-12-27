///////////////////////////////////////////////////////////////////////////////
// DxilHash.cpp
// Copyright (C) Microsoft Corporation. All rights reserved.
// This file is distributed under the University of Illinois Open Source
// License. See THIRD-PARTY-NOTICES.txt for details.
//
// Adapted into managed C#: retail DXBC padding and MD5 transform from
// DirectXShaderCompiler v1.8.2505, lib/DxilHash/DxilHash.cpp.
// https://github.com/microsoft/DirectXShaderCompiler/blob/v1.8.2505/lib/DxilHash/DxilHash.cpp
///////////////////////////////////////////////////////////////////////////////

using System;

namespace ShaderConversion.Core
{
    // Format checksum only; MD5 is not a security or authenticity check.
    internal static class DxbcChecksum
    {
        private static readonly uint[] Constants =
        {
            0xd76aa478, 0xe8c7b756, 0x242070db, 0xc1bdceee, 0xf57c0faf, 0x4787c62a, 0xa8304613, 0xfd469501,
            0x698098d8, 0x8b44f7af, 0xffff5bb1, 0x895cd7be, 0x6b901122, 0xfd987193, 0xa679438e, 0x49b40821,
            0xf61e2562, 0xc040b340, 0x265e5a51, 0xe9b6c7aa, 0xd62f105d, 0x02441453, 0xd8a1e681, 0xe7d3fbc8,
            0x21e1cde6, 0xc33707d6, 0xf4d50d87, 0x455a14ed, 0xa9e3e905, 0xfcefa3f8, 0x676f02d9, 0x8d2a4c8a,
            0xfffa3942, 0x8771f681, 0x6d9d6122, 0xfde5380c, 0xa4beea44, 0x4bdecfa9, 0xf6bb4b60, 0xbebfbc70,
            0x289b7ec6, 0xeaa127fa, 0xd4ef3085, 0x04881d05, 0xd9d4d039, 0xe6db99e5, 0x1fa27cf8, 0xc4ac5665,
            0xf4292244, 0x432aff97, 0xab9423a7, 0xfc93a039, 0x655b59c3, 0x8f0ccc92, 0xffeff47d, 0x85845dd1,
            0x6fa87e4f, 0xfe2ce6e0, 0xa3014314, 0x4e0811a1, 0xf7537e82, 0xbd3af235, 0x2ad7d2bb, 0xeb86d391
        };
        private static readonly int[] Rotations = { 7, 12, 17, 22, 5, 9, 14, 20, 4, 11, 16, 23, 6, 10, 15, 21 };

        internal static uint[] Compute(byte[] container)
        {
            var state = new uint[] { 0x67452301, 0xefcdab89, 0x98badcfe, 0x10325476 };
            var block = new uint[16];
            var length = container.Length - 20;
            var cursor = 20;
            while (container.Length - cursor >= 64)
            {
                for (var i = 0; i < 16; i++) block[i] = DxbcFormat.ReadUInt32(container, cursor + i * 4);
                Transform(state, block);
                cursor += 64;
            }

            var remainder = container.Length - cursor;
            var tail = new byte[64];
            if (remainder >= 56)
            {
                Buffer.BlockCopy(container, cursor, tail, 0, remainder);
                tail[remainder] = 0x80;
                for (var i = 0; i < 16; i++) block[i] = DxbcFormat.ReadUInt32(tail, i * 4);
                Transform(state, block);
                Array.Clear(tail, 0, tail.Length);
            }
            else
            {
                Buffer.BlockCopy(container, cursor, tail, 4, remainder);
                tail[remainder + 4] = 0x80;
            }
            DxbcFormat.WriteUInt32(tail, 0, unchecked((uint)length << 3));
            DxbcFormat.WriteUInt32(tail, 60, unchecked(((uint)length << 1) | 1));
            for (var i = 0; i < 16; i++) block[i] = DxbcFormat.ReadUInt32(tail, i * 4);
            Transform(state, block);
            return state;
        }

        private static void Transform(uint[] state, uint[] words)
        {
            unchecked
            {
                var a = state[0];
                var b = state[1];
                var c = state[2];
                var d = state[3];
                for (var step = 0; step < 64; step++)
                {
                    uint function;
                    int word;
                    if (step < 16) { function = (b & c) | (~b & d); word = step; }
                    else if (step < 32) { function = (b & d) | (c & ~d); word = (5 * step + 1) % 16; }
                    else if (step < 48) { function = b ^ c ^ d; word = (3 * step + 5) % 16; }
                    else { function = c ^ (b | ~d); word = (7 * step) % 16; }
                    var sum = a + function + Constants[step] + words[word];
                    var rotation = Rotations[(step / 16) * 4 + step % 4];
                    var next = b + ((sum << rotation) | (sum >> (32 - rotation)));
                    a = d;
                    d = c;
                    c = b;
                    b = next;
                }
                state[0] += a;
                state[1] += b;
                state[2] += c;
                state[3] += d;
            }
        }
    }
}
