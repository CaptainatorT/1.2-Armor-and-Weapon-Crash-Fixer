// Part of 1.2 Armor and Weapon Crash Fixer, Copyright (C) 2026 SerenWorks. GNU General Public License, version 3 or later, see LICENSE.txt.
//
// A mod: a folder, some loose files or a downloaded archive. Checks it and saves a corrected copy as a .zip.
// The mod itself is only read.

using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text.RegularExpressions;

namespace MeshFixer
{
    /// <summary>One mesh (or bone) with collision.</summary>
    sealed class Finding
    {
        public string File, Part, Reason;
        public State State;
        public bool Fixable;

        public int Chunk;
        public Package Package;
        public Package.Export Export;
        public Body Body;
    }

    /// <summary>One container of a mod after the check.</summary>
    sealed class Checked
    {
        // Collision profiles of the engine. A blueprint that names one has collision settings of its own.
        static readonly HashSet<string> Profiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "NoCollision", "BlockAll", "OverlapAll", "BlockAllDynamic", "OverlapAllDynamic", "IgnoreOnlyPawn", "OverlapOnlyPawn", "Pawn",
            "Spectator", "CharacterMesh", "PhysicsActor", "Destructible", "InvisibleWall", "InvisibleWallDynamic", "Trigger", "Ragdoll", "Vehicle"
        };

        public string Name, Index, Problem;                     // Index = path of the .utoc, Problem = why it could not be read
        public readonly List<Finding> Findings = new List<Finding>();
        public readonly List<string> Elsewhere = new List<string>();        // blueprints with collision settings
        public readonly List<KeyValuePair<string, string>> Unread = new List<KeyValuePair<string, string>>();   // file and reason
        public byte[] NewIndex, Added;                          // set if there is something to correct

        public bool Crashes { get { return Findings.Any(f => f.State == State.Old); } }

        public static Checked Check(string utoc, Action<double> progress)
        {
            var result = new Checked { Name = Path.GetFileNameWithoutExtension(utoc), Index = utoc };
            try
            {
                using (var c = new Container(utoc)) result.Look(c, progress);
            }
            catch (BadDataException e) { result.Problem = e.Message; }
            catch (IOException e) { result.Problem = e.Message; }
            catch (UnauthorizedAccessException e) { result.Problem = e.Message; }
            if (result.Problem != null) result.NewIndex = result.Added = null;
            return result;
        }

        void Look(Container c, Action<double> progress)
        {
            Dictionary<int, string> names = c.Names();
            for (int i = 0; i < c.Count; i++)
            {
                if ((i & 15) == 0) progress((double)i / c.Count);
                if (!c.IsPackage(i)) continue;
                string file;
                file = names.TryGetValue(i, out file) && file.Length > 0 ? file : "file " + i;
                try
                {
                    var p = new Package(c, i);
                    bool any = false;
                    foreach (Package.Export e in p.Exports)
                    {
                        if (!Collision.Is(e.Class)) continue;
                        any = true;
                        Body b = Read(c, i, p, e);
                        Findings.Add(new Finding
                        {
                            File = file, Part = e.Name, State = b.State, Reason = b.Reason, Fixable = b.Value != 0,
                            Chunk = i, Package = p, Export = e, Body = b
                        });
                    }
                    if (!any && p.ByPosition && p.Names.Any(Profiles.Contains)) Elsewhere.Add(file);
                }
                catch (BadDataException e) { Unread.Add(new KeyValuePair<string, string>(file, e.Message)); }
            }

            // Some data can be read both ways. The rest of the same file tells which way is right, or else the other files.
            State? all = Meant(Findings);
            foreach (var file in Findings.GroupBy(f => f.Chunk).ToList())
            {
                State meant = Meant(file) ?? all ?? State.Fine;
                foreach (Finding f in file)
                    if (f.State == State.Unsure) f.State = meant;
            }

            List<Finding> todo = Findings.FindAll(f => f.State == State.Old && f.Fixable);
            if (todo.Count == 0) return;
            foreach (Finding f in todo) c.Change(f.Chunk, f.Export.Start + f.Body.At, BitConverter.GetBytes(f.Body.Value));
            c.Commit();
            foreach (Finding f in todo)                         // read the corrected data once more
            {
                State now = Read(c, f.Chunk, f.Package, f.Export).State;
                if (now != State.Fine && now != State.Unsure) throw new BadDataException("the corrected copy of " + f.File + " does not read cleanly");
            }
            NewIndex = c.Index;
            Added = c.Added;
        }

        static State? Meant(IEnumerable<Finding> findings)
        {
            bool old = findings.Any(f => f.State == State.Old), fine = findings.Any(f => f.State == State.Fine);
            return old == fine ? (State?)null : old ? State.Old : State.Fine;
        }

        static Body Read(Container c, int chunk, Package p, Package.Export e)
        {
            if (!p.ByPosition) return new Body { State = State.Either, Reason = "" };       // stored with names, so nothing can move
            if (e.Size > 100000000) throw new BadDataException("the collision data is too large");
            return Collision.Check(c.Read(chunk, e.Start, (int)e.Size), p.Names.Length, e.Class == Collision.SkeletalBodySetup);
        }
    }

    sealed class Mod
    {
        public struct Item { public string Relative, Full; }

        public string Name;
        public readonly List<Item> Files = new List<Item>();

        // ------------------------------------------------------------------ where a mod comes from

        public static Mod FromFolder(string folder, string name)
        {
            string root = Path.GetFullPath(folder).TrimEnd('\\', '/') + "\\";
            var mod = new Mod { Name = name };
            var todo = new Stack<string>();
            todo.Push(root);
            while (todo.Count > 0)
            {
                string here = todo.Pop();
                foreach (string f in Directory.GetFiles(here)) mod.Files.Add(new Item { Relative = f.Substring(root.Length), Full = f });
                foreach (string d in Directory.GetDirectories(here))
                    if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) == 0) todo.Push(d);      // a link may lead in circles
                if (mod.Files.Count > 100000) throw new BadDataException("there are too many files in this folder for a mod");
            }
            mod.Files.Sort((a, b) => string.Compare(a.Relative, b.Relative, StringComparison.OrdinalIgnoreCase));
            return mod;
        }

        /// <summary>A .pak, .ucas or .utoc: the three belong together, so one of them is enough.</summary>
        public static Mod FromFile(string file)
        {
            string start = Path.ChangeExtension(file, null);
            var mod = new Mod { Name = Regex.Replace(Path.GetFileName(start), "_P$", "") };
            foreach (string e in new[] { ".pak", ".ucas", ".utoc" })
                if (File.Exists(start + e)) mod.Files.Add(new Item { Relative = Path.GetFileName(start) + e, Full = start + e });
            return mod;
        }

        public IEnumerable<string> Containers
        {
            get { return Files.Where(f => Has(f.Full, ".utoc")).Select(f => f.Full); }
        }

        public IEnumerable<string> Archives
        {
            get { return Files.Where(f => IsArchive(f.Full)).Select(f => f.Full); }
        }

        public static bool IsArchive(string file) { return Has(file, ".zip") || Has(file, ".7z") || Has(file, ".rar"); }

        public static bool IsPart(string file) { return Has(file, ".utoc") || Has(file, ".ucas") || Has(file, ".pak"); }

        static bool Has(string file, string end) { return file.EndsWith(end, StringComparison.OrdinalIgnoreCase); }

        /// <summary>The name of a download without the numbers Nexus Mods adds and without the browser's copy mark.</summary>
        public static string CleanName(string name)
        {
            string s = Regex.Replace(name, @"( ?\(\d+\))$", "");
            string t = Regex.Replace(s, @"(-\d+)+-\d{10}$", "");
            t = Regex.Replace(t, @" \d+ \S+ \d{4}-\d\d-\d\dT\d\d-\d\dZ \w+$", "");
            return t.Length == 0 ? name : t;
        }

        // ------------------------------------------------------------------ saving

        /// <summary>Saves the whole mod with the corrections. Returns the path of the new file; nothing is overwritten.</summary>
        public string Save(string folder, IEnumerable<Checked> containers, Action<double> progress)
        {
            Directory.CreateDirectory(folder);
            string name = Name + " (1.2 fix)", target = Path.Combine(folder, name + ".zip");
            for (int i = 2; File.Exists(target); i++) target = Path.Combine(folder, name + " " + i + ".zip");

            var indexes = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            var added = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            foreach (Checked c in containers)
                if (c.NewIndex != null)
                {
                    indexes[c.Index] = c.NewIndex;
                    added[Path.ChangeExtension(c.Index, ".ucas")] = c.Added;
                }

            long total = Files.Sum(f => new FileInfo(f.Full).Length) + 1, done = 0;
            string part = target + ".part";
            try
            {
                using (var zip = new ZipArchive(new FileStream(part, FileMode.Create), ZipArchiveMode.Create))
                    foreach (Item f in Files)
                    {
                        ZipArchiveEntry e = zip.CreateEntry(f.Relative.Replace('\\', '/'), CompressionLevel.Fastest);
                        DateTime time = File.GetLastWriteTime(f.Full);
                        if (time.Year >= 1980 && time.Year < 2108) e.LastWriteTime = time;
                        using (Stream to = e.Open())
                        {
                            byte[] other;
                            if (indexes.TryGetValue(f.Full, out other)) to.Write(other, 0, other.Length);
                            else
                                using (var from = new FileStream(f.Full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                                {
                                    var buffer = new byte[1 << 20];
                                    for (int n; (n = from.Read(buffer, 0, buffer.Length)) > 0; done += n)
                                    {
                                        to.Write(buffer, 0, n);
                                        progress((double)done / total);
                                    }
                                }
                            if (added.TryGetValue(f.Full, out other)) to.Write(other, 0, other.Length);
                        }
                    }
                File.Move(part, target);
            }
            finally
            {
                if (File.Exists(part)) File.Delete(part);
            }
            return target;
        }
    }
}
