# Arcadary

Arcadary is a retro game launcher for Steam Machine and Steam Deck. Bring your own game files, pick up a controller, and make yourself comfortable. Once your games are in the library, you can play offline.

## Early playtesting

Public installation packages are coming soon. We're looking for early playtesters. If you'd like to try Arcadary and share feedback, reach me (Ben) on the [Libretro Discord](https://discord.gg/C4amCeV).

## Features

- **An organized library.** Arcadary recognizes known game files, sorts them by title, and groups releases of the same game. Enable catalog lookup to see game details, custom posters, and backdrops for many classics.
- **A couch-first interface.** Browse, play, and resume with a controller in a full-screen interface inspired by Steam Big Picture.
- **Game-specific defaults.** Arcadary applies catalog settings for known releases, including emulator options and controller mappings where needed. Where a game has a controls guide, you can see what each button does.
- **1,000 games worth trying.** **All-Time Best** is a built-in ranking across systems, from early home consoles through the PlayStation, Nintendo 64, and Dreamcast era. The list includes games through 2002. Dreamcast games are included for browsing.
- **Playthroughs you can take over.** Watch a chaptered walkthrough and use **Play from here** to take control from the frame you’re watching. This works with a compatible recording and a matching copy of the game.
- **A quick look at other games.** **Sample play** offers a short gameplay video, with one sample per game and system where available.
- **Automatic compression.** Turn on **Auto-compress ROMs** in **Disk usage** to save space on eligible game files. **Compress existing games** runs the same pass once.

![Browsing All-Time Best, viewing the Steam Controller layout, and taking over mid-chapter in Super Metroid](docs/demos/launcher-playthrough.gif)

## Add games from a browser

Open **Add Games** in the launcher. On a laptop or phone on the same network, open the address shown, enter the pairing code, and drop your game files into the browser. Both libraries update as files arrive. On Windows and macOS, open the address in a browser on the same computer.

![Steam Machine and browser side by side during pairing and two file drops that update the library](docs/demos/add-games.gif)

## Supported systems

Arcadary supports NES, SNES, Game Boy, Game Boy Color, Atari 2600, and Atari 7800 cartridges. Add loose cartridge files or ZIPs with a single supported game file. A headerless Atari `.bin` needs an exact catalog checksum to identify its system when first added.

PlayStation, Nintendo 64, Sega Mega Drive (Genesis), Commodore 64, and Amiga are available in preview builds. See [the development guide](docs/development.md) for preview setup and supported file formats.

## Thank you

A big thank-you to the Libretro community and the people behind Mesen, bsnes, SameBoy, Tia, ProSystem, Mupen64Plus-Next, SwanStation, BlastEm, VICE, and PUAE. Arcadary depends on years of work by emulator authors, core maintainers, and contributors who have made it possible to play these games on new hardware. Thank you also to the maintainers of Godot, dav1d, Concentus, and Zstandard. [Core sources and version pins](core/src/data/emulator-cores.json) · [License notices](docs/licenses/)

Yes, this is AI slop made with love. We use AI to help build Arcadary, and we care deeply about how these games look, feel, and play. We’re putting that care into the launcher we want to use on the couch, in celebration of retro games and the people who made them.
