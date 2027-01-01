// Unpacks the data Unreal Engine compresses with Oodle: Kraken, Mermaid, Selkie and Leviathan.
//
// This follows kraken.cpp of "ooz", the open-source decoder by Powzix (https://github.com/powzix/ooz).
// It was rewritten in C# for this program by SerenWorks in December 2026. Every array access is checked, so a damaged
// file ends in an error message and nothing worse. No file of the commercial Oodle library is used.
//
// The notice of the original, which holds for this file too:
//
//   === Kraken Decompressor for Windows ===
//   Copyright (C) 2016, Powzix
//
//   This program is free software: you can redistribute it and/or modify
//   it under the terms of the GNU General Public License as published by
//   the Free Software Foundation, either version 3 of the License, or
//   (at your option) any later version.
//
//   This program is distributed in the hope that it will be useful,
//   but WITHOUT ANY WARRANTY; without even the implied warranty of
//   MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
//   GNU General Public License for more details.
//
//   You should have received a copy of the GNU General Public License
//   along with this program.  If not, see <http://www.gnu.org/licenses/>.
//
// Changes: Copyright (C) 2026 SerenWorks, under the same license, see LICENSE.txt.

using System;

namespace MeshFixer
{
    /// <summary>The data is damaged, or in a form this program does not know.</summary>
    class BadDataException : Exception
    {
        public BadDataException(string message) : base(message) { }
    }

    static partial class Kraken
    {
        const int Pad = 32;                 // zeros around the input: reading ahead stays inside the array
        const int MaxDepth = 16;            // streams inside streams
        const int MaxStream = 0x40000;

        public static byte[] Decode(byte[] packed, int size)
        {
            var src = new byte[packed.Length + 2 * Pad];
            Buffer.BlockCopy(packed, 0, src, Pad, packed.Length);
            var dst = new byte[size];
            try
            {
                Blocks(src, Pad, Pad + packed.Length, dst);
            }
            catch (IndexOutOfRangeException) { throw Damaged(); }
            catch (ArgumentException) { throw Damaged(); }
            catch (OverflowException) { throw Damaged(); }
            return dst;
        }

        static BadDataException Damaged() { return new BadDataException("the compressed data is damaged"); }

        static void Need(bool ok) { if (!ok) throw Damaged(); }

        static int U16(byte[] b, int p) { return b[p] | b[p + 1] << 8; }
        static int U24(byte[] b, int p) { return b[p] | b[p + 1] << 8 | b[p + 2] << 16; }
        static int Big24(byte[] b, int p) { return b[p] << 16 | b[p + 1] << 8 | b[p + 2]; }

        static void Fill(byte[] dst, int at, int count, byte value)
        {
            Need(count >= 0 && count <= dst.Length - at);
            for (int end = at + count; at < end; at++) dst[at] = value;
        }

        // ------------------------------------------------------------------ blocks of 256 KB, chunks of 128 KB

        static void Blocks(byte[] src, int p, int end, byte[] dst)
        {
            int format = 0;
            bool stored = false, sums = false;
            for (int at = 0; at < dst.Length; )
            {
                if ((at & 0x3FFFF) == 0)
                {
                    Need(end - p >= 2 && (src[p] & 0x3F) == 0x0C);
                    stored = (src[p] & 0x40) != 0;
                    format = src[p + 1] & 0x7F;
                    sums = (src[p + 1] & 0x80) != 0;
                    p += 2;
                    if (format == 5 || format == 11)
                        throw new BadDataException("an old Oodle format (LZNA or BitKnit)");
                    Need(format == 6 || format == 10 || format == 12);
                }
                int n = Math.Min(0x40000, dst.Length - at);
                if (stored)
                {
                    Need(end - p >= n);
                    Buffer.BlockCopy(src, p, dst, at, n);
                    p += n;
                    at += n;
                    continue;
                }
                Need(end - p >= 3);
                int head = Big24(src, p), size = head & 0x3FFFF;
                p += 3;
                if (size == 0x3FFFF)
                {
                    Need(head >> 18 == 1 && p < end);   // one byte, repeated
                    Fill(dst, at, n, src[p++]);
                    at += n;
                    continue;
                }
                size++;
                if (sums) p += 3;
                Need(size <= n && end - p >= size);
                if (size == n) Buffer.BlockCopy(src, p, dst, at, n);
                else Chunks(format, src, p, p + size, dst, at, n);
                p += size;
                at += n;
            }
        }

        static void Chunks(int format, byte[] src, int p, int end, byte[] dst, int at, int count)
        {
            while (count > 0)
            {
                int n = Math.Min(0x20000, count);
                Need(end - p >= 4);
                int head = Big24(src, p);
                if ((head & 0x800000) == 0)
                {
                    Stream s = ReadStream(src, ref p, end, n, 0);     // packed bytes, no copying from earlier data
                    Need(s.Length == n);
                    Buffer.BlockCopy(s.Data, s.Start, dst, at, n);
                }
                else
                {
                    p += 3;
                    int size = head & 0x7FFFF, mode = head >> 19 & 15;
                    Need(end - p >= size && size <= n);
                    if (size == n)
                    {
                        Need(mode == 0);
                        Buffer.BlockCopy(src, p, dst, at, n);
                    }
                    else if (format == 6) KrakenChunk(mode, src, p, p + size, dst, at, n);
                    else if (format == 10) MermaidChunk(mode, src, p, p + size, dst, at, n);
                    else LeviathanChunk(mode, src, p, p + size, dst, at, n);
                    p += size;
                }
                at += n;
                count -= n;
            }
            Need(p == end);
        }

        // ------------------------------------------------------------------ bits

        /// <summary>Reads bits, highest first, either forwards from the start or backwards from the end.</summary>
        sealed class BitReader
        {
            readonly byte[] data;
            readonly int first, count, step;
            int pos;

            public BitReader(byte[] data, int start, int end, bool backwards)
            {
                Need(end >= start);
                this.data = data;
                count = end - start;
                step = backwards ? -1 : 1;
                first = backwards ? end - 1 : start;
            }

            public uint Peek()
            {
                int i = pos >> 3, at = first + step * i;
                ulong v = 0;
                for (int k = 0; k < 5; k++, i++, at += step) v = v << 8 | (i < count ? data[at] : 0u);
                return (uint)(v >> (8 - (pos & 7)));
            }

            public void Skip(int n) { pos += n; }

            public int Read(int n)
            {
                if (n == 0) return 0;
                uint v = Peek() >> (32 - n);
                pos += n;
                return (int)v;
            }

            public bool Bit() { return Read(1) != 0; }

            /// <summary>Whole bytes used up so far.</summary>
            public int Used { get { return (pos + 7) >> 3; } }

            /// <summary>Zeros in front of the next one; the one itself is used up as well.</summary>
            public int Unary()
            {
                for (int n = 0; ; )
                {
                    uint v = Peek();
                    if (v != 0)
                    {
                        int z = Zeros(v);
                        Skip(z + 1);
                        return n + z;
                    }
                    Skip(32);
                    n += 32;
                    Need(pos >> 3 < count && n < 256);
                }
            }
        }

        static int Zeros(uint v)
        {
            int n = 0;
            if (v == 0) return 32;
            if ((v & 0xFFFF0000) == 0) { n += 16; v <<= 16; }
            if ((v & 0xFF000000) == 0) { n += 8; v <<= 8; }
            if ((v & 0xF0000000) == 0) { n += 4; v <<= 4; }
            if ((v & 0xC0000000) == 0) { n += 2; v <<= 2; }
            if ((v & 0x80000000) == 0) n++;
            return n;
        }

        static int HighestBit(int v) { return 31 - Zeros((uint)v); }

        static int Unsign(int v) { return -(v & 1) ^ (v >> 1); }    // 0, 1, 2, 3, 4 -> 0, -1, 1, -2, 2

        // ------------------------------------------------------------------ streams of bytes, packed in one of five ways

        struct Stream
        {
            public byte[] Data;
            public int Start, Length;
            public Stream(byte[] data, int start, int length) { Data = data; Start = start; Length = length; }
            public int End { get { return Start + Length; } }
        }

        static void StreamHead(byte[] src, ref int p, int end, int limit, out int type, out int size, out int full)
        {
            Need(end - p >= 2);
            type = src[p] >> 4 & 7;
            bool brief = src[p] >= 0x80;
            if (type == 0)
            {
                Need(end - p >= (brief ? 2 : 3));
                size = brief ? (src[p] << 8 | src[p + 1]) & 0xFFF : Big24(src, p);
                p += brief ? 2 : 3;
                full = size;
                Need(size <= 0x3FFFF);
            }
            else if (brief)
            {
                Need(end - p >= 3);
                int v = Big24(src, p);
                p += 3;
                size = v & 0x3FF;
                full = size + (v >> 10 & 0x3FF) + 1;
            }
            else
            {
                Need(end - p >= 5);
                size = (src[p + 2] << 16 | src[p + 3] << 8 | src[p + 4]) & 0x3FFFF;
                full = ((src[p] << 14 | src[p + 1] << 6 | src[p + 2] >> 2) & 0x3FFFF) + 1;
                p += 5;
                Need(size < full);
            }
            Need(end - p >= size && full <= limit);
        }

        static Stream ReadStream(byte[] src, ref int p, int end, int limit, int depth)
        {
            int type, size, full;
            Need(depth <= MaxDepth);
            StreamHead(src, ref p, end, limit, out type, out size, out full);
            Seen("stream", type);
            int start = p;
            p += size;
            if (type == 0) return new Stream(src, start, size);
            var data = new byte[full];
            switch (type)
            {
                case 1: Tans(src, start, p, data); break;
                case 2: Huffman(src, start, p, data, false); break;
                case 3: Runs(src, start, p, data, depth); break;
                case 4: Huffman(src, start, p, data, true); break;
                case 5: Joined(src, start, p, data, depth); break;
                default: throw Damaged();
            }
            return new Stream(data, 0, full);
        }

        // ---- type 2 and 4: Huffman codes of 1 to 11 bits

        static readonly int[] FirstOfLength = { 0, 0, 0x2, 0x6, 0xE, 0x1E, 0x3E, 0x7E, 0xFE, 0x1FE, 0x2FE, 0x3FE };
        static readonly ushort[] Mirrored = MirrorTable();

        static ushort[] MirrorTable()
        {
            var t = new ushort[2048];
            for (int i = 0; i < t.Length; i++)
                for (int b = 0; b < 11; b++)
                    if ((i >> b & 1) != 0) t[i] |= (ushort)(1 << (10 - b));
            return t;
        }

        static void Huffman(byte[] src, int p, int end, byte[] dst, bool halves)
        {
            var bits = new BitReader(src, p, end, false);
            var symbols = new byte[1280];
            var next = (int[])FirstOfLength.Clone();
            int n;
            if (!bits.Bit()) n = CodeLengthsOld(bits, symbols, next);
            else
            {
                Need(!bits.Bit());
                n = CodeLengthsNew(bits, symbols, next);
            }
            p += bits.Used;
            if (n == 1)
            {
                Need(p == end);
                Fill(dst, 0, dst.Length, symbols[0]);
                return;
            }

            // table: the next 11 bits (first bit lowest) -> length of the code and its byte
            var table = new ushort[2048];
            int slot = 0;
            for (int len = 1; len <= 11; len++)
                for (int i = FirstOfLength[len]; i < next[len]; i++)
                {
                    int stop = slot + (1 << (11 - len));
                    Need(stop <= 2048);
                    for (; slot < stop; slot++) table[Mirrored[slot]] = (ushort)(len << 8 | symbols[i]);
                }
            Need(slot == 2048);

            if (!halves)
            {
                Need(end - p >= 3);
                int mid = p + 2 + U16(src, p);
                p += 2;
                Need(mid <= end);
                ThreeStreams(table, src, p, mid, end, dst, 0, dst.Length);
            }
            else
            {
                Need(end - p >= 6);
                int half = (dst.Length + 1) >> 1, second = p + 3 + U24(src, p);
                p += 3;
                Need(second <= end - 3 && second - p >= 2);
                int left = p + 2 + U16(src, p), right = second + 2 + U16(src, second);
                Need(left <= second && right <= end);
                ThreeStreams(table, src, p + 2, left, second, dst, 0, half);
                ThreeStreams(table, src, second + 2, right, end, dst, half, dst.Length);
            }
        }

        /// <summary>Three streams take turns: one from the front, one from the end backwards, one from the middle.</summary>
        static void ThreeStreams(ushort[] table, byte[] src, int front, int mid, int end, byte[] dst, int at, int stop)
        {
            int a = front * 8, b = 0, c = mid * 8, i, e;
            while (at < stop)
            {
                i = a >> 3;
                e = table[(src[i] | src[i + 1] << 8 | src[i + 2] << 16) >> (a & 7) & 0x7FF];
                dst[at++] = (byte)e;
                a += e >> 8;
                if (at == stop) break;
                i = end - 1 - (b >> 3);
                e = table[(src[i] | src[i - 1] << 8 | src[i - 2] << 16) >> (b & 7) & 0x7FF];
                dst[at++] = (byte)e;
                b += e >> 8;
                if (at == stop) break;
                i = c >> 3;
                e = table[(src[i] | src[i + 1] << 8 | src[i + 2] << 16) >> (c & 7) & 0x7FF];
                dst[at++] = (byte)e;
                c += e >> 8;
            }
            Need((a + 7) >> 3 == mid && ((c + 7) >> 3) + ((b + 7) >> 3) == end);
        }

        static int CodeLengthsOld(BitReader bits, byte[] symbols, int[] next)
        {
            if (bits.Bit())
            {
                Seen("lengths", 0);
                int extra = bits.Read(2), symbol = 0, count = 0, average = 32;
                bool gap = !bits.Bit();
                while (true)
                {
                    if (gap)
                    {
                        symbol += Run(bits);
                        if (symbol >= 256) break;
                    }
                    gap = true;
                    int run = Run(bits);
                    Need(symbol + run <= 256);
                    count += run;
                    for (; run > 0; run--)
                    {
                        int z = Zeros(bits.Peek());
                        Need(z <= 20 >> extra);
                        bits.Skip(z + 1);
                        int len = Unsign(z << extra | bits.Read(extra)) + ((average + 2) >> 2);
                        Need(len >= 1 && len <= 11);
                        average = len + ((3 * average + 2) >> 2);
                        symbols[next[len]++] = (byte)symbol++;
                    }
                    if (symbol == 256) break;
                }
                Need(symbol == 256 && count >= 2);
                return count;
            }
            Seen("lengths", 1);
            int n = bits.Read(8);
            Need(n > 0);
            if (n == 1)
            {
                symbols[0] = (byte)bits.Read(8);
                return 1;
            }
            int width = bits.Read(3);
            Need(width <= 4);
            for (int i = 0; i < n; i++)
            {
                byte symbol = (byte)bits.Read(8);
                int len = bits.Read(width) + 1;
                Need(len <= 11);
                symbols[next[len]++] = symbol;
            }
            return n;
        }

        static int Run(BitReader bits)
        {
            int z = Zeros(bits.Peek());
            Need(z < 8);
            return bits.Read(2 * z + 2) - 1;
        }

        static int CodeLengthsNew(BitReader bits, byte[] symbols, int[] next)
        {
            Seen("lengths", 2);
            int extra = bits.Read(2), count = bits.Read(8) + 1, gaps = Gaps(bits, count);
            var len = new int[count + gaps + 16];
            for (int i = 0; i < count + gaps; i++) len[i] = bits.Unary();
            for (int i = 0; i < count; i++) len[i] = len[i] << extra | bits.Read(extra);
            int sum = 30;
            for (int i = 0; i < count; i++)
            {
                int v = Unsign(len[i]);
                len[i] = v + (sum >> 2) + 1;
                Need(len[i] >= 1 && len[i] <= 11);
                sum += v;
            }
            int k = 0;
            foreach (Range r in Ranges(bits, count, gaps, len))
                for (int i = 0; i < r.Count; i++) symbols[next[len[k++]]++] = (byte)(r.First + i);
            return count;
        }

        struct Range { public int First, Count; }

        static int Gaps(BitReader bits, int count)
        {
            if (count == 256) return 0;
            int x = 2 * Math.Min(257 - count, count), width = HighestBit(x - 1) + 1, z = (1 << width) - x;
            int v = (int)(bits.Peek() >> (32 - width));
            if (v >> 1 >= z)
            {
                bits.Skip(width);
                return v - z;
            }
            bits.Skip(width - 1);
            return v >> 1;
        }

        /// <summary>Which byte values occur, as runs with gaps between them.</summary>
        static Range[] Ranges(BitReader bits, int count, int gaps, int[] widths)
        {
            var ranges = new Range[(gaps >> 1) + 1];
            int w = count, symbol = 0, used = 0;
            if ((gaps & 1) != 0) symbol = Gap(bits, widths[w++]);
            for (int i = 0; i < gaps >> 1; i++)
            {
                int v = widths[w++];
                Need(v < 9);
                ranges[i].First = symbol;
                ranges[i].Count = bits.Read(v) + (1 << v);
                used += ranges[i].Count;
                symbol += ranges[i].Count + Gap(bits, widths[w++]);
            }
            Need(symbol < 256 && used < count && symbol + count - used <= 256);
            ranges[gaps >> 1].First = symbol;
            ranges[gaps >> 1].Count = count - used;
            return ranges;
        }

        static int Gap(BitReader bits, int width)
        {
            Need(width < 8);
            return bits.Read(width + 1) + (1 << (width + 1)) - 1;
        }

        // ---- type 1: tANS

        struct TansEntry { public byte Symbol, Bits; public ushort Next; }

        static void Tans(byte[] src, int p, int end, byte[] dst)
        {
            Need(end - p >= 8 && dst.Length >= 5);
            var bits = new BitReader(src, p, end, false);
            Need(!bits.Bit());
            int log = bits.Read(2) + 8;
            var single = new int[256];
            var multi = new int[256];              // symbol << 16 | weight
            int singles = 0, multis = 0;
            TansWeights(bits, log, single, ref singles, multi, ref multis);
            p += bits.Used;
            TansEntry[] table = TansTable(log, single, singles, multi, multis);

            int f = p * 8, b = 0, mask = (1 << log) - 1, stop = dst.Length - 5;
            var state = new int[5];
            for (int i = 0; i < 5; i++) state[i] = (i & 1) == 0 ? Low(src, ref f, log) : LowBack(src, end, ref b, log);
            for (int at = 0, turn = 0; at < stop; at++)
            {
                int s = turn < 5 ? turn : turn - 5;
                TansEntry e = table[state[s] & mask];
                dst[at] = e.Symbol;
                state[s] = e.Next + (turn < 5 ? Low(src, ref f, e.Bits) : LowBack(src, end, ref b, e.Bits));
                if (++turn == 10) turn = 0;
            }
            Need(((f + 7) >> 3) + ((b + 7) >> 3) == end);
            for (int i = 0; i < 5; i++)
            {
                Need(state[i] < 256);
                dst[stop + i] = (byte)state[i];
            }
        }

        static int Low(byte[] src, ref int pos, int n)
        {
            int i = pos >> 3, v = (src[i] | src[i + 1] << 8 | src[i + 2] << 16) >> (pos & 7) & ((1 << n) - 1);
            pos += n;
            return v;
        }

        static int LowBack(byte[] src, int end, ref int pos, int n)
        {
            int i = end - 1 - (pos >> 3), v = (src[i] | src[i - 1] << 8 | src[i - 2] << 16) >> (pos & 7) & ((1 << n) - 1);
            pos += n;
            return v;
        }

        static void TansWeights(BitReader bits, int log, int[] single, ref int singles, int[] multi, ref int multis)
        {
            int total = 1 << log;
            if (bits.Bit())
            {
                Seen("weights", 1);
                int q = bits.Read(3), count = bits.Read(8) + 1;
                Need(count >= 2);
                int gaps = Gaps(bits, count);
                var rice = new int[count + gaps + 16];
                for (int i = 0; i < count + gaps; i++) rice[i] = bits.Unary();
                int k = 0, average = 6, sum = 0;
                foreach (Range r in Ranges(bits, count, gaps, rice))
                    for (int i = 0; i < r.Count; i++)
                    {
                        int extra = q + rice[k++];
                        Need(extra <= 15);
                        int v = bits.Read(extra) + (1 << extra) - (1 << q);
                        int quarter = average >> 2, limit = 2 * quarter;
                        if (v <= limit) v = quarter + Unsign(v);
                        if (limit > v) limit = v;
                        v++;
                        average += limit - quarter;
                        if (v == 1) single[singles++] = r.First + i;
                        else
                        {
                            Need(v >= 2 && v <= total);
                            multi[multis++] = (r.First + i) << 16 | v;
                        }
                        sum += v;
                    }
                Need(sum == total);
                return;
            }
            Seen("weights", 0);
            int n = bits.Read(3) + 1, width = bits.Read(HighestBit(log) + 1), weight = 0, used = 0;
            Need(width > 0 && width <= log);
            var seen = new bool[256];
            int symbol;
            for (; n > 0; n--)
            {
                symbol = bits.Read(8);
                weight += bits.Read(width);
                Need(!seen[symbol] && weight > 0);
                seen[symbol] = true;
                if (weight == 1) single[singles++] = symbol;
                else multi[multis++] = symbol << 16 | weight;
                used += weight;
            }
            symbol = bits.Read(8);
            Need(!seen[symbol] && total - used >= weight && total - used > 1);
            multi[multis++] = symbol << 16 | (total - used);
            Array.Sort(single, 0, singles);
            Array.Sort(multi, 0, multis);
        }

        static TansEntry[] TansTable(int log, int[] single, int singles, int[] multi, int multis)
        {
            int total = 1 << log, left = total - singles;
            var table = new TansEntry[total];
            for (int i = 0; i < singles; i++)
            {
                table[left + i].Symbol = (byte)single[i];
                table[left + i].Bits = (byte)log;
            }
            // the others are dealt out over four interleaved quarters
            var at = new int[4];
            for (int i = 1; i < 4; i++) at[i] = at[i - 1] + (left >> 2) + ((left & 3) >= i ? 1 : 0);
            int sum = 0;
            for (int m = 0; m < multis; m++)
            {
                int weight = multi[m] & 0xFFFF;
                byte symbol = (byte)(multi[m] >> 16);
                if (weight > 4)
                {
                    int high = HighestBit(weight), bits = log - high, add = 1 << bits;
                    int next = (total - 1) & (weight << bits), wide = (1 << (high + 1)) - weight;
                    for (int j = 0; j < 4; j++)
                    {
                        int n = (weight + ((sum - j - 1) & 3)) >> 2;
                        for (; n > 0; n--)
                        {
                            if (wide == 0)
                            {
                                bits--;
                                add >>= 1;
                                next = 0;
                                wide = weight;      // from here on the shorter step holds to the end
                            }
                            TansEntry e;
                            e.Symbol = symbol;
                            e.Bits = (byte)bits;
                            e.Next = (ushort)next;
                            table[at[j]++] = e;
                            next += add;
                            wide--;
                        }
                    }
                }
                else
                {
                    int spots = ((1 << weight) - 1) << (sum & 3);
                    spots |= spots >> 4;
                    int w = weight;
                    for (int j = 0, n = weight; n > 0; j++)
                    {
                        if ((spots >> j & 1) == 0) continue;
                        n--;
                        int bits = log - HighestBit(w);
                        TansEntry e;
                        e.Symbol = symbol;
                        e.Bits = (byte)bits;
                        e.Next = (ushort)((total - 1) & (w++ << bits));
                        table[at[j]++] = e;
                    }
                }
                sum += weight;
            }
            return table;
        }

        // ---- type 3: runs of one byte

        static void Runs(byte[] src, int p, int end, byte[] dst, int depth)
        {
            if (end - p == 1)
            {
                Fill(dst, 0, dst.Length, src[p]);
                return;
            }
            Need(end - p > 1);
            byte[] data = src;
            int front = p + 1, back = end;
            if (src[p] != 0)
            {
                Stream head = ReadStream(src, ref p, end, MaxStream, depth + 1);      // the first part is packed itself
                front = 0;
                back = head.Length + end - p;
                data = new byte[back];
                Buffer.BlockCopy(head.Data, head.Start, data, 0, head.Length);
                Buffer.BlockCopy(src, p, data, head.Length, end - p);
                Seen("runs", 1);
            }
            int at = 0;
            byte value = 0;
            while (front < back)                    // bytes to copy from the front, commands from the back
            {
                int c = data[back - 1], copy = 0, run = 0;
                if (c == 0 || c >= 0x30)
                {
                    back--;
                    copy = ~c & 15;
                    run = c >> 4;
                }
                else if (c == 1)
                {
                    value = data[front++];
                    back--;
                    continue;
                }
                else
                {
                    Need(back - front >= 2);
                    int v = data[back - 2] | c << 8;
                    back -= 2;
                    if (c >= 0x10)
                    {
                        copy = v - 0x1000 & 0x3F;
                        run = v - 0x1000 >> 6;
                    }
                    else if (c >= 9) run = (v - 0x8FF) * 128;
                    else copy = (v - 0x1FF) * 64;
                }
                Need(copy <= back - front && copy + run <= dst.Length - at);
                Buffer.BlockCopy(data, front, dst, at, copy);
                front += copy;
                at += copy;
                Fill(dst, at, run, value);
                at += run;
            }
            Need(front == back && at == dst.Length);
        }

        // ---- type 5: several streams, one after the other or in pieces

        static void Joined(byte[] src, int p, int end, byte[] dst, int depth)
        {
            Need(end - p >= 6);
            int n = src[p] & 0x7F, at = 0;
            Need(n >= 2);
            if ((src[p] & 0x80) != 0)
            {
                Stream whole = Pieces(src, ref p, end, dst.Length, 1, depth + 1)[0];
                Buffer.BlockCopy(whole.Data, whole.Start, dst, 0, whole.Length);
                at = whole.Length;
            }
            else
            {
                Seen("joined", 0);
                for (p++; n > 0; n--)
                {
                    Stream s = ReadStream(src, ref p, end, dst.Length - at, depth + 1);
                    Buffer.BlockCopy(s.Data, s.Start, dst, at, s.Length);
                    at += s.Length;
                }
            }
            Need(at == dst.Length && p == end);
        }

        /// <summary>Several arrays put together from pieces of up to 63 streams.</summary>
        static Stream[] Pieces(byte[] src, ref int p, int end, int limit, int count, int depth)
        {
            Need(end - p >= 4 && (src[p] & 0x80) != 0);
            int n = src[p++] & 0x3F, total = 0;
            var result = new Stream[count];
            if (n == 0)
            {
                Seen("pieces", 0);
                for (int i = 0; i < count; i++)
                {
                    result[i] = ReadStream(src, ref p, end, limit - total, depth);
                    total += result[i].Length;
                }
                return result;
            }
            var pool = new Stream[n];
            for (int i = 0; i < n; i++)
            {
                pool[i] = ReadStream(src, ref p, end, limit - total, depth);
                total += pool[i].Length;
            }
            Need(end - p >= 3);
            int q = U16(src, p);
            p += 2;
            int type, size, entries, peek = p;
            StreamHead(src, ref peek, end, total, out type, out size, out entries);
            int lengths = entries - count;
            Need(lengths >= 1);
            Stream from = ReadStream(src, ref p, end, entries, depth), width;
            Need(from.Length == entries);
            var source = new int[entries];
            var log = new int[entries];
            bool together = (q & 0x8000) != 0;
            Seen("pieces", together ? 2 : 1);
            if (together)
            {
                lengths = entries;
                for (int i = 0; i < entries; i++)
                {
                    source[i] = from.Data[from.Start + i] & 15;
                    log[i] = from.Data[from.Start + i] >> 4;
                }
            }
            else
            {
                width = ReadStream(src, ref p, end, lengths, depth);
                Need(width.Length == lengths);
                for (int i = 0; i < entries; i++) source[i] = from.Data[from.Start + i];
                for (int i = 0; i < lengths; i++)
                {
                    log[i] = width.Data[width.Start + i];
                    Need(log[i] <= 16);
                }
            }
            size = q & 0x3FFF;
            Need(end - p >= size && source[entries - 1] == 0);
            var a = new BitReader(src, p, p + size, false);
            var b = new BitReader(src, p, p + size, true);
            p += size;
            for (int i = 0; i < lengths; i++) log[i] = (1 << log[i]) + ((i & 1) == 0 ? a : b).Read(log[i]);

            var all = new byte[total];
            int entry = 0, piece = 0, at = 0;
            for (int i = 0; i < count; i++)
            {
                int start = at, s;
                while ((s = source[entry++]) != 0)
                {
                    Need(s <= n && piece < lengths);
                    int len = log[piece++];
                    Need(len <= pool[s - 1].Length);
                    Buffer.BlockCopy(pool[s - 1].Data, pool[s - 1].Start, all, at, len);
                    pool[s - 1].Start += len;
                    pool[s - 1].Length -= len;
                    at += len;
                }
                if (together) piece++;
                result[i] = new Stream(all, start, at - start);
            }
            Need(entry == entries && piece == lengths && at == total);
            return result;
        }

        // ------------------------------------------------------------------ copying

        /// <summary>Copies literals; with a distance they are differences to the bytes that far back.</summary>
        static void Literals(byte[] from, ref int p, int end, byte[] dst, ref int at, int stop, int count, int back)
        {
            Need(count >= 0 && count <= stop - at && count <= end - p);
            if (back == 0)
            {
                if (count > 24) Buffer.BlockCopy(from, p, dst, at, count);
                else for (int i = 0; i < count; i++) dst[at + i] = from[p + i];
            }
            else
            {
                Need(back <= -8 || count <= -back);
                for (int i = at, e = at + count, q = p; i < e; i++, q++) dst[i] = (byte)(from[q] + dst[i + back]);
            }
            p += count;
            at += count;
        }

        /// <summary>
        /// Repeats earlier output; the distance is negative. The original copies 8 bytes at a time, so for a
        /// distance under 8 only as many bytes make sense. Newer versions of Oodle do write those.
        /// </summary>
        static void Match(byte[] dst, ref int at, int stop, int count, int back)
        {
            if (count == 0) return;
            Need(count > 0 && count <= stop - at && back < 0 && at + back >= 0 && (back <= -8 || count <= -back));
            if (back > -8) Seen("short distance", 0);
            if (count > 24 && count <= -back) Buffer.BlockCopy(dst, at + back, dst, at, count);
            else for (int i = at, e = at + count; i < e; i++) dst[i] = dst[i + back];
            at += count;
        }

        /// <summary>Distances and long lengths, read from both ends of what is left of the chunk.</summary>
        static void Distances(byte[] src, int p, int end, Stream codes, int scale, Stream low, Stream shorts,
                              out int[] distances, out int[] lengths)
        {
            var a = new BitReader(src, p, end, false);
            var b = new BitReader(src, p, end, true);
            int z = Zeros(b.Peek());
            Need(z <= 18);
            b.Skip(z);
            int longs = b.Read(z + 1) - 1;
            Need(longs <= 512);
            Seen("scale", Math.Min(scale, 2));
            distances = new int[codes.Length];
            for (int i = 0; i < distances.Length; i++)
            {
                BitReader r = (i & 1) == 0 ? a : b;
                int c = codes.Data[codes.Start + i];
                if (scale != 0)
                {
                    int n = c >> 3;
                    Need(n <= 26);
                    distances[i] = 8 - ((8 + (c & 7)) << n | r.Read(n));
                    if (scale > 1) distances[i] = distances[i] * scale - low.Data[low.Start + i];
                }
                else if (c < 0xF0)
                {
                    int n = (c >> 4) + 4;
                    distances[i] = -(((1 << n | r.Read(n)) << 4) + (c & 15) - 248);
                }
                else
                {
                    int n = c - 0xF0 + 4;
                    distances[i] = -(8322816 + ((1 << n | r.Read(n)) << 12) + r.Read(12));
                }
            }
            var big = new int[longs];
            for (int i = 0; i < longs; i++)
            {
                BitReader r = (i & 1) == 0 ? a : b;
                int n = Zeros(r.Peek());
                Need(n <= 12);
                r.Skip(n);
                big[i] = r.Read(n + 7) - 64;
            }
            Need(p + a.Used == end - b.Used);
            lengths = new int[shorts.Length];
            int next = 0;
            for (int i = 0; i < lengths.Length; i++)
            {
                int v = shorts.Data[shorts.Start + i];
                if (v == 255) v += big[next++];
                lengths[i] = v + 3;
            }
            Need(next == longs);
        }

        // ------------------------------------------------------------------ Kraken

        static void KrakenChunk(int mode, byte[] src, int p, int end, byte[] dst, int at, int count)
        {
            Need(mode <= 1 && end - p >= 13);
            Seen("kraken", mode);
            int stop = at + count;
            if (at == 0)
            {
                Buffer.BlockCopy(src, p, dst, 0, 8);
                p += 8;
                at = 8;
            }
            Stream literals = ReadStream(src, ref p, end, count, 0), commands = ReadStream(src, ref p, end, count, 0);
            Need(end - p >= 3);
            int scale = 0;
            if ((src[p] & 0x80) != 0) scale = src[p++] - 127;
            Stream codes = ReadStream(src, ref p, end, commands.Length, 0), low = new Stream();
            if (scale > 1)
            {
                low = ReadStream(src, ref p, end, codes.Length, 0);
                Need(low.Length == codes.Length);
            }
            Stream shorts = ReadStream(src, ref p, end, count >> 2, 0);
            int[] distances, lengths;
            Distances(src, p, end, codes, scale, low, shorts, out distances, out lengths);

            int lit = literals.Start, d = 0, l = 0, back = -8, r1 = -8, r2 = -8;     // back is the newest of the three
            for (int c = commands.Start; c < commands.End; c++)
            {
                int f = commands.Data[c], n = f & 3, match = f >> 2 & 15;
                if (n == 3) n = lengths[l++];
                Literals(literals.Data, ref lit, literals.End, dst, ref at, stop, n, mode == 0 ? back : 0);
                switch (f >> 6)
                {
                    case 0: break;
                    case 1: n = r1; r1 = back; back = n; break;
                    case 2: n = r2; r2 = r1; r1 = back; back = n; break;
                    default: r2 = r1; r1 = back; back = distances[d++]; break;
                }
                Match(dst, ref at, stop, match == 15 ? 14 + lengths[l++] : match + 2, back);
            }
            Need(d == distances.Length && l == lengths.Length && literals.End - lit == stop - at);
            Literals(literals.Data, ref lit, literals.End, dst, ref at, stop, stop - at, mode == 0 ? back : 0);
        }

        // ------------------------------------------------------------------ Mermaid and Selkie

        static void MermaidChunk(int mode, byte[] src, int p, int end, byte[] dst, int begin, int count)
        {
            Need(mode <= 1 && end - p >= 10);
            Seen("mermaid", mode);
            int skip = 0;
            if (begin == 0)
            {
                Buffer.BlockCopy(src, p, dst, 0, 8);
                p += 8;
                skip = 8;
            }
            Stream literals = ReadStream(src, ref p, end, count, 0), commands = ReadStream(src, ref p, end, count, 0);
            int split = commands.Length;
            if (count > 0x10000)
            {
                Need(end - p >= 2);
                split = U16(src, p);
                p += 2;
                Need(split <= commands.Length);
            }
            Need(end - p >= 2);
            int[] near;
            int n = U16(src, p);
            p += 2;
            if (n == 0xFFFF)
            {
                Seen("near", 1);
                Stream hi = ReadStream(src, ref p, end, count >> 1, 0), lo = ReadStream(src, ref p, end, count >> 1, 0);
                Need(hi.Length == lo.Length);
                near = new int[hi.Length];
                for (int i = 0; i < near.Length; i++) near[i] = lo.Data[lo.Start + i] | hi.Data[hi.Start + i] << 8;
            }
            else
            {
                Need(end - p >= 2 * n);
                near = new int[n];
                for (int i = 0; i < n; i++, p += 2) near[i] = U16(src, p);
            }
            Need(end - p >= 3);
            int sizes = U24(src, p), n1 = sizes >> 12, n2 = sizes & 0xFFF;
            p += 3;
            if (n1 == 0xFFF) { n1 = U16(src, p); p += 2; }
            if (n2 == 0xFFF) { n2 = U16(src, p); p += 2; }
            int[] far1 = FarDistances(src, ref p, end, n1, begin), far2 = FarDistances(src, ref p, end, n2, begin + 0x10000);

            // what is left of the chunk are the long lengths
            int lit = literals.Start, ni = 0, back = -8;
            for (int half = 0; half < 2 && count > 0; half++)
            {
                int size = Math.Min(count, 0x10000), stop = begin + size, at = begin + skip, fi = 0;
                int[] far = half == 0 ? far1 : far2;
                int c = commands.Start + (half == 0 ? 0 : split), last = half == 0 ? commands.Start + split : commands.End;
                skip = 0;
                while (c < last)
                {
                    int f = commands.Data[c++];
                    if (f >= 24)
                    {
                        Literals(literals.Data, ref lit, literals.End, dst, ref at, stop, f & 7, mode == 0 ? back : 0);
                        if (f < 0x80) back = -near[ni++];
                        Match(dst, ref at, stop, f >> 3 & 15, back);
                    }
                    else if (f > 2)
                    {
                        back = begin - far[fi++] - at;
                        Match(dst, ref at, stop, f + 5, back);
                    }
                    else
                    {
                        Need(p < end);
                        int len = src[p++];
                        if (len > 251)
                        {
                            Need(end - p >= 2);
                            len += U16(src, p) * 4;
                            p += 2;
                        }
                        if (f == 0) Literals(literals.Data, ref lit, literals.End, dst, ref at, stop, len + 64, mode == 0 ? back : 0);
                        else if (f == 1)
                        {
                            back = -near[ni++];
                            Match(dst, ref at, stop, len + 91, back);
                        }
                        else
                        {
                            back = begin - far[fi++] - at;
                            Match(dst, ref at, stop, len + 29, back);
                        }
                    }
                }
                Literals(literals.Data, ref lit, literals.End, dst, ref at, stop, stop - at, mode == 0 ? back : 0);
                begin = stop;
                count -= size;
            }
            Need(p == end);
        }

        static int[] FarDistances(byte[] src, ref int p, int end, int n, int offset)
        {
            Need(end - p >= 3 * n);
            var far = new int[n];
            for (int i = 0; i < n; i++)
            {
                Need(end - p >= 3);
                far[i] = U24(src, p);
                p += 3;
                if (offset >= 0xC00000 - 1 && far[i] >= 0xC00000)
                {
                    Need(p < end);
                    far[i] += src[p++] << 22;
                }
                Need(far[i] <= offset);
            }
            return far;
        }

        // ------------------------------------------------------------------ Leviathan

        static void LeviathanChunk(int mode, byte[] src, int p, int end, byte[] dst, int at, int count)
        {
            Need(mode <= 5 && end - p >= 13);
            Seen("leviathan", mode);
            int begin = at, stop = at + count;
            if (at == 0)
            {
                Buffer.BlockCopy(src, p, dst, 0, 8);
                p += 8;
                at = 8;
            }
            int scale = 0;
            if ((src[p] & 0x80) != 0) scale = src[p++] - 127;
            Stream codes = ReadStream(src, ref p, end, count / 3, 0), low = new Stream();
            if (scale > 1)
            {
                low = ReadStream(src, ref p, end, count / 3, 0);
                Need(low.Length == codes.Length);
            }
            Stream shorts = ReadStream(src, ref p, end, count / 5, 0);
            Stream[] literals;
            if (mode <= 1) literals = new[] { ReadStream(src, ref p, end, count, 0) };
            else literals = Pieces(src, ref p, end, count, mode == 2 ? 2 : mode == 3 ? 4 : 16, 0);
            Need(p < end);
            Stream[] commands;                      // one list, or eight that take turns by position
            int left;
            if ((src[p] & 0x80) == 0)
            {
                commands = new[] { ReadStream(src, ref p, end, count, 0) };
                left = commands[0].Length;
            }
            else
            {
                Seen("commands", 8);
                Need(src[p++] == 0x83);
                commands = Pieces(src, ref p, end, count, 8, 0);
                left = 0;
                foreach (Stream s in commands) left += s.Length;
            }
            int turn = commands.Length - 1;
            int[] distances, lengths;
            Distances(src, p, end, codes, scale, low, shorts, out distances, out lengths);

            var lit = new Literal(mode, literals, begin);
            var recent = new int[7];
            for (int i = 0; i < 7; i++) recent[i] = -8;
            int d = 0, l = 0, lastLength = lengths.Length, back = -8;
            for (; left > 0; left--)
            {
                int c = at - begin & turn;
                Need(commands[c].Length > 0);
                int f = commands[c].Data[commands[c].Start++], n = f >> 3 & 3;
                commands[c].Length--;
                if (n == 3) n = lengths[l++] & 0xFFFFFF;
                lit.Copy(dst, ref at, stop, n, back);
                int which = f >> 5;
                back = which == 7 ? distances[d++] : recent[which];
                for (int i = Math.Min(which, 6); i > 0; i--) recent[i] = recent[i - 1];
                recent[0] = back;
                n = (f & 7) + 2;
                if (n == 9)
                {
                    Need(l < lastLength);
                    n = lengths[--lastLength] + 6;
                }
                Match(dst, ref at, stop, n, back);
            }
            Need(d == distances.Length && l == lastLength);
            lit.Copy(dst, ref at, stop, stop - at, back);
        }

        /// <summary>Leviathan's six ways to store literals.</summary>
        sealed class Literal
        {
            readonly int mode, begin, mask;
            readonly Stream[] from;

            public Literal(int mode, Stream[] from, int begin)
            {
                this.mode = mode;
                this.from = from;
                this.begin = begin;
                mask = from.Length - 1;
            }

            byte Next(int i)
            {
                Need(from[i].Length > 0);
                from[i].Length--;
                return from[i].Data[from[i].Start++];
            }

            public void Copy(byte[] dst, ref int at, int stop, int count, int back)
            {
                Need(count >= 0 && count <= stop - at);
                if (count == 0) return;
                switch (mode)
                {
                    case 2:                         // the first of every run has a list of its own
                        dst[at] = (byte)(Next(1) + dst[at + back]);
                        at++;
                        count--;
                        goto case 0;
                    case 0:
                    case 1:
                        int p = from[0].Start;
                        Literals(from[0].Data, ref p, from[0].End, dst, ref at, stop, count, mode == 1 ? 0 : back);
                        from[0].Length -= count;
                        from[0].Start = p;
                        break;
                    case 4:                         // 16 lists, chosen by the byte before
                        for (; count > 0; count--, at++) dst[at] = Next(dst[at - 1] >> 4);
                        break;
                    default:                        // 4 or 16 lists, chosen by the position
                        if (back > -8) Seen("short distance", 1);
                        for (; count > 0; count--, at++) dst[at] = (byte)(Next(at - begin & mask) + dst[at + back]);
                        break;
                }
            }
        }

        // ------------------------------------------------------------------ for the tests: which paths were taken

        [System.Diagnostics.Conditional("COUNT_PATHS")]
        static void Seen(string what, int kind)
        {
#if COUNT_PATHS
            string key = what + " " + kind;
            lock (Paths)
            {
                long n;
                Paths.TryGetValue(key, out n);
                Paths[key] = n + 1;
            }
#endif
        }
#if COUNT_PATHS
        public static readonly System.Collections.Generic.SortedDictionary<string, long> Paths =
            new System.Collections.Generic.SortedDictionary<string, long>();
#endif
    }
}
