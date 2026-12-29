"""Run the real launcher with isolated, offline catalog and media fixtures."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile


ROOT = Path(__file__).resolve().parents[2]
CATALOG = "https://api.arcadary.org/v1"
MEDIA = "https://media.arcadary.org/playthrough/fixture"


def key(url):
    return hashlib.sha256(url.encode()).hexdigest()


def write_document(cache, route, document):
    (cache / f"{key(f'{CATALOG}/{route}.json')}.cache").write_text(
        '"smoke-fixture"\n' + json.dumps(document), encoding="utf-8"
    )


def seed(data):
    library = data / "library"
    docs = data / "cache" / "documents"
    videos = data / "cache" / "videos"
    for directory in (library, docs, videos):
        directory.mkdir(parents=True)
    (data / "settings.json").write_text('{"CatalogConsent":true}', encoding="utf-8")

    for game_id, genre in (
        ("tetris", "Puzzle"),
        ("the-legend-of-zelda-ocarina-of-time", "Action-Adventure with Exploration and Puzzle Solving / Fantasy"),
        ("pokemon-red-and-blue", "Role-Playing / Turn-Based"),
    ):
        write_document(docs, f"games/{game_id}", {"id": game_id, "genre": genre})

    chapters = []
    for index, title in enumerate(("Opening", "Second chapter"), start=1):
        name = f"chapter-{index:03d}.webm"
        url = f"{MEDIA}/{name}"
        shutil.copyfile(ROOT / "core" / "tests" / "fixtures" / name, videos / f"{key(url)}.webm")
        chapters.append({"start": index - 1, "title": title, "url": url})
    # A full list exposes accidental focus scrolling on first entry.
    for index in range(2, 18):
        chapters.append({"start": index, "title": f"Chapter {index + 1}", "url": chapters[-1]["url"]})
    chapters[-2]["start"] = 3976.283
    chapters[-1]["start"] = 4058.433
    chapters[-1]["url"] = f"{MEDIA}/unavailable.webm"

    def owned_release(pattern, title, game_id, region, status="verified"):
        # One iNES PRG bank. These images identify different files and are never executed.
        program = bytes([pattern]) * (16 * 1024)
        cartridge = b"NES\x1a\x01" + bytes(11) + program
        checksum = hashlib.sha1(cartridge).hexdigest()
        rom = library / f"{checksum}.nes"
        rom.write_bytes(cartridge)
        rom.with_suffix(".nes.title").write_text(title, encoding="utf-8")
        write_document(docs, f"files/{checksum}", {
            "sha1": checksum, "status": status, "system": "nes", "game_id": game_id,
        })
        return {"system": "nes", "region": region, "files": [{"sha1": checksum, "status": status}]}

    def owned_atari_release(pattern, title, game_id):
        # A headered Atari 7800 image that identifies a file and is never executed.
        payload = bytes([pattern]) * (16 * 1024)
        header = bytearray(128)
        header[0] = 1
        header[1:10] = b"ATARI7800"
        header[49:53] = len(payload).to_bytes(4, "big")
        cartridge = bytes(header) + payload
        checksum = hashlib.sha1(cartridge).hexdigest()
        rom = library / f"{checksum}.a78"
        rom.write_bytes(cartridge)
        rom.with_suffix(".a78.title").write_text(title, encoding="utf-8")
        write_document(docs, f"files/{checksum}", {
            "sha1": checksum, "status": "verified", "system": "atari7800", "game_id": game_id,
        })
        return {"system": "atari7800", "region": "USA", "files": [{"sha1": checksum, "status": "verified"}]}

    for pattern, title, video_system in ((0, "A Incompatible Fixture", "snes"),
                                         (1, "B Compatible Fixture", "nes"),
                                         (3, "C Sample Fixture", "nes")):
        game_id = f"playthrough-smoke-{pattern}"
        releases = [owned_release(pattern, title, game_id, "USA")]
        # The recording itself is not seeded, so asking for it takes the offline path.
        releases[0]["recordings"] = [{"id": "fixture-recording", "video_id": f"fixture-{video_system}"}]
        if pattern == 0:
            alternate = owned_release(2, "Z Alternate Fixture", game_id, "Europe", status="unverified")
            warning = {"status": "attention", "reason": "The title screen flickers."}
            alternate["verification"] = {"steam_machine": warning, "steam_deck": warning}
            alternate["controls"] = [
                {"button": "a", "action": "Jump over hazards", "detail": "Hold for a higher jump."},
                {"button": "b", "action": "Not used"},
            ]
            releases.append(alternate)
            releases.append({"system": "nes", "region": "Region 0"})
            releases.extend({"system": "nes", "region": "USA, Europe", "label": f"{color} Version · Super Game Boy Enhanced"}
                            for color in ("Red", "Blue"))
            releases.extend({"system": "nes", "region": f"Region {i}"} for i in range(1, 16))
            releases.append({"system": "snes", "region": "Japan", "recordings": releases[0]["recordings"]})
        video = {"id": f"fixture-{video_system}", "system": video_system, "kind": "playthrough",
                 "position": 1, "duration": 4110, "chapters": chapters}
        story = {}
        if pattern == 3:
            video["is_sample"] = True
            releases[0]["recorded_video_ids"] = [video["id"]]
            video["chapters"] = chapters[:1]
            video["duration"] = 1
            releases.extend({"system": "snes", "region": region} for region in ("USA", "Europe"))
            releases[0]["verification"] = {device: {"status": "works"} for device in ("steam_machine", "steam_deck")}
            story = {"about": "About the sample.", "impact": "Literal [b]text[/b].", "significance": "Context."}
        videos = [video]
        pictures = []
        if pattern == 1:
            atari = owned_atari_release(pattern, title, game_id)
            atari["recordings"] = [{"id": "second-recording", "video_id": "atari-game-2"}]
            atari["recorded_video_ids"] = ["fixture-atari7800"]
            releases.append(atari)
            releases.extend({"system": system, "region": "Europe"} for system in ("nes", "atari7800"))
            releases.append({"system": "snes", "region": "Japan"})
            pictures = [
                {"system": system, "kind": kind, "url": f"{MEDIA}/{system}-{kind}.png"}
                for system, kind in (("nes", "title"), ("nes", "gameplay"), ("atari7800", "title"), ("snes", "title"))
            ]
            videos.insert(0, {**video, "id": "fixture-atari7800", "system": "atari7800", "duration": 1,
                              "chapters": [{"start": 0, "title": "Atari opening", "url": chapters[1]["url"]}]})
            videos.append({**videos[0], "id": "atari-game-2", "title": "Game 2", "position": 2,
                           "chapters": [{"start": 0, "title": "Atari second quest", "url": chapters[1]["url"]}]})
        write_document(docs, f"games/{game_id}", {
            "id": game_id,
            "title": title,
            "releases": releases,
            "videos": videos,
            "pictures": pictures,
            **story,
        })

    for pattern in range(4, 27):
        game_id = "double-dragon-ii-the-revenge" if pattern == 26 else f"library-smoke-{pattern}"
        title = f"Library Fixture {pattern:02d}"
        pictures = []
        if pattern in (24, 25):
            pictures.append({"kind": "poster", "url": f"{MEDIA}/{pattern}-poster.png"})
            pictures.append({"kind": "title", "url": f"{MEDIA}/{pattern}-title.png"})
        if pattern == 25:
            pictures.append({"kind": "landscape", "url": f"{MEDIA}/{pattern}-landscape.png"})
        write_document(docs, f"games/{game_id}", {
            "id": game_id, "title": title, "releases": [owned_release(pattern, title, game_id, "USA")],
            "pictures": pictures,
        })


def seed_c64_controls(data):
    library = data / "library"
    docs = data / "cache" / "documents"
    library.mkdir(parents=True)
    docs.mkdir(parents=True)
    (data / "settings.json").write_text('{"CatalogConsent":true}', encoding="utf-8")
    for pulse, title, release_fields in (
        (1, "C64 with a guide", {
            "controls": [
                {"button": "start", "action": "Start the game"},
                {"button": "select", "action": "Pause or resume"},
                {"button": "x", "action": "Launch Force"},
                {"button": "y", "action": "Skip trainer"},
            ],
            "input_overrides": {"start_key": "f1", "select_key": "space", "x_action": "space", "y_action": "n"},
        }),
        (2, "C64 without a guide", {}),
    ):
        # Version-zero TAP with one pulse. The fixture is browsed without starting a core.
        tape = b"C64-TAPE-RAW" + bytes(4) + (1).to_bytes(4, "little") + bytes([pulse])
        checksum = hashlib.sha1(tape).hexdigest()
        (library / f"{checksum}.tap").write_bytes(tape)
        game_id = f"c64-control-fixture-{pulse}"
        match = {"sha1": checksum, "system": "c64", "status": "verified"}
        write_document(docs, f"files/{checksum}", {**match, "game_id": game_id})
        write_document(docs, f"games/{game_id}", {
            "id": game_id, "title": title,
            "releases": [{"system": "c64", "region": "Europe", "files": [match], **release_fields}],
        })


def seed_manage_release(data):
    library = data / "library"
    docs = data / "cache" / "documents"
    saves = data / "saves"
    for directory in (library, docs, saves):
        directory.mkdir(parents=True)
    (data / "settings.json").write_text('{"CatalogConsent":true}', encoding="utf-8")
    game_id = "manage-release-fixture"
    files = []
    for pattern, title, slot in ((1, "A European boot", 1), (2, "B American boot", 1), (3, "Shared data", 2)):
        # An Amiga-sized image is enough to identify a disk that will never be booted.
        image = bytes([pattern]) + bytes(880 * 1024 - 1)
        checksum = hashlib.sha1(image).hexdigest()
        disk = library / f"{checksum}.adf"
        disk.write_bytes(image)
        disk.with_suffix(".adf.title").write_text(title, encoding="utf-8")
        (saves / f"{checksum}.adf").write_bytes(image)
        write_document(docs, f"files/{checksum}", {"sha1": checksum, "system": "amiga", "game_id": game_id})
        files.append({"sha1": checksum, "disk_number": slot, "status": "verified"})
    europe, usa, shared = files
    warning = {"status": "attention", "reason": "The title screen flickers."}
    write_document(docs, f"games/{game_id}", {
        "id": game_id, "title": "Manage Release Fixture",
        "releases": [
            {"system": "amiga", "region": "Europe", "disk_count": 2, "files": [europe, shared],
             "verification": {"steam_machine": warning, "steam_deck": warning}},
            {"system": "amiga", "region": "USA", "disk_count": 2, "files": [usa], "shared_disks": [shared]},
        ],
    })
    return sorted(saves.glob("*.adf"))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--headless", action="store_true", help="Skip only framebuffer readback")
    headless = parser.parse_args().headless
    godot = os.environ.get("GODOT_BIN")
    executable = shutil.which(godot) if godot else shutil.which("Godot") or shutil.which("godot")
    library = os.environ.get("ARCADARY_DAV1D")
    if not executable or not library or not Path(library).is_file():
        parser.error("Godot .NET and ARCADARY_DAV1D pointing to dav1d 1.5.5 are required")

    build = ROOT / "build"
    build.mkdir(exist_ok=True)
    with tempfile.TemporaryDirectory(prefix="playthrough-smoke-", dir=build) as directory:
        stage = Path(directory)
        project = stage / "client"
        data = stage / "data"
        for folder in ("client", "core/src", "docs/licenses"):
            shutil.copytree(ROOT / folder, stage / folder, ignore=shutil.ignore_patterns(".godot", "obj", "bin"))
        shutil.copyfile(ROOT / "LICENSE", stage / "LICENSE")
        seed(data)
        shutil.copyfile(Path(__file__).with_suffix(".gd"), project / "playthrough_smoke.gd")
        with (project / "project.godot").open("a", encoding="utf-8") as project_file:
            project_file.write('\n[autoload]\nPlaythroughSmoke="*res://playthrough_smoke.gd"\n')

        # Exercise the real pause menu and session teardown with the synthetic core.
        # Stage Godot so the fixture never touches the installed toolchain.
        source = Path(executable).resolve()
        executable = stage / "Godot"
        if sys.platform == "darwin":
            if source.parent.parts[-2:] != ("Contents", "MacOS"):
                parser.error("Use the Godot .NET executable in the app’s Contents/MacOS directory")
            executable = stage / "Contents" / "MacOS" / "Godot"
            shutil.copytree(source.parent.parent, stage / "Contents", symlinks=True)
        else:
            shutil.copy2(source, executable)
            (stage / "GodotSharp").symlink_to(source.parent / "GodotSharp", target_is_directory=True)
            (stage / "libdav1d.so.7").symlink_to(Path(library).resolve())
        subprocess.run(["cc", "-dynamiclib" if sys.platform == "darwin" else "-shared", "-fPIC",
                        str(ROOT / "core/tests/fixtures/controller-core.c"), "-o",
                        str(executable.parent / "mesen_libretro.so")], check=True)

        subprocess.run(["dotnet", "build", str(project / "Arcadary.Client.csproj"), "--nologo"], check=True)
        if sys.platform == "darwin":
            (executable.parent / "mesen_libretro.dylib").symlink_to("mesen_libretro.so")
        # These fixtures exercise installation detection without starting the cores.
        for system in ("tia", "swanstation"):
            (stage / f"{system}-fixture.so").touch()
        env = {
            **os.environ,
            "ARCADARY_DAV1D": str(Path(library).resolve()),
            "ARCADARY_PROSYSTEM": str(stage / "missing-prosystem.so"),
            "ARCADARY_TIA": str(stage / "tia-fixture.so"),
            "ARCADARY_BSNES": str(stage / "missing-bsnes.so"),
            "ARCADARY_MUPEN64PLUS": str(stage / "missing-mupen64plus.so"),
            "ARCADARY_SWANSTATION": str(stage / "swanstation-fixture.so"),
            "XDG_DATA_HOME": str(stage / "xdg-data"),
            "XDG_CONFIG_HOME": str(stage / "xdg-config"),
            "XDG_CACHE_HOME": str(stage / "xdg-cache"),
            # Catalog revalidation should immediately take the normal offline cache path.
            "https_proxy": "http://127.0.0.1:1",
            "HTTPS_PROXY": "http://127.0.0.1:1",
            "no_proxy": "",
            "NO_PROXY": "",
        }
        command = [str(executable), "--path", str(project), "--audio-driver", "Dummy",
                   "--log-file", str(stage / "godot.log")]
        user_args = [f"--data={data}"]
        if headless:
            command.append("--headless")
            user_args.append("--smoke-headless")
        # The first run checks device results as a Steam Deck. The later runs check that another computer shows none.
        env.pop("SteamDeck", None)
        subprocess.run([*command, "--", *user_args], env={**env, "SteamDeck": "1"}, check=True, timeout=45)
        launches = [json.loads(line) for line in (data / "launches.jsonl").read_text().splitlines()]
        assert [(entry["action"], entry["system"], entry["title"]) for entry in launches] == [
            ("play", "atari7800", "B Compatible Fixture"),
            ("play-from-here", "nes", "B Compatible Fixture"),
            ("play", "nes", "Z Alternate Fixture"),
            ("play", "nes", "A Incompatible Fixture"),
        ], launches

        controls_data = stage / "controls-data"
        seed_c64_controls(controls_data)
        subprocess.run([*command, "--", f"--data={controls_data}", "--smoke-c64-controls"],
                       env=env, check=True, timeout=15)

        manage_data = stage / "manage-data"
        saved_disks = seed_manage_release(manage_data)
        subprocess.run([*command, "--", f"--data={manage_data}", "--smoke-manage-release"],
                       env=env, check=True, timeout=15)
        assert all(saved.is_file() for saved in saved_disks), "Release removal deleted a saved disk"
        assert not list((manage_data / "library").glob("*.adf")), "Unused disks remained after final removal"


if __name__ == "__main__":
    main()
