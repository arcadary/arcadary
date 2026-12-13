"""Prove the core pin format accepts a new emulator and independently pinned tool."""

import json
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[2]


class CorePinsTest(unittest.TestCase):
    def setUp(self):
        self.lock = json.loads((ROOT / "core/src/data/emulator-cores.json").read_text())
        self.lock["cores"]["future-core"] = {
            "kind": "source",
            "repository": "https://git.example.test/arcade/core.git",
            "commit": "1" * 40,
            "source_prefix": "FutureCore",
            "display_version": "Example 1.0",
            "targets": ["linux-x64"],
            "build_tools": {
                "example-assembler": {
                    "repository": "https://git.example.test/tools/assembler.git",
                    "commit": "2" * 40,
                    "targets": ["linux-x64"],
                }
            },
        }

    def invoke(self, *args, error=None):
        with tempfile.TemporaryDirectory() as work:
            path = Path(work) / "emulator-cores.json"
            path.write_text(json.dumps(self.lock))
            result = subprocess.run(
                [sys.executable, ROOT / "tools/core-pins.py", "--lock", path, *args],
                capture_output=True, text=True,
            )
        if error is None:
            self.assertEqual(result.returncode, 0, result.stderr)
        else:
            self.assertEqual(result.returncode, 1, result.stdout)
            self.assertIn(error, result.stderr)
        return result.stdout.strip()

    def test_build_target_and_tool(self):
        self.invoke("check")
        self.assertEqual(self.invoke("build", "future-core", "linux-x64").split("\t"), [
            "https://git.example.test/arcade/core.git", "1" * 40, "FutureCore-1111111",
            self.lock["toolchains"]["linux-x64"],
        ])
        self.assertEqual(self.invoke("build-tool", "future-core", "example-assembler", "linux-x64"),
                         "https://git.example.test/tools/assembler.git\t" + "2" * 40)
        self.invoke("build", "future-core", "macos-arm64", error="has no pin for target macos-arm64")
        self.invoke("release", "future-core", "linux-x64", error="no approved release binary SHA-256")
        self.lock["cores"]["future-core"]["release_sha256"] = {"linux-x64": "3" * 64}
        self.assertEqual(self.invoke("release", "future-core", "linux-x64"), "3" * 64)

    def test_build_tool_git_revision_and_sdk_are_required(self):
        self.lock["cores"]["future-core"]["build_tools"]["example-assembler"]["commit"] = "main"
        self.invoke("check", error="example-assembler Git commit")
        self.lock["cores"]["future-core"]["build_tools"]["example-assembler"]["commit"] = "2" * 40
        self.lock["toolchains"]["linux-x64"] = "registry.example.test/steam/sdk:latest"
        self.invoke("check", error="linux-x64 toolchain image digest")

    def test_prebuilt_entry_can_declare_one_target(self):
        sha = "4" * 64
        self.lock["cores"]["next-core"] = {
            "kind": "prebuilt",
            "repository": "https://git.example.test/arcade/next.git",
            "commit": "5" * 40,
            "source_suffix": "source",
            "source_url": "https://release.example.test/next.tar.gz",
            "source_sha256": "6" * 64,
            "binaries": {
                "macos-arm64": {
                    "url": "https://release.example.test/core.dylib",
                    "filename": "core.dylib",
                    "sha256": sha,
                },
            },
        }
        self.assertEqual(self.invoke("binary", "next-core", "macos-arm64"), f"cores/macos-arm64/core.dylib\t{sha}")
        self.assertEqual(self.invoke("release", "next-core", "macos-arm64"), sha)
        self.invoke("binary", "next-core", "linux-x64", error="has no pin for target linux-x64")
        self.lock["cores"]["next-core"]["binaries"]["macos-arm64"].pop("sha256")
        self.invoke("check", error="macos-arm64 is missing sha256")


    def test_source_build_can_pin_its_input_archive(self):
        source = self.lock["cores"]["future-core"]
        source["repository"] = "https://github.com/example/core.git"
        source["source_sha256"] = sha = "6" * 64
        path = "build/downloads/future-core-1111111-source.tar.gz"
        self.assertEqual(self.invoke("source", "future-core"), f"{'1' * 40}\t{path}\t{sha}")
        self.assertEqual(self.invoke("artifact", path),
                         f"https://codeload.github.com/example/core/tar.gz/{'1' * 40}\t{sha}")
        source["source_sha256"] = "incorrect"
        self.invoke("check", error="future-core source SHA-256")


if __name__ == "__main__":
    unittest.main()
