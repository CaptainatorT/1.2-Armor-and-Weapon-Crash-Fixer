// Part of 1.2 Armor and Weapon Crash Fixer, Copyright (C) 2026 SerenWorks. GNU General Public License, version 3 or later, see LICENSE.txt.
//
// Reads .7z archives packed with LZMA, LZMA2 or not at all, which covers nearly every mod.
// Written after the public-domain documents of the LZMA SDK by Igor Pavlov (7zFormat.txt, lzma-specification.txt).
// Anything else (other methods, passwords) throws NotSupportedException, and another unpacker gets a try.

using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;

namespace MeshFixer
{
    static class SevenZip
    {
        // ------------------------------------------------------------------ the index at the end of the file

        sealed class Coder { public ulong Method; public byte[] Settings = new byte[0]; }

        sealed class Folder
        {
            public Coder Coder;
            public long Size;
            public uint? Sum;
            public long[] Sizes;                    // of the files in it
            public uint?[] Sums;
        }

        sealed class Index
        {
            public long PackedAt;
            public long[] PackedSizes = new long[0];
            public Folder[] Folders = new Folder[0];
        }

        sealed class Head
        {
            readonly byte[] b;
            int at;
            public Head(byte[] b) { this.b = b; }

            public byte Byte()
            {
                if (at >= b.Length) throw Damaged();
                return b[at++];
            }

            public byte[] Bytes(long n)
            {
                if (n < 0 || n > b.Length - at) throw Damaged();
                var r = new byte[n];
                Buffer.BlockCopy(b, at, r, 0, (int)n);
                at += (int)n;
                return r;
            }

            /// <summary>1 to 9 bytes; the ones at the top of the first byte say how many follow.</summary>
            public long Number()
            {
                int first = Byte(), mask = 0x80;
                ulong v = 0;
                for (int i = 0; i < 8; i++, mask >>= 1)
                {
                    if ((first & mask) == 0) return Whole(v + ((ulong)(first & (mask - 1)) << (8 * i)));
                    v |= (ulong)Byte() << (8 * i);
                }
                return Whole(v);
            }

            static long Whole(ulong v)
            {
                if (v > long.MaxValue) throw Damaged();
                return (long)v;
            }

            /// <summary>A number of things. Each of them, except perhaps the last, takes up room in the header.</summary>
            public int Count()
            {
                long n = Number();
                if (n > b.Length - at + 1) throw Damaged();
                return (int)n;
            }

            public bool[] Bits(int n)
            {
                var r = new bool[n];
                for (int i = 0, v = 0; i < n; i++)
                {
                    if ((i & 7) == 0) v = Byte();
                    r[i] = (v & 0x80 >> (i & 7)) != 0;
                }
                return r;
            }

            public bool[] BitsOrAll(int n)
            {
                if (Byte() == 0) return Bits(n);
                var r = new bool[n];
                for (int i = 0; i < n; i++) r[i] = true;
                return r;
            }

            public uint?[] Sums(int n)
            {
                bool[] known = BitsOrAll(n);
                var r = new uint?[n];
                for (int i = 0; i < n; i++)
                    if (known[i]) r[i] = BitConverter.ToUInt32(Bytes(4), 0);
                return r;
            }

            public void Expect(int id) { if (Byte() != id) throw Damaged(); }
        }

        static BadDataException Damaged() { return new BadDataException("the .7z file is damaged"); }

        static Index ReadIndex(Head h)
        {
            var index = new Index();
            int id = h.Byte();
            if (id == 6)                                            // where the packed data is
            {
                index.PackedAt = h.Number();
                index.PackedSizes = new long[h.Count()];
                while ((id = h.Byte()) != 0)
                {
                    if (id == 9) for (int i = 0; i < index.PackedSizes.Length; i++) index.PackedSizes[i] = h.Number();
                    else if (id == 10) h.Sums(index.PackedSizes.Length);
                    else throw Damaged();
                }
                id = h.Byte();
            }
            if (id == 7)                                            // how it is packed
            {
                h.Expect(11);
                index.Folders = new Folder[h.Count()];
                if (h.Byte() != 0) throw new NotSupportedException();
                for (int i = 0; i < index.Folders.Length; i++) index.Folders[i] = ReadFolder(h);
                h.Expect(12);
                foreach (Folder f in index.Folders) f.Size = h.Number();
                while ((id = h.Byte()) != 0)
                {
                    if (id != 10) throw Damaged();
                    uint?[] sums = h.Sums(index.Folders.Length);
                    for (int i = 0; i < sums.Length; i++) index.Folders[i].Sum = sums[i];
                }
                id = h.Byte();
            }
            foreach (Folder f in index.Folders)
            {
                f.Sizes = new[] { f.Size };
                f.Sums = new[] { f.Sum };
            }
            if (id == 8)                                            // which files are in it
            {
                id = h.Byte();
                if (id == 13)
                {
                    foreach (Folder f in index.Folders)
                    {
                        f.Sizes = new long[h.Count()];
                        f.Sums = new uint?[f.Sizes.Length];
                    }
                    id = h.Byte();
                }
                foreach (Folder f in index.Folders)
                {
                    long left = f.Size;
                    for (int i = 0; i < f.Sizes.Length; i++)
                    {
                        f.Sizes[i] = i == f.Sizes.Length - 1 ? left : id == 9 ? h.Number() : 0;
                        left -= f.Sizes[i];
                        if (left < 0) throw Damaged();
                    }
                    if (f.Sizes.Length == 1) f.Sums[0] = f.Sum;
                }
                if (id == 9) id = h.Byte();
                if (id == 10)
                {
                    int unknown = 0;
                    foreach (Folder f in index.Folders)
                        if (f.Sizes.Length != 1 || f.Sum == null) unknown += f.Sizes.Length;
                    uint?[] sums = h.Sums(unknown);
                    int k = 0;
                    foreach (Folder f in index.Folders)
                        if (f.Sizes.Length != 1 || f.Sum == null)
                            for (int i = 0; i < f.Sizes.Length; i++) f.Sums[i] = sums[k++];
                    id = h.Byte();
                }
                if (id != 0) throw Damaged();
                id = h.Byte();
            }
            if (id != 0) throw Damaged();
            return index;
        }

        static Folder ReadFolder(Head h)
        {
            if (h.Number() != 1) throw new NotSupportedException();             // several methods one after the other
            int kind = h.Byte();
            if ((kind & 0x10) != 0 || (kind & 0x0F) > 8) throw new NotSupportedException();
            var coder = new Coder();
            foreach (byte b in h.Bytes(kind & 0x0F)) coder.Method = coder.Method << 8 | b;
            if ((kind & 0x20) != 0) coder.Settings = h.Bytes(h.Number());
            if (coder.Method != 0 && coder.Method != 0x21 && coder.Method != 0x030101) throw new NotSupportedException();
            return new Folder { Coder = coder };
        }

        // ------------------------------------------------------------------ unpacking

        sealed class Entry { public string Name; public bool Empty, File; public DateTime? Time; }

        public static void Unpack(string archive, string folder, CancellationToken cancel)
        {
            using (var f = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                var start = new byte[32];
                if (f.Read(start, 0, 32) != 32 || Sum(start, 12, 20) != BitConverter.ToUInt32(start, 8)) throw Damaged();
                long at = BitConverter.ToInt64(start, 12), size = BitConverter.ToInt64(start, 20);
                if (size == 0) return;
                if (at < 0 || size < 0 || size > 0x20000000 || at > f.Length - 32 || size > f.Length - 32 - at) throw Damaged();
                var head = new byte[size];
                f.Position = 32 + at;
                if (f.Read(head, 0, head.Length) != head.Length || Sum(head, 0, head.Length) != BitConverter.ToUInt32(start, 28)) throw Damaged();
                var h = new Head(head);
                int id = h.Byte();
                for (int i = 0; id == 23 && i < 4; i++)                         // the index itself is packed
                {
                    Index packed = ReadIndex(h);
                    if (packed.Folders.Length != 1 || packed.Folders[0].Size > 0x20000000) throw Damaged();
                    var m = new MemoryStream();
                    Decode(f, packed, 0, new Pieces(new Stream[] { m }, packed.Folders[0]), cancel);
                    h = new Head(m.ToArray());
                    id = h.Byte();
                }
                if (id != 1) throw Damaged();
                Files(f, h, folder, cancel);
            }
        }

        static void Files(FileStream f, Head h, string folder, CancellationToken cancel)
        {
            int id = h.Byte();
            if (id == 2)
            {
                while (h.Byte() != 0) h.Bytes(h.Number());
                id = h.Byte();
            }
            if (id == 3) throw new NotSupportedException();
            var index = new Index();
            if (id == 4)
            {
                index = ReadIndex(h);
                id = h.Byte();
            }
            if (id == 0) return;
            if (id != 5) throw Damaged();
            var entries = new Entry[h.Count()];
            for (int i = 0; i < entries.Length; i++) entries[i] = new Entry { File = true };
            while ((id = h.Byte()) != 0)
            {
                var p = new Head(h.Bytes(h.Number()));
                if (id == 14)
                {
                    bool[] empty = p.Bits(entries.Length);
                    for (int i = 0; i < empty.Length; i++) entries[i].File = !(entries[i].Empty = empty[i]);
                }
                else if (id == 15)
                {
                    var empty = Array.FindAll(entries, e => e.Empty);
                    bool[] file = p.Bits(empty.Length);
                    for (int i = 0; i < file.Length; i++) empty[i].File = file[i];
                }
                else if (id == 17)
                {
                    if (p.Byte() != 0) throw new NotSupportedException();
                    foreach (Entry e in entries)
                    {
                        var s = new StringBuilder();
                        for (int c; (c = p.Byte() | p.Byte() << 8) != 0; ) s.Append((char)c);
                        e.Name = s.ToString();
                    }
                }
                else if (id == 20)
                {
                    bool[] known = p.BitsOrAll(entries.Length);
                    if (p.Byte() != 0) throw new NotSupportedException();
                    for (int i = 0; i < known.Length; i++)
                        if (known[i])
                        {
                            long t = BitConverter.ToInt64(p.Bytes(8), 0);
                            if (t > 0 && t < DateTime.MaxValue.ToFileTimeUtc()) entries[i].Time = DateTime.FromFileTimeUtc(t);
                        }
                }
            }

            int next = 0;
            for (int k = 0; k <= index.Folders.Length; k++)
            {
                int n = k < index.Folders.Length ? index.Folders[k].Sizes.Length : 0;
                var paths = new List<Entry>();
                while (next < entries.Length && (entries[next].Empty || paths.Count < n))
                {
                    Entry e = entries[next++];
                    if (string.IsNullOrEmpty(e.Name)) throw Damaged();
                    string path = Unpacker.Inside(folder, e.Name);
                    if (!e.File) Directory.CreateDirectory(path);
                    else if (e.Empty)
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(path));
                        File.WriteAllBytes(path, new byte[0]);
                    }
                    else paths.Add(e);
                }
                if (paths.Count != n) throw Damaged();
                if (n == 0) continue;
                var open = new Stream[n];
                try
                {
                    for (int i = 0; i < n; i++)
                    {
                        string path = Unpacker.Inside(folder, paths[i].Name);
                        Directory.CreateDirectory(Path.GetDirectoryName(path));
                        open[i] = new Late(path);
                    }
                    Decode(f, index, k, new Pieces(open, index.Folders[k]), cancel);
                }
                finally
                {
                    foreach (Stream s in open)
                        if (s != null) s.Dispose();
                }
                foreach (Entry e in paths)
                    if (e.Time != null) File.SetLastWriteTimeUtc(Unpacker.Inside(folder, e.Name), e.Time.Value);
            }
            if (next != entries.Length) throw Damaged();
        }

        static void Decode(FileStream f, Index index, int folder, Pieces to, CancellationToken cancel)
        {
            if (folder >= index.PackedSizes.Length) throw Damaged();
            long at = 32 + index.PackedAt;
            for (int i = 0; i < folder; i++) at += index.PackedSizes[i];
            long size = index.PackedSizes[folder];
            if (at < 0 || size < 0 || at > f.Length || size > f.Length - at) throw Damaged();
            var from = new Input(f, at, size, cancel);
            Folder d = index.Folders[folder];
            byte[] s = d.Coder.Settings;
            if (d.Coder.Method == 0)
            {
                var buffer = new byte[1 << 16];
                for (long left = d.Size; left > 0; )
                {
                    int n = (int)Math.Min(left, buffer.Length);
                    from.Read(buffer, n);
                    to.Write(buffer, 0, n);
                    left -= n;
                }
            }
            else if (d.Coder.Method == 0x21)
            {
                if (s.Length != 1 || s[0] > 40) throw Damaged();
                long dictionary = s[0] == 40 ? uint.MaxValue : (2L | s[0] & 1) << (s[0] / 2 + 11);
                Lzma.Chunks(from, new Window(to, Math.Min(dictionary, d.Size)), d.Size);
            }
            else
            {
                if (s.Length != 5) throw Damaged();
                var lzma = new Lzma(from, new Window(to, Math.Min(BitConverter.ToUInt32(s, 1), d.Size)));
                lzma.Settings(s[0]);
                lzma.Reset();
                lzma.Begin();
                lzma.Decode(d.Size);
            }
            to.Finish();
        }

        // ------------------------------------------------------------------ in and out

        /// <summary>A file that is only created when something is written to it.</summary>
        sealed class Late : Stream
        {
            readonly string path;
            FileStream file;
            public Late(string path) { this.path = path; }
            public override void Write(byte[] b, int at, int n)
            {
                if (file == null) file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 16);
                file.Write(b, at, n);
            }
            public void Done()
            {
                Write(new byte[0], 0, 0);
                file.Dispose();
            }
            protected override void Dispose(bool disposing)
            {
                if (file != null) file.Dispose();
                base.Dispose(disposing);
            }
            public override bool CanRead { get { return false; } }
            public override bool CanSeek { get { return false; } }
            public override bool CanWrite { get { return true; } }
            public override long Length { get { throw new NotSupportedException(); } }
            public override long Position { get { throw new NotSupportedException(); } set { throw new NotSupportedException(); } }
            public override void Flush() { }
            public override int Read(byte[] b, int at, int n) { throw new NotSupportedException(); }
            public override long Seek(long o, SeekOrigin s) { throw new NotSupportedException(); }
            public override void SetLength(long n) { throw new NotSupportedException(); }
        }

        /// <summary>Deals the unpacked data out to the files it belongs to, and checks their sums.</summary>
        public sealed class Pieces
        {
            readonly Stream[] files;
            readonly long[] sizes;
            readonly uint?[] sums;
            int i;
            long done;
            uint sum = uint.MaxValue;

            internal Pieces(Stream[] files, object folder)
            {
                this.files = files;
                sizes = ((Folder)folder).Sizes;
                sums = ((Folder)folder).Sums;
                Close();
            }

            void Close()                            // also takes care of files without content
            {
                while (i < sizes.Length && done == sizes[i])
                {
                    if (sums[i] != null && sums[i] != ~sum) throw Damaged();
                    var late = files[i] as Late;
                    if (late != null) late.Done();
                    i++;
                    done = 0;
                    sum = uint.MaxValue;
                }
            }

            public void Write(byte[] b, int at, int n)
            {
                while (n > 0)
                {
                    if (i == sizes.Length) throw Damaged();
                    int part = (int)Math.Min(n, sizes[i] - done);
                    files[i].Write(b, at, part);
                    sum = Add(sum, b, at, part);
                    at += part;
                    n -= part;
                    done += part;
                    Close();
                }
            }

            public void Finish() { if (i != sizes.Length) throw Damaged(); }
        }

        static readonly uint[] Table = MakeTable();

        static uint[] MakeTable()
        {
            var t = new uint[256];
            for (uint i = 0; i < 256; i++)
            {
                uint v = i;
                for (int k = 0; k < 8; k++) v = (v & 1) != 0 ? v >> 1 ^ 0xEDB88320 : v >> 1;
                t[i] = v;
            }
            return t;
        }

        static uint Add(uint sum, byte[] b, int at, int n)
        {
            for (int end = at + n; at < end; at++) sum = Table[(byte)(sum ^ b[at])] ^ sum >> 8;
            return sum;
        }

        static uint Sum(byte[] b, int at, int n) { return ~Add(uint.MaxValue, b, at, n); }

        public sealed class Input
        {
            readonly FileStream file;
            readonly CancellationToken cancel;
            readonly byte[] buffer = new byte[1 << 16];
            int at, end;
            long left;

            public Input(FileStream file, long start, long size, CancellationToken cancel)
            {
                this.file = file;
                this.cancel = cancel;
                file.Position = start;
                left = size;
            }

            public byte Next()
            {
                if (at == end) Fill();
                return buffer[at++];
            }

            void Fill()
            {
                cancel.ThrowIfCancellationRequested();
                end = file.Read(buffer, 0, (int)Math.Min(left, buffer.Length));
                at = 0;
                left -= end;
                if (end == 0) throw Damaged();
            }

            public void Read(byte[] to, int n)
            {
                for (int done = 0; done < n; )
                {
                    if (at == end) Fill();
                    int part = Math.Min(n - done, end - at);
                    Buffer.BlockCopy(buffer, at, to, done, part);
                    at += part;
                    done += part;
                }
            }
        }

        /// <summary>The unpacked data that can still be referred to.</summary>
        public sealed class Window
        {
            readonly Pieces to;
            readonly byte[] b;
            int at, saved;
            long total;                             // since the last reset

            public Window(Pieces to, long size)
            {
                if (size > 0x7FFFFFC7) throw new NotSupportedException();
                this.to = to;
                b = new byte[Math.Max(size, 4096)];
            }

            public long Total { get { return total; } }
            public void Reset() { total = 0; }

            public void Put(byte v)
            {
                b[at++] = v;
                total++;
                if (at == b.Length) Save();
            }

            public void Put(byte[] from, int n) { for (int i = 0; i < n; i++) Put(from[i]); }

            /// <summary>The byte that many places back; 0 is the last one.</summary>
            public byte Back(uint distance)
            {
                if (distance >= total || distance >= b.Length) throw Damaged();
                long i = at - 1L - distance;
                return b[i < 0 ? i + b.Length : i];
            }

            public void Copy(uint distance, int n)
            {
                if (distance >= total || distance >= b.Length) throw Damaged();
                long back = at - 1L - distance;
                int from = (int)(back < 0 ? back + b.Length : back);
                total += n;
                for (; n > 0; n--)
                {
                    b[at++] = b[from++];
                    if (from == b.Length) from = 0;
                    if (at == b.Length) Save();
                }
            }

            public void Save()
            {
                to.Write(b, saved, at - saved);
                if (at == b.Length) at = 0;
                saved = at;
            }
        }

        // ------------------------------------------------------------------ LZMA

        public sealed class Lzma
        {
            readonly Input from;
            readonly Window window;
            uint range, code, rep0, rep1, rep2, rep3;
            int state, lc, lp, pb;
            ushort[] literals;
            readonly ushort[] isMatch = new ushort[12 << 4], isRep = new ushort[12], isRep0 = new ushort[12], isRep1 = new ushort[12], isRep2 = new ushort[12],
                isLong = new ushort[12 << 4], slots = new ushort[4 << 6], far = new ushort[115], align = new ushort[16];
            readonly ushort[] length = new ushort[2 + (16 << 3) * 2 + 256], repLength = new ushort[2 + (16 << 3) * 2 + 256];

            public Lzma(Input from, Window window) { this.from = from; this.window = window; }

            public void Settings(int v)
            {
                if (v >= 225) throw Damaged();
                lc = v % 9;
                lp = v / 9 % 5;
                pb = v / 45;
                literals = new ushort[0x300 << (lc + lp)];
            }

            public void Reset()
            {
                if (literals == null) throw Damaged();
                foreach (ushort[] a in new[] { literals, isMatch, isRep, isRep0, isRep1, isRep2, isLong, slots, far, align, length, repLength })
                    for (int i = 0; i < a.Length; i++) a[i] = 1024;
                state = 0;
                rep0 = rep1 = rep2 = rep3 = 0;
            }

            public void Begin()
            {
                if (from.Next() != 0) throw Damaged();
                range = uint.MaxValue;
                code = 0;
                for (int i = 0; i < 4; i++) code = code << 8 | from.Next();
            }

            int Bit(ushort[] odds, int i)
            {
                uint p = odds[i], bound = (range >> 11) * p;
                int bit;
                if (code < bound)
                {
                    odds[i] = (ushort)(p + (2048 - p >> 5));
                    range = bound;
                    bit = 0;
                }
                else
                {
                    odds[i] = (ushort)(p - (p >> 5));
                    code -= bound;
                    range -= bound;
                    bit = 1;
                }
                if (range < 1 << 24)
                {
                    range <<= 8;
                    code = code << 8 | from.Next();
                }
                return bit;
            }

            int Tree(ushort[] odds, int at, int bits)
            {
                int m = 1;
                for (int i = 0; i < bits; i++) m = m << 1 | Bit(odds, at + m);
                return m - (1 << bits);
            }

            int TreeBack(ushort[] odds, int at, int bits)
            {
                int m = 1, v = 0;
                for (int i = 0; i < bits; i++)
                {
                    int b = Bit(odds, at + m);
                    m = m << 1 | b;
                    v |= b << i;
                }
                return v;
            }

            uint Direct(int bits)
            {
                uint v = 0;
                for (; bits > 0; bits--)
                {
                    range >>= 1;
                    uint b = code >= range ? 1u : 0u;
                    if (b != 0) code -= range;
                    v = v << 1 | b;
                    if (range < 1 << 24)
                    {
                        range <<= 8;
                        code = code << 8 | from.Next();
                    }
                }
                return v;
            }

            int Length(ushort[] odds, int position)
            {
                if (Bit(odds, 0) == 0) return Tree(odds, 2 + (position << 3), 3);
                if (Bit(odds, 1) == 0) return 8 + Tree(odds, 2 + (16 << 3) + (position << 3), 3);
                return 16 + Tree(odds, 2 + (16 << 3) * 2, 8);
            }

            uint Distance(int len)
            {
                int slot = Tree(slots, Math.Min(len, 3) << 6, 6);
                if (slot < 4) return (uint)slot;
                int bits = (slot >> 1) - 1;
                uint d = (uint)(2 | slot & 1) << bits;
                if (slot < 14) return d + (uint)TreeBack(far, (int)d - slot, bits);
                return d + (Direct(bits - 4) << 4) + (uint)TreeBack(align, 0, 4);
            }

            /// <summary>Unpacks this many bytes.</summary>
            public void Decode(long left)
            {
                while (left > 0)
                {
                    int position = (int)(window.Total & (1 << pb) - 1), len;
                    if (Bit(isMatch, (state << 4) + position) == 0)
                    {
                        int before = window.Total > 0 ? window.Back(0) : 0, symbol = 1;
                        int at = 0x300 * ((int)(window.Total & (1 << lp) - 1) << lc | before >> 8 - lc);
                        if (state >= 7)
                        {
                            int match = window.Back(rep0);
                            do
                            {
                                int m = match >> 7 & 1;
                                match <<= 1;
                                int b = Bit(literals, at + (1 + m << 8) + symbol);
                                symbol = symbol << 1 | b;
                                if (m != b) break;
                            } while (symbol < 0x100);
                        }
                        while (symbol < 0x100) symbol = symbol << 1 | Bit(literals, at + symbol);
                        window.Put((byte)symbol);
                        state = state < 4 ? 0 : state < 10 ? state - 3 : state - 6;
                        left--;
                        continue;
                    }
                    if (Bit(isRep, state) != 0)
                    {
                        if (Bit(isRep0, state) == 0)
                        {
                            if (Bit(isLong, (state << 4) + position) == 0)
                            {
                                state = state < 7 ? 9 : 11;
                                window.Put(window.Back(rep0));
                                left--;
                                continue;
                            }
                        }
                        else
                        {
                            uint d;
                            if (Bit(isRep1, state) == 0) d = rep1;
                            else
                            {
                                if (Bit(isRep2, state) == 0) d = rep2;
                                else
                                {
                                    d = rep3;
                                    rep3 = rep2;
                                }
                                rep2 = rep1;
                            }
                            rep1 = rep0;
                            rep0 = d;
                        }
                        len = Length(repLength, position);
                        state = state < 7 ? 8 : 11;
                    }
                    else
                    {
                        rep3 = rep2;
                        rep2 = rep1;
                        rep1 = rep0;
                        len = Length(length, position);
                        state = state < 7 ? 7 : 10;
                        rep0 = Distance(len);
                        if (rep0 == uint.MaxValue) throw Damaged();             // an end mark before the end
                    }
                    len += 2;
                    if (len > left) throw Damaged();
                    window.Copy(rep0, len);
                    left -= len;
                }
                window.Save();
            }

            /// <summary>LZMA2: LZMA in chunks of up to 2 MB, with chunks in between that are not packed.</summary>
            public static void Chunks(Input from, Window window, long left)
            {
                var lzma = new Lzma(from, window);
                var plain = new byte[1 << 16];
                for (int c; (c = from.Next()) != 0; )
                {
                    if (c < 0x80)
                    {
                        if (c > 2) throw Damaged();
                        if (c == 1) window.Reset();
                        int n = (from.Next() << 8 | from.Next()) + 1;
                        if (n > left) throw Damaged();
                        from.Read(plain, n);
                        window.Put(plain, n);
                        window.Save();
                        left -= n;
                        continue;
                    }
                    int size = ((c & 0x1F) << 16 | from.Next() << 8 | from.Next()) + 1;
                    from.Next();                                                // the packed size, which follows from the rest
                    from.Next();
                    if (size > left) throw Damaged();
                    if (c >= 0xE0) window.Reset();
                    if (c >= 0xC0) lzma.Settings(from.Next());
                    if (c >= 0xA0) lzma.Reset();
                    lzma.Begin();
                    lzma.Decode(size);
                    left -= size;
                }
                if (left != 0) throw Damaged();
            }
        }
    }
}
