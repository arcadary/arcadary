# Windows preview ships every core

Decided by Ben, 2026-12-14 and 2026-12-15.

Arcadary builds a Windows x86-64 zip on GitHub Actions with every emulator core, including VICE x64sc with its embedded Commodore firmware and the Nintendo 64 and PlayStation preview cores. The zip is uploaded as a public workflow artifact. Packages keep the embedded C64 firmware for now; if a rights holder objects, players supply their own firmware as they do for Amiga Kickstart. An open-source replacement ROM may follow later.

The zip is unsigned and has no installer or updater. Steam distribution, code signing and Windows release SHA-256 pins are later work.
