"""Create synthetic cases and exercise the checker against deliberately bad results."""
import argparse
import csv
import io
from pathlib import Path
import struct
from tempfile import TemporaryDirectory

from metadata import XMP, require
from photos import check, inventory, pixels, report, sha
from recipes import Case, PRIVATE, chunk, recipes, segment


def prepare(work, fixtures, headers):
    require(headers.resolve() == (work / "headers").resolve(), "Generate samples under WORK/headers")
    require(fixtures.resolve() == Path(__file__).resolve().parents[1] / "KeelMatrix.ImageMetadataFilter.Tests/Fixtures",
            "Use the repository fixtures")
    inputs = work / "input"
    inputs.mkdir(parents=True)
    cases = recipes(fixtures, headers)
    for name, case in cases.items():
        (inputs / name).write_bytes(case.data)
    inventory(work, cases)


def write_rows(path, rows):
    with path.open("w", encoding="utf-8", newline="") as stream:
        writer = csv.DictWriter(stream, fieldnames=rows[0], delimiter="\t")
        writer.writeheader()
        writer.writerows(rows)


def forged_successes(work, records, cases):
    # Give the checker a matching false expectation, input digest, plausible removals,
    # clean output and a success report from the equivalent admitted image.
    for name, row in records.items():
        unchanged = False
        count = "1"
        if name.startswith("table-") and "-II." in name:
            donor, removed = "orientation" + Path(name).suffix, "exif"
        elif name.startswith(("attr-", "elem-")):
            donor, removed = ("base.jpg" if name.endswith(".jpg") else "rgb.png"), "xmp"
        elif name == "late-comment.jpg":
            donor, removed = "base.jpg", "comments"
        elif name in ("late-tEXt.png", "late-zTXt.png", "late-iTXt.png", "late-tIME.png"):
            donor, removed = "rgb.png", "time" if name == "late-tIME.png" else "text"
        elif name.startswith("probe-") and cases[name].failure != "None":
            stem = Path(name).stem.removeprefix("probe-")
            donor = "base.jpg" if name.endswith(".jpg") else "rgb.png"
            if stem.startswith(("depth-", "single-", "nodes-", "mixed-", "xmp-bytes-", "characters-")):
                removed = "xmp"
                count = "2" if stem.startswith(("nodes-", "characters-")) else "1"
            elif stem in ("space", "decl", "reserved"):
                removed = "xmp"
            elif stem.startswith(("lang-", "empty-compressed", "text-framing-")):
                removed = "text"
            elif stem.startswith(("bad-icc-name", "container-", "idats-", "dc2-", "dc3-", "ac2-", "ac3-")):
                unchanged, removed = True, None
            else:
                continue
        else:
            continue
        failure = cases[name].failure
        require(failure != "None" and row["actual"]["failure"] == failure, "Expected an excluded input")
        with TemporaryDirectory(dir=work) as directory:
            probe = Path(directory)
            (probe / "input").mkdir()
            (probe / "output").mkdir()
            data = (work / "input" / name).read_bytes()
            (probe / "input" / name).write_bytes(data)
            dest = data if unchanged else (work / "output" / donor).read_bytes()
            (probe / "output" / name).write_bytes(dest)
            require(pixels(probe / "input" / name) == pixels(probe / "output" / name), "Invalid pixel donor")
            forged = records[donor]["expected"] | {"image": name, "sha256": sha(data)}
            write_rows(probe / "expectations.tsv", [forged])
            result = records[donor]["actual"] | {"image": name, "consumed": str(len(data)), "written": str(len(dest))}
            if removed:
                result[removed] = count
            if name == "probe-bad-icc-name.png":
                result["flags"] = "2"
            write_rows(probe / "outcomes.tsv", [result])
            try:
                check(probe, {name: cases[name]})
            except ValueError as exc:
                require(f"Input admission mismatch: {failure}" in str(exc), f"Unexpected error: {exc}")
                print(f"Rejected forged success for {exc}")
            else:
                raise AssertionError(f"Accepted forged success for {name}")


def negative(work):
    fixtures = Path(__file__).resolve().parents[1] / "KeelMatrix.ImageMetadataFilter.Tests/Fixtures"
    cases = recipes(fixtures, work / "headers")
    records = {row["image"]: row for row in check(work, cases)}
    for name in ("dense-DQT", "dense-DHT", "single-DQT", "single-DHT", "DRI",
                 "between-single", "between-dense", "between-DRI", "mixed-limit"):
        sample = records[name + ".jpg"]
        original = records["progressive.jpg" if name.startswith("between") else "base.jpg"]
        require(sample["pillow_output"] == original["pillow_input"] and
                sample["actual"]["gdi_output"] == original["actual"]["gdi_input"], "Codec pixels changed")
    for name in ("fill-Distributed.jpg", "fill-Split.jpg", "split-eoi.jpg"):
        sample, original = records[name], records["fill-End.jpg"]
        require(sample["pillow_output"] == original["pillow_input"] and
                sample["actual"]["gdi_output"] == original["actual"]["gdi_input"], "Restart pixels changed")
    forged_successes(work, records, cases)
    unclassified(work, records)
    # Exercise mutations on the affected files without decoding every large header fixture again.
    with TemporaryDirectory(dir=work) as directory:
        probe = Path(directory)
        names = ("base.jpg", "rgb.png", "orientation.jpg", "orientation.png", "fields.jpg", "fields.png",
                 "aspect.png", "thumb.jpg", "unsupported.jpg")
        for folder in ("input", "output"):
            (probe / folder).mkdir()
            for name in names:
                source = work / folder / name
                if source.exists():
                    (probe / folder / name).write_bytes(source.read_bytes())
        write_rows(probe / "expectations.tsv", [records[name]["expected"] for name in names])
        write_rows(probe / "outcomes.tsv", [records[name]["actual"] for name in names])
        mutations(probe, {name: cases[name] for name in names})


def unclassified(work, records):
    """Unknown shapes and sources stop both passes, even with a matching digest and clean donor."""
    with TemporaryDirectory(dir=work) as directory:
        probe = Path(directory)
        name = "rgb.png"
        clean = (work / "input" / name).read_bytes()
        data = clean[:33] + chunk(b"iTXt", b"k\0\0\0zh-Hant-TW\0\0abc") + clean[33:]
        (probe / "input").mkdir()
        (probe / "input" / name).write_bytes(data)
        (probe / "output").mkdir()
        (probe / "output" / name).write_bytes(clean)
        for original, reference, reason in (
            (data, Case(data, "None"), "Unclassified iTXt"),
            (clean, sha(clean), "Unclassified photo source"),
            (clean, Case(clean, "UnsupportedFeature"), "Recipe disagreement"),
            (clean, {"input": name, "input_sha256": sha(clean), "encoding": "Windows GDI+ PNG"}, "Unclassified GDI+"),
        ):
            (probe / "input" / name).write_bytes(original)
            expected = probe / "expectations.tsv"
            try:
                inventory(probe, {name: reference})
            except ValueError as exc:
                require(reason in str(exc) and not expected.exists(), str(exc))
            else:
                raise AssertionError("Inventoried an unclassified input")
            write_rows(expected, [records[name]["expected"] | {"sha256": sha(original)}])
            write_rows(probe / "outcomes.tsv", [records[name]["actual"] | {
                "consumed": str(len(original)), "text": "1" if original == data else "0"}])
            try:
                check(probe, {name: reference})
            except ValueError as exc:
                require(reason in str(exc), str(exc))
                print("Stopped at inventory and reconciliation:", reason)
            else:
                raise AssertionError("Certified an unclassified input")
            expected.unlink()


def mutations(work, sources):
    check(work, sources)
    outputs = work / "output"
    outcomes = work / "outcomes.tsv"

    def rejects(path, replacement, reason):
        original = path.read_bytes() if path.exists() else None
        try:
            if replacement is None:
                path.unlink()
            else:
                path.write_bytes(replacement)
            try:
                check(work, sources)
            except ValueError as exc:
                require(reason in str(exc), f"Unexpected error: {exc}")
                print(f"Rejected {path.name}: {reason}")
            else:
                raise AssertionError(f"Missed {reason} for {path.name}")
        finally:
            if original is None:
                path.unlink()
            else:
                path.write_bytes(original)

    jpg = outputs / "base.jpg"
    png = outputs / "rgb.png"
    clean, rgb = jpg.read_bytes(), png.read_bytes()
    require(clean == (work / "input" / jpg.name).read_bytes() and
            rgb == (work / "input" / png.name).read_bytes(), "Clean fixtures changed")
    rejects(jpg, None, "Output missing")
    rejects(outputs / "unsupported.jpg", clean, "Output missing or extra")
    rejects(outputs / "orientation.jpg", clean, "Presentation fields changed")
    rejects(outputs / "orientation.png", rgb, "Presentation fields changed")
    oriented = outputs / "orientation.jpg"
    wire = oriented.read_bytes()
    pos = wire.index(b"Exif\0\0") + 6 + 18
    rejects(oriented, wire[:pos] + b"\x08" + wire[pos + 1:], "Presentation fields changed")
    rejects(outputs / "fields.jpg", clean, "Presentation fields changed")
    rejects(outputs / "fields.png", rgb, "Presentation fields changed")
    rejects(jpg, clean[:20] + segment(254, PRIVATE) + clean[20:], "Forbidden JPEG comment")
    rejects(png, rgb[:33] + chunk(b"tEXt", b"Comment\0" + PRIVATE) + rgb[33:], "Forbidden PNG metadata")
    rejects(jpg, clean[:20] + segment(225, XMP + b"<x/>") + clean[20:], "Forbidden JPEG XMP")
    rejects(jpg, clean[:14] + b"\1" + clean[15:], "Retained bytes changed")
    rejects(jpg, clean[:-4] + bytes([clean[-4] ^ 1]) + clean[-3:], "Retained bytes changed")
    rejects(outputs / "thumb.jpg", (work / "input/thumb.jpg").read_bytes(), "Retained JFIF thumbnail")
    rejects(outputs / "fields.jpg", (work / "input/fields.jpg").read_bytes(), "Forbidden EXIF tag")

    # Mutate each retained value independently, including an equal-valued but
    # differently encoded gamma. The decoder sees the same image samples.
    path = outputs / "fields.jpg"
    wire = path.read_bytes()
    start = wire.index(b"Exif\0\0") + 6
    for tag, replacement in [(0x112, b"\x08"), (0x11A, struct.pack("<II", 600, 2)),
                             (0x11B, struct.pack("<II", 301, 1)), (0x128, b"\3"),
                             (0x213, b"\2"), (0xA001, b"\2\0"),
                             (0xA500, struct.pack("<II", 11, 5)), (1, b"R98\0")]:
        kind = 5 if len(replacement) == 8 else 2 if tag == 1 else 3
        pos = wire.index(struct.pack("<HHI", tag, kind, 4 if tag == 1 else 1), start) + 8
        if kind == 5:
            pos = start + struct.unpack_from("<I", wire, pos)[0]
        rejects(path, wire[:pos] + replacement + wire[pos + len(replacement):], "Presentation fields changed")
    rejects(path, wire.replace(b"0232", b"0231"), "Invalid EXIF version")
    rejects(path, wire.replace(b"0100", b"0101"), "Invalid EXIF version")
    # Mutate the corresponding big-endian PNG fields, preserving chunk lengths and CRCs.
    path = outputs / "fields.png"
    wire = path.read_bytes()
    pos = wire.index(b"eXIf")
    end = pos + 4 + int.from_bytes(wire[pos - 4:pos])
    tiff = wire[pos + 4:end]
    require(tiff[:2] == b"MM", "Expected big-endian TIFF")

    def changed(body):
        return wire[:pos - 4] + chunk(b"eXIf", body) + wire[end + 4:]

    for tag, value in [(274, b"\0\7"), (282, struct.pack(">II", 600, 2)), (283, struct.pack(">II", 299, 1)),
                       (296, b"\0\3"), (531, b"\0\2"), (40961, b"\xff\xff"),
                       (42240, struct.pack(">II", 11, 5)), (1, b"R03\0")]:
        kind = 5 if len(value) == 8 else 2 if tag == 1 else 3
        at = tiff.index(struct.pack(">HHI", tag, kind, 4 if tag == 1 else 1)) + 8
        if kind == 5:
            at = int.from_bytes(tiff[at:at + 4])
        reason = "Conflicting EXIF color signals" if tag == 1 else "Presentation fields changed"
        rejects(path, changed(tiff[:at] + value + tiff[at + len(value):]), reason)
    rejects(path, changed(tiff + PRIVATE), "Trailing TIFF bytes")
    rejects(path, None, "Output missing")
    rejects(outputs / "extra.png", wire, "Output missing or extra")
    rejects(path, wire[:33] + chunk(b"tEXt", b"Caption\0" + PRIVATE) + wire[33:], "Forbidden PNG metadata")
    aspect = outputs / "aspect.png"
    wire = aspect.read_bytes()
    rejects(aspect, wire.replace(chunk(b"tRNS", bytes(6)), chunk(b"tRNS", bytes(5) + b"\1")),
            "Retained bytes changed")
    rows = report(outcomes)
    rejects(work / "input" / "orientation.jpg", clean, "Source hash changed")
    for key, value, reason in [("failure", "UnsupportedFeature", "Unexpected outcome"),
                               ("flags", "0", "False preservation claim"),
                               ("orientation", "8", "False preservation claim"),
                               ("comments", "0", "Removal count mismatch"),
                               ("gdi_output", "", "Missing or different GDI+")]:
        stream = io.StringIO()
        writer = csv.DictWriter(stream, fieldnames=rows["fields.jpg"], delimiter="\t")
        writer.writeheader()
        writer.writerows(row | {key: value} if name == "fields.jpg" else row for name, row in rows.items())
        rejects(outcomes, stream.getvalue().encode(), reason)
    for key, value in (("flags", "1"), ("orientation", "6"), ("offset", "")):
        stream = io.StringIO()
        writer = csv.DictWriter(stream, fieldnames=rows["unsupported.jpg"], delimiter="\t")
        writer.writeheader()
        writer.writerows(row | {key: value} if name == "unsupported.jpg" else row for name, row in rows.items())
        rejects(outcomes, stream.getvalue().encode(), "Unjustified refusal")
    lines = outcomes.read_bytes().splitlines(keepends=True)
    rejects(outcomes, b"".join(lines[:-1]), "Input or result missing")
    rejects(outcomes, b"".join(lines + lines[-1:]), "Empty or duplicate report")

    def altered(table, name, **changes):
        stream = io.StringIO()
        writer = csv.DictWriter(stream, fieldnames=table[name], delimiter="\t")
        writer.writeheader()
        writer.writerows(row | changes if key == name else row for key, row in table.items())
        return stream.getvalue().encode()

    for key, value, reason in (("failure", "UnsupportedFeature", "Unexpected outcome"),
                               ("flags", "1", "False preservation claim"),
                               ("written", "1", "Byte counts"), ("consumed", "1", "Byte counts"),
                               ("orientation", "8", "False preservation claim"),
                               ("text", "0", "Removal count mismatch"),
                               ("gdi_output", "0" * 64, "Missing or different GDI+")):
        rejects(outcomes, altered(rows, "fields.png", **{key: value}), reason)
    rejects(outcomes, altered(rows, "unsupported.jpg", comments="1"), "Removal count mismatch")
    rejects(outcomes, altered(rows, "unsupported.jpg", offset="1"), "Unjustified refusal")
    inventory_path = work / "expectations.tsv"
    expected = report(inventory_path)
    for name in ("fields.png", "unsupported.jpg"):
        for key, value in (("reason", "other rule"), ("facts", "{}"), ("max_characters", "1"), ("sha256", "0" * 64)):
            rejects(inventory_path, altered(expected, name, **{key: value}), "Source facts, reason or hash changed")
    # A matching false refusal must fail even with no destination and no claimed preservation.
    original = outcomes.read_bytes()
    original_png = path.read_bytes()
    try:
        path.unlink()
        outcomes.write_bytes(altered(rows, "fields.png", failure="UnsupportedFeature", flags="0", orientation="",
                                     offset="33", gdi_input="", gdi_output=""))
        rejects(inventory_path, altered(expected, "fields.png", failure="UnsupportedFeature"), "Input admission mismatch")
    finally:
        outcomes.write_bytes(original)
        path.write_bytes(original_png)
    check(work, sources)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Test admission, forged predictions and outcomes on reviewed synthetic recipes.")
    parser.add_argument("work", type=Path)
    parser.add_argument("--fixtures", type=Path, help="prepare and classify synthetic inputs before filtering instead")
    parser.add_argument("--headers", type=Path, help="generated JPEG samples in WORK/headers for use with --fixtures")
    args = parser.parse_args()
    if bool(args.fixtures) != bool(args.headers):
        parser.error("Supply --fixtures and --headers together.")
    if args.fixtures:
        prepare(args.work, args.fixtures, args.headers)
    else:
        negative(args.work)
