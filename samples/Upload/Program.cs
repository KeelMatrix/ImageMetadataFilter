using KeelMatrix.ImageMetadataFilter;

// Stage a small upload privately. Callers handling large inputs can stage to private storage.
static async Task<bool> Accept(Stream incoming, Stream published)
{
    using var staged = new MemoryStream();
    var result = await ImageMetadataFilter.FilterAsync(incoming, staged);
    if (!result.Succeeded) return false;
    staged.Position = 0;
    await staged.CopyToAsync(published);
    return true;
}

if (args.Length != 2) throw new ArgumentException("Supply a supported JPEG and PNG sample path.");
foreach (var path in args)
{
    using var source = File.OpenRead(path);
    using var accepted = new MemoryStream();
    if (!await Accept(source, accepted) || source.Position != source.Length) throw new InvalidDataException();
    accepted.Position = 0;
    using var second = new MemoryStream();
    if (!ImageMetadataFilter.Filter(accepted, second).Succeeded) throw new InvalidDataException();
}
using var untouched = new MemoryStream();
using var truncated = new MemoryStream(new byte[] { 137, 80 });
if (await Accept(truncated, untouched) || untouched.Length != 0) throw new InvalidDataException();
Console.WriteLine("Filtered JPEG and PNG. A refused upload published zero bytes.");
