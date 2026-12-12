"""Create synthetic cases and exercise the checker against deliberately bad results."""
import argparse
import csv
import io
from pathlib import Path
import struct
import zlib

from metadata import XMP, require
from photos import check, inventory, report, sha

PRIVATE = b"PRIVATE_TEST_MARKER"


def segment(code, body):
    return struct.pack(">BBH", 255, code, len(body) + 2) + body


def chunk(code, body):
    return struct.pack(">I", len(body)) + code + body + struct.pack(">I", zlib.crc32(code + body))


def prepare(work, fixtures, headers):
    inputs = work / "input"
    inputs.mkdir(parents=True)
    jpg = (fixtures / "base.jpg").read_bytes()
    png = (fixtures / "rgb.png").read_bytes()
    tiff = (fixtures / "adobe-le.tif").read_bytes()
    orientation = struct.pack("<2sHIHHHIH6x", b"II", 42, 8, 1, 0x112, 3, 1, 6)
    packet = b'<x xmlns:t="http://ns.adobe.com/tiff/1.0/" t:Orientation="+06"/>'

    def jpeg(*parts):
        return jpg[:20] + b"".join(parts) + jpg[20:]

    def image(*parts):
        return png[:33] + b"".join(parts) + png[33:]

    cases = {
        "base.jpg": jpg,
        "rgb.png": png,
        "progressive.jpg": (fixtures / "progressive.jpg").read_bytes(),
        "orientation.jpg": jpeg(segment(225, b"Exif\0\0" + orientation)),
        "orientation.png": image(chunk(b"eXIf", orientation)),
        "fields.jpg": jpeg(segment(225, b"Exif\0\0" + tiff), segment(254, PRIVATE)),
        "fields.png": image(chunk(b"eXIf", (fixtures / "srgb-be.tif").read_bytes()),
                            chunk(b"tEXt", b"Comment\0" + PRIVATE)),
        "xmp.jpg": jpeg(segment(225, XMP + packet)),
        "xmp.png": image(chunk(b"iTXt", b"XML:com.adobe.xmp\0\0\0\0\0" + packet)),
        "thumb.jpg": jpg[:2] + segment(224, jpg[6:18] + b"\1\1abc") + jpg[20:],
        "aspect.png": image(chunk(b"pHYs", struct.pack(">IIB", 300, 150, 1)),
                            chunk(b"tRNS", bytes(6)), chunk(b"tIME", b"\x07\xe8\1\1\0\0\0"),
                            chunk(b"zTXt", b"Comment\0\0" + zlib.compress(PRIVATE))),
        "unsupported.jpg": jpeg(segment(227, PRIVATE)),
        "duplicate.png": image(chunk(b"eXIf", tiff), chunk(b"eXIf", tiff)),
    }
    cases.update({sample.name: sample.read_bytes() for sample in headers.glob("*.jpg")})
    for name, data in cases.items():
        (inputs / name).write_bytes(data)
    hashes = {name: sha(data) for name, data in cases.items()}
    inventory(work, hashes, {"unsupported.jpg": ("UnsupportedFeature", "APP3 is outside the JPEG allowlist"),
                             "duplicate.png": ("UnsupportedFeature", "Second eXIf carrier")})


def negative(work):
    records = {row["image"]: row for row in check(work)}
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
                check(work)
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
    aspect = outputs / "aspect.png"
    wire = aspect.read_bytes()
    rejects(aspect, wire.replace(chunk(b"tRNS", bytes(6)), chunk(b"tRNS", bytes(5) + b"\1")),
            "Retained bytes changed")
    rows = report(outcomes)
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
    lines = outcomes.read_bytes().splitlines(keepends=True)
    rejects(outcomes, b"".join(lines[:-1]), "Input or result missing")
    rejects(outcomes, b"".join(lines + lines[-1:]), "Empty or duplicate report")
    check(work)


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("work", type=Path)
    parser.add_argument("--fixtures", type=Path)
    parser.add_argument("--headers", type=Path)
    args = parser.parse_args()
    if args.fixtures:
        prepare(args.work, args.fixtures, args.headers)
    else:
        negative(args.work)
