// Part of 1.2 Armor and Weapon Crash Fixer, Copyright (C) 2026 SerenWorks. GNU General Public License, version 3 or later, see LICENSE.txt.
//
// Does the work behind the window, one mod after the other, on a thread of its own.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;

namespace MeshFixer
{
    sealed class Worker : IDisposable
    {
        const int Deepest = 3;                      // archives inside archives

        readonly BlockingCollection<Action> jobs = new BlockingCollection<Action>();
        readonly CancellationTokenSource stop = new CancellationTokenSource();
        readonly List<Entry> entries = new List<Entry>();
        readonly Thread thread;
        readonly string temp;
        int folders, waiting, version;

        public volatile string Paks;                // the game, once it is found
        public volatile Match Match;
        public volatile bool Looked;
        public volatile string Message;             // what does not belong to one mod; until the next thing is asked for

        public Worker()
        {
            string all = Path.Combine(Path.GetTempPath(), "1.2 Armor and Weapon Crash Fixer");
            temp = Path.Combine(all, Process.GetCurrentProcess().Id.ToString());
            Do(() => Tidy(all));
            Do(() => Look(null));
            thread = new Thread(Run) { IsBackground = true };
            thread.Start();
        }

        public bool Busy { get { return Volatile.Read(ref waiting) > 0; } }

        /// <summary>Goes up with every change.</summary>
        public int Version { get { return Volatile.Read(ref version); } }

        void Changed() { Interlocked.Increment(ref version); }

        public List<Entry> Entries { get { lock (entries) return entries.ToList(); } }

        void Say(string text)
        {
            text = char.ToUpper(text[0]) + text.Substring(1).TrimEnd('.') + ".";
            Message = Message == null ? text : Message + " " + text;
        }

        void Do(Action job)
        {
            Interlocked.Increment(ref waiting);
            jobs.Add(job);
        }

        void Run()
        {
            foreach (Action job in jobs.GetConsumingEnumerable())
            {
                if (!stop.IsCancellationRequested)
                    try { job(); }
                    catch (OperationCanceledException) { }
                    catch (Exception e) { Say(Plain(e)); }
                Interlocked.Decrement(ref waiting);
                Changed();
            }
            Delete(temp);
        }

        public void Dispose()
        {
            stop.Cancel();
            jobs.CompleteAdding();
            thread.Join(5000);
        }

        // ------------------------------------------------------------------ the game

        void Look(string folder)
        {
            try
            {
                string paks = folder == null ? Game.Find() : Game.PaksIn(folder);
                if (paks == null) return;
                Match = Match.Unknown;
                Paks = paks;
                Match = Game.Compare(paks);
            }
            catch (BadDataException) { }                // then the version stays unknown
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            finally
            {
                Looked = true;
                Changed();
            }
        }

        /// <summary>Can corrected copies be used with the installed game?</summary>
        public bool Fits { get { return Match == Match.Same || Match == Match.Unknown; } }

        // ------------------------------------------------------------------ checking

        /// <summary>Folder = where the game is, if it was not found.</summary>
        public void AddInstalled(string folder)
        {
            Message = null;
            Do(() => Installed(folder));
        }

        void Installed(string folder)
        {
            if (folder != null) Look(folder);
            if (Paks == null) { Say("The game was not found in that folder"); return; }
            List<Mod> mods = Game.Installed(Paks);
            if (mods.Count == 0) Say("No mods with .utoc files are in the game's folder. With Mod Organizer 2, drop its mods folder here");
            foreach (Entry e in mods.Select(m => Add(m.Name, "installed|" + m.Files[0].Full, null, m)).ToList()) Check(e);
        }

        public void Add(IEnumerable<string> paths)
        {
            Message = null;
            foreach (string p in paths.Select(One).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
            {
                string path = p;
                if (Directory.Exists(path))
                {
                    if (Game.PaksIn(path) != null) Do(() => Installed(path));
                    else Do(() => Folder(path));
                }
                else
                {
                    Entry e = Add(Named(path), path, path, null);
                    Do(() => Open(e, 1));
                }
            }
        }

        /// <summary>The three files of a container are one mod, whichever of them was chosen.</summary>
        static string One(string path) { return Mod.IsPart(path) && !Directory.Exists(path) ? Path.ChangeExtension(path, ".utoc") : path; }

        static string Named(string file)
        {
            return Mod.IsArchive(file) || Mod.IsPart(file) ? Mod.CleanName(Path.GetFileNameWithoutExtension(file)) : Path.GetFileName(file);
        }

        Entry Add(string name, string source, string path, Mod mod)
        {
            var e = new Entry { Name = name, Source = source, Path = path, Mod = mod };
            lock (entries)
            {
                foreach (Entry old in entries.Where(x => x.Source.Equals(source, StringComparison.OrdinalIgnoreCase)).ToList()) Remove(old);
                entries.Add(e);
            }
            Changed();
            return e;
        }

        void Remove(Entry e)
        {
            lock (entries) entries.Remove(e);
            if (e.Temp != null) Delete(e.Temp);
            Changed();
        }

        /// <summary>A folder is one mod, or a folder of mods.</summary>
        void Folder(string path)
        {
            var whole = new DirectoryInfo(path);
            if (whole.Parent == null) { Say("Choose the folder of a mod, not a whole drive"); return; }
            Mod all = Mod.FromFolder(path, Mod.CleanName(whole.Name));
            var todo = new List<Entry>();
            List<string> parts = all.Files.Where(f => f.Relative.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase)).Select(f => f.Relative).ToList();
            List<string> inside = parts.Where(f => f.Contains("\\")).Select(f => f.Substring(0, f.IndexOf('\\'))).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(d => d, StringComparer.OrdinalIgnoreCase).ToList();
            bool installer = all.Files.Any(f => f.Relative.StartsWith("fomod\\", StringComparison.OrdinalIgnoreCase));
            if (inside.Count > 1 && !installer && parts.All(f => f.Contains("\\")))
                foreach (string d in inside)
                {
                    string sub = Path.Combine(path, d);
                    todo.Add(Add(Mod.CleanName(d), sub, null, Mod.FromFolder(sub, Mod.CleanName(d))));
                }
            else if (parts.Count > 0 || !all.Archives.Any()) todo.Add(Add(all.Name, path, null, all));
            foreach (string a in all.Archives.ToList()) todo.Add(Add(Named(a), a, a, null));
            foreach (Entry e in todo)
                if (e.Mod != null) Check(e);
                else Open(e, 1);
        }

        void Open(Entry e, int depth)
        {
            try
            {
                if (Mod.IsPart(e.Path)) e.Mod = Mod.FromFile(e.Path);
                if (e.Mod == null ? !File.Exists(e.Path) : e.Mod.Files.Count == 0) throw new BadDataException("the file does not exist");
                if (Mod.IsArchive(e.Path))
                {
                    Set(e, Step.Unpacking);
                    e.Temp = Path.Combine(temp, (++folders).ToString());
                    Directory.CreateDirectory(e.Temp);
                    Unpacker.Unpack(e.Path, e.Temp, stop.Token);
                    e.Mod = Mod.FromFolder(e.Temp, e.Name);
                }
                else if (e.Mod == null) throw new BadDataException("this is not a mod file. Use a .zip, .7z or .rar file, a folder, or a .utoc file");
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception x)
            {
                Fail(e, x);
                return;
            }
            List<string> more = depth < Deepest ? e.Mod.Archives.ToList() : new List<string>();
            bool own = e.Mod.Containers.Any() || more.Count == 0;
            foreach (string a in more) Open(Add(Named(a), e.Source + "|" + a.Substring(e.Temp.Length), a, null), depth + 1);
            if (own) Check(e);
            else Remove(e);
        }

        void Check(Entry e)
        {
            Set(e, Step.Checking);
            try
            {
                foreach (string utoc in e.Mod.Containers)
                    e.Containers.Add(Checked.Check(utoc, p => stop.Token.ThrowIfCancellationRequested()));
                if (e.Temp != null && !e.Containers.Any(c => c.NewIndex != null)) Delete(e.Temp);
                Set(e, Step.Done);
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception x) { Fail(e, x); }
        }

        void Set(Entry e, Step step)
        {
            e.Step = step;
            Changed();
        }

        void Fail(Entry e, Exception x)
        {
            e.Problem = Plain(x);
            if (e.Temp != null) Delete(e.Temp);
            Set(e, Step.Done);
        }

        static string Plain(Exception x)
        {
            if (x is BadDataException || x is IOException || x is UnauthorizedAccessException) return x.Message;
            return "unexpected error: " + x.GetType().Name + ", " + x.Message;
        }

        // ------------------------------------------------------------------ saving

        public void Save(string folder)
        {
            Message = null;
            foreach (Entry entry in Entries.Where(e => e.Fixable))
            {
                Entry e = entry;
                Do(() =>
                {
                    if (!e.Fixable) return;
                    Set(e, Step.Saving);
                    try
                    {
                        e.Saved = e.Mod.Save(folder, e.Containers, p => stop.Token.ThrowIfCancellationRequested());
                        if (e.Temp != null) Delete(e.Temp);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception x) { Say("The copy of \"" + e.Name + "\" could not be saved: " + Plain(x)); }
                    finally { Set(e, Step.Done); }
                });
            }
        }

        // ------------------------------------------------------------------ unpacked files

        /// <summary>Removes what an earlier run left behind, if it was ended by force.</summary>
        static void Tidy(string all)
        {
            if (!Directory.Exists(all)) return;
            foreach (string d in Directory.GetDirectories(all))
            {
                int id;
                if (!int.TryParse(Path.GetFileName(d), out id)) continue;
                try { using (Process.GetProcessById(id)) continue; }
                catch (ArgumentException) { }       // no such process any more
                Delete(d);
            }
        }

        static void Delete(string folder)
        {
            try { if (Directory.Exists(folder)) Directory.Delete(folder, true); }
            catch (IOException) { }                 // still in use; the next run takes care of it
            catch (UnauthorizedAccessException) { }
        }
    }
}
