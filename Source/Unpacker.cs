// Part of 1.2 Armor and Weapon Crash Fixer, Copyright (C) 2026 SerenWorks. GNU General Public License, version 3 or later, see LICENSE.txt.
//
// Unpacks a downloaded mod into a folder of its own.
// .zip and .7z are read by this program. For .rar, and for anything unusual, it asks what is on the computer already:
// the unpacker that comes with Windows, 7-Zip, WinRAR, or the one inside Vortex.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Threading;

namespace MeshFixer
{
    static class Unpacker
    {
        public static void Unpack(string archive, string folder, CancellationToken cancel)
        {
            string kind = Kind(archive);
            if (kind == "zip")
            {
                try { Zip(archive, folder, cancel); return; }
                catch (InvalidDataException) { }                // an unusual one, the others may know it
            }
            if (kind == "7z")
            {
                try { SevenZip.Unpack(archive, folder, cancel); return; }
                catch (NotSupportedException) { }
            }
            if (kind == null) throw new BadDataException("this is not a .zip, .7z or .rar file");
            foreach (var tool in Tools())
            {
                cancel.ThrowIfCancellationRequested();
                Empty(folder);
                if (Run(tool.Key, string.Format(tool.Value, archive, folder), cancel) && Directory.GetFileSystemEntries(folder).Length > 0) return;
            }
            throw new BadDataException("the ." + kind + " file could not be unpacked. Install the mod with your mod manager, then use Check Installed Mods. If that fails too, the file is damaged");
        }

        /// <summary>By what is in the file, not by its name.</summary>
        static string Kind(string archive)
        {
            var b = new byte[8];
            using (var f = new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) f.Read(b, 0, 8);
            if (b[0] == 'P' && b[1] == 'K') return "zip";
            if (b[0] == '7' && b[1] == 'z' && b[2] == 0xBC && b[3] == 0xAF) return "7z";
            if (b[0] == 'R' && b[1] == 'a' && b[2] == 'r' && b[3] == '!') return "rar";
            return null;
        }

        static void Zip(string archive, string folder, CancellationToken cancel)
        {
            using (var zip = new ZipArchive(new FileStream(archive, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)))
                foreach (ZipArchiveEntry e in zip.Entries)
                {
                    cancel.ThrowIfCancellationRequested();
                    string path = Inside(folder, e.FullName);
                    if (path.EndsWith("\\")) { Directory.CreateDirectory(path); continue; }
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    using (Stream from = e.Open())
                    using (var to = new FileStream(path, FileMode.Create)) from.CopyTo(to);
                    File.SetLastWriteTime(path, e.LastWriteTime.LocalDateTime);
                }
        }

        /// <summary>The place for a packed file. An archive must not write anywhere else.</summary>
        public static string Inside(string folder, string name)
        {
            string root = Path.GetFullPath(folder).TrimEnd('\\') + "\\", path;
            try { path = Path.GetFullPath(root + name.Replace('/', '\\')); }
            catch (ArgumentException) { throw new BadDataException("the archive has a file with an impossible name"); }
            catch (NotSupportedException) { throw new BadDataException("the archive has a file with an impossible name"); }
            if (!path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) throw new BadDataException("the archive wants to write outside its folder");
            return path;
        }

        static IEnumerable<KeyValuePair<string, string>> Tools()
        {
            string files = Environment.GetEnvironmentVariable("ProgramW6432") ?? Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string old = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            const string seven = "x -y -bd \"-o{1}\" -- \"{0}\"";
            var all = new[]
            {
                new KeyValuePair<string, string>(Path.Combine(Environment.SystemDirectory, "tar.exe"), "-xf \"{0}\" -C \"{1}\""),
                new KeyValuePair<string, string>(Path.Combine(files, @"7-Zip\7z.exe"), seven),
                new KeyValuePair<string, string>(Path.Combine(old, @"7-Zip\7z.exe"), seven),
                new KeyValuePair<string, string>(Path.Combine(files, @"WinRAR\UnRAR.exe"), "x -y -idq -- \"{0}\" \"{1}\\\\\""),
                new KeyValuePair<string, string>(Path.Combine(old, @"WinRAR\UnRAR.exe"), "x -y -idq -- \"{0}\" \"{1}\\\\\""),
                new KeyValuePair<string, string>(Path.Combine(files, @"Black Tree Gaming Ltd\Vortex\resources\app.asar.unpacked\node_modules\7z-bin\win32\7z.exe"), seven)
            };
            foreach (var t in all)
                if (File.Exists(t.Key)) yield return t;
        }

        static bool Run(string program, string arguments, CancellationToken cancel)
        {
            var start = new ProcessStartInfo(program, arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true };
            using (Process p = Process.Start(start))
            {
                p.StandardInput.Close();                        // a question, such as one for a password, gets no answer
                while (!p.WaitForExit(100))
                    if (cancel.IsCancellationRequested)
                    {
                        try { p.Kill(); } catch (InvalidOperationException) { }
                        cancel.ThrowIfCancellationRequested();
                    }
                return p.ExitCode == 0;
            }
        }

        static void Empty(string folder)
        {
            foreach (string f in Directory.GetFiles(folder)) File.Delete(f);
            foreach (string d in Directory.GetDirectories(folder)) Directory.Delete(d, true);
        }
    }
}
