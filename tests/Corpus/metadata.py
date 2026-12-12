"""Independent wire and metadata checks for known, trusted qualification images."""
import hashlib
import re
import struct
from collections import Counter
from dataclasses import dataclass, field
from xml.parsers import expat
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
TIFF = "{http://ns.adobe.com/tiff/1.0/}"
EXCLUDED_TAGS = {0x012D: "TransferFunction", 0x013E: "WhitePoint", 0x013F: "PrimaryChromaticities",
                 0x0211: "YCbCrCoefficients", 0x0214: "ReferenceBlackWhite"}
EXCLUDED_XMP = {TIFF + name for name in (*EXCLUDED_TAGS.values(), "XResolution", "YResolution",
                                        "ResolutionUnit", "YCbCrPositioning", "PhotometricInterpretation")}
EXCLUDED_XMP.update({"{http://ns.adobe.com/exif/1.0/}ColorSpace", "{http://cipa.jp/exif/1.0/}Gamma",
                     "{http://ns.adobe.com/photoshop/1.0/}ICCProfile", "{http://ns.adobe.com/xmp/note/}HasExtendedXMP"})


class Refusal(ValueError):
    """Only identified input violations can predict a package refusal."""

    def __init__(self, failure, reason):
        super().__init__(reason)
        self.failure = failure


def admit(ok, reason, failure="MalformedContainer"):
    if not ok:
        raise Refusal(failure, reason)


def require(ok, message):
    if not ok:
        raise ValueError(message)


def read_tiff(data, output, tags=None):
    """Read integer pairs directly. A floating-point metadata API loses rational precision."""
    admit(data[:2] in (b"II", b"MM"), "Invalid TIFF byte order")
    endian = "<" if data[:2] == b"II" else ">"

    def read(fmt, offset):
        admit(offset + struct.calcsize(endian + fmt) <= len(data), "Truncated TIFF")
        return struct.unpack_from(endian + fmt, data, offset)

    magic, offset = read("HI", 2)
    admit(magic != 43, "BigTIFF", "UnsupportedFeature")
    admit(magic == 42, "Invalid TIFF")
    regions = [(0, 8)]
    values, seen = {}, set()
    visited = set()
    entries = 0
    for directory in range(3):
        admit(offset >= 8 and offset not in visited, "Bad or repeated directory offset")
        visited.add(offset)
        count, = read("H", offset)
        entries += count
        admit(entries <= 4096, "TIFF entry limit", "ContainerLimitExceeded")
        end = offset + 2 + count * 12
        admit(end + 4 <= len(data), "Truncated directory")
        regions.append((offset, end + 4))
        link, previous = None, -1
        for pos in range(offset + 2, end, 12):
            tag, kind, items, raw = read("HHI4s", pos)
            key = directory, tag
            if tags is not None:
                tags.append(f"{('IFD0', 'ExifIFD', 'InteropIFD')[directory]}/{tag:04x}")
            if directory == 0 and tag in EXCLUDED_TAGS:
                raise Refusal("UnsupportedFeature", "IFD0 " + EXCLUDED_TAGS[tag])
            if output:
                require(tag > previous, "Unsorted or duplicate tag")
            previous = tag
            if key not in TAGS and key not in LINKS and key not in VERSIONS:
                require(not output, "Forbidden EXIF tag")
                continue
            if not output and key in VERSIONS:
                continue
            admit(key not in seen, "Duplicate EXIF tag")
            seen.add(key)
            if key in LINKS:
                admit((kind, items) == (4, 1), "Invalid link")
                link, = read("I", pos + 8)
            elif key in VERSIONS:
                require(not output or (kind, items, raw) == (7, 4, VERSIONS[key]), "Invalid EXIF version")
            else:
                name, expected_type, size, _ = TAGS[key]
                admit((kind, items) == (expected_type, size), "Incorrect field type or count")
                if kind == 5:
                    at, = read("I", pos + 8)
                    admit(at >= 8, "Bad rational offset")
                    regions.append((at, at + 8))
                    values[name] = read("II", at)
                    admit(all(values[name]), "Zero rational component")
                elif kind == 3:
                    require(not output or raw[2:] == b"\0\0", "Unexpected inline data")
                    values[name], = read("H", pos + 8)
                    if name == "ColorSpace":
                        admit(values[name] in (1, 2, 65535), name, "UnsupportedFeature")
                    else:
                        maximum = {"Orientation": 8, "ResolutionUnit": 3, "YCbCrPositioning": 2}[name]
                        admit(1 <= values[name] <= maximum, "Invalid " + name)
                else:
                    admit(raw in (b"R03\0", b"R98\0"), "Invalid interoperability index", "UnsupportedFeature")
                    values[name] = raw[:3].decode("ascii")
        if output:
            require(read("I", end) == (0,), "Extra TIFF directory")
        if link is None:
            break
        offset = link
    admit((values.get("ColorSpace"), values.get("InteropIndex")) not in ((1, "R03"), (2, "R98")),
          "Conflicting EXIF color signals", "AmbiguousPresentation")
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


def read_packet(meta, packet):
    """Count reader events across packets, including namespaces and text runs."""
    wire = packet.removeprefix(b"\xef\xbb\xbf")
    try:
        text = wire.decode("utf-8")
    except UnicodeDecodeError as exc:
        raise Refusal("MalformedContainer", "Invalid XMP UTF-8") from exc
    characters = len(text.encode("utf-16-le")) // 2
    meta.documents.append(characters)
    admit(characters <= meta.max_characters, "XMP document character limit", "ContainerLimitExceeded")
    parser = expat.ParserCreate("UTF-8", "}")
    depth = 0
    previous = None
    orientation = None

    def event(kind, count=1):
        nonlocal previous
        previous = kind
        meta.nodes += count
        admit(meta.nodes <= 10000, "Aggregate XMP node and attribute limit", "ContainerLimitExceeded")

    def declaration(version, encoding, standalone):
        event("declaration")
        admit(version == "1.0" and (encoding is None or encoding.lower() == "utf-8"), "Invalid XMP declaration")

    def doctype(*args):
        raise Refusal("MalformedContainer", "XMP document type")

    def field_name(name):
        key = "{" + name if "}" in name else name
        admit(key not in EXCLUDED_XMP and not key.startswith("{http://ns.adobe.com/hdr-gain-map/1.0/}"),
              "XMP " + key, "UnsupportedFeature")
        return key

    def resolve(value):
        token = value.strip(" \r\n\t")
        admit(re.fullmatch(r"\+?0*[1-8]", token), "Invalid XMP orientation")
        number = int(token[-1])
        admit(meta.fields.setdefault("Orientation", number) == number,
              "Conflicting Orientation", "AmbiguousPresentation")

    def start(name, attributes):
        nonlocal depth, orientation
        depth += 1
        meta.depth = max(meta.depth, depth)
        event("start", 1 + len(attributes))
        admit(depth <= 64, "XMP element depth limit", "ContainerLimitExceeded")
        admit(orientation is None, "Nested XMP orientation")
        if field_name(name) == TIFF + "Orientation":
            orientation = []
        for key, value in attributes.items():
            if key == "http://www.w3.org/XML/1998/namespace}space":
                admit(value in ("default", "preserve"), "Invalid xml:space")
            if field_name(key) == TIFF + "Orientation":
                resolve(value)

    def end(name):
        nonlocal depth, orientation
        # Expat reports a synthetic end immediately after '/>'. Count an empty element once.
        pos = parser.CurrentByteIndex
        empty = previous == "start" and wire[pos - 2:pos] == b"/>"
        event("end", 0 if empty else 1)
        if orientation is not None:
            resolve("".join(orientation))
            orientation = None
        depth -= 1

    def content(value):
        if previous not in ("text", "cdata"):
            event("text")
        if orientation is not None:
            orientation.append(value)

    parser.XmlDeclHandler = declaration
    parser.StartDoctypeDeclHandler = doctype
    parser.StartNamespaceDeclHandler = lambda prefix, uri: event("namespace")
    parser.StartElementHandler = start
    parser.EndElementHandler = end
    parser.CharacterDataHandler = content
    parser.CommentHandler = lambda value: event("comment")
    parser.ProcessingInstructionHandler = lambda target, value: event("instruction")
    parser.StartCdataSectionHandler = lambda: event("cdata")
    parser.EndCdataSectionHandler = lambda: event("end-cdata", 0)
    parser.DefaultHandlerExpand = content  # Whitespace outside the root.
    try:
        parser.Parse(wire, True)
    except expat.ExpatError as exc:
        raise Refusal("MalformedContainer", "Malformed XMP") from exc


@dataclass
class Metadata:
    format: str
    fields: dict = field(default_factory=dict)
    removed: Counter = field(default_factory=Counter)
    order: str = "II"
    icc: bool = False
    retained: str = ""
    tags: list = field(default_factory=list)
    carriers: Counter = field(default_factory=Counter)
    profile: str = ""
    max_characters: int = 262144
    nodes: int = 0
    depth: int = 0
    documents: list = field(default_factory=list)
    containers: int = 0
    metadata_bytes: int = 0
    profile_bytes: int = 0
    offset: int = 0

    def count(self, offset):
        self.offset = offset
        self.containers += 1
        admit(self.containers <= 10000, "Marker or chunk count limit", "ContainerLimitExceeded")

    def payload(self, length):
        self.metadata_bytes += length
        admit(length <= 8388608, "Metadata carrier byte limit", "MetadataLimitExceeded")
        admit(self.metadata_bytes <= 16777216, "Aggregate metadata byte limit", "MetadataLimitExceeded")

    def profile_part(self, size):
        self.profile_bytes += size
        admit(self.profile_bytes <= 8388608, "ICC profile byte limit", "MetadataLimitExceeded")
        self.icc = True

    @property
    def flags(self):
        return (2 if self.icc else 0) + sum(bit for name, _, _, bit in TAGS.values() if name in self.fields)

    def exif(self, data, output):
        admit(not self.removed["exif"], "Duplicate EXIF", "UnsupportedFeature")
        values = read_tiff(data, output, self.tags)
        self.order = data[:2].decode("ascii")
        for name, value in values.items():
            admit(self.fields.setdefault(name, value) == value, "Conflicting " + name, "AmbiguousPresentation")
        self.removed["exif"] += 1

    def xmp(self, packet):
        read_packet(self, packet)
        self.removed["xmp"] += 1


PNG_DEPTHS = {0: (1, 2, 4, 8, 16), 2: (8, 16), 3: (1, 2, 4, 8), 4: (8, 16), 6: (8, 16)}
PNG_COLOR = {b"iCCP", b"sRGB", b"gAMA", b"cHRM", b"sBIT"}
PNG_TEXT = {b"tEXt", b"zTXt", b"iTXt"}
SRGB_CHROMA = struct.pack(">8I", 31270, 32900, 64000, 33000, 30000, 60000, 15000, 6000)


def keyword(body):
    key, separator, payload = body.partition(b"\0")
    admit(separator and 1 <= len(key) <= 79 and key == key.strip(b" ") and b"  " not in key
          and all(32 <= c <= 126 or c >= 161 for c in key), "Invalid PNG keyword")
    return key, payload


def png_text(code, body, meta, output):
    require(not output, "Forbidden PNG metadata")
    key, payload = keyword(body)
    admit(not key.lower().startswith(b"raw profile type "), "Raw profile", "UnsupportedFeature")
    xmp = key == b"XML:com.adobe.xmp"
    if xmp:
        admit(len(body) <= 262144, "XMP carrier byte limit", "MetadataLimitExceeded")
    if code == b"zTXt":
        admit(len(payload) > 1 and not payload[0], "Invalid zTXt")
    elif code == b"iTXt":
        parts = payload[2:].split(b"\0", 2)
        admit(len(parts) == 3 and payload[:2] in (b"\0\0", b"\1\0"), "Invalid iTXt framing")
        language, translated, text = parts
        if language:
            admit(re.fullmatch(rb"[a-zA-Z0-9]+(-[a-zA-Z0-9]+)*", language), "Invalid iTXt language separators")
            require(re.fullmatch(rb"[a-zA-Z]{2,3}(-[a-zA-Z]{2})?", language), "Unclassified iTXt language")
        try:
            translated.decode("utf-8")
            if not payload[0] and not xmp:
                admit(b"\0" not in text, "Invalid iTXt text")
                text.decode("utf-8")
        except UnicodeDecodeError as exc:
            raise Refusal("MalformedContainer", "Invalid iTXt UTF-8") from exc
        admit(not payload[0] or text, "Empty compressed iTXt")
    elif not xmp:
        admit(b"\0" not in payload, "Invalid tEXt")
    if xmp:
        admit(code == b"iTXt" and payload.startswith(bytes(4)), "Unsupported PNG XMP", "UnsupportedFeature")
        meta.xmp(text)
    else:
        meta.removed["text"] += 1


def png(data, meta, output):
    pos = 8
    seen = set()
    palette = 0
    compatible = True
    yield data[:pos]
    while pos < len(data):
        meta.count(pos)
        admit(pos + 12 <= len(data), "Truncated PNG header")
        length, code = struct.unpack_from(">I4s", data, pos)
        end = pos + 8 + length
        admit(end + 4 <= len(data) and code.isalpha() and code[2] < 97, "Invalid PNG chunk")
        body = data[pos + 8:end]
        admit(zlib.crc32(data[pos + 4:end]) == struct.unpack_from(">I", data, end)[0], "Invalid PNG CRC")
        name = code.decode("ascii")
        if code != b"IDAT":
            meta.payload(length)
        admit(seen or code == b"IHDR", "Missing IHDR")
        if b"IDAT" in seen and code not in (b"IDAT", b"IEND"):
            misplaced = code in PNG_COLOR or code in (b"IHDR", b"PLTE", b"tRNS", b"bKGD", b"pHYs")
            raise Refusal("MalformedContainer" if misplaced else "UnsupportedFeature", name + " after IDAT")
        admit(code not in seen or code in PNG_TEXT or code in (b"IDAT", b"eXIf"), "Duplicate " + name)
        seen.add(code)
        meta.carriers[name] += 1
        if code in PNG_COLOR:
            admit(not palette, name + " after PLTE")
        if code == b"IHDR":
            admit(length == 13, "Invalid IHDR")
            width, height, depth, color, compression, method, interlace = struct.unpack(">IIBBBBB", body)
            admit(0 < width < 2**31 and 0 < height < 2**31 and depth in PNG_DEPTHS.get(color, ())
                  and compression == method == 0 and interlace <= 1, "Invalid PNG header")
            meta.profile = f"PNG type {color}, depth {depth}, interlace {interlace}"
        elif code == b"PLTE":
            palette = length // 3
            admit(not seen.intersection((b"bKGD", b"tRNS")) and color in (2, 3, 6) and length % 3 == 0
                  and 1 <= palette <= min(256, 1 << depth), "Invalid PLTE")
        elif code == b"IDAT":
            admit(color != 3 or palette, "Missing palette")
        elif code == b"IEND":
            admit(b"IDAT" in seen and not length and end + 4 == len(data), "Invalid PNG end")
        elif code == b"gAMA":
            admit(length == 4 and 0 < int.from_bytes(body) < 2**31, "Invalid gAMA")
            compatible &= int.from_bytes(body) == 45455
        elif code == b"cHRM":
            admit(length == 32 and max(struct.unpack(">8I", body)) < 2**31, "Invalid cHRM")
            compatible &= body == SRGB_CHROMA
        elif code == b"sRGB":
            admit(length == 1 and body[0] < 4, "Invalid sRGB")
        elif code == b"iCCP":
            _, profile = keyword(body)
            admit(len(profile) >= 2 and profile[0] == 0, "Invalid iCCP compression")
            meta.profile_part(len(profile) - 1)
        elif code == b"sBIT":
            admit(length == {0: 1, 2: 3, 3: 3, 4: 2, 6: 4}[color]
                  and 1 <= min(body) <= max(body) <= (8 if color == 3 else depth), "Invalid sBIT")
        elif code == b"pHYs":
            admit(length == 9 and body[8] <= 1 and max(body[0], body[4]) < 128, "Invalid pHYs")
        elif code in (b"tRNS", b"bKGD"):
            if color == 3:
                admit(0 < length <= palette if code == b"tRNS" else length == 1 and body[0] < palette, name)
            else:
                admit((code == b"bKGD" or color in (0, 2)) and length == (2 if color in (0, 4) else 6), name)
        elif code not in PNG_TEXT and code not in (b"tIME", b"eXIf"):
            raise Refusal("UnsupportedFeature", "Excluded PNG chunk " + name)
        admit(b"sRGB" not in seen or (compatible and not meta.icc), "Conflicting PNG color", "AmbiguousPresentation")
        if code == b"eXIf":
            meta.exif(body, output)
        elif code == b"tIME":
            require(not output, "Forbidden PNG metadata")
            admit(length == 7 and 1 <= body[2] <= 12 and 1 <= body[3] <= 31 and body[4] < 24
                  and body[5] < 60 and body[6] <= 60, "Invalid tIME")
            meta.removed["time"] += 1
        elif code in PNG_TEXT:
            png_text(code, body, meta, output)
        else:
            yield data[pos:end + 4]
        pos = end + 4
        if code == b"IEND":
            return
    raise Refusal("MalformedContainer", "Missing IEND")


def jpeg_tables(code, body, quant, revisions, tables):
    admit(body, "Empty table marker")
    cursor = 0
    while cursor < len(body):
        kind, table = divmod(body[cursor], 16)
        cursor += 1
        admit(table < 4, "Invalid table identifier")
        if code == 0xDB:
            values = body[cursor:cursor + 64]
            admit(kind == 0 and len(values) == 64 and all(values), "Invalid quantization table")
            if quant.get(table) != values:
                revisions[table] += 1
            quant[table] = values
            cursor += 64
        else:
            counts = body[cursor:cursor + 16]
            symbols = sum(counts)
            admit(kind < 2 and len(counts) == 16 and 1 <= symbols <= 256
                  and sum(n << (15 - i) for i, n in enumerate(counts)) < 65536, "Invalid Huffman lengths")
            cursor += 16
            values = body[cursor:cursor + symbols]
            admit(len(values) == symbols and all((x & 15) <= 10 if kind else x <= 11 for x in values),
                  "Invalid Huffman values")
            cursor += symbols
            tables.add((kind, table))


def scan(body, progressive, components, revisions, tables, used, approximation):
    admit(len(body) >= 6 and len(body) == 4 + 2 * body[0], "Invalid SOS")
    first, last, shift = body[-3:]
    high, low = divmod(shift, 16)
    if progressive:
        admit(first <= last < 64 and (last == 0 if not first else body[0] == 1)
              and low <= 13 and (not high or high == low + 1 <= 13), "Invalid progressive scan")
    else:
        admit((first, last, shift) == (0, 63, 0), "Invalid baseline scan")
    previous = samples = 0
    for c, selectors in struct.iter_unpack("BB", body[1:-3]):
        admit(c in components, "Missing component")
        index, blocks, table = components[c]
        admit(previous < index and table in revisions, "Invalid scan order or missing quantization")
        previous = index
        samples += blocks
        admit(used.setdefault(c, revisions[table]) == revisions[table], "Changed active quantization table")
        dc, ac = divmod(selectors, 16)
        admit(max(dc, ac) < (4 if progressive else 2), "Invalid table selector")
        if progressive:
            admit(dc == 0 and (c, 0) in approximation if first else ac == 0, "Invalid progressive selectors")
        admit((first or high or (0, dc) in tables) and (not last or (1, ac) in tables),
              "Missing Huffman table")
        for band in range(first, last + 1):
            admit(approximation.get((c, band)) == (high or None),
                  "Inconsistent scan progression")
            approximation[c, band] = low
    admit(body[0] == 1 or samples <= 10, "Too many samples")


def jpeg(data, meta, output):
    meta.count(0)  # SOI
    pos = 2
    scanned = False
    components, quant, used, approximation = {}, {}, {}, {}
    revisions = Counter()
    tables, parts = set(), set()
    total = interval = 0
    jfif = progressive = False
    adobe = None
    yield data[:pos]
    while pos < len(data):
        start = pos
        meta.count(pos)
        admit(data[pos] == 255, "Expected JPEG marker")
        pos = FILL.match(data, pos).end()
        admit(pos < len(data), "Truncated JPEG marker")
        code = data[pos]
        pos += 1
        name = f"FF{code:02X}"
        meta.carriers[name] += 1
        if code == 0xD9:
            admit(scanned and all((c, 0) in approximation for c in components) and pos == len(data), "Invalid JPEG end")
            admit(len(parts) == total, "Incomplete ICC")
            yield data[start:pos]
            return
        if code == 0xFE or 0xE0 <= code <= 0xEF:
            admit(not scanned, name + " after SOS", "UnsupportedFeature")
        admit(pos + 2 <= len(data), "Truncated JPEG length")
        length, = struct.unpack_from(">H", data, pos)
        end = pos + length
        admit(length >= 2 and end <= len(data), "Invalid JPEG length")
        body = data[pos + 2:end]
        if code == 0xFE or 0xE0 <= code <= 0xEF:
            meta.payload(len(body))
        if code == 0xFE:
            require(not output, "Forbidden JPEG comment")
            meta.removed["comments"] += 1
        elif code == 0xE1 and body.startswith(b"Exif\0\0"):
            meta.exif(body[6:], output)
        elif code == 0xE1 and body.startswith(XMP):
            require(not output, "Forbidden JPEG XMP")
            meta.xmp(body[len(XMP):])
        elif code == 0xE0 and body.startswith(b"JFIF\0"):
            admit(start == 2 and len(body) >= 14 and body[7] <= 2 and all(struct.unpack(">HH", body[8:12])),
                  "Invalid JFIF placement or density")
            admit(body[5] == 1 and body[6] <= 2, "JFIF version", "UnsupportedFeature")
            jfif = True
            thumbs = 3 * body[12] * body[13]
            admit(len(body) == 14 + thumbs, "Invalid JFIF thumbnail")
            require(not output or body[12:14] == b"\0\0", "Retained JFIF thumbnail")
            meta.removed["thumbnails"] += int(bool(thumbs))
            yield data[start:pos] + b"\0\x10" + body[:12] + b"\0\0"
        else:
            if code == 0xE2 and body.startswith(b"ICC_PROFILE\0"):
                admit(len(body) > 14, "Empty ICC segment")
                index, count = body[12:14]
                admit(1 <= index <= count and total in (0, count), "Invalid ICC sequence")
                admit(index not in parts, "Duplicate ICC segment")
                parts.add(index)
                total = count
                meta.profile_part(len(body) - 14)
            elif code == 0xEE and body.startswith(b"Adobe"):
                admit(adobe is None and len(body) == 12, "Invalid Adobe marker")
                version, flags, extra, adobe = struct.unpack(">HHHB", body[5:])
                admit(version in (100, 101) and flags in (0, 32768) and extra == 0 and adobe < 2,
                      "Unsupported Adobe transform", "UnsupportedFeature")
            elif code in (0xC0, 0xC2):
                admit(not components and len(body) >= 6 and len(body) == 6 + 3 * body[5], "Invalid SOF")
                bits, height, width, count = struct.unpack(">BHHB", body[:6])
                admit(count and width and (bits == 8 or code == 0xC2 and bits == 12), "Invalid frame header")
                admit(bits == 8 and height and count in (1, 3), "Excluded frame profile", "UnsupportedFeature")
                progressive = code == 0xC2
                meta.profile = f"JPEG SOF{code - 192}, {bits} bit, {count} components"
                for index, (c, hv, table) in enumerate(struct.iter_unpack("BBB", body[6:]), 1):
                    h, v = divmod(hv, 16)
                    admit(width and c not in components and 1 <= h <= 4 and 1 <= v <= 4 and table < 4
                          and (not jfif or index == c), "Invalid JPEG component")
                    components[c] = (index, h * v, table)
            elif code in (0xDB, 0xC4):
                jpeg_tables(code, body, quant, revisions, tables)
            elif code == 0xDD:
                admit(len(body) == 2, "Invalid restart interval")
                interval = int.from_bytes(body)
            elif code == 0xDA:
                admit(len(parts) == total, "Incomplete ICC")
                admit(adobe != 1 or len(components) == 3, "Invalid Adobe transform")
                admit(not (jfif and adobe == 0 and len(components) == 3), "JFIF/Adobe conflict", "AmbiguousPresentation")
                scan(body, progressive, components, revisions, tables, used, approximation)
            else:
                raise Refusal("UnsupportedFeature", "Excluded JPEG marker " + name)
            if components and not progressive and code in (0xC0, 0xC4):
                admit(all(table < 2 for _, table in tables), "Baseline Huffman table identifier")
            yield data[start:end]
        pos = end
        if code == 0xDA:
            scanned = True
            restart = 0
            while True:
                marker = data.find(255, pos)
                admit(marker >= 0, "Missing scan terminator")
                pos = FILL.match(data, marker).end()
                admit(pos < len(data), "Truncated entropy stream")
                if data[pos] != 0 and not 208 <= data[pos] <= 215:
                    yield data[end:marker]
                    pos = marker
                    break
                if data[pos]:
                    meta.count(marker)
                    admit(interval and data[pos] == 208 + restart, "Invalid restart")
                    restart = (restart + 1) % 8
                else:
                    admit(pos == marker + 1, "Invalid stuffing")
                pos += 1
    raise Refusal("MalformedContainer", "Missing EOI")


def inspect(data, output=False, max_characters=262144):
    is_png = data.startswith(b"\x89PNG\r\n\x1a\n")
    require(is_png or data.startswith(b"\xff\xd8"), "Unrecognized image")
    meta = Metadata("Png" if is_png else "Jpeg", max_characters=max_characters)
    digest = hashlib.sha256()
    try:
        require(len(data) <= 268435456, "Unclassified input size")
        for part in (png if is_png else jpeg)(data, meta, output):
            digest.update(part)
    except Refusal as exc:
        exc.metadata = meta
        raise
    meta.retained = digest.hexdigest()
    return meta
