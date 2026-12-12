"""Trusted synthetic sources and predictions, independent of the qualification reader."""
from typing import NamedTuple
import struct
import zlib

from metadata import require


class Case(NamedTuple):
    data: bytes
    failure: str
    max_characters: int = 262144
    header_count: int | None = None


XMP = b"http://ns.adobe.com/xap/1.0/\0"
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


def recipes(fixtures, headers):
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
    }
    result = {name: Case(data, "None") for name, data in cases.items()}
    result["unsupported.jpg"] = Case(jpeg(segment(227, PRIVATE)), "UnsupportedFeature")
    result["duplicate.png"] = Case(image(chunk(b"eXIf", tiff) * 2), "UnsupportedFeature")
    # Resource generators add markers to metadata-free codec samples. Counts include SOI, RST and EOI.
    samples = {"dense-DQT": 26, "dense-DHT": 26, "single-DQT": 8202, "single-DHT": 8202, "DRI": 8202,
               "between-single": 9997, "between-dense": 57, "between-DRI": 8217, "mixed-limit": 10000,
               "fill-Distributed": 9007, "fill-Split": 9007, "fill-End": 9007, "split-eoi": 9007}
    expected = {stem + ".jpg" for stem in samples}
    require(expected == {p.name for p in headers.glob("*.jpg")}, "Missing or unknown JPEG samples")
    for name in expected:
        result[name] = Case((headers / name).read_bytes(), "None", header_count=samples[name[:-4]])
    for name, data, failure in admission_cases(fixtures, jpg, png, orientation):
        require(name not in result, "Duplicate fixture")
        result[name] = Case(data, failure)
    for name, case in boundaries(jpg, png, cases["progressive.jpg"]):
        require(name not in result, "Duplicate boundary fixture")
        result[name] = case
    return result


def boundaries(jpg, png, progressive):
    """Isolate each limit or framing rule on a decodable donor."""
    ok, bad, unsupported = "None", "MalformedContainer", "UnsupportedFeature"
    limit, conflict = "ContainerLimitExceeded", "AmbiguousPresentation"
    tiff = "http://ns.adobe.com/tiff/1.0/"
    for jpeg, base, start, end, ext in ((True, jpg, 20, -2, ".jpg"), (False, png, 33, -12, ".png")):
        def insert(stem, payload, failure, at=start, source=base, characters=262144):
            return "probe-" + stem + ext, Case(source[:at] + payload + source[at:], failure, characters)

        def xmp(xml):
            packet = xml.encode()
            if jpeg:
                return segment(225, XMP + packet)
            return chunk(b"iTXt", b"XML:com.adobe.xmp" + bytes(5) + packet)

        def exif(order, number):
            wire = struct.pack(("<" if order == "II" else ">") + "2sHIHHHIH6x",
                               order.encode(), 42, 8, 1, 274, 3, 1, number)
            return segment(225, b"Exif\0\0" + wire) if jpeg else chunk(b"eXIf", wire)

        for order in ("II", "MM"):
            for value in (1, 6, 8):
                packet = xmp(f'<r xmlns:k="{tiff}" k:Orientation=" +0{value} ">'
                             f'<k:Orientation>0<!--a--><![CDATA[{value}]]></k:Orientation></r>')
                yield insert(f"equal{order}{value}", packet + exif(order, value), ok)
                other = xmp(f'<Orientation xmlns="{tiff}">7</Orientation>')
                yield insert(f"conflict{order}{value}", exif(order, value) + other, conflict)
        for uri, field in ((tiff, "WhitePoint"), ("http://cipa.jp/exif/1.0/", "Gamma"),
                           ("http://ns.adobe.com/photoshop/1.0/", "ICCProfile"),
                           ("http://ns.adobe.com/exif/1.0/", "ColorSpace")):
            rebound = f'<x xmlns:t="urn:other"><z xmlns:t="{uri}" t:{field}="3"/></x>'
            yield insert("shadow" + field, xmp(rebound), unsupported)
            yield insert("default" + field, xmp(f'<x xmlns="{uri}"><{field}/></x>'), unsupported)
            yield insert("wrong" + field, xmp(f'<x xmlns="{uri}" {field}="3"><{field} xmlns="urn:other"/></x>'), ok)
        yield insert("bad-orientation", xmp(f'<Orientation xmlns="{tiff}">\uff16</Orientation>'), bad)
        yield insert("two-xmp", b"".join(xmp(f'<Orientation xmlns="{tiff}">{v}</Orientation>') for v in (8, 1)), conflict)
        yield insert("late-XMP", xmp("<x/>"), unsupported, end)
        yield insert("late-TIFF", exif("MM", 6), unsupported, end)
        for depth in (63, 64, 65):
            xml = "<x>" * (depth - 1) + "<z/>" + "</x>" * (depth - 1)
            yield insert(f"depth-{depth}", xmp(xml), ok if depth <= 64 else limit)
        for count in (9999, 10000, 10001):
            expected = limit if count > 10000 else ok
            first = xmp('<a xmlns:t="urn:t">' + "<b/>" * 4997 + "</a>")  # 5,000 events
            second = xmp("<a>" + "<b/>" * (count - 5002) + "</a>")
            yield insert(f"nodes-{count}", first + second, expected)
            yield insert(f"single-{count}", xmp("<r>" + "<x/>" * (count - 2) + "</r>"), expected)
            # Declaration, PI, element, attribute, text, CDATA, comment, end.
            mixed = '<?xml version="1.0"?><?a b?><r a="1">a&amp;b<![CDATA[x]]><!--c-->'
            yield insert(f"mixed-{count}", xmp(mixed + "<x/>" * (count - 8) + "</r>"), expected)
            if jpeg:
                yield insert(f"container-{count}", segment(221, bytes(2)) * (count - 11), expected)
            else:
                yield insert(f"idats-{count}", chunk(b"IDAT", b"") * (count - 3), expected)
        yield insert("utf8", xmp('<?xml version="1.0" encoding="UTF-8"?><x/>'), ok)
        yield insert("decl", xmp('<?xml version="1.0" encoding="UTF-16"?><x/>'), bad)
        yield insert("space", xmp('<x xml:space="bogus"/>'), bad)
        yield insert("preserve", xmp('<x xml:space="preserve"> </x>'), ok)
        yield insert("reserved", xmp('<x xmlns:xml="urn:other"/>'), bad)
        # Each document has nine UTF-16 code units, excluding its UTF-8 BOM.
        exact = xmp("\ufeff<x>\U0001f600</x>")
        yield insert("characters", exact * 2, ok, characters=9)
        yield insert("characters-over", exact + xmp("<x>abc</x>"), limit, characters=9)
        if jpeg:
            split = progressive.index(b"\xff\xda", progressive.index(b"\xff\xda") + 2)
            comment = segment(254, b"test")
            for kind, blob in (("com", comment), ("xmp", xmp("<x/>")), ("exif", exif("MM", 6))):
                yield insert("between-" + kind, blob, unsupported, split, progressive)
            sos = jpg.index(b"\xff\xda")
            yield insert("pre-COM", comment, ok, sos)
            dht = jpg.index(b"\xff\xc4")
            dc = jpg[dht + 4:dht + 2 + int.from_bytes(jpg[dht + 2:dht + 4])]
            dht = jpg.index(b"\xff\xc4", dht + 2)
            ac = jpg[dht + 4:dht + 2 + int.from_bytes(jpg[dht + 2:dht + 4])]
            for label, pos in (("pre", sos), ("end", end)):
                for number in (2, 3):
                    yield insert(f"dc{number}-{label}", segment(196, bytes([number]) + dc[1:]), bad, pos)
                    yield insert(f"ac{number}-{label}", segment(196, bytes([16 + number]) + ac[1:]), bad, pos)
            for name, payload in (("quant", segment(219, bytes(65))), ("restart", segment(221, b"\0")),
                                  ("huffman", segment(196, bytes(17)))):
                yield insert(name + "-gap", payload, bad, split, progressive)
                yield insert(name + "-end", payload, bad, end)
        else:
            for code, body in ((b"iTXt", b"A" + bytes(5) + b"B"), (b"tEXt", b"key\0text"),
                               (b"zTXt", b"key\0\0" + zlib.compress(b"x"))):
                yield insert("pre-" + code.decode(), chunk(code, body), ok)
                yield insert("after-empty-" + code.decode(), chunk(b"IDAT", b"") + chunk(code, body), unsupported)
            for language in (b"en-GB", b"en_US", b"x-", b"bad--tag"):
                body = b"Desc\0\0\0" + language + b"\0\0ok"
                yield insert("lang-" + language.decode(), chunk(b"iTXt", body), ok if language == b"en-GB" else bad)
            compressed = b"Comment\0\1\0\0\0"
            yield insert("empty-compressed", chunk(b"iTXt", compressed), bad)
            yield insert("compressed-text", chunk(b"iTXt", compressed + zlib.compress(b"ok")), ok)
            for size in (262143, 262144, 262145):
                carrier = xmp("<x>" + "a" * (size - 22 - 7) + "</x>")
                yield insert(f"xmp-bytes-{size}", carrier, ok if size <= 262144 else "MetadataLimitExceeded")
            yield insert("bad-icc-name", chunk(b"iCCP", b" bad\0\0" + zlib.compress(b"abc")), bad)
            yield insert("raw", chunk(b"tEXt", b"rAW PROFILE type exif\0test"), unsupported)
            yield insert("xmp-compressed", chunk(b"iTXt", b"XML:com.adobe.xmp\0\1\0\0\0" + zlib.compress(b"<x/>")), unsupported)
            for code in (b"iCCP", b"zTXt", b"iTXt", b"tEXt"):
                for index, key in enumerate((b"", b"k ", b"k  k", b"k\x7f", b"k" * 80)):
                    payload = key + (bytes(5) if code == b"iTXt" else bytes(2)) + zlib.compress(b"x")
                    yield insert(f"keyword-{code.decode()}-{index}", chunk(code, payload), bad)
            for index, payload in enumerate((b"k\0\0\0", b"k\0\1\1\0\0abc", b"k\0\0\0\0\xff\0", b"k\0\0\0\0\0\xff")):
                yield insert(f"text-framing-{index}", chunk(b"iTXt", payload), bad)
