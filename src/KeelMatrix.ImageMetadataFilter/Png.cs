using System.Text;
using static KeelMatrix.ImageMetadataFilter.ImageFilterFailure;

namespace KeelMatrix.ImageMetadataFilter;

internal sealed partial class Operation
{
    private static readonly uint[] CrcTable = MakeCrcTable();
    private static readonly uint[] SrgbChromaticities = [31270, 32900, 64000, 33000, 30000, 60000, 15000, 6000];
    private readonly byte[] chunkHeader = new byte[8], checksum = new byte[4];
    private readonly HashSet<string> chunks = new(StringComparer.Ordinal);
    private int color, depth, paletteSize;
    private bool hasData, compatibleGamma = true, compatibleChroma = true;

    private static uint[] MakeCrcTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < table.Length; i++)
        {
            uint v = i;
            for (int j = 0; j < 8; j++) v = (v >> 1) ^ ((v & 1) != 0 ? 0xedb88320u : 0);
            table[i] = v;
        }
        return table;
    }

    private static uint Crc(uint crc, byte[] bytes, int start, int length)
    {
        for (int i = start; i < start + length; i++) crc = (crc >> 8) ^ CrcTable[(byte)(crc ^ bytes[i])];
        return crc;
    }

    private static void Big32(byte[] bytes, int p, uint v)
    {
        for (int i = 3; i >= 0; i--) { bytes[p + i] = (byte)v; v >>= 8; }
    }

    private async Task Png()
    {
        while (true)
        {
            Location = IO.Position;
            CountContainer();
            // Keep split IDAT headers and checksums in the same async operation
            // as the payload, including when every chunk begins at a read boundary.
            for (int n = 0; n < chunkHeader.Length;)
            {
                Require(await IO.Available());
                n += IO.Take(chunkHeader, n, chunkHeader.Length - n);
            }
            uint declared = U32(chunkHeader, 0);
            Require(declared <= int.MaxValue);
            int length = (int)declared;
            for (int i = 4; i < 8; i++) Require(chunkHeader[i] is >= 65 and <= 90 or >= 97 and <= 122);
            Require(chunkHeader[6] <= 90);
            string name = U32(chunkHeader, 4) == 0x49444154 ? "IDAT" : Encoding.ASCII.GetString(chunkHeader, 4, 4);
            uint crc = Crc(uint.MaxValue, chunkHeader, 4, 4);
            Require(containerCount != 1 || name == "IHDR");
            if (name == "IDAT")
            {
                if (!hasData)
                {
                    Require(color != 3 || paletteSize > 0);
                    var tiff = Presentation.Encode();
                    if (tiff != null) await WriteExifChunk(tiff).ConfigureAwait(false);
                    hasData = true;
                }
                await IO.Write(chunkHeader, 0, 8).ConfigureAwait(false);
                while (length > 0)
                {
                    Require(await IO.Available());
                    int take = Math.Min(length, Math.Min(IO.WriteRoom, IO.End - IO.Start));
                    crc = Crc(crc, IO.Buffer, IO.Start, take);
                    await IO.Write(IO.Buffer, IO.Start, take).ConfigureAwait(false);
                    IO.Start += take;
                    length -= take;
                }
                for (int n = 0; n < checksum.Length;)
                {
                    Require(await IO.Available());
                    n += IO.Take(checksum, n, checksum.Length - n);
                }
                Require(U32(checksum, 0) == ~crc);
                await IO.Write(checksum, 0, 4).ConfigureAwait(false);
                continue;
            }

            CountMetadata(length);
            bool text = name is "tEXt" or "zTXt" or "iTXt";
            if (hasData && name != "IEND")
                throw new Refusal(name is "IHDR" or "PLTE" or "tRNS" or "sBIT" or "gAMA" or "cHRM" or
                    "iCCP" or "sRGB" or "bKGD" or "pHYs" ? MalformedContainer : UnsupportedFeature);
            Require(text || chunks.Add(name), name == "eXIf" ? UnsupportedFeature : MalformedContainer);
            switch (name)
            {
                case "IHDR": Require(length == 13); break;
                case "IEND": Require(hasData && length == 0); break;
                case "PLTE": Require(length is >= 3 and <= 768 && length % 3 == 0); break;
                case "pHYs": Require(length == 9); break;
                case "cHRM": Require(length == 32); break;
                case "gAMA": Require(length == 4); break;
                case "sRGB": Require(length == 1); break;
                case "sBIT": Require(length is >= 1 and <= 4); break;
                case "bKGD": Require(length is 1 or 2 or 6); break;
                case "tRNS": Require(length is >= 1 and <= 256); break;
                case "tIME": Require(length == 7); break;
                case "eXIf": case "iCCP": case "iTXt": case "zTXt": case "tEXt": break;
                default: throw new Refusal(UnsupportedFeature);
            }
            if (name is "cHRM" or "gAMA" or "sBIT" or "sRGB" or "iCCP") Require(paletteSize == 0);
            await CheckInputRoom(length).ConfigureAwait(false);
            int prefixLength = text || name == "iCCP" ? Math.Min(81, length) : 0;
            byte[] prefix = new byte[prefixLength];
            await IO.Read(prefix, 0, prefixLength).ConfigureAwait(false);
            int keyEnd = -1;
            bool xmp = false;
            if (text || name == "iCCP")
            {
                keyEnd = Keyword(prefix);
                string key = Encoding.ASCII.GetString(prefix, 0, keyEnd);
                if (text)
                {
                    Require(!key.StartsWith("Raw profile type ", StringComparison.OrdinalIgnoreCase), UnsupportedFeature);
                    xmp = key == "XML:com.adobe.xmp";
                    if (xmp) Require(length <= options.MaxXmpCarrierBytes, MetadataLimitExceeded);
                }
                else Require(length - keyEnd - 2 <= options.MaxIccProfileBytes, MetadataLimitExceeded);
            }
            var data = new byte[length];
            Buffer.BlockCopy(prefix, 0, data, 0, prefixLength);
            await IO.Read(data, prefixLength, length - prefixLength).ConfigureAwait(false);
            for (int p = 0; p < length; p += StreamCursor.BlockSize)
            {
                token.ThrowIfCancellationRequested();
                crc = Crc(crc, data, p, Math.Min(length - p, StreamCursor.BlockSize));
            }
            await CheckCrc(crc).ConfigureAwait(false);
            if (text) TextChunk(name, data, keyEnd, xmp);
            else if (name == "eXIf") Exif(data, 0);
            else if (name == "tIME")
            {
                Require(data[2] is >= 1 and <= 12 && data[3] is >= 1 and <= 31 &&
                    data[4] <= 23 && data[5] <= 59 && data[6] <= 60);
                PngTimeChunks++;
            }
            else
            {
                CheckPresentation(name, data, keyEnd);
                await IO.Write(chunkHeader, 0, 8).ConfigureAwait(false);
                await IO.Write(data, 0, length).ConfigureAwait(false);
                await IO.Write(checksum, 0, 4).ConfigureAwait(false);
            }
            if (name == "IEND") return;
        }
    }

    private async Task CheckCrc(uint crc)
    {
        await IO.Read(checksum, 0, 4).ConfigureAwait(false);
        Require(U32(checksum, 0) == ~crc);
    }

    private async Task WriteExifChunk(byte[] data)
    {
        byte[] header = [0, 0, 0, 0, 101, 88, 73, 102];
        Big32(header, 0, (uint)data.Length);
        Big32(checksum, 0, ~Crc(Crc(uint.MaxValue, header, 4, 4), data, 0, data.Length));
        await IO.Write(header, 0, 8).ConfigureAwait(false);
        await IO.Write(data, 0, data.Length).ConfigureAwait(false);
        await IO.Write(checksum, 0, 4).ConfigureAwait(false);
    }

    private static int Keyword(byte[] b)
    {
        int end = Array.IndexOf(b, (byte)0);
        Require(end is >= 1 and <= 79 && b[0] != 32 && b[end - 1] != 32);
        for (int i = 0; i < end; i++)
            Require((b[i] is >= 32 and <= 126 or >= 161) && !(i > 0 && b[i] == 32 && b[i - 1] == 32));
        return end;
    }

    private void TextChunk(string name, byte[] data, int end, bool xmp)
    {
        int p = end + 1;
        if (name == "zTXt") Require(p < data.Length && data[p++] == 0 && p < data.Length);
        bool compressed = name == "zTXt";
        if (name == "iTXt")
        {
            Require(p + 2 <= data.Length && data[p] <= 1 && data[p + 1] == 0);
            compressed = data[p] == 1;
            p += 2;
            int language = p;
            int separator = TextSeparator(data, p);
            PngLanguageTag.Validate(data, p, separator, token);
            p = separator + 1;
            int translated = TextSeparator(data, p);
            ValidateText(data, p, translated, true);
            if (xmp) Require(language == separator && p == translated, UnsupportedFeature);
            p = translated + 1;
            Require(!compressed || p < data.Length);
        }
        if (!compressed && !xmp) ValidateText(data, p, data.Length, name == "iTXt");
        if (xmp)
        {
            Require(!compressed && name == "iTXt", UnsupportedFeature);
            Xmp(data, p);
        }
        else PngTextChunks++;
    }

    private int TextSeparator(byte[] data, int start)
    {
        while (start < data.Length)
        {
            token.ThrowIfCancellationRequested();
            int count = Math.Min(StreamCursor.BlockSize, data.Length - start);
            int end = Array.IndexOf(data, (byte)0, start, count);
            if (end >= 0) return end;
            start += count;
        }
        throw new Refusal(MalformedContainer);
    }

    private void ValidateText(byte[] data, int start, int end, bool utf8)
    {
        if (start == end) return;
        var decoder = utf8 ? new UTF8Encoding(false, true).GetDecoder() : null;
        var chars = utf8 ? new char[4096] : null;
        while (start < end)
        {
            token.ThrowIfCancellationRequested();
            int size = Math.Min(4096, end - start);
            Require(Array.IndexOf(data, (byte)0, start, size) < 0);
            if (decoder != null)
            {
                try
                {
                    decoder.Convert(data, start, size, chars!, 0, chars!.Length, start + size == end,
                        out size, out _, out _);
                }
                catch (DecoderFallbackException) { throw new Refusal(MalformedContainer); }
            }
            start += size;
        }
    }

    private void CheckPresentation(string name, byte[] d, int key)
    {
        switch (name)
        {
            case "IHDR":
                Require(U32(d, 0) is > 0 and <= int.MaxValue && U32(d, 4) is > 0 and <= int.MaxValue);
                depth = d[8]; color = d[9];
                Require(color switch
                {
                    0 => depth is 1 or 2 or 4 or 8 or 16,
                    3 => depth is 1 or 2 or 4 or 8,
                    2 or 4 or 6 => depth is 8 or 16,
                    _ => false
                });
                Require(d[10] == 0 && d[11] == 0 && d[12] <= 1);
                break;
            case "PLTE":
                Require(color is 2 or 3 or 6 && !chunks.Contains("bKGD") && !chunks.Contains("tRNS"));
                paletteSize = d.Length / 3;
                Require(color != 3 || paletteSize <= 1 << depth);
                break;
            case "tRNS":
            case "bKGD":
                bool background = name == "bKGD";
                if (color == 3) Require(paletteSize > 0 && (background ? d.Length == 1 && d[0] < paletteSize : d.Length <= paletteSize));
                else
                {
                    Require(background || color is 0 or 2);
                    Require(d.Length == (color is 0 or 4 ? 2 : 6));
                    // PNG readers use only the low bit-depth bits of each stored sample.
                }
                break;
            case "sBIT":
                int components = color switch { 0 => 1, 4 => 2, 6 => 4, _ => 3 };
                Require(d.Length == components && d.All(value => value > 0 && value <= (color == 3 ? 8 : depth)));
                break;
            case "pHYs": Require(U32(d, 0) <= int.MaxValue && U32(d, 4) <= int.MaxValue && d[8] <= 1); break;
            case "gAMA":
                uint gamma = U32(d, 0);
                Require(gamma is > 0 and <= int.MaxValue);
                compatibleGamma = gamma == 45455;
                break;
            case "cHRM":
                for (int i = 0; i < 8; i++)
                {
                    uint chroma = U32(d, i * 4);
                    Require(chroma <= int.MaxValue);
                    compatibleChroma &= chroma == SrgbChromaticities[i];
                }
                break;
            case "sRGB": Require(d[0] <= 3); break;
            case "iCCP":
                Require(key + 2 < d.Length && d[key + 1] == 0);
                Presentation.Fields |= ImagePresentationFields.IccProfile;
                break;
        }
        if (chunks.Contains("sRGB"))
            Require(!chunks.Contains("iCCP") && compatibleGamma && compatibleChroma, AmbiguousPresentation);
    }
}
