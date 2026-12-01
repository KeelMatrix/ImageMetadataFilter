using static KeelMatrix.ImageMetadataFilter.Operation;
using static KeelMatrix.ImageMetadataFilter.ImageFilterFailure;

namespace KeelMatrix.ImageMetadataFilter;

internal sealed class Presentation
{
    private const int OrientationTag = 0x112, ExifLink = 0x8769, InteropLink = 0xa005;
    private readonly SortedDictionary<int, Field>[] directories = [new(), new(), new()];
    private bool little = true;
    internal byte? Orientation { get; private set; }
    internal ImagePresentationFields Fields { get; set; }

    // Bytes are in the retained TIFF byte order. Only checked, fixed-width selected values enter these maps.
    private sealed class Field(int type, int count, byte[] value)
    {
        internal readonly int Type = type, Count = count;
        internal readonly byte[] Value = value;
    }

    internal void SetOrientation(int value)
    {
        Require(value is >= 1 and <= 8);
        Require(Orientation == null || Orientation == value, AmbiguousPresentation);
        Orientation = (byte)value;
        Fields |= ImagePresentationFields.Orientation;
    }

    private uint Number(byte[] bytes, int offset, int width)
    {
        uint value = 0;
        for (int i = 0; i < width; i++)
            value = value << 8 | bytes[offset + (little ? width - 1 - i : i)];
        return value;
    }

    private void Put(byte[] bytes, int offset, int width, uint value)
    {
        for (int i = 0; i < width; i++)
        {
            bytes[offset + (little ? i : width - i - 1)] = (byte)value;
            value >>= 8;
        }
    }

    internal void ReadExif(byte[] data, int start, int maxEntries, CancellationToken token)
    {
        Require(data.Length - start >= 8);
        little = data[start] == 'I';
        Require((little || data[start] == 'M') && data[start] == data[start + 1]);
        Require(Number(data, start + 2, 2) == 42, Number(data, start + 2, 2) == 43 ? UnsupportedFeature : MalformedContainer);
        int Offset(uint relative, int length)
        {
            Require(relative >= 8 && (long)relative + length <= data.Length - start);
            return start + (int)relative;
        }

        var visited = new HashSet<int>();
        uint next = Number(data, start + 4, 4);
        for (int directory = 0; directory < 3; directory++)
        {
            int at = Offset(next, 2);
            Require(visited.Add(at));
            int count = (int)Number(data, at, 2);
            Require(count <= maxEntries, ContainerLimitExceeded);
            maxEntries -= count;
            Offset(next, 2 + 12 * count + 4);
            uint? link = null;
            for (int i = 0; i < count; i++)
            {
                token.ThrowIfCancellationRequested();
                int entry = at + 2 + 12 * i;
                int tag = (int)Number(data, entry, 2);
                int type = (int)Number(data, entry + 2, 2);
                uint items = Number(data, entry + 4, 4);
                int value = entry + 8;
                if ((directory == 0 && tag == ExifLink) || (directory == 1 && tag == InteropLink))
                {
                    Require(link == null && type == 4 && items == 1);
                    link = Number(data, value, 4);
                    continue;
                }
                if (directory == 0 && tag is 0x12d or 0x13e or 0x13f or 0x211 or 0x214)
                    throw new Refusal(UnsupportedFeature);
                var bit = (directory, tag) switch
                {
                    (0, OrientationTag) => ImagePresentationFields.Orientation,
                    (0, 0x11a) => ImagePresentationFields.ExifXResolution,
                    (0, 0x11b) => ImagePresentationFields.ExifYResolution,
                    (0, 0x128) => ImagePresentationFields.ExifResolutionUnit,
                    (0, 0x213) => ImagePresentationFields.ExifYCbCrPositioning,
                    (1, 0xa001) => ImagePresentationFields.ExifColorSpace,
                    (1, 0xa500) => ImagePresentationFields.ExifGamma,
                    (2, 1) => ImagePresentationFields.ExifInteropIndex,
                    _ => ImagePresentationFields.None
                };
                if (bit == 0) continue;
                Require(!directories[directory].ContainsKey(tag));
                int size;
                if (tag is 0x11a or 0x11b or 0xa500)
                {
                    Require(type == 5 && items == 1);
                    size = 8;
                    value = Offset(Number(data, value, 4), size);
                    Require(Number(data, value, 4) > 0 && Number(data, value + 4, 4) > 0);
                }
                else if (tag == 1)
                {
                    Require(type == 2 && items == 4);
                    size = 4;
                    Require(data[value] == 'R' && data[value + 3] == 0 &&
                        ((data[value + 1] == '9' && data[value + 2] == '8') ||
                         (data[value + 1] == '0' && data[value + 2] == '3')), UnsupportedFeature);
                }
                else
                {
                    Require(type == 3 && items == 1);
                    size = 2;
                    int number = (int)Number(data, value, size);
                    switch (tag)
                    {
                        case OrientationTag: SetOrientation(number); break;
                        case 0x128: Require(number is >= 1 and <= 3); break;
                        case 0x213: Require(number is 1 or 2); break;
                        case 0xa001: Require(number is 1 or 2 or 65535, UnsupportedFeature); break;
                    }
                }
                var bytes = new byte[size];
                Buffer.BlockCopy(data, value, bytes, 0, size);
                directories[directory].Add(tag, new(type, (int)items, bytes));
                Fields |= bit;
            }
            if (!link.HasValue) break;
            next = link.Value;
        }
        if (directories[1].TryGetValue(0xa001, out var color) && directories[2].TryGetValue(1, out var index))
        {
            var space = Number(color.Value, 0, 2);
            Require(!(space == 1 && index.Value[1] == '0' || space == 2 && index.Value[1] == '9'), AmbiguousPresentation);
        }
    }

    internal byte[]? Encode()
    {
        if ((Fields & ~ImagePresentationFields.IccProfile) == 0) return null;
        if (Orientation.HasValue)
        {
            var bytes = new byte[2];
            Put(bytes, 0, 2, Orientation.Value);
            directories[0][OrientationTag] = new(3, 1, bytes);
        }
        if (directories[2].Count > 0)
        {
            directories[1][InteropLink] = new(4, 1, new byte[4]);
            directories[2][2] = new(7, 4, [(byte)'0', (byte)'1', (byte)'0', (byte)'0']);
        }
        if (directories[1].Count > 0)
        {
            directories[0][ExifLink] = new(4, 1, new byte[4]);
            directories[1][0x9000] = new(7, 4, [(byte)'0', (byte)'2', (byte)'3', (byte)'2']);
        }

        int[] offsets = new int[3];
        int end = 8;
        for (int d = 0; d < 3 && directories[d].Count > 0; d++)
        {
            offsets[d] = end;
            end += 6 + 12 * directories[d].Count;
        }
        int valueStart = end;
        foreach (var directory in directories)
            foreach (var field in directory.Values) if (field.Value.Length > 4) end += field.Value.Length;
        var result = new byte[end];
        result[0] = result[1] = (byte)(little ? 'I' : 'M');
        Put(result, 2, 2, 42);
        Put(result, 4, 4, 8);
        for (int d = 0; d < 3 && offsets[d] > 0; d++)
        {
            int entry = offsets[d];
            Put(result, entry, 2, (uint)directories[d].Count);
            entry += 2;
            foreach (var pair in directories[d])
            {
                var f = pair.Value;
                Put(result, entry, 2, (uint)pair.Key);
                Put(result, entry + 2, 2, (uint)f.Type);
                Put(result, entry + 4, 4, (uint)f.Count);
                if (pair.Key is ExifLink or InteropLink) Put(result, entry + 8, 4, (uint)offsets[d + 1]);
                else if (f.Value.Length <= 4) Buffer.BlockCopy(f.Value, 0, result, entry + 8, f.Value.Length);
                else
                {
                    Put(result, entry + 8, 4, (uint)valueStart);
                    Buffer.BlockCopy(f.Value, 0, result, valueStart, f.Value.Length);
                    valueStart += f.Value.Length;
                }
                entry += 12;
            }
        }
        return result;
    }
}
