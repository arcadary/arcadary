# NES v1 architecture

This decision describes the completed NES v1 release. [The next system decision](005-atari-7800-after-nes-v1.md) adds Atari 7800 and expands the launcher beyond one emulator.

The core is a plain C# .NET class library that builds and tests headlessly. It owns game identification by SHA-1, Mesen's libretro lifecycle inside the launcher process, battery saves, resume state, configuration, and service lookup with ETag revalidation. The Godot .NET client references the core through one narrow interface with engine-independent types for game and session operations, input, and audio and video data. Godot dependencies stay in `client/`.

Steam Machine and Steam Deck are the supported targets. The Mac Studio is for development. V1 has one emulator and no Steamworks SDK. Players add their own game files over the local network from a laptop or phone. Arcadary writes imported copies to its own library folder and preserves the originals. Saves, resume state, configuration, and lookups live in separate app data.

`arcadary/service` owns the service implementation. Local play works offline. The launcher asks for consent before any service request and persists the choice. Checksums used for lookup must match the rewritten service's contract. Keep its response model and caching behind the core boundary. A 304 reuses the representation associated with the ETag sent in the request.

Arcadary is licensed under GPL-3.0 and loads Mesen in-process. Arcadary builds Mesen from a pinned libretro/Mesen source commit (`tools/mesen.sh`) and ships that source with the core. The precise NES hash rules remain open. Keep exact file identity distinct from a normalized catalog lookup hash if the service adopts headerless NES checksums.
