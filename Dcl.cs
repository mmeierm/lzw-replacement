// PKWARE DCL decoding tables and format interpretation are adapted from
// Mark Adler's blast 1.3, https://github.com/madler/zlib/tree/master/contrib/blast.
// This is an altered C# implementation, not the original blast source.
//
// Copyright (C) 2003, 2012, 2013 Mark Adler
// This software is provided 'as-is', without any express or implied
// warranty. In no event will the author be held liable for any damages
// arising from the use of this software.
//
// Permission is granted to anyone to use this software for any purpose,
// including commercial applications, and to alter it and redistribute it
// freely, subject to the following restrictions:
// 1. The origin of this software must not be misrepresented; you must not
//    claim that you wrote the original software. If you use this software
//    in a product, an acknowledgment in the product documentation would be
//    appreciated but is not required.
// 2. Altered source versions must be plainly marked as such, and must not be
//    misrepresented as being the original software.
// 3. This notice may not be removed or altered from any source distribution.

using System;
using System.Collections.Generic;
using System.IO;

internal sealed class DclDecoder
{
    private static readonly byte[] LiteralLengths = {
        11,124,8,7,28,7,188,13,76,4,10,8,12,10,12,10,8,23,8,9,7,6,7,8,7,6,
        55,8,23,24,12,11,7,9,11,12,6,7,22,5,7,24,6,11,9,6,7,22,7,11,38,7,9,
        8,25,11,8,11,9,12,8,12,5,38,5,38,5,11,7,5,6,21,6,10,53,8,7,24,10,27,
        44,253,253,253,252,252,252,13,12,45,12,45,12,61,12,45,44,173
    };
    private static readonly byte[] LengthLengths = { 2,35,36,53,38,23 };
    private static readonly byte[] DistanceLengths = { 2,20,53,230,247,151,248 };
    private static readonly int[] LengthBases = { 3,2,4,5,6,7,8,9,10,12,16,24,40,72,136,264 };
    private static readonly int[] LengthExtra = { 0,0,0,0,0,0,0,0,1,2,3,4,5,6,7,8 };
    private static readonly Huffman Literals = new Huffman(LiteralLengths);
    private static readonly Huffman Lengths = new Huffman(LengthLengths);
    private static readonly Huffman Distances = new Huffman(DistanceLengths);

    private readonly Stream input;
    private readonly Stream output;
    private readonly byte[] window = new byte[4096];
    private readonly long maxOutput;
    private uint bitBuffer;
    private int bitCount;
    private long written;

    internal DclDecoder(Stream input, Stream output, long maxOutput)
    {
        this.input = input;
        this.output = output;
        this.maxOutput = maxOutput;
    }

    private int Bits(int count)
    {
        while (bitCount < count)
        {
            int b = input.ReadByte();
            if (b < 0) throw new InvalidDataException("Truncated DCL stream.");
            bitBuffer |= (uint)b << bitCount;
            bitCount += 8;
        }
        int value = (int)(bitBuffer & ((1U << count) - 1));
        bitBuffer >>= count;
        bitCount -= count;
        return value;
    }

    private void Put(byte value)
    {
        if (written >= maxOutput) throw new InvalidDataException("DCL output limit exceeded.");
        window[(int)(written & 4095)] = value;
        output.WriteByte(value);
        written++;
    }

    internal long Decode()
    {
        int mode = Bits(8);
        int dictionary = Bits(8);
        if (mode > 1 || dictionary < 4 || dictionary > 6)
            throw new InvalidDataException("Invalid DCL header.");
        while (true)
        {
            if (Bits(1) == 0)
            {
                Put((byte)(mode == 0 ? Bits(8) : Literals.Decode(this)));
                continue;
            }
            int symbol = Lengths.Decode(this);
            int length = LengthBases[symbol] + Bits(LengthExtra[symbol]);
            if (length == 519) break;
            int extra = length == 2 ? 2 : dictionary;
            int distance = (Distances.Decode(this) << extra) + Bits(extra) + 1;
            if (distance > written || distance > window.Length)
                throw new InvalidDataException("Invalid DCL back-reference.");
            for (int i = 0; i < length; i++)
                Put(window[(int)((written - distance) & 4095)]);
        }
        return written;
    }

    private sealed class Huffman
    {
        private readonly int[] count = new int[14];
        private readonly int[] symbols;

        internal Huffman(byte[] packed)
        {
            List<int> lengths = new List<int>();
            foreach (byte value in packed)
                for (int i = 0; i < (value >> 4) + 1; i++)
                    lengths.Add(value & 15);
            foreach (int length in lengths) count[length]++;
            List<int> sorted = new List<int>();
            for (int length = 1; length <= 13; length++)
                for (int i = 0; i < lengths.Count; i++)
                    if (lengths[i] == length) sorted.Add(i);
            symbols = sorted.ToArray();
        }

        internal int Decode(DclDecoder reader)
        {
            int code = 0, first = 0, index = 0;
            for (int length = 1; length <= 13; length++)
            {
                code |= reader.Bits(1) ^ 1;
                if (code < first + count[length]) return symbols[index + code - first];
                index += count[length];
                first = (first + count[length]) << 1;
                code <<= 1;
            }
            throw new InvalidDataException("Invalid DCL Huffman code.");
        }
    }
}
