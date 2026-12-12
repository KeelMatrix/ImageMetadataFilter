"""Prepare and check a local, attributed corpus. Requires Pillow. No images are redistributed."""
import argparse
import csv
import hashlib
import io
import json
from pathlib import Path
import subprocess
import tarfile

from PIL import Image, PngImagePlugin

from metadata import inspect, require

ARCHIVE_SHA = "4c54ace7911aaffe13a365c34f650e71dd5bf1be0a58b464e5a7183e3e595d9c"


def sha(data):
    return hashlib.sha256(data).hexdigest()


def prepare(archive, work):
    with archive.open("rb") as source:
        if hashlib.file_digest(source, "sha256").hexdigest() != ARCHIVE_SHA:
            raise ValueError("Unexpected flower_photos archive")
    images = work / "input"
    images.mkdir(parents=True)
    with tarfile.open(archive) as tf, (work / "credits.tsv").open("w", encoding="utf-8", newline="") as stream:
        licenses = tf.extractfile("flower_photos/LICENSE.txt").read().decode("utf-8")
        require("https://creativecommons.org/licenses/by/2.0/" in licenses, "Unexpected license")
        credits = dict(line.split(" CC-BY by ", 1) for line in licenses.splitlines() if " CC-BY by " in line)
        writer = csv.writer(stream, delimiter="\t")
        writer.writerow(["input", "archive_member", "photographer_and_original_url", "license", "encoding", "source_sha256", "input_sha256"])
        conversions = work / "conversions"
        conversions.mkdir()
        queued = []
        # Use distinct photographs across five classes. Keep 100 actual JPEG files in their original encoding.
        families = sorted({name.split("/")[0] for name in credits})
        selection = [sorted(name for name in credits if name.startswith(family + "/"))[:40] for family in families]
        # Read the compressed archive in member order, then process the small selected set.
        wanted = {"flower_photos/" + name for names in selection for name in names}
        photos = {entry.name: tf.extractfile(entry).read() for entry in tf.getmembers() if entry.name in wanted}
        for family, names in zip(families, selection):
            for index, name in enumerate(names):
                data = photos["flower_photos/" + name]
                original = sha(data)
                dest = family + "-" + Path(name).name
                encoding = "original archive JPEG (device unknown)"
                if index >= 30:
                    (conversions / dest).write_bytes(data)
                    queued.append((dest, name, original))
                    continue
                if index >= 20:
                    dest = Path(dest).stem + ".png"
                    with Image.open(io.BytesIO(data)) as photo:
                        pixels = photo.convert("RGB")
                        buf = io.BytesIO()
                        if index % 2:
                            pixels = pixels.quantize(128)
                        info = PngImagePlugin.PngInfo()
                        info.add_text("Description", "local corpus preparation")
                        pixels.save(buf, format="PNG", pnginfo=info)
                        data = buf.getvalue()
                        encoding = "Pillow PNG " + pixels.mode
                (images / dest).write_bytes(data)
                writer.writerow([dest, name, credits[name], "https://creativecommons.org/licenses/by/2.0/", encoding, original, sha(data)])
        # A second known encoder without inferring camera models from archive names.
        subprocess.run(["pwsh", "-NoProfile", "-File", Path(__file__).with_name("Encode.ps1"),
                        conversions, images], check=True)
        for dest, name, original in queued:
            dest = Path(dest).stem + ".png"
            writer.writerow([dest, name, credits[name], "https://creativecommons.org/licenses/by/2.0/",
                             "Windows GDI+ PNG", original, sha((images / dest).read_bytes())])
    with (work / "credits.tsv").open(encoding="utf-8") as stream:
        rows = list(csv.DictReader(stream, delimiter="\t"))
    credited = {row["input"]: row["input_sha256"] for row in rows}
    require(len(rows) == len({row["source_sha256"] for row in rows}) == len(set(credited.values())) == 200,
            "Incomplete or repeated corpus")
    inventory(work, credited)


def inventory(work, hashes, refusals=None):
    """Freeze the expected outcomes before the installed consumer runs."""
    refusals = refusals or {}
    with (work / "expectations.tsv").open("x", encoding="utf-8", newline="") as stream:
        writer = csv.writer(stream, delimiter="\t")
        writer.writerow(["image", "sha256", "failure", "reason"])
        for name, digest in sorted(hashes.items()):
            failure, reason = refusals.get(name, ("None", ""))
            writer.writerow([name, digest, failure, reason])


def report(path):
    with path.open(encoding="utf-8-sig", newline="") as stream:
        rows = list(csv.DictReader(stream, delimiter="\t"))
    by_name = {row["image"]: row for row in rows}
    require(by_name and len(rows) == len(by_name), "Empty or duplicate report")
    return by_name


def pixels(path):
    with Image.open(path) as image:
        return image.size, sha(image.convert("RGBA").tobytes())


def verify(source, dest, expected, result):
    data = source.read_bytes()
    require(sha(data) == expected["sha256"], "Source hash changed")
    require(result["failure"] == expected["failure"], "Unexpected outcome")
    if expected["failure"] != "None":
        require(expected["reason"].strip() and not result["orientation"] and result["flags"] == "0"
                and result["offset"] and not result["gdi_input"] and not result["gdi_output"],
                "Unjustified refusal or partial preservation")
        return {"refused": expected["failure"], "reason": expected["reason"]}

    filtered = dest.read_bytes()
    before, after = inspect(data), inspect(filtered, output=True)
    require(before.format == after.format == result["format"], "Format mismatch")
    require(before.retained == after.retained, "Retained bytes changed")
    require(before.fields == after.fields and (not before.fields or before.order == after.order),
            "Presentation fields changed")
    require(int(result["flags"]) == before.flags == after.flags
            and result["orientation"] == str(before.fields.get("Orientation", "")), "False preservation claim")
    require(not result["offset"] and int(result["consumed"]) == len(data)
            and int(result["written"]) == len(filtered), "Byte counts or offset differ")
    for key in ("exif", "xmp", "comments", "text", "time", "thumbnails"):
        require(int(result[key]) == before.removed[key], "Removal count mismatch")
    require(len(bytes.fromhex(result["gdi_input"])) == 32
            and result["gdi_input"] == result["gdi_output"], "Missing or different GDI+ pixels")
    left, right = pixels(source), pixels(dest)
    require(left == right, "Pillow pixel difference")
    return {"output_sha256": sha(filtered), "retained_sha256": after.retained,
            "expected_fields": before.fields, "output_fields": after.fields,
            "expected_flags": before.flags, "removed": dict(before.removed),
            "size": left[0], "pillow_input": left[1], "pillow_output": right[1]}


def check(work):
    expected = report(work / "expectations.tsv")
    results = report(work / "outcomes.tsv")
    inputs, outputs = work / "input", work / "output"
    require(expected.keys() == results.keys() == {p.name for p in inputs.iterdir()}, "Input or result missing or extra")
    successes = {name for name, row in expected.items() if row["failure"] == "None"}
    require(successes == {p.name for p in outputs.iterdir()}, "Output missing or extra")
    records = []
    for name, row in expected.items():
        try:
            checks = verify(inputs / name, outputs / name, row, results[name])
        except ValueError as exc:
            raise ValueError(f"{name}: {exc}") from exc
        records.append({"image": name, "expected": row, "actual": results[name], **checks})
    return records


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("work", type=Path)
    parser.add_argument("--archive", type=Path)
    args = parser.parse_args()
    if args.archive:
        prepare(args.archive, args.work)
    else:
        records = check(args.work)
        (args.work / "checks.json").write_text(json.dumps(records, indent=2), encoding="utf-8")
        print(f"Reconciled {len(records)} outcomes including {sum('refused' in r for r in records)} expected refusals.")
