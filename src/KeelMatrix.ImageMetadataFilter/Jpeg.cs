using static KeelMatrix.ImageMetadataFilter.ImageFilterFailure;

namespace KeelMatrix.ImageMetadataFilter;

internal sealed partial class Operation
{
    private const string ExifId = "Exif\0\0", XmpId = "http://ns.adobe.com/xap/1.0/\0", IccId = "ICC_PROFILE\0";
    private readonly JpegHeaders jpeg = new();
    private readonly bool[] iccParts = new bool[256];
    private int iccTotal, iccCount, iccBytes, nextRestart;
    private bool jfif, adobe, scanned;
    private int adobeTransform;
    private long fill;
    private readonly byte[] markerHeader = new byte[3];

    // Consume ordinary entropy and complete stuffed pairs in bulk. Carry a split fill run as a count.
    private async Task<int> Entropy()
    {
        fill = 0;
        while (await IO.Available())
        {
            if (fill != 0)
            {
                // A prefix can span any number of reads. Hold it until its code
                // determines whether the marker belongs to this scan or the next segment.
                while (IO.Start < IO.End && IO.Buffer[IO.Start] == 255) { IO.Start++; fill++; }
                if (IO.Start == IO.End) continue;
                int code = IO.Buffer[IO.Start++];
                if (code == 0) Require(fill == 1);
                else if (code is >= 0xd0 and <= 0xd7) Restart(code);
                else return code;
                await WriteMarker(code, fill).ConfigureAwait(false);
                fill = 0;
                continue;
            }

            int end = Math.Min(IO.End, IO.Start + IO.WriteRoom);
            int p = IO.Start;
            while (p < end)
            {
                int ff = Array.IndexOf(IO.Buffer, (byte)255, p, end - p);
                if (ff < 0) { p = end; break; }
                if (ff + 1 < end)
                {
                    int code = IO.Buffer[ff + 1];
                    if (code == 0) { p = ff + 2; continue; }
                    if (code is >= 0xd0 and <= 0xd7)
                    {
                        Location = IO.Position + ff - IO.Start;
                        Restart(code);
                        p = ff + 2;
                        continue;
                    }
                }
                p = ff;
                break;
            }
            await IO.Write(IO.Buffer, IO.Start, p - IO.Start).ConfigureAwait(false);
            IO.Start = p;
            if (p < end)
            {
                Location = IO.Position;
                IO.Start++;
                fill = 1;
            }
        }
        Location = IO.Position;
        throw new Refusal(MalformedContainer);
    }

    private void Restart(int code)
    {
        CountContainer();
        Require(jpeg.RestartInterval > 0 && code == 0xd0 + nextRestart);
        nextRestart = (nextRestart + 1) & 7;
    }

    private async Task WriteMarker(int code, long prefix)
    {
        await IO.Fill(255, prefix).ConfigureAwait(false);
        markerHeader[0] = (byte)code;
        await IO.Write(markerHeader, 0, 1).ConfigureAwait(false);
    }

    private async Task Segment(int code, byte[] payload, int length, long prefix)
    {
        await IO.Fill(255, prefix).ConfigureAwait(false);
        markerHeader[0] = (byte)code;
        markerHeader[1] = (byte)((length + 2) >> 8);
        markerHeader[2] = (byte)(length + 2);
        await IO.Write(markerHeader, 0, 3).ConfigureAwait(false);
        await IO.Write(payload, 0, length).ConfigureAwait(false);
    }

    private async Task Jpeg()
    {
        CountContainer(); // SOI
        // One buffer for all codec payloads. Keep the actual length separate:
        // the unused tail may contain a previous definition.
        var codec = new byte[ushort.MaxValue - 2];
        int code = -1;
        while (true)
        {
            // Entropy returns the next marker with its prefix already consumed.
            // Await refills directly here so a split header needs no per-marker task.
            if (code < 0)
            {
                Location = IO.Position;
                fill = 0;
                while (await IO.Available())
                {
                    int p = IO.Start;
                    while (p < IO.End && IO.Buffer[p] == 255) p++;
                    fill += p - IO.Start;
                    IO.Start = p;
                    if (p < IO.End)
                    {
                        Require(fill > 0);
                        code = IO.Buffer[IO.Start++];
                        break;
                    }
                }
                if (code < 0)
                {
                    Location = IO.Position;
                    throw new Refusal(MalformedContainer);
                }
            }
            CountContainer();
            if (code == 0xd9)
            {
                Require(scanned && jpeg.Complete);
                await WriteMarker(code, fill).ConfigureAwait(false);
                return;
            }
            Require(code != 0 && code != 0xd8 && !(code is >= 0xd0 and <= 0xd7));
            bool metadata = code is >= 0xe0 and <= 0xef or 0xfe;
            Require(metadata || code is 0xdb or 0xc4 or 0xdd or 0xc0 or 0xc2 or 0xda, UnsupportedFeature);
            Require(!metadata || !scanned, UnsupportedFeature);
            Require(await IO.Available());
            int high = IO.Buffer[IO.Start++];
            Require(await IO.Available());
            int length = (high << 8 | IO.Buffer[IO.Start++]) - 2;
            Require(length >= 0);
            if (metadata) CountMetadata(length);
            await CheckInputRoom(length).ConfigureAwait(false);
            if (metadata)
            {
                await MetadataSegment(code, length).ConfigureAwait(false);
                code = -1;
                continue;
            }

            for (int offset = 0; offset < length;)
            {
                Require(await IO.Available());
                offset += IO.Take(codec, offset, length - offset);
            }
            if (code == 0xda)
            {
                jpeg.Scan(codec, length);
                if (!scanned) await WritePresentation().ConfigureAwait(false);
                scanned = true;
                nextRestart = 0;
            }
            else jpeg.Header(code, codec, length, jfif);

            // Stop at the output block boundary and await the caller's write
            // directly, even when a header straddles two blocks.
            while (fill > 0)
            {
                int take = (int)Math.Min(fill, IO.WriteRoom);
                await IO.FillBlock(255, take).ConfigureAwait(false);
                fill -= take;
            }
            markerHeader[0] = (byte)code;
            markerHeader[1] = (byte)high;
            markerHeader[2] = (byte)(length + 2);
            for (int i = 0; i < markerHeader.Length; i++)
                await IO.Write(markerHeader, i, 1).ConfigureAwait(false);
            for (int offset = 0; offset < length;)
            {
                int take = Math.Min(length - offset, IO.WriteRoom);
                await IO.Write(codec, offset, take).ConfigureAwait(false);
                offset += take;
            }
            code = code == 0xda ? await Entropy().ConfigureAwait(false) : -1;
        }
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
            var exif = new byte[6 + tiff.Length];
            System.Text.Encoding.ASCII.GetBytes(ExifId, 0, 6, exif, 0);
            Buffer.BlockCopy(tiff, 0, exif, 6, tiff.Length);
            await Segment(0xe1, exif, exif.Length, 1).ConfigureAwait(false);
        }
    }

    private async Task MetadataSegment(int code, int length)
    {
        int probe = code is 0xe1 or 0xe2 ? Math.Min(length, XmpId.Length) : 0;
        var prefix = new byte[probe];
        await IO.Read(prefix, 0, probe).ConfigureAwait(false);
        if (code == 0xe1 && Prefix(prefix, XmpId)) Require(length <= options.MaxXmpCarrierBytes, MetadataLimitExceeded);
        if (code == 0xe2 && Prefix(prefix, IccId)) Require((long)iccBytes + length - 14 <= options.MaxIccProfileBytes, MetadataLimitExceeded);
        var data = new byte[length];
        Buffer.BlockCopy(prefix, 0, data, 0, probe);
        await IO.Read(data, probe, length - probe).ConfigureAwait(false);
        int retained = JpegMetadata(code, data);
        if (retained >= 0) await Segment(code, data, retained, fill).ConfigureAwait(false);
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
