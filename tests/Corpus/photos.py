"""Prepare and check a local, attributed corpus. Requires Pillow. No images are redistributed."""
import argparse
from collections import Counter
import csv
import hashlib
import io
import json
from pathlib import Path
import subprocess
import tarfile

from PIL import Image, PngImagePlugin

from metadata import Refusal, inspect, require
from recipes import Case, recipes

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
        require("All images in this archive are licensed under the Creative Commons By-Attribution License" in licenses
                and "https://creativecommons.org/licenses/by/2.0/" in licenses, "Unexpected license")
        credits = dict(line.split(" CC-BY by ", 1) for line in licenses.splitlines() if " CC-BY by " in line)
        writer = csv.writer(stream, delimiter="\t")
        writer.writerow(["input", "archive_member", "photographer_and_original_url", "license", "encoding", "source_sha256", "input_sha256"])
        conversions = work / "conversions"
        conversions.mkdir()
        queued = []
        # Use distinct photographs across five classes. Keep 100 actual JPEG files in their original encoding.
        families = sorted({name.split("/")[0] for name in credits})
        selection = [sorted(name for name in credits if name.startswith(family + "/"))[:40] for family in families]
        require(len(families) == 5 and all(len(names) == 40 for names in selection), "Incomplete selection")
        # Read the compressed archive in member order, then process the small selected set.
        wanted = {"flower_photos/" + name for names in selection for name in names}
        photos = {entry.name: tf.extractfile(entry).read() for entry in tf.getmembers() if entry.name in wanted}
        for family, names in zip(families, selection):
            for index, name in enumerate(names):
                require(" - https://www.flickr.com/photos/" in credits[name], "Missing source credit")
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
    inventory(work, photo_sources(work))


def photo_sources(work):
    with (work / "credits.tsv").open(encoding="utf-8") as stream:
        rows = list(csv.DictReader(stream, delimiter="\t"))
    for key in ("input", "archive_member", "source_sha256", "input_sha256"):
        require(len(rows) == len({row[key] for row in rows}) == 200, "Incomplete or repeated corpus")
    require(Counter(row["encoding"] for row in rows) == {
        "original archive JPEG (device unknown)": 100, "Windows GDI+ PNG": 50,
        "Pillow PNG P": 25, "Pillow PNG RGB": 25}, "Unclassified photo encoders")
    return {row["input"]: row for row in rows}


def photo_profile(meta, encoding):
    """Only these reviewed archive and conversion shapes can supply photo positives."""
    counts = meta.carriers
    require(not meta.fields and not meta.documents and meta.containers <= 15, "Unclassified photo metadata")
    if encoding == "original archive JPEG (device unknown)":
        required = {"FFE0": 1, "FFDB": 2, "FFC0": 1, "FFC4": 4, "FFDA": 1, "FFD9": 1}
        optional = {"FFE1", "FFE2", "FFFE"}
        require(meta.profile == "JPEG SOF0, 8 bit, 3 components" and
                all(counts[k] == v for k, v in required.items()) and set(counts) <= required.keys() | optional and
                all(counts[k] <= 1 for k in optional) and not meta.removed["thumbnails"] and
                meta.tags == (["IFD0/8298"] if counts["FFE1"] else []), "Unclassified archive JPEG")
    else:
        indexed = encoding == "Pillow PNG P"
        require(meta.profile == f"PNG type {3 if indexed else 2}, depth 8, interlace 0", "Unclassified photo PNG")
        prefix = tuple(k for k in counts if k not in ("IHDR", "IDAT", "IEND"))
        if encoding == "Windows GDI+ PNG":
            require(tuple(k for k in prefix if k != "tEXt") in (
                ("sRGB", "gAMA", "pHYs"), ("gAMA", "cHRM", "iCCP", "pHYs"), ("gAMA", "iCCP", "pHYs"))
                and counts["tEXt"] <= 2, "Unclassified GDI+ color or text")
        elif encoding in ("Pillow PNG P", "Pillow PNG RGB"):
            tail = ("tEXt", "PLTE") if indexed else ("tEXt",)
            require(prefix in (tail, ("iCCP",) + tail) and counts["tEXt"] == 1, "Unclassified Pillow PNG")
        else:
            raise ValueError("Unclassified photo encoder")


def classify(name, data, source):
    """Require both a reviewed source and an independent reading of the actual bytes."""
    digest = sha(data)
    synthetic = isinstance(source, Case)
    if synthetic:
        require(data == source.data, "Source hash changed or unclassified fixture")
        origin, characters = "synthetic", source.max_characters
    else:
        require(isinstance(source, dict) and source.get("input") == name and source.get("input_sha256") == digest,
                "Unclassified photo source")
        origin, characters = source["encoding"], 262144
        require(origin != "original archive JPEG (device unknown)" or source["source_sha256"] == digest,
                "Archive JPEG changed")
    try:
        meta = inspect(data, max_characters=characters)
    except Refusal as exc:
        meta, failure, reason = exc.metadata, exc.failure, str(exc)
    else:
        if not synthetic:
            photo_profile(meta, origin)
        failure, reason = "None", f"{origin}, {meta.profile}, verified framing and presentation"
    if synthetic:
        require(failure == source.failure, f"Recipe disagreement for {name}: {failure} ({reason})")
        if source.header_count is not None:
            require(meta.containers == source.header_count and meta.format == "Jpeg" and not meta.metadata_bytes
                    and not meta.removed and not meta.fields, "Unclassified JPEG header sample")
    facts = dict(vars(meta), order=meta.order if meta.removed["exif"] else None)
    if not synthetic:
        facts["credit_sha256"] = sha(json.dumps(source, sort_keys=True).encode())
    row = dict(image=name, sha256=digest, failure=failure, reason=reason, max_characters=str(characters),
               facts=json.dumps(facts, sort_keys=True, separators=(",", ":")))
    return meta, row


def inventory(work, sources):
    """Decide every outcome from the original bytes before the installed consumer runs."""
    inputs = work / "input"
    require(sources and sources.keys() == {p.name for p in inputs.iterdir()}, "Incomplete inventory")
    rows = []
    for name, source in sorted(sources.items()):
        data = (inputs / name).read_bytes()
        _, row = classify(name, data, source)
        rows.append(row)
    with (work / "expectations.tsv").open("x", encoding="utf-8", newline="") as stream:
        writer = csv.DictWriter(stream, fieldnames=rows[0], delimiter="\t")
        writer.writeheader()
        writer.writerows(rows)
    print(f"Classified {len(rows)} originals before filtering, {sum(row['failure'] != 'None' for row in rows)} exclusions.")


def report(path):
    with path.open(encoding="utf-8-sig", newline="") as stream:
        reader = csv.DictReader(stream, delimiter="\t", strict=True)
        rows = list(reader)
        require(reader.fieldnames and len(reader.fieldnames) == len(set(reader.fieldnames))
                and all(None not in r and None not in r.values() for r in rows), "Malformed report")
    by_name = {row["image"]: row for row in rows}
    require(by_name and len(rows) == len(by_name), "Empty or duplicate report")
    return by_name


def pixels(path):
    with Image.open(path) as image:
        return image.size, sha(image.convert("RGBA").tobytes())


def verify(source, dest, expected, result, reference):
    data = source.read_bytes()
    before, row = classify(source.name, data, reference)
    failure, reason = row["failure"], row["reason"]
    require(failure == expected["failure"], f"Input admission mismatch: {failure} ({reason})")
    require(expected == row, "Source facts, reason or hash changed")
    require(result["failure"] == failure, "Unexpected outcome")
    for key in ("exif", "xmp", "comments", "text", "time", "thumbnails"):
        require(result[key] == str(before.removed[key]), "Removal count mismatch")
    if failure != "None":
        require(not dest.exists() and not result["orientation"] and result["flags"] == "0"
                and result["format"] == before.format and result["offset"] == str(before.offset)
                and before.offset <= int(result["consumed"]) <= len(data)
                and 0 <= int(result["written"]) <= len(data) + 1024
                and not result["gdi_input"] and not result["gdi_output"],
                "Unjustified refusal or partial preservation")
        return {"refused": failure, "reason": reason, "published": False}

    filtered = dest.read_bytes()
    require(len(filtered) <= len(data) + 1024, "Excess output")
    after = inspect(filtered, output=True)
    require(before.format == after.format == result["format"], "Format mismatch")
    require(before.retained == after.retained, "Retained bytes changed")
    require(before.fields == after.fields and (not before.fields or before.order == after.order),
            "Presentation fields changed")
    require(int(result["flags"]) == before.flags == after.flags
            and result["orientation"] == str(before.fields.get("Orientation", "")), "False preservation claim")
    require(not result["offset"] and int(result["consumed"]) == len(data)
            and int(result["written"]) == len(filtered), "Byte counts or offset differ")
    require(len(bytes.fromhex(result["gdi_input"])) == 32
            and result["gdi_input"] == result["gdi_output"], "Missing or different GDI+ pixels")
    left, right = pixels(source), pixels(dest)
    require(left == right, "Pillow pixel difference")
    return {"output_sha256": sha(filtered), "retained_sha256": after.retained,
            "input_retained_sha256": before.retained, "profile": before.profile,
            "input_carriers": before.carriers, "output_carriers": after.carriers,
            "input_tags": before.tags, "output_tags": after.tags,
            "input_order": before.order if before.removed["exif"] else None,
            "output_order": after.order if after.removed["exif"] else None,
            "expected_fields": before.fields, "output_fields": after.fields,
            "expected_flags": before.flags, "removed": dict(before.removed),
            "size": left[0], "pillow_input": left[1], "pillow_output": right[1]}


def check(work, sources=None):
    expected = report(work / "expectations.tsv")
    if sources is None:
        fixtures = Path(__file__).resolve().parents[1] / "KeelMatrix.ImageMetadataFilter.Tests/Fixtures"
        sources = photo_sources(work) if (work / "credits.tsv").exists() else recipes(fixtures, work / "headers")
    results = report(work / "outcomes.tsv")
    inputs, outputs = work / "input", work / "output"
    require(sources.keys() == expected.keys() == results.keys() == {p.name for p in inputs.iterdir()},
            "Input or result missing or extra")
    successes = {name for name, row in expected.items() if row["failure"] == "None"}
    require(successes == {p.name for p in outputs.iterdir()}, "Output missing or extra")
    records = []
    for name, row in expected.items():
        try:
            checks = verify(inputs / name, outputs / name, row, results[name], sources[name])
        except ValueError as exc:
            raise ValueError(f"{name}: {exc}") from exc
        records.append({"image": name, "expected": row, "actual": results[name], **checks})
    return records


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Recheck original bytes, frozen evidence and observed results for reviewed inputs.")
    parser.add_argument("work", type=Path, help="qualification directory outside the checkout")
    parser.add_argument("--archive", type=Path, help="prepare credited photos and stop on any unclassified profile")
    args = parser.parse_args()
    if args.archive:
        prepare(args.archive, args.work)
    else:
        records = check(args.work)
        (args.work / "checks.json").write_text(json.dumps(records, indent=2), encoding="utf-8")
        print(f"Reconciled {len(records)} outcomes including {sum('refused' in r for r in records)} expected refusals.")
