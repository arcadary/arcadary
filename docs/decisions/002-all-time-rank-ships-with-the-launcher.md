# All-time rank ships with the launcher

Decided by Ben, 2026-11-30.

The all-time rank (for example "#4 of the all-time best") is part of the launcher, not of the Arcadary service. The service knows nothing about rankings: its game document has no rank field, and none is planned.

- **Source.** The list is curated outside the catalog. Today it is the top 100 NES games in `reference-material/rankings/top-100-nes-games.csv`.
- **Shipping.** The launcher bundles a ranking data file with each release, read-only. A new or changed ranking is a launcher release, not a service change or deploy.
- **Contents.** The bundled file holds only what the launcher shows: the rank, the system and the catalog game ID. Titles and texts in the source list are not used; the catalog stays the only source for game facts and texts.
- **Matching.** A library game gets a rank when its catalog game ID (from the file lookup) is in the bundled list for its system. A game without a lookup gets no rank: no consent, offline without a cache, or not in the catalog.
- **Use.** The TV game page and the web library show the rank: as a chip ("#4 of the all-time best") and as the sortable "All-time" column. Unranked games show "—". An all-time best browse view stays deferred.
- **Systems.** Each system has its own list. NES is the only one in v1.
