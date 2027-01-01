import argparse
import hashlib
import json
import subprocess
import tempfile
from pathlib import Path


def tags(path):
    output = subprocess.check_output(["ffprobe", "-v", "error", "-show_entries", "format_tags", "-of", "json", path])
    return {k.upper(): v for k, v in json.loads(output)["format"].get("tags", {}).items()}


def generate(root):
    ffmpeg = ["ffmpeg", "-nostdin", "-v", "error"]
    silence = "anullsrc=r=44100:cl=stereo:d="
    for fmt, count in (("mp3", 80), ("flac", 12)):
        source = root / f"source.{fmt}"
        options = ["-id3v2_version", "0"] if fmt == "mp3" else []
        subprocess.run(
            [*ffmpeg, "-f", "lavfi", "-i", silence + "180", "-bitexact", *options, source],
            check=True,
        )
        if tags(source):
            raise ValueError(f"Unexpected tags on {source}")
        outputs = []
        for n in range(1, count + 1):
            outputs.extend(
                [
                    "-t",
                    "30",
                    "-c",
                    "copy",
                    "-metadata",
                    f"title=Track {n:02}",
                    "-metadata",
                    "artist=Fixture",
                    "-metadata",
                    "album=Collection",
                    root / f"{n:02}.{fmt}",
                ]
            )
        subprocess.run([*ffmpeg, "-i", source, *outputs], check=True)


def check_disk(directory):
    failures = {}
    for n in range(1, 13):
        name = f"{n:02}.{'mp3' if n % 2 else 'flac'}"
        actual = tags(directory / name)
        if (
            actual.get("REPLAYGAIN_TRACK_GAIN") != f"-{n}.25 dB"
            or actual.get("REPLAYGAIN_TRACK_PEAK") != f"0.{n:02}0000"
        ):
            failures[name] = actual
    return failures


def trial(root, dll, scenario, workers):
    with tempfile.TemporaryDirectory(dir=root) as scratch:
        output = subprocess.check_output(
            ["dotnet", dll, scenario, str(workers)],
            cwd=scratch if scenario == "write" else root,
            timeout=60,
        )
        result = json.loads(output)
        result["disk"] = check_disk(Path(scratch)) if scenario == "write" else {}
        return result


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("dll", type=Path, nargs="+", help="Paths to built Verify.dll files")
    parser.add_argument("--runs", type=int, default=10)
    parser.add_argument("--workers", type=int, nargs="+", default=[1, 8, 16])
    args = parser.parse_args()
    if args.runs < 1 or min(args.workers) < 1:
        parser.error("Runs and worker counts must be positive")
    builds = {dll.resolve(): hashlib.sha256(dll.with_name("ATL.dll").read_bytes()).hexdigest() for dll in args.dll}
    failed = False
    with tempfile.TemporaryDirectory() as temp:
        root = Path(temp)
        generate(root)
        for workers in args.workers:
            for run in range(1, args.runs + 1):
                for scenario in ("mp3", "flac", "write"):
                    for dll, sha in builds.items():
                        result = trial(root, dll, scenario, workers)
                        failed |= bool(result["errors"] or result["formats"] or result["disk"])
                        row = dict(sha256=sha, run=run, scenario=scenario, **result)
                        print(json.dumps(row), flush=True)
    return int(failed)


if __name__ == "__main__":
    raise SystemExit(main())
