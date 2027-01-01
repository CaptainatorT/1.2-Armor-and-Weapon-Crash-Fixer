// Part of 1.2 Armor and Weapon Crash Fixer, Copyright (C) 2026 SerenWorks. GNU General Public License, version 3 or later, see LICENSE.txt.
//
// Finds the installed game, tells whether this program fits its version, and lists the mods that are installed in it.
// Nothing in the game's folder is changed.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace MeshFixer
{
    enum Match
    {
        Unknown,        // not found, or its files could not be read
        Same,           // the game stores its own meshes the way this program expects
        Older,          // the game is from before patch 1.2
        Different       // neither: a later patch has changed something again
    }

    static class Game
    {
        const string Paks = @"OblivionRemastered\Content\Paks";

        /// <summary>The folder with the game's containers, or null.</summary>
        public static string Find()
        {
            foreach (string library in Libraries())
            {
                string found = PaksIn(library);
                if (found != null) return found;
            }
            return null;
        }

        /// <summary>For a folder in which the game is, or for one of the folders inside the game.</summary>
        public static string PaksIn(string folder)
        {
            if (string.IsNullOrEmpty(folder)) return null;
            foreach (string s in new[] { Paks, @"Content\" + Paks, @"Content\Paks", "Paks", "" })
            {
                string f = Path.Combine(folder, s).TrimEnd('\\');
                if (Directory.Exists(f) && Own(f).Length > 0) return f;
            }
            string parent = Path.GetDirectoryName(folder.TrimEnd('\\'));                    // "~mods"
            return parent != null && Path.GetFileName(parent).Equals("Paks", StringComparison.OrdinalIgnoreCase) && Own(parent).Length > 0 ? parent : null;
        }

        static string[] Own(string paks) { return Directory.GetFiles(paks, "OblivionRemastered-*.utoc"); }

        static IEnumerable<string> Libraries()
        {
            var steam = new List<string>();
            foreach (string key in new[] { @"HKEY_CURRENT_USER\Software\Valve\Steam|SteamPath", @"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam|InstallPath" })
            {
                string[] k = key.Split('|');
                var path = Registry.GetValue(k[0], k[1], null) as string;
                if (string.IsNullOrEmpty(path)) continue;
                path = path.Replace('/', '\\');
                steam.Add(path);
                string list = Path.Combine(path, @"steamapps\libraryfolders.vdf");
                if (File.Exists(list))
                    foreach (System.Text.RegularExpressions.Match m in Regex.Matches(File.ReadAllText(list), "\"path\"\\s+\"([^\"]+)\""))
                        steam.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
            }
            foreach (string s in steam.Distinct(StringComparer.OrdinalIgnoreCase)) yield return Path.Combine(s, @"steamapps\common\Oblivion Remastered");
            foreach (DriveInfo d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
            {
                string xbox = Path.Combine(d.Name, "XboxGames");
                if (Directory.Exists(xbox))
                    foreach (string g in Directory.GetDirectories(xbox, "*Oblivion Remastered*")) yield return g;
            }
        }

        // ------------------------------------------------------------------ the version

        /// <summary>
        /// Looks at how the game stores its own meshes. That says more than a version number, and it also holds for patches
        /// that did not exist when this program was made.
        /// </summary>
        public static Match Compare(string paks)
        {
            const int Enough = 25;
            foreach (string utoc in Own(paks))
            {
                int same = 0, older = 0, neither = 0;
                using (var c = new Container(utoc))
                    for (int i = 0; i < c.Count && same + older + neither < Enough; i++)
                    {
                        if (!c.IsPackage(i)) continue;
                        var p = new Package(c, i);
                        if (!p.ByPosition) continue;
                        foreach (Package.Export e in p.Exports)
                        {
                            if (e.Class != Collision.BodySetup) continue;
                            State s = Collision.Check(c.Read(i, e.Start, (int)e.Size), p.Names.Length, false).State;
                            if (s == State.Fine) same++;
                            if (s == State.Old) older++;
                            if (s == State.Unknown) neither++;
                        }
                    }
                int all = same + older + neither;
                if (all < Enough) continue;
                return same == all ? Match.Same : older == all ? Match.Older : Match.Different;
            }
            return Match.Unknown;
        }

        // ------------------------------------------------------------------ installed mods

        /// <summary>
        /// Every mod with containers. Vortex notes where each file came from; then the mod is taken whole from Vortex's own folder.
        /// Anything else is a mod for each container.
        /// </summary>
        public static List<Mod> Installed(string paks)
        {
            string root = Path.GetFullPath(Path.Combine(paks, @"..\..\.."));
            var from = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (string folder in new[] { root, paks, Path.Combine(paks, "~mods"), Path.Combine(paks, "LogicMods") })
                if (Directory.Exists(folder))
                    foreach (string json in Directory.GetFiles(folder, "vortex.deployment*.json")) ReadVortex(json, folder, from);

            var mods = new List<Mod>();
            var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (string utoc in Directory.GetFiles(paks, "*.utoc", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            {
                bool top = Path.GetDirectoryName(utoc).Equals(paks, StringComparison.OrdinalIgnoreCase);
                string name = Path.GetFileName(utoc), whole;
                if (top && (name.StartsWith("OblivionRemastered-", StringComparison.OrdinalIgnoreCase) || name.Equals("global.utoc", StringComparison.OrdinalIgnoreCase))) continue;
                if (!from.TryGetValue(utoc, out whole) || !Directory.Exists(whole)) mods.Add(Mod.FromFile(utoc));
                else if (taken.Add(whole)) mods.Add(Mod.FromFolder(whole, Mod.CleanName(Path.GetFileName(whole))));
            }
            return mods;
        }

        static void ReadVortex(string json, string folder, Dictionary<string, string> from)
        {
            try
            {
                var reader = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
                var all = (Dictionary<string, object>)reader.DeserializeObject(File.ReadAllText(json));
                var staging = (string)all["stagingPath"];
                foreach (Dictionary<string, object> f in (object[])all["files"])
                    from[Path.GetFullPath(Path.Combine(folder, (string)f["relPath"]))] = Path.Combine(staging, (string)f["source"]);
            }
            catch (Exception e)
            {
                // written by another program, so anything is possible; without it every container counts as a mod of its own
                if (e is OutOfMemoryException) throw;
            }
        }
    }
}
