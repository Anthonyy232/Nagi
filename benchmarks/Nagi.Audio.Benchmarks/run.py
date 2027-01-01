import argparse
import hashlib
import json
import re
import shutil
import subprocess
import sys
import tempfile
from http.server import BaseHTTPRequestHandler, HTTPServer
from pathlib import Path
from statistics import median
from threading import Thread

PROJECT = Path(__file__).resolve().parent
ALBUM = ("one.flac", "two.flac")
LOSSY = ("mp3", "m4a", "opus")
SCAN_FORMATS = {
    "latm.aac": "-c:a aac -f latm",
    "ima.aiff": "-c:a adpcm_ima_qt",
    "g726.wav": "-ar 8000 -c:a g726",
    "wave64.wav": "-f w64",
}
FORMATS = {
    "aac": "aac -f adts",
    "aiff": "pcm_s16be",
    "flac": "flac",
    "m4a": "aac",
    "m4b": "aac -f mp4",
    "mp3": "libmp3lame -q:a 2",
    "ogg": "libvorbis",
    "oga": "libvorbis -f ogg",
    "opus": "libopus",
    "wav": "pcm_s16le",
    "wma": "wmav2",
    "wv": "wavpack",
    "webm": "libopus",
    "asf": "wmav2",
    "mp4": "aac",
    "m4v": "aac -f mp4",
    "mpeg": "mp2 -f mpeg",
    "mpg": "mp2 -f mpeg",
    "mpe": "mp2 -f mpeg",
}


def ffmpeg(*args):
    return subprocess.check_output(["ffmpeg", "-v", "error", "-nostdin", "-y", *args], timeout=30)


def generate(directory, features, steady):
    def tone(name, hz=1000, seconds=3, filters="volume=-59dB", *codec):
        ffmpeg(
            "-f",
            "lavfi",
            "-i",
            f"sine=f={hz}:r=48000:d={seconds}",
            "-af",
            filters,
            "-ac",
            "2",
            *codec,
            directory / name,
        )

    tone("one.flac")
    tone("two.flac", 500)
    tone("short.flac", seconds=1)
    tone("seek.flac", seconds=8, filters="volume=-59dB,adelay=3000:all=1")
    tone("previous.flac", seconds=2, filters="volume=-59dB,apad=whole_dur=11")
    if steady:
        for extension in ("mp3", "flac"):
            ffmpeg(
                "-f",
                "lavfi",
                "-i",
                "anoisesrc=c=pink:r=48000:a=0.0002:d=15:s=73",
                "-ac",
                "2",
                "-c:a",
                *FORMATS[extension].split(),
                directory / f"long.{extension}",
            )
    if steady or features:
        tone("live.flac", seconds=16)
    if features:
        tone("reference.flac", hz=997, filters="volume=0dB")
        for file, codec in SCAN_FORMATS.items():
            ffmpeg("-f", "lavfi", "-i", "sine=f=997:r=48000:d=3", *codec.split(), directory / file)
        tone("short.mp3", seconds=1)
        tone("long.aac", seconds=6, filters="volume=-50dB")
        tone("padded.flac", filters="volume=-59dB,adelay=200:all=1,apad=pad_dur=0.2")
        for extension in ("flac", "mp3"):
            codec = FORMATS[extension].split()
            for name, hz in (("first", 1000), ("next", 500)):
                tone(f"{name}-44100.{extension}", hz, 3, "volume=-59dB", "-ar", "44100", "-c:a", *codec)
        source = directory / "one.flac"
        ffmpeg(
            "-i", source, "-ar", "96000", "-sample_fmt", "s32", "-bits_per_raw_sample", "24", directory / "hires.flac"
        )
        ffmpeg("-i", source, "-ac", "6", "-channel_layout", "5.1", directory / "surround.flac")
        ffmpeg("-i", source, "-ac", "1", "-ar", "22050", "-c:a", "libmp3lame", directory / "mono.mp3")
        ffmpeg("-i", source, "-c:a", "copy", "-metadata", "REPLAYGAIN_TRACK_GAIN=-6.00 dB", directory / "tagged.flac")
        for extension, codec in FORMATS.items():
            tone(f"sample.{extension}", 1000, 3, "volume=-50dB", "-c:a", *codec.split())
            if extension in LOSSY:
                tone(f"next.{extension}", 500, 3, "volume=-50dB", "-c:a", *codec.split())
        (directory / "broken.mp3").write_bytes(b"invalid audio")
        (directory / "one.ttml").write_text("<tt>sidecar</tt>")
        (directory / "夜 [1], # & %.flac").write_bytes((directory / "one.flac").read_bytes())


class Stream(BaseHTTPRequestHandler):
    def do_GET(self):
        self.server.requests.append((self.headers.get("User-Agent"), self.headers.get("Range")))
        if self.path != "/stream?token=test" or self.server.data is None:
            self.send_error(404)
            return
        data = self.server.data
        selection = re.fullmatch(r"bytes=(\d+)-(\d*)", self.headers.get("Range", ""))
        first, last = 0, len(data) - 1
        if selection:
            first = int(selection[1])
            if selection[2]:
                last = min(last, int(selection[2]))
            if first > last:
                self.send_error(416)
                return
        self.send_response(206 if selection else 200)
        self.send_header("Content-Type", self.server.media_type)
        self.send_header("Content-Length", str(last - first + 1))
        self.send_header("Accept-Ranges", "bytes")
        if selection:
            self.send_header("Content-Range", f"bytes {first}-{last}/{len(data)}")
        self.end_headers()
        try:
            self.wfile.write(data[first : last + 1])
        except (ConnectionResetError, BrokenPipeError):
            pass

    def log_message(self, *args):
        pass


def streams(directory, measure):
    with HTTPServer(("127.0.0.1", 0), Stream) as server:
        thread = Thread(target=server.serve_forever)
        thread.start()
        url = f"http://127.0.0.1:{server.server_port}/stream?token=test"
        try:
            for name, file, content_type, extension in [
                ("flac", "sample.flac", "audio/flac", "flac"),
                ("m4a", "sample.m4a", "audio/mp4", "m4a"),
                ("transcoded", "sample.mp3", "audio/mpeg", "flac"),
                ("probe", "sample.mp3", "audio/mpeg", "unknown"),
                ("missing", None, "text/plain", "flac"),
            ]:
                server.data = (directory / file).read_bytes() if file else None
                server.media_type = content_type
                server.requests = []
                result = measure(f"http/{name}", "tone", f"server.{extension}", "http", url)
                result["requests"] = server.requests
        finally:
            server.shutdown()
            thread.join()


def compare_pcm(directory, first, second):
    def pcm(file):
        return ffmpeg("-i", directory / file, "-f", "s32le", "-")

    reference = pcm(first) + pcm(second)
    output = pcm("joined.wav")
    return {"frames": len(output) // 8, "exact": len(reference) == 288000 * 8 and output == reference}


def experiment(options, directory, results):
    app = directory / "app"
    subprocess.run(
        ["dotnet", "build", PROJECT, "-c", "Release", "-p:Platform=x64", "-o", app, "-v:q"],
        check=True,
    )
    library = app / "libmpv-2.dll"
    if options.libmpv:
        shutil.copyfile(options.libmpv, library)
    digest = hashlib.sha256()
    with library.open("rb") as file:
        while chunk := file.read(1024 * 1024):
            digest.update(chunk)
    print(f"libmpv: {library.stat().st_size:,} bytes, SHA-256 {digest.hexdigest()}", flush=True)
    features = options.suite in ("features", "all")
    timing = options.suite in ("timing", "all")
    generate(directory, features, timing)

    def measure(case, scenario, *extra):
        command = [app / "Nagi.Audio.Benchmarks.exe", scenario, directory, *extra]
        try:
            run = subprocess.run(command, capture_output=True, timeout=25, check=True)
            result = json.loads(run.stdout)
            if scenario == "pcm":
                result.update(compare_pcm(directory, *extra))
        except (subprocess.CalledProcessError, subprocess.TimeoutExpired) as error:
            result = {"failure": (error.stderr or b"").decode(errors="replace") or str(error)}
        print(case, json.dumps(result, ensure_ascii=True), flush=True)
        results.setdefault(case, []).append(result)
        return result

    if options.suite != "timing":
        measure("pcm/flac", "pcm", *ALBUM)
        measure("controls", "controls")
        measure("mixer", "mixer")
        measure("short", "tone", "short.flac", "flat")
        measure("repeat", "repeat", *ALBUM)
    if features:
        measure("normalization", "normalize", "reference.flac")
        for file in SCAN_FORMATS:
            measure(f"normalization/{file}", "normalize", file)
        for extension in FORMATS:
            measure(f"format/{extension}", "tone", f"sample.{extension}", "flat")
        for file in ("short.mp3", "long.aac", "padded.flac", "hires.flac", "surround.flac", "mono.mp3"):
            measure(file, "tone", file, "flat")
        reference = measure("level/flat", "tone", "one.flac", "flat").get("rms")
        for mode, db in (("eq", 6), ("preamp", -6), ("gain", -6), ("quiet", 14), ("tagged", -6)):
            file = "tagged.flac" if mode == "tagged" else "one.flac"
            row = measure(f"level/{mode}", "tone", file, "gain" if mode == "tagged" else mode)
            expected = 10 ** (db / 20)
            if reference and "rms" in row and abs(row["rms"] / reference - expected) > expected * 0.05:
                row["failure"] = f"Expected {db:+} dB relative to flat playback"
        for mode in ("adjacent", "half", "speed", "mute", "fade"):
            measure(f"level/{mode}", "tone", "one.flac", mode)
        measure("level/mono-eq", "tone", "mono.mp3", "treble")
        measure("unicode", "tone", "夜 [1], # & %.flac", "flat")
        measure("corrupt", "tone", "broken.mp3", "flat")
        measure("preseek", "tone", "seek.flac", "preseek")
        streams(directory, measure)
        for extension in LOSSY:
            pair = (f"sample.{extension}", f"next.{extension}")
            measure(f"pcm/{extension}", "pcm", *pair)
            measure(f"gap/{extension}", "gap", *pair)
        for extension in ("flac", "mp3"):
            measure(f"gap/44100/{extension}", "gap", f"first-44100.{extension}", f"next-44100.{extension}")
        measure("gap/mixed", "gap", "one.flac", "next-44100.flac")
        measure("gap/44100-to-48000", "gap", "first-44100.flac", "two.flac")
        measure("gap/96000-to-44100", "gap", "hires.flac", "next-44100.flac")
    for _ in range(options.rounds if timing else 1):
        measure("gap", "gap", *ALBUM)
        if options.suite != "features":
            measure("latency", "latency")
            measure("previous", "previous")
        if features or timing:
            measure("live", "live")
        if timing:
            for extension in ("flac", "mp3"):
                measure(f"steady/{extension}", "steady", f"long.{extension}")


def unexpected(case, row):
    if "failure" in row or row.get("exact") is False:
        return True
    if case == "normalization":
        return abs(row["loudnessLufs"] + 21.1) > 0.2 or abs(row["peak"] - 0.0884) > 0.001
    if case.startswith("normalization/"):
        return abs(row["loudnessLufs"] + 21.1) > 1
    if case in ("corrupt", "http/missing"):
        return row["outcome"] != "error" or row["signalMs"] > 0
    if "outcome" in row and row["outcome"] != "eof":
        return True
    if "hz" in row:
        if case == "level/mute":
            return row["signalMs"] > 0
        if row["signalMs"] == 0:
            return True
        if case == "short" and row["signalMs"] < 950:
            return True
        if case == "level/speed" and not 1700 <= row["signalMs"] <= 2200:
            return True
        return abs(row["hz"] - 1000) > 3
    if case == "repeat" and (
        row["replayGapMs"] >= 1 or abs(row["replayMs"] - 3000) > 250 or abs(row["spanMs"] - 9000) > 250
    ):
        return True
    if case in ("gap", "repeat") or case.startswith("gap/"):
        return (
            row["gapMs"] >= 1
            or row["trackChangedMs"] is None
            or abs(row["trackChangedMs"]) > 250
            or abs(row["beforeRatio"] - 1) > 0.05
            or abs(row["afterRatio"] - 10 ** (-6 / 20)) > 0.05
        )
    if case == "controls":
        return (
            row["ends"] != 0
            or row["errors"] != 1
            or row["invalid"]
            or row["accepted"] != 1.125
            or not all(row[k] for k in ("selected", "reset", "paused", "resume", "cancelledFade", "faded", "stopped"))
        )
    if case == "live":
        cuts = (row["unmuteRatio"], row["selectedRatio"], row["resetRatio"])
        return (
            row["boostMs"] is None
            or row["cutMs"] is None
            or row["boostGapMs"] >= 1
            or row["cutGapMs"] >= 1
            or abs(row["afterSeekRatio"] - 10 ** (6 / 20)) > 0.05
            or row["muteRatio"] != 0
            or any(abs(level - 10 ** (-6 / 20)) > 0.05 for level in cuts if level is not None)
        )
    if case == "mixer":
        return (
            abs(row["initial"] - 0.5) > 0.02
            or abs(row["reported"] - 0.35) > 0.02
            or abs(row["after"] - 0.35) > 0.02
            or not row["muted"]
            or not row["afterMute"]
            or abs(row["replaced"] - 0.2) > 0.02
            or not row["replacedMute"]
            or row["restoredMute"]
            or abs(row["restored"] - 1) > 0.02
        )
    return False


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--suite", choices=("quick", "features", "timing", "all"), default="quick")
    parser.add_argument("--rounds", type=int, default=6)
    parser.add_argument(
        "--libmpv", type=Path, help="Test a trusted, self-contained x64 libmpv-2.dll in the temporary app"
    )
    parser.add_argument("--out", type=Path, default=PROJECT / "bin" / "measurements.json")
    options = parser.parse_args()
    if options.rounds < 1:
        parser.error("rounds must be positive")
    if options.libmpv and not options.libmpv.is_file():
        parser.error("--libmpv must point to an existing DLL")
    results = {}
    try:
        with tempfile.TemporaryDirectory(prefix="nagi-audio-") as folder:
            experiment(options, Path(folder), results)
    finally:
        options.out.parent.mkdir(parents=True, exist_ok=True)
        options.out.write_text(json.dumps(results, indent=2) + "\n", encoding="utf-8")
    failed = False
    for case, runs in results.items():
        if any(unexpected(case, row) for row in runs):
            print("Failed", case, file=sys.stderr)
            failed = True
        elif len(runs) > 1:
            print(
                case, {k: round(median(r[k] for r in runs), 2) for k in runs[0] if all(r[k] is not None for r in runs)}
            )
    return int(failed)


if __name__ == "__main__":
    sys.exit(main())
