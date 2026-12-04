# Atari 7800 after NES v1

Decided by Ben, 2026-12-03.

NES v1 is complete. Atari 7800 is the first additional system, with ProSystem running through the launcher's existing in-process libretro host. NES continues to run through Mesen. The launcher selects the core for the installed cartridge's system.

Atari 7800 uses the existing Add Games, offline play and explicit save/resume flows. The service uses the same checksum lookup and release catalog as NES, with `atari7800` as the system identifier.
