using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using KeelMatrix.ImageMetadataFilter;

if (args.Length != 1) throw new ArgumentException("Supply the prepared corpus directory.");
string work = args[0];
string output = Path.Combine(work, "output");
Directory.CreateDirectory(output);
if (Directory.EnumerateFileSystemEntries(output).Any()) throw new InvalidDataException("Output must be empty.");
var inventory = File.ReadAllLines(Path.Combine(work, "expectations.tsv"));
if (inventory.FirstOrDefault() != "image\tsha256\tfailure\treason\tmax_characters\tfacts")
    throw new InvalidDataException("Missing qualification evidence.");
var expected = inventory.Skip(1).Select(line => line.Split('\t')).ToDictionary(c => c[0], StringComparer.Ordinal);
var sources = Directory.GetFiles(Path.Combine(work, "input")).OrderBy(p => p, StringComparer.Ordinal).ToArray();
if (sources.Length == 0 || sources.Length != expected.Count) throw new InvalidDataException("Input count mismatch.");
foreach (string source in sources)
{
    var row = expected[Path.GetFileName(source)];
    if (row.Length != 6 || row.Any(string.IsNullOrWhiteSpace) ||
        !Enum.GetNames(typeof(ImageFilterFailure)).Contains(row[2]) ||
        !int.TryParse(row[4], out int characters) || characters is < 1 or > 262144)
        throw new InvalidDataException("Unclassified source: " + row[0]);
}

using var report = new StreamWriter(Path.Combine(work, "outcomes.tsv"));
report.WriteLine("image\tformat\tfailure\toffset\tconsumed\twritten\torientation\tflags\texif\txmp\tcomments\ttext\ttime\tthumbnails\tgdi_input\tgdi_output");
foreach (string source in sources)
{
    string name = Path.GetFileName(source);
    var entry = expected[name];
    using var bytes = File.OpenRead(source);
    using (var hash = SHA256.Create())
    {
        string digest = BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", "");
        if (!digest.Equals(entry[1], StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Input changed: " + name);
        bytes.Position = 0;
    }
    using var staged = new MemoryStream();
    var options = entry[4] == "262144" ? null : new ImageFilterOptions(maxXmpCharacters: int.Parse(entry[4]));
    var result = await ImageMetadataFilter.FilterAsync(bytes, staged, options);
    if (result.Failure.ToString() != entry[2])
        throw new InvalidDataException($"{name}: expected {entry[2]}, got {result.Failure} at {result.FailureOffset}");
    if (result.InputBytesConsumed != bytes.Position || result.OutputBytesWritten != staged.Length)
        throw new InvalidDataException("Stream counters differ in " + name);
    string before = "", after = "";
    if (result.Succeeded)
    {
        if (staged.Length > bytes.Length + 1024) throw new InvalidDataException(name);
        staged.Position = bytes.Position = 0;
        before = PixelHash(bytes);
        after = PixelHash(staged);
        if (before != after) throw new InvalidDataException("GDI+ pixel difference in " + name);
        staged.Position = 0;
        using var dest = new FileStream(Path.Combine(output, name), FileMode.CreateNew, FileAccess.Write);
        staged.CopyTo(dest);
    }
    var removed = result.RemovedMetadata;
    report.WriteLine(string.Join("\t", name, result.Format, result.Failure, result.FailureOffset,
        result.InputBytesConsumed, result.OutputBytesWritten, result.Orientation, (int)result.PreservedFields,
        removed.ExifContainers, removed.XmpPackets, removed.JpegComments, removed.PngTextChunks,
        removed.PngTimeChunks, removed.JfifThumbnails, before, after));
}
Console.WriteLine($"Recorded {sources.Length} corpus outcomes with GDI+ comparisons on success.");

static string PixelHash(Stream source)
{
    using var image = new Bitmap(source);
    var bounds = new Rectangle(0,0,image.Width,image.Height);
    var locked = image.LockBits(bounds,ImageLockMode.ReadOnly,PixelFormat.Format32bppArgb);
    try
    {
        var rgba = new byte[image.Width * image.Height * 4];
        for (int y = 0; y < image.Height; y++)
            Marshal.Copy(IntPtr.Add(locked.Scan0,y*locked.Stride),rgba,y*image.Width*4,image.Width*4);
        using var hash = SHA256.Create();
        return BitConverter.ToString(hash.ComputeHash(rgba)).Replace("-", "");
    }
    finally {image.UnlockBits(locked);}
}
