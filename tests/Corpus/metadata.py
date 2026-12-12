"""Independent wire and metadata checks for known, trusted qualification images."""
import hashlib
import re
import struct
from collections import Counter
from dataclasses import dataclass, field
from xml.etree import ElementTree
import zlib

# (directory, tag) -> name, TIFF type, count, public preservation bit
TAGS = {
    (0, 0x0112): ("Orientation", 3, 1, 1),
    (0, 0x011A): ("XResolution", 5, 1, 32),
    (0, 0x011B): ("YResolution", 5, 1, 64),
    (0, 0x0128): ("ResolutionUnit", 3, 1, 128),
    (0, 0x0213): ("YCbCrPositioning", 3, 1, 256),
    (1, 0xA001): ("ColorSpace", 3, 1, 4),
    (1, 0xA500): ("Gamma", 5, 1, 8),
    (2, 0x0001): ("InteropIndex", 2, 4, 16),
}
LINKS = {(0, 0x8769), (1, 0xA005)}
VERSIONS = {(1, 0x9000): b"0232", (2, 2): b"0100"}
FILL = re.compile(b"\xff+")
XMP = b"http://ns.adobe.com/xap/1.0/\0"
ORIENTATION = "{http://ns.adobe.com/tiff/1.0/}Orientation"


def require(ok, message):
    if not ok:
        raise ValueError(message)


def read_tiff(data, output):
    """Read integer pairs directly. A floating-point metadata API loses rational precision."""
    endian = {b"II": "<", b"MM": ">"}[data[:2]]

    def read(fmt, offset):
        return struct.unpack_from(endian + fmt, data, offset)

    magic, offset = read("HI", 2)
    require(magic == 42, "Invalid TIFF")
    regions = [(0, 8)]
    values, seen = {}, set()
    for directory in range(3):
        count, = read("H", offset)
        end = offset + 2 + count * 12
        regions.append((offset, end + 4))
        link, previous = None, -1
        for pos in range(offset + 2, end, 12):
            tag, kind, items, raw = read("HHI4s", pos)
            key = directory, tag
            if output:
                require(tag > previous, "Unsorted or duplicate tag")
            previous = tag
            if key not in TAGS and key not in LINKS and key not in VERSIONS:
                require(not output, "Forbidden EXIF tag")
                continue
            require(key not in seen, "Duplicate EXIF tag")
            seen.add(key)
            if key in LINKS:
                require((kind, items) == (4, 1), "Invalid link")
                link, = read("I", pos + 8)
            elif key in VERSIONS:
                require(not output or (kind, items, raw) == (7, 4, VERSIONS[key]), "Invalid EXIF version")
            else:
                name, expected_type, size, _ = TAGS[key]
                require((kind, items) == (expected_type, size), "Incorrect field type or count")
                if kind == 5:
                    at, = read("I", pos + 8)
                    regions.append((at, at + 8))
                    values[name] = read("II", at)
                elif kind == 3:
                    require(not output or raw[2:] == b"\0\0", "Unexpected inline data")
                    values[name], = read("H", pos + 8)
                else:
                    require(raw in (b"R03\0", b"R98\0"), "Invalid interoperability index")
                    values[name] = raw[:3].decode("ascii")
        if output:
            require(read("I", end) == (0,), "Extra TIFF directory")
        if link is None:
            break
        offset = link
    if output:
        required = {k for k, spec in TAGS.items() if spec[0] in values}
        if "InteropIndex" in values:
            required.update({(1, 0xA005), (2, 2)})
        if any(d > 0 for d, _ in required):
            required.update({(0, 0x8769), (1, 0x9000)})
        require(values and seen == required, "Unexpected reconstructed tag set")
        cursor = 0
        for start, end in sorted(regions):
            require(start == cursor, "Unaccounted or overlapping TIFF bytes")
            cursor = end
        require(cursor == len(data), "Trailing TIFF bytes")
    return values


@dataclass
class Metadata:
    format: str
    fields: dict = field(default_factory=dict)
    removed: Counter = field(default_factory=Counter)
    order: str = "II"
    icc: bool = False
    retained: str = ""

    @property
    def flags(self):
        return (2 if self.icc else 0) + sum(bit for name, _, _, bit in TAGS.values() if name in self.fields)

    def exif(self, data, output):
        require(not self.removed["exif"], "Duplicate EXIF")
        self.removed["exif"] += 1
        self.order = data[:2].decode("ascii")
        for name, value in read_tiff(data, output).items():
            require(self.fields.setdefault(name, value) == value, "Conflicting EXIF")

    def xmp(self, packet):
        self.removed["xmp"] += 1
        for node in ElementTree.fromstring(packet).iter():
            for key, text in [*node.attrib.items(), (node.tag, node.text)]:
                if key == ORIENTATION:
                    value = int(text)
                    require(self.fields.setdefault("Orientation", value) == value, "Conflicting XMP")


def png(data, meta, output):
    pos = 8
    seen_image = False
    yield data[:pos]
    while pos < len(data):
        length, code = struct.unpack_from(">I4s", data, pos)
        end = pos + 8 + length
        body = data[pos + 8:end]
        require(zlib.crc32(data[pos + 4:end]) == struct.unpack_from(">I", data, end)[0], "Invalid PNG CRC")
        if code == b"eXIf":
            require(not seen_image, "Late PNG EXIF")
            meta.exif(body, output)
        elif code in (b"tEXt", b"zTXt", b"iTXt", b"tIME"):
            require(not output, "Forbidden PNG metadata")
            if body.startswith(b"XML:com.adobe.xmp\0"):
                require(code == b"iTXt" and body[18:22] == bytes(4), "Unsupported XMP")
                meta.xmp(body[22:])
            else:
                meta.removed["time" if code == b"tIME" else "text"] += 1
        else:
            require(code in (b"IHDR", b"PLTE", b"IDAT", b"IEND", b"iCCP", b"sRGB", b"gAMA",
                             b"cHRM", b"tRNS", b"pHYs", b"sBIT", b"bKGD"), "Unexpected PNG chunk")
            seen_image |= code == b"IDAT"
            meta.icc |= code == b"iCCP"
            yield data[pos:end + 4]
        pos = end + 4
        if code == b"IEND":
            require(pos == len(data), "PNG trailer")
            return
    raise ValueError("Missing IEND")


def jpeg(data, meta, output):
    pos = 2
    scanned = False
    yield data[:pos]
    while pos < len(data):
        start = pos
        require(data[pos] == 255, "Expected JPEG marker")
        pos = FILL.match(data, pos).end()
        code = data[pos]
        pos += 1
        if code == 217:
            require(pos == len(data), "JPEG trailer")
            yield data[start:pos]
            return
        length, = struct.unpack_from(">H", data, pos)
        end = pos + length
        require(length >= 2 and end <= len(data), "Invalid JPEG length")
        body = data[pos + 2:end]
        if code == 0xFE:
            require(not output, "Forbidden JPEG comment")
            meta.removed["comments"] += 1
        elif code == 0xE1 and body.startswith(b"Exif\0\0"):
            require(not scanned, "Late JPEG EXIF")
            meta.exif(body[6:], output)
        elif code == 0xE1 and body.startswith(XMP):
            require(not output, "Forbidden JPEG XMP")
            meta.xmp(body[len(XMP):])
        elif code == 0xE0 and body.startswith(b"JFIF\0"):
            thumbs = 3 * body[12] * body[13]
            require(len(body) == 14 + thumbs, "Invalid JFIF thumbnail")
            require(not output or body[12:14] == b"\0\0", "Retained JFIF thumbnail")
            meta.removed["thumbnails"] += int(bool(thumbs))
            yield data[start:pos] + b"\0\x10" + body[:12] + b"\0\0"
        else:
            if 0xE0 <= code <= 0xEF:
                meta.icc |= code == 0xE2 and body.startswith(b"ICC_PROFILE\0")
                require((code == 0xE2 and body.startswith(b"ICC_PROFILE\0")) or
                        (code == 0xEE and body.startswith(b"Adobe")), "Unexpected JPEG APP")
            yield data[start:end]
        pos = end
        if code == 0xDA:
            scanned = True
            while True:
                marker = data.index(255, pos)
                pos = FILL.match(data, marker).end()
                if data[pos] != 0 and not 208 <= data[pos] <= 215:
                    yield data[end:marker]
                    pos = marker
                    break
                pos += 1
    raise ValueError("Missing EOI")


def inspect(data, output=False):
    is_png = data.startswith(b"\x89PNG\r\n\x1a\n")
    require(is_png or data.startswith(b"\xff\xd8"), "Unrecognized image")
    meta = Metadata("Png" if is_png else "Jpeg")
    digest = hashlib.sha256()
    for part in (png if is_png else jpeg)(data, meta, output):
        digest.update(part)
    meta.retained = digest.hexdigest()
    return meta
