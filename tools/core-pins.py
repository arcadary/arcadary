#!/usr/bin/env python3
"""Read the native core, toolchain and build-tool pins."""

import argparse
import json
from pathlib import Path
import re

TARGET_EXTENSIONS = {"linux-x64": "so", "macos-arm64": "dylib"}
NAME = r"[a-z0-9][a-z0-9-]*"
HTTPS = r"https://[A-Za-z0-9.-]+/[^\s]+"
SHA256 = r"[0-9a-f]{64}"
TOOLS = Path(__file__).resolve().parent
LOCK = TOOLS.parent / "core/src/data/emulator-cores.json"
if not LOCK.is_file():
    LOCK = TOOLS / "emulator-cores.json"  # Next to this tool in a release source bundle.


def object_without_duplicate_keys(pairs):
    result = {}
    for key, value in pairs:
        if key in result:
            raise ValueError(f"duplicate key: {key}")
        result[key] = value
    return result


def checked(value, pattern, field):
    if not isinstance(value, str) or re.fullmatch(pattern, value) is None:
        raise ValueError(f"invalid or missing {field}")
    return value


def fields(obj, required, optional, context):
    if not isinstance(obj, dict):
        raise ValueError(f"{context} must be an object")
    missing = required - obj.keys()
    unexpected = obj.keys() - required - optional
    if missing:
        raise ValueError(f"{context} is missing {', '.join(sorted(missing))}")
    if unexpected:
        raise ValueError(f"{context} has unknown fields: {', '.join(sorted(unexpected))}")


def source_revision(pin, context):
    checked(pin["repository"], HTTPS, f"{context} repository URL")
    checked(pin["commit"], r"[0-9a-f]{40}", f"{context} Git commit")


def targets(value, allowed, context):
    if not isinstance(value, list) or not value:
        raise ValueError(f"{context} must list at least one target")
    seen = set()
    for target in value:
        if not isinstance(target, str) or target not in allowed:
            raise ValueError(f"{context} has unsupported target {target!r}")
        if target in seen:
            raise ValueError(f"{context} repeats target {target}")
        seen.add(target)


def source_pin(core, pin):
    commit = pin["commit"]
    path = f"build/downloads/{core}-{commit[:7]}-{pin.get('source_suffix', 'source')}.tar.gz"
    url = pin.get("source_url")
    if url is None and pin["repository"].startswith("https://github.com/"):
        slug = pin["repository"].removeprefix("https://github.com/").removesuffix(".git")
        if re.fullmatch(r"[\w.-]+/[\w.-]+", slug):
            url = f"https://codeload.github.com/{slug}/tar.gz/{commit}"
    checked(url, HTTPS, f"{core} corresponding source URL (specify source_url for non-GitHub sources)")
    return path, url, pin["source_sha256"]


def binary_pin(core, target, binary):
    extension = TARGET_EXTENSIONS[target]
    filename = binary.get("filename", f"{core.replace('-', '_')}_libretro.{extension}")
    checked(filename, r"[a-zA-Z0-9][a-zA-Z0-9_.-]*\." + extension, f"{core} binary filename for {target}")
    return f"cores/{target}/{filename}", binary["url"], binary["sha256"]


def load_pins(path):
    lock = json.loads(path.read_text(encoding="utf-8"), object_pairs_hook=object_without_duplicate_keys)
    fields(lock, {"toolchains", "cores"}, set(), "lock")
    toolchains = lock["toolchains"]
    if not isinstance(toolchains, dict):
        raise ValueError("toolchains must be an object")
    for target, image in toolchains.items():
        targets([target], {"linux-x64"}, "container toolchains")
        checked(image, r"[a-zA-Z0-9][a-zA-Z0-9._:/-]*@sha256:" + SHA256, f"{target} toolchain image digest")

    cores = lock["cores"]
    if not isinstance(cores, dict) or not cores:
        raise ValueError("cores must be a non-empty object")
    artifacts = {}
    common = {"kind", "repository", "commit"}

    def add_artifact(path, url, sha):
        if path in artifacts:
            raise ValueError(f"duplicate artifact path: {path}")
        artifacts[path] = (url, sha)

    for core, pin in cores.items():
        checked(core, NAME, "core name")
        kind = pin.get("kind") if isinstance(pin, dict) else None
        if kind == "source":
            fields(pin, common | {"source_prefix", "targets"},
                   {"display_version", "build_tools", "release_sha256", "source_sha256"}, core)
            checked(pin["source_prefix"], r"[a-zA-Z0-9][a-zA-Z0-9_-]*", f"{core} source prefix")
            if "source_sha256" in pin:
                checked(pin["source_sha256"], SHA256, f"{core} source SHA-256")
                add_artifact(*source_pin(core, pin))
            targets(pin["targets"], TARGET_EXTENSIONS, core)
            if "linux-x64" in pin["targets"] and "linux-x64" not in toolchains:
                raise ValueError(f"{core} requires a digest-pinned linux-x64 toolchain")
            release_hashes = pin.get("release_sha256", {})
            if not isinstance(release_hashes, dict):
                raise ValueError(f"{core} release_sha256 must be an object")
            if release_hashes:
                targets(list(release_hashes), pin["targets"], f"{core} release_sha256")
            for target, sha in release_hashes.items():
                checked(sha, SHA256, f"{core} approved release binary SHA-256 for {target}")
            build_tools = pin.get("build_tools", {})
            if not isinstance(build_tools, dict):
                raise ValueError(f"{core} build_tools must be an object")
            for tool, tool_pin in build_tools.items():
                label = f"{core} build tool {tool}"
                checked(tool, NAME, "build tool name")
                fields(tool_pin, {"repository", "commit", "targets"}, set(), label)
                source_revision(tool_pin, label)
                targets(tool_pin["targets"], pin["targets"], label)
        elif kind == "prebuilt":
            fields(pin, common | {"binaries", "source_suffix", "source_sha256"},
                   {"display_version", "source_url"}, core)
            if not isinstance(pin["binaries"], dict):
                raise ValueError(f"{core} binaries must be an object")
            targets(list(pin["binaries"]), TARGET_EXTENSIONS, core)
            checked(pin["source_suffix"], NAME, f"{core} source suffix")
            checked(pin["source_sha256"], SHA256, f"{core} source SHA-256")
            source_revision(pin, core)
            add_artifact(*source_pin(core, pin))
            for target, binary in pin["binaries"].items():
                label = f"{core} binary for {target}"
                fields(binary, {"url", "sha256"}, {"filename"}, label)
                checked(binary["url"], HTTPS, f"{label} URL")
                checked(binary["sha256"], SHA256, f"{label} SHA-256")
                add_artifact(*binary_pin(core, target, binary))
        else:
            raise ValueError(f"{core} kind must be source or prebuilt")
        source_revision(pin, core)
        if "display_version" in pin:
            checked(pin["display_version"], r"[^\x00-\x1f\x7f]+", f"{core} display version")
    return cores, toolchains, artifacts


def lookup(entries, key, description):
    if key not in entries:
        raise ValueError(f"no pin for {description} {key!r}")
    return entries[key]


def require_target(core, target, available):
    if target not in available:
        raise ValueError(f"{core} has no pin for target {target}")


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--lock", type=Path, default=LOCK)
    commands = parser.add_subparsers(dest="command", required=True)
    commands.add_parser("check", help="validate the lock without building or downloading")
    for name, args in (
        ("build", ("core", "target")),
        ("build-tool", ("core", "tool", "target")),
        ("source", ("core",)),
        ("binary", ("core", "target")),
        ("release", ("core", "target")),
        ("artifact", ("path",)),
    ):
        command = commands.add_parser(name)
        for arg in args:
            command.add_argument(arg)
    args = parser.parse_args()
    try:
        cores, toolchains, artifacts = load_pins(args.lock)
        if args.command == "check":
            return
        if args.command == "artifact":
            print(*lookup(artifacts, args.path, "artifact"), sep="\t")
            return

        pin = lookup(cores, args.core, "core")
        if args.command == "release":
            if pin["kind"] == "source":
                require_target(args.core, args.target, pin["targets"])
                sha = pin.get("release_sha256", {}).get(args.target)
                if sha is None:
                    raise ValueError(f"{args.core} has no approved release binary SHA-256 for {args.target}")
            else:
                require_target(args.core, args.target, pin["binaries"])
                sha = pin["binaries"][args.target]["sha256"]
            print(sha)
        elif args.command in ("build", "build-tool"):
            if pin["kind"] != "source":
                raise ValueError(f"{args.core} is pinned as prebuilt and has no source build recipe")
            require_target(args.core, args.target, pin["targets"])
            if args.command == "build-tool":
                tool = lookup(pin.get("build_tools", {}), args.tool, f"{args.core} build tool")
                require_target(f"{args.core} build tool {args.tool}", args.target, tool["targets"])
                print(tool["repository"], tool["commit"], sep="\t")
            else:
                commit = pin["commit"]
                tree = f"{pin['source_prefix']}-{commit[:7]}"
                print(pin["repository"], commit, tree, toolchains.get(args.target, ""), sep="\t")
        elif args.command == "source":
            if "source_sha256" not in pin:
                raise ValueError(f"{args.core} has no pinned source archive")
            path, _, sha = source_pin(args.core, pin)
            print(pin["commit"], path, sha, sep="\t")
        else:
            if pin["kind"] != "prebuilt":
                raise ValueError(f"{args.core} is built from source and has no pinned prebuilt artifact")
            require_target(args.core, args.target, pin["binaries"])
            path, _, sha = binary_pin(args.core, args.target, pin["binaries"][args.target])
            print(path, sha, sep="\t")
    except (OSError, ValueError) as error:
        parser.exit(1, f"core pins: {error}\n")


if __name__ == "__main__":
    main()
