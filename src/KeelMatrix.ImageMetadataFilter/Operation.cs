using static KeelMatrix.ImageMetadataFilter.ImageFilterFailure;

namespace KeelMatrix.ImageMetadataFilter;

internal sealed class Refusal(ImageFilterFailure failure) : Exception
{
    internal ImageFilterFailure Failure { get; } = failure;
}

internal sealed partial class Operation(Stream input, Stream output, ImageFilterOptions options, bool asynchronous, CancellationToken token)
{
    internal readonly StreamCursor IO = new(input, output, options.MaxInputBytes, asynchronous, token);
    internal readonly Presentation Presentation = new();
    internal ImageFilterFormat Format;
    internal long Location;
    internal int ExifContainers, XmpPackets, JpegComments, PngTextChunks, PngTimeChunks, JfifThumbnails;
    private long metadataBytes;
    private int containerCount, xmlNodes;
    private static readonly byte[] PngMagic = [137, 80, 78, 71, 13, 10, 26, 10];
    private static readonly byte[] JpegMagic = [255, 216];

    internal async Task<ImageFilterResult> Run()
    {
        try
        {
            if (!await IO.Available()) throw new Refusal(UnsupportedFormat);
            int first = IO.Buffer[IO.Start++];
            byte[] magic;
            if (first == PngMagic[0]) { Format = ImageFilterFormat.Png; magic = PngMagic; }
            else if (first == 255) { Format = ImageFilterFormat.Jpeg; magic = JpegMagic; }
            else throw new Refusal(UnsupportedFormat);
            for (int i = 1; i < magic.Length; i++)
            {
                Location = i;
                if (await IO.Next().ConfigureAwait(false) != magic[i])
                {
                    Format = ImageFilterFormat.Unknown;
                    throw new Refusal(UnsupportedFormat);
                }
            }
            await IO.Write(magic, 0, magic.Length).ConfigureAwait(false);
            if (Format == ImageFilterFormat.Jpeg) await Jpeg().ConfigureAwait(false);
            else await Png().ConfigureAwait(false);
            Location = IO.Position;
            Require(!await IO.Available());
            await IO.Drain().ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return new(this, None);
        }
        catch (Refusal refusal)
        {
            if (refusal.Failure == InputLimitExceeded) Location = options.MaxInputBytes;
            return new(this, refusal.Failure);
        }
    }

    internal static void Require(bool condition, ImageFilterFailure failure = MalformedContainer)
    {
        if (!condition) throw new Refusal(failure);
    }

    private void CountContainer() => Require(++containerCount <= options.MaxContainerCount, ContainerLimitExceeded);

    // If the payload cannot possibly fit, distinguish actual overflow from early EOF using only
    // the fixed read buffer. A small input budget must also bound speculative payload allocation.
    private async Task CheckInputRoom(int length)
    {
        if (length <= options.MaxInputBytes - IO.Position) return;
        while (await IO.Available()) IO.Start = IO.End;
        throw new Refusal(MalformedContainer);
    }

    private void CountMetadata(int length)
    {
        metadataBytes += length;
        Require(length <= options.MaxMetadataCarrierBytes && metadataBytes <= options.MaxTotalMetadataBytes, MetadataLimitExceeded);
    }

    private void Exif(byte[] data, int start)
    {
        Require(ExifContainers == 0, UnsupportedFeature);
        Presentation.ReadExif(data, start, options.MaxExifDirectoryEntries, token);
        ExifContainers++;
    }

    private void Xmp(byte[] data, int start)
    {
        XmpReader.Read(data, start, Presentation, options, ref xmlNodes, token);
        XmpPackets++;
    }

    private static int U16(byte[] data, int p) => data[p] << 8 | data[p + 1];
    private static uint U32(byte[] data, int p) => (uint)U16(data, p) << 16 | (uint)U16(data, p + 2);
    private static bool Prefix(byte[] data, string ascii)
    {
        if (ascii.Length > data.Length) return false;
        for (int i = 0; i < ascii.Length; i++) if (data[i] != ascii[i]) return false;
        return true;
    }
}
