#!/usr/bin/env python3
"""Snapshot release evidence for the bundled ranking. See docs/development.md."""
import argparse
import json
from pathlib import Path


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    data = Path(__file__).resolve().parents[1] / "core/src/data"
    parser.add_argument("catalog", type=Path, help="Service registry and [game ID, system ID] release pairs")
    parser.add_argument("--ranking", type=Path, default=data / "all-time-rank.json")
    parser.add_argument("--output", type=Path, default=data / "ranked-catalog-systems.json")
    args = parser.parse_args()
    catalog = json.loads(args.catalog.read_text())
    shipped = {}
    for entry in json.loads(args.ranking.read_text())["entries"]:
        shipped.setdefault(entry["game"], set()).update(entry["systems"])
    systems = dict(catalog["systems"])
    additions = {}
    for game, system in catalog["releases"]:
        systems.setdefault(system, None)
        if game in shipped and system not in shipped[game]:
            additions.setdefault(game, set()).add(system)
    snapshot = {"Systems": systems, "AdditionalGameSystems": {k: sorted(v) for k, v in additions.items()}}
    args.output.write_text(json.dumps(snapshot, indent=2, sort_keys=True) + "\n")


if __name__ == "__main__":
    main()
