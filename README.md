# 1.2 Armor and Weapon Crash Fixer

A small Windows program for Oblivion Remastered. It updates armor and weapon mods from before patch 1.2 (July 2025), so they don't crash the game on 1.2 anymore. You give it a mod and it saves a fixed copy, which you install instead.

This is the source code. The finished program is on Nexus Mods.

## How to build it

1. Click **Code**, then **Download ZIP**, and unzip it.
2. Open the `Source` folder and run `build.bat`. It uses the C# compiler that comes with Windows, so there's nothing to install.
3. The finished .exe shows up in the folder above `Source`.

You'll get the same program that's on Nexus Mods. Only the build time and the IDs the compiler makes up each time will be different.

## What it changes in a mod

Patch 1.2 added three new collision settings for meshes. Old meshes don't have them, so the game misreads the file and crashes. The program changes one number in each mesh, which tells the game to skip the new settings.

## License and credits

Copyright (C) 2026 SerenWorks. This is free software under the GNU General Public License, version 3 or (at your option) any later version. See [LICENSE.txt](LICENSE.txt).

`Kraken.cs` is based on [ooz](https://github.com/powzix/ooz), Copyright (C) 2016 Powzix, under the same license. `SevenZip.cs` follows the LZMA SDK documentation by Igor Pavlov.

The code and the icon were made with Claude, Anthropic's AI. The program itself doesn't use any AI.
