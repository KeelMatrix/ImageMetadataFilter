"""Create synthetic cases and exercise the checker against deliberately bad results."""
import argparse
import csv
import io
from pathlib import Path
import struct
from tempfile import TemporaryDirectory
import zlib

from metadata import XMP, require
from photos import check, inventory, report, sha

PRIVATE = b"PRIVATE_TEST_MARKER"


def segment(code, body):
    return struct.pack(">BBH", 255, code, len(body) + 2) + body


def chunk(code, body):
    return struct.pack(">I", len(body)) + code + body + struct.pack(">I", zlib.crc32(code + body))


def with_table(tag, endian):
    # Orientation plus a complete external table. Each test removes only the excluded field.
    order = b"II" if endian == "<" else b"MM"
    count = {301: 768, 318: 2, 319: 6, 529: 3, 532: 6}[tag]
    if tag == 301:
        kind, values = 3, struct.pack(endian + "256H", *range(256)) * 3
    else:
        kind, values = 5, struct.pack(endian + "II", 1, 2) * count
    return (struct.pack(endian + "2sHIHHHIH2x", order, 42, 8, 2, 274, 3, 1, 6)
            + struct.pack(endian + "HHIII", tag, kind, count, 38, 0) + values)


def admission_cases(fixtures, jpg, png, orientation):
    """Literal predictions independent of the reader, including nearby allowed forms."""
    excluded, conflict, malformed = "UnsupportedFeature", "AmbiguousPresentation", "MalformedContainer"
    names = {
        "http://ns.adobe.com/tiff/1.0/": ("XResolution", "YResolution", "ResolutionUnit", "YCbCrPositioning",
                                         "YCbCrCoefficients", "ReferenceBlackWhite", "TransferFunction",
                                         "WhitePoint", "PrimaryChromaticities", "PhotometricInterpretation"),
        "http://ns.adobe.com/exif/1.0/": ("ColorSpace",),
        "http://cipa.jp/exif/1.0/": ("Gamma",),
        "http://ns.adobe.com/photoshop/1.0/": ("ICCProfile",),
    }
    for ext, data, start, end in ((".jpg", jpg, 20, -2), (".png", png, 33, -12)):
        def exif(tiff):
            return segment(225, b"Exif\0\0" + tiff) if ext == ".jpg" else chunk(b"eXIf", tiff)

        def xmp(packet):
            if ext == ".jpg":
                return segment(225, b"http://ns.adobe.com/xap/1.0/\0" + packet)
            return chunk(b"iTXt", b"XML:com.adobe.xmp" + bytes(5) + packet)

        def case(name, body, failure, at=start):
            return name + ext, data[:at] + body + data[at:], failure

        for tag in (301, 318, 319, 529, 532):
            for endian, order in (("<", "II"), (">", "MM")):
                yield case(f"table-{tag}-{order}", exif(with_table(tag, endian)), excluded)
        for uri, fields in names.items():
            for field in fields:
                attr = f'<x xmlns:q="{uri}" q:{field}="1"/>'
                elem = f'<x><{field} xmlns="{uri}">1</{field}></x>'
                yield case("attr-" + field, xmp(attr.encode()), excluded)
                yield case("elem-" + field, xmp(elem.encode()), excluded)
        yield case("unrelated", xmp(b'<x xmlns:tiff="urn:other" tiff:XResolution="72"><ColorSpace/></x>'), "None")
        yield case("literal", xmp(b'<x><![CDATA[<!DOCTYPE x>]]></x>'), "None")
        yield case("doctype", xmp(b'<!DOCTYPE x><x/>'), malformed)
        yield case("extended", xmp(b'<x xmlns:n="http://ns.adobe.com/xmp/note/" n:HasExtendedXMP="1"/>'), excluded)
        yield case("gain", xmp(b'<x xmlns:h="http://ns.adobe.com/hdr-gain-map/1.0/" h:Version="1"/>'), excluded)
        equal = xmp(b'<Orientation xmlns="http://ns.adobe.com/tiff/1.0/"><![CDATA[ +006 ]]></Orientation>')
        other = xmp(b'<x xmlns:t="http://ns.adobe.com/tiff/1.0/" t:Orientation="8"/>')
        yield case("matching", exif(orientation) + equal, "None")
        yield case("reverse", equal + exif(orientation), "None")
        yield case("different", exif(orientation) + other, conflict)
        yield case("different-reverse", other + exif(orientation), conflict)
        yield case("different-packets", other + equal, conflict)
        yield case("matching-packets", other * 2, "None")
        yield case("nested-field", equal + xmp(b'<x xmlns:t="http://ns.adobe.com/tiff/1.0/">'
                                              b'<y><t:WhitePoint>1</t:WhitePoint></y></x>'), excluded)
        yield case("double", exif(orientation) * 2, excluded)
        for index, token in enumerate((b"0", b"9", b"-1", b"1_0", b"6<x/>", b"+ 6", b"")):
            xml = b'<Orientation xmlns="http://ns.adobe.com/tiff/1.0/">' + token + b'</Orientation>'
            yield case(f"invalid-{index}", xmp(xml), malformed)
        for stem, failure in (("conflict-srgb-r03", conflict), ("adobe-nonstandard-colorspace-2", "None"),
                              ("duplicate-color", malformed), ("outside-ifd", malformed),
                              ("zero-gamma-denominator", malformed)):
            yield case(stem, exif((fixtures / (stem + ".tif")).read_bytes()), failure)
        adobe = (fixtures / "adobe-nonstandard-colorspace-2.tif").read_bytes()
        yield case("conflict-adobe-r98", exif(adobe.replace(b"R03\0", b"R98\0")), conflict)
        yield case("other-index", exif(adobe.replace(b"R03\0", b"R00\0")), excluded)
        yield case("late-exif", exif(orientation), excluded, end)
        yield case("late-xmp", equal, excluded, end)
        if ext == ".jpg":
            comment = segment(254, PRIVATE)
            yield case("early-comment", comment, "None")
            yield case("late-comment", comment, excluded, end)
            icc = segment(226, b"ICC_PROFILE\0\1\1abc")
            yield case("late-icc", icc, excluded, end)
            yield case("duplicate-icc", icc * 2, malformed)
            yield case("inconsistent-icc", icc + segment(226, b"ICC_PROFILE\0\2\2def"), malformed)
            yield case("missing-icc", segment(226, b"ICC_PROFILE\0\1\2abc"), malformed)
            yield case("late-jfif", jpg[2:20], excluded, end)
            marker = segment(238, b"Adobe\0d" + bytes(5))
            yield case("late-adobe", marker, excluded, end)
            yield case("jfif-conflict", marker, conflict)
            progressive = (fixtures / "progressive.jpg").read_bytes()
            split = progressive.index(b"\xff\xda", progressive.index(b"\xff\xda") + 2)
            yield "between-comment.jpg", progressive[:split] + comment + progressive[split:], excluded
        else:
            for code, body in ((b"tEXt", b"A\0test"), (b"zTXt", b"A\0\0" + zlib.compress(PRIVATE)),
                               (b"iTXt", b"A" + bytes(5) + PRIVATE), (b"tIME", b"\x07\xe8\1\1\0\0\0")):
                yield case("early-" + code.decode(), chunk(code, body), "None")
                yield case("late-" + code.decode(), chunk(code, body), excluded, end)
            yield case("raw", chunk(b"tEXt", b"Raw profile type exif\0abc"), excluded)
            yield case("compressed", chunk(b"iTXt", b"XML:com.adobe.xmp\0\1\0\0\0" + zlib.compress(b"<x/>")), excluded)
            srgb = chunk(b"sRGB", b"\0")
            yield case("color-match", srgb + chunk(b"gAMA", struct.pack(">I", 45455)), "None")
            yield case("color-conflict", chunk(b"gAMA", struct.pack(">I", 45454)) + srgb, conflict)
            chroma = struct.pack(">8I", 31270, 32900, 64000, 33000, 30000, 60000, 15000, 6000)
            yield case("chroma-match", chunk(b"cHRM", chroma) + srgb, "None")
            yield case("chroma-conflict", srgb + chunk(b"cHRM", chroma[:-1] + b"\0"), conflict)
            yield case("profile-conflict", srgb + chunk(b"iCCP", b"ICC\0\0" + zlib.compress(b"test")), conflict)
            yield case("late-color", srgb, malformed, end)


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
    predictions = {"unsupported.jpg": "UnsupportedFeature", "duplicate.png": "UnsupportedFeature"}
    for name, data, failure in admission_cases(fixtures, jpg, png, orientation):
        require(name not in cases, "Duplicate fixture")
        cases[name] = data
        predictions[name] = failure
    for name, data in cases.items():
        (inputs / name).write_bytes(data)
    hashes = {name: sha(data) for name, data in cases.items()}
    inventory(work, hashes)
    for name, row in report(work / "expectations.tsv").items():
        require(row["failure"] == predictions.get(name, "None"), f"Incorrect classification for {name}: {row}")


def write_rows(path, rows):
    with path.open("w", encoding="utf-8", newline="") as stream:
        writer = csv.DictWriter(stream, fieldnames=rows[0], delimiter="\t")
        writer.writeheader()
        writer.writerows(rows)


def forged_successes(work, records):
    # Give the checker a matching false expectation, input digest, plausible removals,
    # clean output and a success report from the equivalent admitted image.
    for name, row in records.items():
        if name.startswith("table-") and "-II." in name:
            donor, removed = "orientation" + Path(name).suffix, "exif"
        elif name.startswith(("attr-", "elem-")):
            donor, removed = ("base.jpg" if name.endswith(".jpg") else "rgb.png"), "xmp"
        elif name == "late-comment.jpg":
            donor, removed = "base.jpg", "comments"
        elif name in ("late-tEXt.png", "late-zTXt.png", "late-iTXt.png", "late-tIME.png"):
            donor, removed = "rgb.png", "time" if name == "late-tIME.png" else "text"
        else:
            continue
        require(row["actual"]["failure"] == "UnsupportedFeature", "Expected an excluded input")
        with TemporaryDirectory(dir=work) as directory:
            probe = Path(directory)
            (probe / "input").mkdir()
            (probe / "output").mkdir()
            data = (work / "input" / name).read_bytes()
            (probe / "input" / name).write_bytes(data)
            (probe / "output" / name).write_bytes((work / "output" / donor).read_bytes())
            write_rows(probe / "expectations.tsv", [row["expected"] | {"failure": "None", "reason": "admitted"}])
            result = records[donor]["actual"] | {"image": name, "consumed": str(len(data)), removed: "1"}
            write_rows(probe / "outcomes.tsv", [result])
            try:
                check(probe)
            except ValueError as exc:
                require("Input admission mismatch: UnsupportedFeature" in str(exc), f"Unexpected error: {exc}")
                print(f"Rejected forged success for {exc}")
            else:
                raise AssertionError(f"Accepted forged success for {name}")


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
    forged_successes(work, records)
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
        mutations(probe)


def mutations(work):
    check(work)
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
    check(work)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description="Test the checker with forged results on a disposable synthetic corpus.")
    parser.add_argument("work", type=Path)
    parser.add_argument("--fixtures", type=Path, help="prepare and classify synthetic inputs before filtering instead")
    parser.add_argument("--headers", type=Path, help="generated JPEG samples for use with --fixtures")
    args = parser.parse_args()
    if bool(args.fixtures) != bool(args.headers):
        parser.error("Supply --fixtures and --headers together.")
    if args.fixtures:
        prepare(args.work, args.fixtures, args.headers)
    else:
        negative(args.work)
