using System.Text;
using System.Xml;
using static KeelMatrix.ImageMetadataFilter.ImageFilterFailure;
using static KeelMatrix.ImageMetadataFilter.Operation;

namespace KeelMatrix.ImageMetadataFilter;

internal static class XmpReader
{
    private const string Tiff = "http://ns.adobe.com/tiff/1.0/";
    private static bool Orientation(XmlReader reader) => reader.NamespaceURI == Tiff && reader.LocalName == "Orientation";

    private static void CheckField(XmlReader reader)
    {
        bool unsupported = reader.NamespaceURI switch
        {
            Tiff => reader.LocalName is "XResolution" or "YResolution" or "ResolutionUnit" or "YCbCrPositioning" or
                "YCbCrCoefficients" or "ReferenceBlackWhite" or "TransferFunction" or "WhitePoint" or
                "PrimaryChromaticities" or "PhotometricInterpretation",
            "http://ns.adobe.com/exif/1.0/" => reader.LocalName == "ColorSpace",
            "http://cipa.jp/exif/1.0/" => reader.LocalName == "Gamma",
            "http://ns.adobe.com/photoshop/1.0/" => reader.LocalName == "ICCProfile",
            "http://ns.adobe.com/hdr-gain-map/1.0/" => true,
            "http://ns.adobe.com/xmp/note/" => reader.LocalName == "HasExtendedXMP",
            _ => false
        };
        Require(!unsupported, UnsupportedFeature);
    }

    // Read text and CDATA as one lexical value, even when split by comments or XML buffer boundaries.
    private struct IntegerText
    {
        private bool sign, digits, ended;
        private int value;
        internal void Add(char ch)
        {
            if (ch is ' ' or '\t' or '\r' or '\n') { ended |= digits || sign; return; }
            Require(!ended);
            if (!digits && !sign && ch == '+') { sign = true; return; }
            Require(ch is >= '0' and <= '9');
            digits = true;
            value = value * 10 + ch - '0';
            Require(value <= 8);
        }
        internal readonly int Value => digits ? value : 0;
    }

    internal static void Read(byte[] bytes, int offset, Presentation presentation, ImageFilterOptions limits,
        ref int nodes, CancellationToken token)
    {
        // XML in standard XMP uses Unicode. Count decoded code units before XML newline/entity normalization.
        int length = bytes.Length - offset;
        var encoding = EncodingFor(bytes, ref offset, ref length);
        try
        {
            var decoder = encoding.GetDecoder();
            char[] buffer = new char[2048];
            int end = offset + length;
            long characters = 0;
            for (int p = offset; p < end;)
            {
                token.ThrowIfCancellationRequested();
                int size = Math.Min(2048, end - p);
                decoder.Convert(bytes, p, size, buffer, 0, buffer.Length, p + size == end,
                    out int used, out int count, out _);
                p += used;
                characters += count;
                Require(characters <= limits.MaxXmpCharacters, ContainerLimitExceeded);
            }
            using var source = new MemoryStream(bytes, offset, length, false);
            using var text = new StreamReader(source, encoding, false);
            using var xml = XmlReader.Create(text, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            int orientationDepth = -1;
            IntegerText integer = default;
            while (xml.Read())
            {
                token.ThrowIfCancellationRequested();
                nodes++;
                Require(nodes <= limits.MaxXmpNodesAndAttributes, ContainerLimitExceeded);
                if (xml.NodeType == XmlNodeType.Element)
                {
                    Require(orientationDepth < 0);
                    Require(xml.Depth < limits.MaxXmpDepth, ContainerLimitExceeded);
                    CheckField(xml);
                    if (Orientation(xml)) { Require(!xml.IsEmptyElement); orientationDepth = xml.Depth; integer = default; }
                    while (xml.MoveToNextAttribute())
                    {
                        token.ThrowIfCancellationRequested();
                        Require(++nodes <= limits.MaxXmpNodesAndAttributes, ContainerLimitExceeded);
                        CheckField(xml);
                        if (!Orientation(xml)) continue;
                        IntegerText attr = default;
                        ReadValue(xml, buffer, ref attr, token);
                        presentation.SetOrientation(attr.Value);
                    }
                    xml.MoveToElement();
                }
                else if (orientationDepth >= 0)
                {
                    if (xml.NodeType == XmlNodeType.EndElement)
                    {
                        presentation.SetOrientation(integer.Value);
                        orientationDepth = -1;
                    }
                    else if (xml.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)
                        ReadValue(xml, buffer, ref integer, token);
                }
            }
        }
        catch (XmlException) { throw new Refusal(MalformedContainer); }
        catch (DecoderFallbackException) { throw new Refusal(MalformedContainer); }
    }

    private static void ReadValue(XmlReader xml, char[] buffer, ref IntegerText value, CancellationToken token)
    {
        int count;
        while ((count = xml.ReadValueChunk(buffer, 0, buffer.Length)) > 0)
        {
            token.ThrowIfCancellationRequested();
            for (int i = 0; i < count; i++) value.Add(buffer[i]);
        }
    }

    private static Encoding EncodingFor(byte[] b, ref int p, ref int n)
    {
        uint prefix = n >= 4 ? ((uint)b[p] << 24) | ((uint)b[p + 1] << 16) | ((uint)b[p + 2] << 8) | b[p + 3] : 0;
        int skip = 0;
        Encoding encoding;
        if (prefix is 0xfffe0000 or 0x0000feff or 0x3c000000 or 0x0000003c)
        {
            encoding = new UTF32Encoding(prefix is 0x0000feff or 0x0000003c, false, true);
            if (prefix is 0xfffe0000 or 0x0000feff) skip = 4;
        }
        else if (n >= 2 && ((b[p] == 0xfe && b[p + 1] == 0xff) || (b[p] == 0xff && b[p + 1] == 0xfe)))
        {
            encoding = new UnicodeEncoding(b[p] == 0xfe, false, true);
            skip = 2;
        }
        else if (n >= 2 && (b[p] == 0 || b[p + 1] == 0))
            encoding = new UnicodeEncoding(b[p] == 0, false, true);
        else
        {
            encoding = new UTF8Encoding(false, true);
            if (n >= 3 && b[p] == 239 && b[p + 1] == 187 && b[p + 2] == 191) skip = 3;
        }
        p += skip;
        n -= skip;
        return encoding;
    }
}
