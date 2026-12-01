using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using KeelMatrix.ImageMetadataFilter;

if (args.Length != 2) throw new ArgumentException("Supply corpus and empty output directories.");
Directory.CreateDirectory(args[1]);
foreach (string source in Directory.GetFiles(args[0]).OrderBy(p => p, StringComparer.Ordinal))
{
    string name = Path.GetFileName(source);
    using var bytes = File.OpenRead(source);
    using var staged = new MemoryStream();
    var result = await ImageMetadataFilter.FilterAsync(bytes, staged);
    Console.WriteLine($"{name}\t{result.Failure}\t{result.FailureOffset}\t{result.PreservedFields}");
    if (!result.Succeeded) continue;
    if (staged.Length > bytes.Length + 1024) throw new InvalidDataException(name);
    staged.Position = 0;
    bytes.Position = 0;
    if (!PixelHash(bytes).SequenceEqual(PixelHash(staged))) throw new InvalidDataException("GDI+ pixel difference in " + name);
    staged.Position = 0;
    using var output = new FileStream(Path.Combine(args[1],name),FileMode.CreateNew,FileAccess.Write);
    staged.CopyTo(output);
}

static byte[] PixelHash(Stream source)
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
        return hash.ComputeHash(rgba);
    }
    finally {image.UnlockBits(locked);}
}
