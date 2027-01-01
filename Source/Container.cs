// Part of 1.2 Armor and Weapon Crash Fixer, Copyright (C) 2026 SerenWorks. GNU General Public License, version 3 or later, see LICENSE.txt.
//
// Reads the game's containers: .utoc (the index) and .ucas (the data).
// Nothing is written here. Corrected blocks are collected and go behind the end of the .ucas when a copy is saved.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace MeshFixer
{
    sealed class Container : IDisposable
    {
        const int Package = 1;                      // the kind of chunk that holds an .uasset
        const string Magic = "-==--==--==--==-";

        readonly byte[] toc;
        readonly FileStream data;
        readonly long dataLength;
        readonly int ids, spans, blocks, blockCount, blockSize, directory, directorySize;
        readonly string[] methods;
        readonly MemoryStream added = new MemoryStream();
        readonly SortedDictionary<int, byte[]> changed = new SortedDictionary<int, byte[]>();
        int cached = -1;
        byte[] cache;

        public readonly int Count;

        public Container(string utoc)
        {
            toc = File.ReadAllBytes(utoc);
            if (toc.Length < 144 || Encoding.ASCII.GetString(toc, 0, 16) != Magic)
                throw new BadDataException("the .utoc file is not a container index");
            int version = toc[16];
            if (version < 3 || version > 5)
                throw new BadDataException("container version " + version + ", this program reads 3 to 5");
            if ((toc[80] & 2) != 0) throw new BadDataException("the container is encrypted");
            if ((toc[80] & 4) != 0) throw new BadDataException("the container is signed");
            if (BitConverter.ToUInt32(toc, 52) != 1) throw new BadDataException("the container is split over several files");
            long at = Size(20), chunks = Size(24), count = Size(28), methodCount = Size(36), methodLength = Size(40);
            if (Size(32) != 12) throw new BadDataException("the container index has an unknown form");
            blockSize = Size(44);
            directorySize = Size(48);
            Count = (int)chunks;
            blockCount = (int)count;
            ids = (int)at;
            at += 12 * chunks;
            spans = (int)at;
            at += 10 * chunks;
            if (version >= 4) at += 4L * Size(84);
            if (version >= 5) at += 4L * Size(96);
            blocks = (int)at;
            at += 12 * count;
            long names = at;
            at += methodCount * methodLength;
            directory = (int)at;
            if (at + directorySize > toc.Length || blockSize <= 0 || methodCount > 100)
                throw new BadDataException("the container index is damaged");
            methods = new string[methodCount + 1];
            methods[0] = "None";
            for (int i = 1; i < methods.Length; i++)
                methods[i] = Encoding.ASCII.GetString(toc, (int)(names + (i - 1) * methodLength), (int)methodLength).TrimEnd('\0');

            string ucas = Path.ChangeExtension(utoc, ".ucas");
            if (!File.Exists(ucas)) throw new BadDataException("the .ucas file that belongs to it is missing");
            data = new FileStream(ucas, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            dataLength = data.Length;
        }

        int Size(int at)
        {
            uint v = BitConverter.ToUInt32(toc, at);
            if (v > int.MaxValue) throw new BadDataException("the container index is damaged");
            return (int)v;
        }

        public void Dispose()
        {
            if (data != null) data.Dispose();
        }

        // ------------------------------------------------------------------ chunks

        public bool IsPackage(int chunk) { return toc[ids + 12 * chunk + 11] == Package; }

        /// <summary>Where a chunk starts in the unpacked data; five bytes, highest first.</summary>
        long Start(int chunk) { return Five(spans + 10 * chunk); }

        public long Length(int chunk) { return Five(spans + 10 * chunk + 5); }

        long Five(int at)
        {
            return (long)toc[at] << 32 | (long)toc[at + 1] << 24 | (long)toc[at + 2] << 16 | (long)toc[at + 3] << 8 | toc[at + 4];
        }

        /// <summary>A part of a chunk. Only the blocks it lies in are unpacked.</summary>
        public byte[] Read(int chunk, long from, int count)
        {
            long at = Start(chunk) + from;
            if (from < 0 || count < 0 || from > Length(chunk) - count || at > (long)blockCount * blockSize - count)
                throw new BadDataException("a file in the container is cut off");
            var result = new byte[count];
            for (int done = 0; done < count; )
            {
                byte[] block = Block(at / blockSize);
                int skip = (int)(at % blockSize), n = Math.Min(count - done, block.Length - skip);
                if (n <= 0) throw new BadDataException("a file in the container is cut off");
                Buffer.BlockCopy(block, skip, result, done, n);
                done += n;
                at += n;
            }
            return result;
        }

        // ------------------------------------------------------------------ blocks

        byte[] Block(long number)
        {
            if (number >= blockCount) throw new BadDataException("the container index is damaged");
            int i = (int)number;
            byte[] block;
            if (changed.TryGetValue(i, out block)) return block;
            if (i == cached) return cache;
            int e = blocks + 12 * i;
            long at = BitConverter.ToUInt32(toc, e) | (long)toc[e + 4] << 32;
            int packed = toc[e + 5] | toc[e + 6] << 8 | toc[e + 7] << 16, size = toc[e + 8] | toc[e + 9] << 8 | toc[e + 10] << 16;
            byte[] raw = Raw(at, packed);
            string method = toc[e + 11] < methods.Length ? methods[toc[e + 11]] : "?";
            if (size > blockSize) throw new BadDataException("the container index is damaged");
            if (method == "None")
            {
                if (packed < size) throw new BadDataException("the container index is damaged");
                Array.Resize(ref raw, size);
                block = raw;
            }
            else if (method.Equals("Oodle", StringComparison.OrdinalIgnoreCase)) block = Kraken.Decode(raw, size);
            else if (method.Equals("Zlib", StringComparison.OrdinalIgnoreCase)) block = Inflate(raw, size);
            else throw new BadDataException("it is packed with " + method + ", which this program cannot unpack");
            cached = i;
            return cache = block;
        }

        byte[] Raw(long at, int count)
        {
            var raw = new byte[count];
            if (at >= dataLength)                   // one of ours
            {
                long start = at - dataLength;
                if (start + count > added.Length) throw new BadDataException("the .ucas file is shorter than its index says");
                Buffer.BlockCopy(added.GetBuffer(), (int)start, raw, 0, count);
                return raw;
            }
            data.Position = at;
            for (int done = 0, n; done < count; done += n)
            {
                n = data.Read(raw, done, count - done);
                if (n == 0) throw new BadDataException("the .ucas file is shorter than its index says");
            }
            return raw;
        }

        static byte[] Inflate(byte[] packed, int size)
        {
            var result = new byte[size];
            try
            {
                using (var s = new DeflateStream(new MemoryStream(packed, 2, packed.Length - 2), CompressionMode.Decompress))
                    for (int done = 0, n; done < size; done += n)
                        if ((n = s.Read(result, done, size - done)) == 0) throw new BadDataException("the compressed data is damaged");
            }
            catch (InvalidDataException) { throw new BadDataException("the compressed data is damaged"); }
            catch (ArgumentException) { throw new BadDataException("the compressed data is damaged"); }
            return result;
        }

        // ------------------------------------------------------------------ changes

        /// <summary>Changes bytes in a chunk, in memory only.</summary>
        public void Change(int chunk, long from, byte[] value)
        {
            for (int k = 0; k < value.Length; k++)
            {
                long at = Start(chunk) + from + k;
                int i = (int)(at / blockSize);
                if (!changed.ContainsKey(i)) changed[i] = (byte[])Block(i).Clone();
                changed[i][at % blockSize] = value[k];
            }
        }

        /// <summary>Puts the changed blocks, not compressed, behind the end of the .ucas and enters them in the index.</summary>
        public void Commit()
        {
            foreach (var c in changed)
            {
                Align();
                long at = dataLength + added.Length;
                int e = blocks + 12 * c.Key, size = c.Value.Length;
                Buffer.BlockCopy(BitConverter.GetBytes(at), 0, toc, e, 5);
                Buffer.BlockCopy(BitConverter.GetBytes(size), 0, toc, e + 5, 3);
                Buffer.BlockCopy(BitConverter.GetBytes(size), 0, toc, e + 8, 3);
                toc[e + 11] = 0;
                added.Write(c.Value, 0, size);
                Align();
            }
            changed.Clear();
            cached = -1;
        }

        void Align()
        {
            while ((dataLength + added.Length) % 16 != 0) added.WriteByte(0);
        }

        /// <summary>The .utoc as it has to be saved.</summary>
        public byte[] Index { get { return toc; } }

        /// <summary>What has to be saved behind the end of the old .ucas.</summary>
        public byte[] Added { get { return added.ToArray(); } }

        // ------------------------------------------------------------------ names

        /// <summary>Chunk number -> file name without the ending, from the directory at the end of the index. It may be missing.</summary>
        public Dictionary<int, string> Names()
        {
            var names = new Dictionary<int, string>();
            if (directorySize == 0) return names;
            try
            {
                int at = directory;
                Text(ref at);                                               // where the game mounts it
                at += 4 + 16 * Entries(at, 16);                             // folders
                int files = Entries(at, 12), first = at + 4;
                at = first + 12 * files;
                var texts = new string[Entries(at, 4)];
                at += 4;
                for (int i = 0; i < texts.Length; i++) texts[i] = Text(ref at);
                for (int i = 0; i < files; i++)
                    names[Size(first + 12 * i + 8)] = Plain(texts[Size(first + 12 * i)]);
            }
            catch (Exception e)
            {
                if (!(e is ArgumentException || e is IndexOutOfRangeException || e is OverflowException || e is BadDataException)) throw;
            }
            return names;                                                   // they are only there to be shown
        }

        static string Plain(string name)
        {
            int dot = name.LastIndexOf('.');
            return new string(Array.ConvertAll((dot > 0 ? name.Substring(0, dot) : name).ToCharArray(), c => char.IsControl(c) ? '?' : c));
        }

        /// <summary>The length of a list, if there is room for it.</summary>
        int Entries(int at, int size)
        {
            int n = Size(at);
            if (n > (toc.Length - at) / size) throw new BadDataException("the container index is damaged");
            return n;
        }

        string Text(ref int at)
        {
            int n = BitConverter.ToInt32(toc, at);
            at += 4;
            string s = n < 0 ? Encoding.Unicode.GetString(toc, at, -2 * n) : Encoding.UTF8.GetString(toc, at, n);
            at += n < 0 ? -2 * n : n;
            return s.TrimEnd('\0');
        }
    }
}
