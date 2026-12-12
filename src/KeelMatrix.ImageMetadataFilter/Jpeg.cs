using static KeelMatrix.ImageMetadataFilter.ImageFilterFailure;

namespace KeelMatrix.ImageMetadataFilter;

internal sealed partial class Operation
{
    private const string ExifId = "Exif\0\0", XmpId = "http://ns.adobe.com/xap/1.0/\0", IccId = "ICC_PROFILE\0";
    private readonly JpegHeaders jpeg = new();
    private readonly bool[] iccParts = new bool[256];
    private int iccTotal, iccCount, iccBytes, nextRestart;
    private bool jfif, adobe;
    private int adobeTransform;

    // Complete stuffed pairs can travel with ordinary entropy. Leave a split
    // pair or marker at its first FF for the same prefix reader as all headers.
    private int EntropyEnd(int end)
    {
        int p = IO.Start;
        while (p < end)
        {
            int ff = Array.IndexOf(IO.Buffer, (byte)255, p, end - p);
            if (ff < 0) return end;
            if (ff + 1 == end || IO.Buffer[ff + 1] != 0) return ff;
            p = ff + 2;
        }
        return p;
    }

    private async Task Jpeg()
    {
        CountContainer(); // SOI
        // The unused tail of the shared codec buffer can contain a previous definition.
        var codec = new byte[ushort.MaxValue - 2];
        var header = new byte[3];
        bool scanned = false, inScan = false;
        while (await IO.Available())
        {
            if (inScan)
            {
                int end = Math.Min(IO.End, IO.Start + IO.WriteRoom);
                int p = EntropyEnd(end);
                await IO.Write(IO.Buffer, IO.Start, p - IO.Start).ConfigureAwait(false);
                IO.Start = p;
                if (p == end) continue;
            }

            Location = IO.Position;
            long fill = 0;
            do
            {
                int start = IO.Start;
                while (IO.Start < IO.End && IO.Buffer[IO.Start] == 255) IO.Start++;
                fill += IO.Start - start;
                if (IO.Start < IO.End) break;
            } while (await IO.Available());
            if (IO.Start == IO.End) break;
            Require(fill > 0);
            int code = IO.Buffer[IO.Start++];
            byte[] payload = codec;
            int length = 0;
            int headerSize = 1;
            // A stuffed FF is data. Every actual marker counts, including RST and EOI.
            if (!inScan || code != 0) CountContainer();
            if (code == 0) Require(inScan && fill == 1);
            else if (code == 0xd9) Require(scanned && jpeg.Complete);
            else if (code is >= 0xd0 and <= 0xd7)
            {
                Require(inScan && jpeg.RestartInterval > 0 && code == 0xd0 + nextRestart);
                nextRestart = (nextRestart + 1) & 7;
            }
            else
            {
                Require(code != 0xd8);
                bool metadata = code is >= 0xe0 and <= 0xef or 0xfe;
                Require(metadata || code is 0xdb or 0xc4 or 0xdd or 0xc0 or 0xc2 or 0xda, UnsupportedFeature);
                Require(!metadata || !scanned, UnsupportedFeature);
                Require(await IO.Available());
                int high = IO.Buffer[IO.Start++];
                Require(await IO.Available());
                length = (high << 8 | IO.Buffer[IO.Start++]) - 2;
                Require(length >= 0);
                if (metadata) CountMetadata(length);
                await CheckInputRoom(length).ConfigureAwait(false);
                if (metadata)
                {
                    (payload, length) = await MetadataSegment(code, length).ConfigureAwait(false);
                    if (length < 0) continue;
                }
                else
                {
                    for (int offset = 0; offset < length;)
                    {
                        Require(await IO.Available());
                        offset += IO.Take(codec, offset, length - offset);
                    }
                    inScan = code == 0xda;
                    if (inScan)
                    {
                        jpeg.Scan(codec, length);
                        if (!scanned) await WritePresentation().ConfigureAwait(false);
                        scanned = true;
                        nextRestart = 0;
                    }
                    else jpeg.Header(code, codec, length, jfif);
                }
                header[1] = (byte)((length + 2) >> 8);
                header[2] = (byte)(length + 2);
                headerSize = 3;
            }

            // Keep all marker progress in this operation. A pending drain must
            // resume this loop without creating an async helper per fill run.
            while (fill > 0)
            {
                int take = (int)Math.Min(fill, IO.WriteRoom);
                await IO.FillBlock(255, take).ConfigureAwait(false);
                fill -= take;
            }
            header[0] = (byte)code;
            for (int i = 0; i < headerSize; i++)
                await IO.Write(header, i, 1).ConfigureAwait(false);
            for (int offset = 0; offset < length;)
            {
                int take = Math.Min(length - offset, IO.WriteRoom);
                await IO.Write(payload, offset, take).ConfigureAwait(false);
                offset += take;
            }
            if (code == 0xd9) return;
        }
        Location = IO.Position;
        throw new Refusal(MalformedContainer);
    }

    private async Task WritePresentation()
    {
        Require(iccCount == iccTotal);
        Require(!adobe || adobeTransform != 1 || jpeg.Components == 3);
        Require(!(adobe && jfif && jpeg.Components == 3 && adobeTransform == 0), AmbiguousPresentation);
        if (iccTotal > 0) Presentation.Fields |= ImagePresentationFields.IccProfile;
        var tiff = Presentation.Encode();
        if (tiff != null)
        {
            var exif = new byte[10 + tiff.Length];
            exif[0] = 255;
            exif[1] = 0xe1;
            exif[2] = (byte)((exif.Length - 2) >> 8);
            exif[3] = (byte)(exif.Length - 2);
            System.Text.Encoding.ASCII.GetBytes(ExifId, 0, 6, exif, 4);
            Buffer.BlockCopy(tiff, 0, exif, 10, tiff.Length);
            await IO.Write(exif, 0, exif.Length).ConfigureAwait(false);
        }
    }

    private async Task<(byte[] Data, int Length)> MetadataSegment(int code, int length)
    {
        int probe = code is 0xe1 or 0xe2 ? Math.Min(length, XmpId.Length) : 0;
        var prefix = new byte[probe];
        await IO.Read(prefix, 0, probe).ConfigureAwait(false);
        if (code == 0xe1 && Prefix(prefix, XmpId)) Require(length <= options.MaxXmpCarrierBytes, MetadataLimitExceeded);
        if (code == 0xe2 && Prefix(prefix, IccId)) Require((long)iccBytes + length - 14 <= options.MaxIccProfileBytes, MetadataLimitExceeded);
        var data = new byte[length];
        Buffer.BlockCopy(prefix, 0, data, 0, probe);
        await IO.Read(data, probe, length - probe).ConfigureAwait(false);
        return (data, JpegMetadata(code, data));
    }

    private int JpegMetadata(int code, byte[] data)
    {
        switch (code)
        {
            case 0xfe: JpegComments++; return -1;
            case 0xe0 when Prefix(data, "JFIF\0"):
                // Location is the input offset of the marker's first FF, including any fill.
                Require(Location == JpegMagic.Length);
                Require(data.Length >= 14 && data[7] <= 2 && U16(data, 8) > 0 && U16(data, 10) > 0);
                Require(data[5] == 1 && data[6] <= 2, UnsupportedFeature);
                Require(data.Length == 14 + 3 * data[12] * data[13]);
                jfif = true;
                if (data.Length > 14) JfifThumbnails++;
                data[12] = data[13] = 0;
                return 14;
            case 0xe1 when Prefix(data, ExifId): Exif(data, 6); return -1;
            case 0xe1 when Prefix(data, XmpId): Xmp(data, XmpId.Length); return -1;
            case 0xe2 when Prefix(data, IccId):
                Require(data.Length > 14);
                int seq = data[12], total = data[13];
                Require(seq > 0 && seq <= total && !iccParts[seq] && (iccTotal == 0 || iccTotal == total));
                iccBytes += data.Length - 14;
                Require(iccBytes <= options.MaxIccProfileBytes, MetadataLimitExceeded);
                iccParts[seq] = true;
                iccTotal = total;
                iccCount++;
                return data.Length;
            case 0xee when Prefix(data, "Adobe"):
                Require(!adobe && data.Length == 12);
                Require(U16(data, 5) is 100 or 101 && U16(data, 7) is 0 or 0x8000 &&
                    U16(data, 9) == 0, UnsupportedFeature);
                adobe = true;
                adobeTransform = data[11];
                Require(adobeTransform <= 1, UnsupportedFeature);
                return data.Length;
            default: throw new Refusal(UnsupportedFeature);
        }
    }
}
