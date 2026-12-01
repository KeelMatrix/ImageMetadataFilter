"""Prepare and check a local, attributed corpus. Requires Pillow. No images are redistributed."""
import argparse
import csv
import hashlib
import io
from pathlib import Path
import struct
import tarfile
import zlib
from PIL import Image, PngImagePlugin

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
        credits = dict(line.split(" CC-BY by ", 1) for line in licenses.splitlines() if " CC-BY by " in line)
        writer = csv.writer(stream, delimiter="\t")
        writer.writerow(["input", "archive_member", "photographer_and_original_url", "license", "encoding", "source_sha256", "input_sha256"])
        # Use distinct photographs across five classes. Keep 100 actual JPEG files in their original encoding.
        for family in sorted({name.split("/")[0] for name in credits}):
            names = sorted(name for name in credits if name.startswith(family + "/"))[:25]
            for index, name in enumerate(names):
                data = tf.extractfile("flower_photos/" + name).read()
                original = sha(data)
                dest = family + "-" + Path(name).name
                encoding = "archive JPEG"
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


def payload(data):
    if data.startswith(b"\x89PNG"):
        pos, kept = 8, bytearray()
        while pos < len(data):
            length = struct.unpack_from(">I", data, pos)[0]
            name = data[pos + 4:pos + 8]
            body = data[pos + 4:pos + 8 + length]
            if zlib.crc32(body) != struct.unpack_from(">I", data, pos + 8 + length)[0]:
                raise ValueError("Invalid PNG CRC")
            if name not in (b"tEXt", b"zTXt", b"iTXt", b"eXIf", b"tIME"):
                kept.extend(body)
            pos += length + 12
        return sha(kept)
    # Include every scan, table and retained APP2 profile. Descriptive APP/COM can change.
    pos, kept = 2, bytearray()
    while pos < len(data):
        start = pos
        if data[pos] != 255:
            raise ValueError("Expected JPEG marker")
        while data[pos] == 255:
            pos += 1
        code = data[pos]
        pos += 1
        if code == 217:
            kept.extend(data[start:pos])
            break
        end = pos + int.from_bytes(data[pos:pos + 2], "big")
        if code != 254 and (not 224 <= code <= 239 or code in (226, 238)):
            kept.extend(data[start:end])
        pos = end
        if code == 218:
            start = pos
            while True:
                marker = data.index(255, pos)
                pos = marker + 1
                while data[pos] == 255:
                    pos += 1
                if data[pos] != 0 and not 208 <= data[pos] <= 215:
                    kept.extend(data[start:marker])
                    pos = marker
                    break
                pos += 1
    return sha(kept)


def check(work):
    with (work / "hashes.tsv").open("w", encoding="utf-8", newline="") as stream:
        writer = csv.writer(stream, delimiter="\t")
        writer.writerow(["image", "source_sha256", "filtered_sha256", "retained_container_sha256", "rgba_sha256"])
        for dest in sorted((work / "output").iterdir()):
            source = work / "input" / dest.name
            a, b = source.read_bytes(), dest.read_bytes()
            with Image.open(source) as x, Image.open(dest) as y:
                left = x.convert("RGBA").tobytes()
                if x.size != y.size or left != y.convert("RGBA").tobytes() or payload(a) != payload(b):
                    raise ValueError("Retained data or decoded pixels changed in " + dest.name)
            writer.writerow([dest.name, sha(a), sha(b), payload(b), sha(left)])


if __name__ == "__main__":
    parser = argparse.ArgumentParser()
    parser.add_argument("work", type=Path)
    parser.add_argument("--archive", type=Path)
    args = parser.parse_args()
    if args.archive:
        prepare(args.archive, args.work)
    else:
        check(args.work)
