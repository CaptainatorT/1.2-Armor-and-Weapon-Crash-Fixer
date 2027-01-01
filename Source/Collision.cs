// Part of 1.2 Armor and Weapon Crash Fixer, Copyright (C) 2026 SerenWorks. GNU General Public License, version 3 or later, see LICENSE.txt.
//
// Finds the collision data in a file of the game and tells which version of the game it was made for.
//
// Every mesh carries a "body setup", its collision. Part of it is the "body instance", a list of settings that are stored by
// position and without names. Patch 1.2 (game version 1.512.105) put three new settings into that list, at 21, 22 and 23.
// Since then everything that used to be at 21 and up is three places further on. A mesh from before says "21 = name of the
// collision profile", the game reads a one-byte switch there, loses its place and stops with "Bad name index".
//
// The cure is to say 24 where the old file says 21. The list only says how many positions to skip, so one number changes.

using System;
using System.Collections.Generic;
using System.Text;

namespace MeshFixer
{
    /// <summary>One file of the game: its names and its objects.</summary>
    sealed class Package
    {
        public struct Export
        {
            public string Name;
            public ulong Class;
            public long Start, Size;                // counted from the start of the file
        }

        const int HeadSize = 52, ExportSize = 72;
        const uint WithoutNames = 0x2000;           // the settings are stored by position

        public readonly string[] Names;
        public readonly Export[] Exports;
        public readonly bool ByPosition;

        public Package(Container c, int chunk)
        {
            long length = c.Length(chunk);
            if (length < HeadSize + 4) throw new BadDataException("a file is too short");
            byte[] d = c.Read(chunk, 0, (int)Math.Min(length, 0x10000));
            uint size = BitConverter.ToUInt32(d, 4);
            if (size > length || size < HeadSize) throw new BadDataException("a file has an unknown header");
            if (size > d.Length) d = c.Read(chunk, 0, (int)size);
            ByPosition = (BitConverter.ToUInt32(d, 16) & WithoutNames) != 0;
            try
            {
                Names = ReadNames(d, BitConverter.ToUInt32(d, 0) != 0 ? VersionInfo(d) : HeadSize);
                int first = BitConverter.ToInt32(d, 32), n = (BitConverter.ToInt32(d, 36) - first) / ExportSize;
                if (first < 0 || n > (d.Length - first) / ExportSize) throw new BadDataException("a file has an unknown header");
                Exports = new Export[n];
                for (int i = 0, at = first; i < n; i++, at += ExportSize)
                {
                    int number = BitConverter.ToInt32(d, at + 20);
                    Exports[i].Start = size + BitConverter.ToInt64(d, at);
                    Exports[i].Size = BitConverter.ToInt64(d, at + 8);
                    Exports[i].Name = Names[BitConverter.ToInt32(d, at + 16) & 0x3FFFFFFF] + (number > 0 ? "_" + (number - 1) : "");
                    Exports[i].Class = BitConverter.ToUInt64(d, at + 32);
                }
            }
            catch (Exception e)
            {
                if (!(e is ArgumentException || e is IndexOutOfRangeException || e is OverflowException)) throw;
                throw new BadDataException("a file has an unknown header");
            }
        }

        /// <summary>Some files say which engine version made them. The names stand behind that.</summary>
        static int VersionInfo(byte[] d)
        {
            int custom = BitConverter.ToInt32(d, HeadSize + 16);
            return checked(HeadSize + 20 + 20 * custom);
        }

        static string[] ReadNames(byte[] d, int at)
        {
            int n = BitConverter.ToInt32(d, at);
            if (n > d.Length / 10) throw new BadDataException("a file has an unknown header");
            var names = new string[n];
            if (n == 0) return names;
            int lengths = checked(at + 16 + 8 * n);
            at = lengths + 2 * n;
            for (int i = 0; i < n; i++)
            {
                int a = d[lengths + 2 * i], size = (a & 0x7F) << 8 | d[lengths + 2 * i + 1];
                if ((a & 0x80) != 0)
                {
                    at += at & 1;
                    names[i] = Encoding.Unicode.GetString(d, at, 2 * size);
                    at += 2 * size;
                }
                else
                {
                    names[i] = Encoding.ASCII.GetString(d, at, size);
                    at += size;
                }
            }
            return names;
        }
    }

    enum State
    {
        Fine,           // reads as 1.2, and only as 1.2
        Either,         // has none of the settings that moved
        Unsure,         // reads both ways, but means something else each way
        Old,            // reads only as the older version: this is what crashes
        Unknown         // reads neither way
    }

    /// <summary>The collision of one mesh, or of one bone.</summary>
    sealed class Body
    {
        public State State;
        public string Reason;                       // what the game stumbles over
        public int At;                              // where the number to change is
        public ushort Value;                        // and what it has to be; 0 = nothing can be changed
    }

    static class Collision
    {
        public const ulong BodySetup = 0x6623523DEF01A2F7;              // of a mesh, /Script/Engine.BodySetup
        public const ulong SkeletalBodySetup = 0x7E606950971DB15A;      // of a bone, /Script/Engine.SkeletalBodySetup
        const int FirstMoved = 21, MovedBy = 3;

        public static bool Is(ulong type) { return type == BodySetup || type == SkeletalBodySetup; }

        // ------------------------------------------------------------------ what the settings are

        delegate void Setting(Reader r);

        static Setting Bytes(int n) { return r => r.Skip(n); }
        static Setting Group(params Setting[] settings) { return r => r.Settings(settings); }
        static Setting List(Setting item)
        {
            return r =>
            {
                uint n = r.Number();
                if (n > 1000000) throw new BadDataException("a list of " + n + " entries");
                for (; n > 0; n--) item(r);
            };
        }
        static Setting[] Join(params Setting[][] parts)
        {
            var all = new List<Setting>();
            foreach (Setting[] p in parts) all.AddRange(p);
            return all.ToArray();
        }
        static Setting[] Times(int n, Setting s)
        {
            var all = new Setting[n];
            for (int i = 0; i < n; i++) all[i] = s;
            return all;
        }

        static readonly Setting Flag = Bytes(1), Number = Bytes(4), Vector = Bytes(24), Name = r => r.Name();
        static readonly Setting Other = r => { throw new BadDataException("a kind of shape this program does not know"); };

        // the shapes a collision is made of
        static readonly Setting[] Shape = { Number, Name, Flag, Flag };                     // rest offset, name, mass, collision on or off
        static readonly Setting Transform = Group(Bytes(32), Vector, Vector);
        static readonly Setting Sphere = Group(Join(new[] { Vector, Number }, Shape));
        static readonly Setting Box = Group(Join(new[] { Vector, Vector, Number, Number, Number }, Shape));
        static readonly Setting Capsule = Group(Join(new[] { Vector, Vector, Number, Number }, Shape));
        static readonly Setting Tapered = Group(Join(new[] { Vector, Vector, Number, Number, Number }, Shape));
        static readonly Setting Convex = Group(Join(new[] { List(Vector), List(Number), Bytes(49), Transform }, Shape));
        static readonly Setting Geometry = Group(List(Sphere), List(Box), List(Capsule), List(Convex), List(Tapered), Other, Other);

        static readonly Setting Slope = Group(Flag, Number);
        static readonly Setting Responses = Group(Bytes(9), List(Group(Name, Flag)));

        // the body instance, before and since patch 1.2
        static readonly Setting[] Head = Times(21, Flag);                                   // 0 to 20
        static readonly Setting[] Added = { Flag, Flag, Number };                           // one-way interaction, own time step on or off, time step
        static readonly Setting[] Tail =
        {
            Name, Flag, Flag, Responses,                                                    // profile, solver steps (2), responses
            Number, Number, Number, Number, Vector, Vector, Number, Vector, Slope,          // depenetration, mass, damping (2), plane, center, scale, inertia
            Number, Number, Number, Number, Number,                                         // material, spin, sleep, stability, blend
            Flag, Flag, Flag, Flag, Flag, Flag, Flag, Flag                                  // simulation, own mass, gravity and so on
        };
        static readonly Setting[] Before = Join(Head, Tail), Since = Join(Head, Added, Tail);

        static readonly Setting Animation = Group(Name, Group(Join(new[] { Name, Flag }, Times(6, Number))));
        static readonly Setting[] OfBone = { Flag, List(Animation) };                       // what only a bone has stands in front

        static Setting[] Setup(bool bone, Setting instance)
        {
            Setting[] all = Join(new[] { Geometry }, Times(9, Flag), new[] { Number, Slope, instance, Vector, Name, Flag, Flag, Flag });
            return bone ? Join(OfBone, all) : all;
        }

        // ------------------------------------------------------------------ reading them the way the game does

        struct Span { public int At, First, Count; public ushort Value; }

        sealed class Reader
        {
            readonly byte[] data;
            readonly int names;
            public int At;
            public List<Span> Spans;                // of the list read last

            public Reader(byte[] data, int names) { this.data = data; this.names = names; }

            public void Skip(int n)
            {
                if (n < 0 || n > data.Length - At) throw new BadDataException("the collision data ends too early");
                At += n;
            }

            public uint Number()
            {
                Skip(4);
                return BitConverter.ToUInt32(data, At - 4);
            }

            public void Name()
            {
                uint i = Number();
                if ((i & 0x3FFFFFFF) >= names) throw new BadDataException("Bad name index " + i + "/" + names);
                Skip(4);
            }

            /// <summary>A list says which positions it holds, then which of those are zero, then the values of the others.</summary>
            public void Settings(Setting[] settings)
            {
                var spans = new List<Span>();
                int zeros = 0, position = 0;
                while (true)
                {
                    Skip(2);
                    ushort v = BitConverter.ToUInt16(data, At - 2);
                    position += v & 0x7F;
                    spans.Add(new Span { At = At - 2, First = position, Count = v >> 9, Value = v });
                    position += v >> 9;
                    if ((v & 0x80) != 0) zeros += v >> 9;
                    if ((v & 0x100) != 0) break;
                    if (spans.Count > 32) throw new BadDataException("the list of settings has no end");
                }
                int mask = At, bit = 0;
                if (zeros > 0) Skip(zeros <= 8 ? 1 : zeros <= 16 ? 2 : 4 * ((zeros + 31) / 32));
                foreach (Span s in spans)
                    for (int i = 0; i < s.Count; i++)
                    {
                        if (s.First + i >= settings.Length) throw new BadDataException("setting " + (s.First + i) + " does not exist");
                        bool zero = false;
                        if ((s.Value & 0x80) != 0)
                        {
                            zero = (data[mask + (bit >> 3)] >> (bit & 7) & 1) != 0;
                            bit++;
                        }
                        if (!zero) settings[s.First + i](this);
                    }
                Spans = spans;
            }
        }

        /// <summary>Reads a whole body setup. Returns the settings of its body instance, or throws.</summary>
        static List<Span> Read(byte[] data, int names, bool bone, Setting[] layout)
        {
            var found = new List<Span>();
            var r = new Reader(data, names);
            r.Settings(Setup(bone, q =>
            {
                q.Settings(layout);
                found = q.Spans;
            }));
            if (r.Number() != 0) r.Skip(16);                                                // id of the object
            r.Skip(16);                                                                     // id of the collision
            uint cooked = r.Number(), has = r.Number(), formats = r.Number();
            bool good = cooked == 1 && has <= 1 && formats == has;
            if (good && has == 1)                                                           // the collision mesh, which this program leaves alone
            {
                r.Name();
                r.Number();
                good = r.Number() == 4;                                                     // it is made of 4-byte numbers
            }
            else good = good && r.At == data.Length;
            if (!good) throw new BadDataException("something else follows the settings");
            return found;
        }

        public static Body Check(byte[] data, int names, bool bone)
        {
            List<Span> old = null, now = null;
            var body = new Body { Reason = "" };
            try { now = Read(data, names, bone, Since); }
            catch (BadDataException e) { body.Reason = e.Message; }
            try { old = Read(data, names, bone, Before); }
            catch (BadDataException e) { if (now == null) body.Reason += "; read as the older version: " + e.Message; }

            if (now == null) body.State = old == null ? State.Unknown : State.Old;
            else body.State = old == null ? State.Fine : old.Exists(s => s.First + s.Count > FirstMoved) ? State.Unsure : State.Either;
            if (body.State == State.Old || body.State == State.Unsure)
            {
                // the first entry that reaches 21 has to skip three more
                Span s = old.Find(x => x.First + x.Count > FirstMoved);
                if (s.Count > 0 && s.First >= FirstMoved && (s.Value & 0x7F) + MovedBy <= 0x7F)
                {
                    body.At = s.At;
                    body.Value = (ushort)(s.Value + MovedBy);
                }
            }
            return body;
        }
    }
}
