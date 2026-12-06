#!/usr/bin/env python3
"""Build the launcher's bundled all-time ranking from reviewed catalog matches."""

import argparse
import csv
import json
from pathlib import Path


def build_entries(ranking, catalog_map, default_system, supported_systems):
    with ranking.open(encoding="utf-8-sig", newline="") as source:
        reader = csv.DictReader(source)
        rank_column = "Overall Rank" if "Overall Rank" in (reader.fieldnames or []) else "Rank"
        rows = sorted((int(row[rank_column]), row["Game Title"]) for row in reader)
    ranks = [rank for rank, _ in rows]
    if not ranks or ranks != list(range(1, len(rows) + 1)):
        raise ValueError("CSV ranks must be unique and contiguous from 1")

    mapping = json.loads(catalog_map.read_text(encoding="utf-8"))
    matches = mapping["matched"]
    by_rank = {match["rank"]: match for match in matches}
    if mapping.get("missing") or len(matches) != len(rows) or by_rank.keys() != set(ranks):
        raise ValueError("Supply exactly one catalog match per CSV rank")

    by_game = {}
    entries = []
    for rank, title in rows:
        match = by_rank[rank]
        if match["title"] != title:
            raise ValueError(f"Catalog match for rank {rank} has a different source title")
        game = match["game"]
        if not isinstance(game, str) or not game.strip():
            raise ValueError(f"Rank {rank} needs a catalog game ID")
        systems = match.get("systems", [default_system])
        if (not isinstance(systems, list) or not systems or
                any(not isinstance(system, str) or not system.strip() for system in systems) or
                len(systems) != len(set(systems))):
            raise ValueError(f"Rank {rank} needs unique system IDs in 'systems' or a --default-system")
        if game in by_game:
            first = by_game[game]
            if match.get("same_game_as") != first["rank"]:
                raise ValueError(f"Rank {rank} duplicates {game!r}; confirm its first rank in 'same_game_as'")
            if supported_systems is not None:
                first["systems"].extend(system for system in systems if system not in first["systems"])
        elif "same_game_as" in match:
            raise ValueError(f"Rank {rank} must reference an earlier rank with the same game ID")
        else:
            by_game[game] = {"rank": rank, "game": game, "title": title, "systems": systems}

        if supported_systems is None:
            entries.append({"rank": rank, "game": game, "title": title, "systems": systems})

    if supported_systems is None:
        return entries
    for entry in by_game.values():
        shipped = [system for system in entry["systems"] if system in supported_systems]
        if shipped:
            entries.append({**entry, "systems": shipped})
    return entries


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("ranking", type=Path, help="Ranking CSV with Rank or Overall Rank, and Game Title")
    parser.add_argument("catalog_map", type=Path,
                        help="JSON matches with rank, title, game, optional systems and same_game_as for confirmed ports")
    parser.add_argument("--default-system", help="System to use when a match omits systems")
    parser.add_argument("--supported-systems",
                        help="Comma-separated systems this launcher release supports; other entries are left out and ranks stay global")
    parser.add_argument("--output", type=Path,
                        default=Path(__file__).resolve().parents[1] / "core/src/data/all-time-rank.json")
    args = parser.parse_args()
    try:
        entries = build_entries(args.ranking, args.catalog_map, args.default_system,
                                {system.strip() for system in args.supported_systems.split(',') if system.strip()}
                                if args.supported_systems else None)
        args.output.parent.mkdir(parents=True, exist_ok=True)
        args.output.write_text(json.dumps({"version": 1, "entries": entries}, indent=2) + "\n", encoding="utf-8")
    except (KeyError, OSError, TypeError, ValueError) as error:
        parser.error(str(error))


if __name__ == "__main__":
    main()
