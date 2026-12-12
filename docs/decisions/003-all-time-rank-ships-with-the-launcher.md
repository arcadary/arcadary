# All-time rank ships with the launcher

Decided by Ben, 2026-11-30.

The all-time rank (for example "#4 of the all-time best") is part of the launcher, not of the Arcadary service. The service knows nothing about rankings: its game document has no rank field, and none is planned.

- **One mixed list across systems.** There is a single all-time list, not one per system.
  - It ranks games, not releases or systems. With SNES added, #1 could be an SNES game, #2 an NES game, and #3 a game available on both.
  - A game's rank is the same on every system it exists on.
  - The list started with the top 100 NES games and now holds 1,000 games.
- **Shipping.** The list is always shipped with the launcher, as a read-only data file in each release. A new or changed ranking is a launcher release, not a service change or deploy.
  - As of December 2026, the list covers games across all ranked platforms, and every ranked game has a catalog page. Browsing a rank does not require an emulator or a catalog release for its platform.
- **Contents.** The launcher bundles each position’s rank, display title, catalog game ID and systems. Ownership and catalog details still resolve through the catalog game ID after opt-in.
- **Matching.** A library game gets a rank when its catalog game ID (from the file lookup) is in the list. A game without a lookup gets no rank: no consent, offline without a cache, or not in the catalog.
- **Use.**
  - The TV game page and the web library show the rank: as a chip ("#4 of the all-time best") and as the sortable "All-time" column. Unranked games show "—".
  - Filtering by system keeps the global rank numbers. Ranks are not renumbered per system.
  - The All-time best tab shows the shipped ranks in order with ownership progress. It displays bundled titles, reads additional facts from the catalog after opt-in and can filter by system and to games in the library without renumbering ranks. The picker offers systems with an emulator core supported and installed in Arcadary. A system filter keeps every game that came out on that system. The Genre column shows the primary catalog genre or an em dash when unavailable. The Systems column has up to three short system chips and a count of the remaining systems on one line. Local copies come first, followed by the selected system, recommended systems and playable systems. The systems come from all its bundled ranks, catalog releases and local copies. Filled chips are the systems it is in the library on.

The list and its catalog mapping are in `reference-material/rankings/top-1000-games.csv` and `catalog-ids.json`. Their system columns use the service's system IDs. Separately ranked ports retain their source positions. A shared game page shows the earliest position.
