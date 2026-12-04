# All-time rank ships with the launcher

Decided by Ben, 2026-11-30.

The all-time rank (for example "#4 of the all-time best") is part of the launcher, not of the Arcadary service. The service knows nothing about rankings: its game document has no rank field, and none is planned.

- **One mixed list across systems.** There is a single all-time list, not one per system.
  - It ranks games, not releases or systems. With SNES added, #1 could be an SNES game, #2 an NES game, and #3 a game available on both.
  - A game's rank is the same on every system it exists on.
  - The list starts with the top 100 NES games, in `reference-material/rankings/top-100-nes-games.csv`, and aims for about 1,000 games eventually.
- **Shipping.** The list is always shipped with the launcher, as a read-only data file in each release. A new or changed ranking is a launcher release, not a service change or deploy.
  - The bundled file covers only the systems that launcher release supports. The first release carried NES entries only.
  - Entries keep their global rank numbers: if #1 is an SNES game, an NES-only launcher's best game shows as #2.
  - Adding a system to the launcher brings its entries with it.
- **Contents.** Each entry holds the rank, the catalog game ID, and the systems the ranking covers for that game. Titles and texts in the source list are not used. The catalog stays the only source for game facts and texts.
- **Matching.** A library game gets a rank when its catalog game ID (from the file lookup) is in the list. A game without a lookup gets no rank: no consent, offline without a cache, or not in the catalog.
- **Use.**
  - The TV game page and the web library show the rank: as a chip ("#4 of the all-time best") and as the sortable "All-time" column. Unranked games show "—".
  - Filtering by system keeps the global rank numbers. Ranks are not renumbered per system.
  - The All-time best tab shows the shipped ranks in order with ownership progress. It reads titles and facts from the catalog after opt-in and can filter to games in the library without renumbering ranks.

The December 2026 expansion uses `top-1000-retro-games-starter-v2.csv` and `catalog-ids-v2.json` in `reference-material/rankings/` for the NES, Atari 2600 and Atari 7800 ranking. Confirmed ports retain their first global rank and share one catalog game ID.
