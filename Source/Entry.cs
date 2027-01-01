// Part of 1.2 Armor and Weapon Crash Fixer, Copyright (C) 2026 SerenWorks. GNU General Public License, version 3 or later, see LICENSE.txt.
//
// A line in the window: one mod, what was found in it, and how that is said.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace MeshFixer
{
    enum Step { Waiting, Unpacking, Checking, Saving, Done }

    enum Tone { Quiet, Good, Bad }

    sealed class Entry
    {
        public string Name, Source, Path;           // Source tells the entries apart, Path = the file to open
        public volatile Step Step;
        public volatile string Problem, Saved;      // Saved = path of the corrected copy
        public Mod Mod;
        public string Temp;                         // folder with the unpacked download
        public List<Checked> Containers = new List<Checked>();

        public IEnumerable<Finding> Findings { get { return Containers.SelectMany(c => c.Findings); } }

        /// <summary>Can a corrected copy be saved?</summary>
        public bool Fixable { get { return Step == Step.Done && Problem == null && Saved == null && Containers.Any(c => c.NewIndex != null); } }

        bool Unread { get { return Containers.Any(c => c.Problem != null || c.Unread.Count > 0) || Findings.Any(Lost); } }

        static bool Lost(Finding f) { return f.State == State.Unknown || f.State == State.Old && !f.Fixable; }

        public Tone Tone
        {
            get
            {
                if (Step != Step.Done) return Tone.Quiet;
                if (Problem != null || Fixable || Unread) return Tone.Bad;
                return Saved != null || Findings.Any() ? Tone.Good : Tone.Quiet;
            }
        }

        /// <summary>For the list.</summary>
        public string Short
        {
            get
            {
                if (Step != Step.Done) return Step.ToString();
                if (Problem != null) return "Could Not Be Checked";
                if (Saved != null) return Unread ? "Partly Fixed" : "Fixed Copy Saved";
                if (Fixable) return "Needs the Fix";
                if (Unread) return "Could Not Be Read";
                if (Findings.Any()) return "No Fix Needed";
                return Containers.Any(c => c.Elsewhere.Count > 0) ? "Blueprints Not Checked" : "Nothing to Check";
            }
        }

        /// <summary>For the text below the list. Without folder names, so that it can be passed on.</summary>
        public string Detail
        {
            get
            {
                if (Step != Step.Done) return "";
                if (Problem != null) return Sentence(Problem);
                var text = new List<string>();
                int all = Findings.Count(), old = Findings.Count(f => f.State == State.Old && f.Fixable);
                if (Saved != null) text.Add("Remove the old mod in your mod manager, then install \"" + System.IO.Path.GetFileName(Saved) + "\".");
                else if (old > 0) text.Add(Many(old, "mesh was", "meshes were") + " made before patch 1.2 and can crash the game. Save a fixed copy and install that instead of this mod.");
                else if (all > 0 && !Unread) text.Add(all == 1 ? "Its mesh works with patch 1.2." : (all == 2 ? "Both" : "All " + all) + " meshes work with patch 1.2.");
                else if (Containers.Count == 0) text.Add("It has no .utoc file. Only mods with a .utoc file can have this problem.");
                else if (all == 0 && !Unread) text.Add("It has no models with collision.");
                if (old > 0) text.Add((Saved != null ? "Fixed: " : "Old: ") + Names(Findings.Where(f => f.State == State.Old && f.Fixable).Select(f => f.File)));

                foreach (Checked c in Containers.Where(c => c.Problem != null)) text.Add(c.Name + " could not be read: " + c.Problem + ".");
                if (Findings.Any(Lost)) text.Add("Could not be read, so the game may still crash with this mod: " + Names(Findings.Where(Lost).Select(f => f.File)));
                foreach (var g in Containers.SelectMany(c => c.Unread).GroupBy(u => u.Value)) text.Add("Could not be read, because " + g.Key + ": " + Names(g.Select(u => u.Key)));
                List<string> other = Containers.SelectMany(c => c.Elsewhere).Distinct().ToList();
                if (other.Count > 0)
                    text.Add("Collision settings in blueprints are not checked: " + Names(other) + ". If the game still crashes with this mod, they may be the reason.");
                return string.Join(Environment.NewLine, text);
            }
        }

        /// <summary>For whoever has to find out why something could not be read.</summary>
        public string Technical
        {
            get
            {
                return Step != Step.Done ? "" : string.Concat(Findings.Where(Lost).Take(20).Select(f => f.File + ", " + f.Part + ": " + f.Reason + Environment.NewLine));
            }
        }

        static string Many(int n, string one, string more) { return n + " " + (n == 1 ? one : more); }

        static string Names(IEnumerable<string> names)
        {
            List<string> all = names.Distinct().OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            return string.Join(", ", all.Take(30)) + (all.Count > 30 ? " and " + (all.Count - 30) + " more" : "");
        }

        static string Sentence(string s) { return char.ToUpper(s[0]) + s.Substring(1).TrimEnd('.') + "."; }
    }
}
