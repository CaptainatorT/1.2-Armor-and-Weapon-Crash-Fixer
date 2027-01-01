// 1.2 Armor and Weapon Crash Fixer: fixes mods for Oblivion Remastered whose meshes crash the game since patch 1.2.
// Copyright (C) 2026 SerenWorks
//
// This program is free software: you can redistribute it and/or modify it under the terms of the GNU General Public License
// as published by the Free Software Foundation, either version 3 of the License, or (at your option) any later version.
//
// This program is distributed in the hope that it will be useful, but WITHOUT ANY WARRANTY; without even the implied warranty
// of MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License along with this program (LICENSE.txt).
// If not, see <https://www.gnu.org/licenses/>.

using System;
using System.Reflection;
using System.Runtime.Versioning;
using System.Windows.Forms;

[assembly: AssemblyTitle("1.2 Armor and Weapon Crash Fixer")]
[assembly: AssemblyProduct("1.2 Armor and Weapon Crash Fixer")]
[assembly: AssemblyDescription("Updates armor and weapon mods for Oblivion Remastered from before patch 1.2")]
[assembly: AssemblyCompany("SerenWorks")]
[assembly: AssemblyCopyright("Copyright (C) 2026 SerenWorks. GNU General Public License, version 3 or later")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]
[assembly: TargetFramework(".NETFramework,Version=v4.8")]

namespace MeshFixer
{
    static class Program
    {
        public const string Name = "1.2 Armor and Weapon Crash Fixer", Version = "1.0";

        public const string About = Name + " v" + Version + "\nCopyright (C) 2026 SerenWorks\n\n" +
            "Free software under the GNU General Public License, version 3 or later. It comes without any warranty. " +
            "The license and the source code are in the download.\n\n" +
            "The part that unpacks the game's files is based on ooz, Copyright (C) 2016 Powzix.";

        [STAThread]
        static void Main(string[] paths)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += (s, a) => MessageBox.Show(a.Exception.Message, Name, MessageBoxButtons.OK, MessageBoxIcon.Error);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.Run(new Window(paths));
        }
    }
}
