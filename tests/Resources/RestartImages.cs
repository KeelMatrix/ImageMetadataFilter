internal enum FillPlacement { End, Distributed, Split }

internal static class RestartImages
{
    internal const int Block = 65536;

    // 800 x 720 grayscale, 100 x 90 MCUs. One DC symbol (eight zero bits,
    // category 8), value +255, then EOB (one zero bit) and seven pad bits.
    // The DC predictor resets at every restart. Each MCU contains a stuffed FF.
    internal static byte[] Gray(int size, FillPlacement placement, int intervals = 1)
    {
        const int blocks = 100 * 90;
        byte[] data = new byte[size];
        using var image = new MemoryStream(data);
        void Put(params byte[] bytes) => image.Write(bytes, 0, bytes.Length);
        Put(255, 216, 255, 219, 0, 67, 0);
        for (int i = 0; i < 64; i++) image.WriteByte(1);
        Put(255, 192, 0, 11, 8, 2, 208, 3, 32, 1, 1, 17, 0);
        Put(255, 196, 0, 20, 0, 0, 0, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 8);
        Put(255, 196, 0, 20, 16, 1);
        Put(new byte[16]);
        if (placement == FillPlacement.Split)
            while (image.Position < Block - 1) image.WriteByte(255);
        for (int i = 0; i < intervals; i++) Put(255, 221, 0, 4, 0, 1);
        Put(255, 218, 0, 8, 1, 1, 0, 0, 63, 0);
        int extra = size - (int)image.Position - 6 * blocks;
        byte[] entropy = [0, 255, 0, 127];
        for (int i = 0; i < blocks; i++)
        {
            Put(entropy);
            bool last = i == blocks - 1;
            int padding = last ? extra : 0;
            if (!last && placement == FillPlacement.Distributed) padding = extra / (blocks - 1 - i);
            if (!last && placement == FillPlacement.Split)
            {
                // Cycle through FF|RST, RST|entropy and FF|00 on successive drains.
                int boundary = (i + 2) * Block;
                int code = boundary - ((i % 3) switch { 0 => 0, 1 => 1, _ => 3 });
                int needed = code - (int)image.Position - 1;
                if (needed <= extra) padding = needed;
            }
            extra -= padding;
            for (int j = 0; j <= padding; j++) image.WriteByte(255);
            image.WriteByte(last ? (byte)217 : (byte)(208 + (i & 7)));
        }
        return data;
    }
}
