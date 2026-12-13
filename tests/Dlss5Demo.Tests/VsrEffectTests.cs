using Dlss5Demo.Core;

internal static class VsrEffectTests
{
    // Compare the same input at the same output resolution before any codec or NR processing.
    internal static unsafe void Run()
    {
        const int width = 512, height = 288;
        var root = Directory.CreateTempSubdirectory("vsr-effect-");
        var pixels = new byte[width * height * 4];
        for (int y = 0; y < height; y++)
        for (int x = 0; x < width; x++)
        {
            int i = (y * width + x) * 4;
            byte value = (byte)(((x / 5 ^ y / 7) & 1) * 128 + (x * 17 + y * 23) % 75);
            pixels[i] = value;
            pixels[i + 1] = (byte)(value + x % 43);
            pixels[i + 2] = (byte)(value + y % 37);
            pixels[i + 3] = 255;
        }
        byte[] Eval(int scale, int quality)
        {
            using var worker = RtxVideoWorker.Create(DemoPaths.VsrHostDllPath, DemoPaths.VsrRuntimeDllPath,
                Path.Combine(root.FullName, "vsr.log"), width, height, scale, quality, false, 1, "", default);
            pixels.CopyTo(new Span<byte>(worker.Source(0), pixels.Length));
            worker.ProcessFrame(0, true);
            return new ReadOnlySpan<byte>(worker.Output(0), pixels.Length * scale * scale).ToArray();
        }
        try
        {
            foreach (int scale in new[] { 2, 4 })
            {
                var low = Eval(scale, 1);
                var high = Eval(scale, 4);
                var repeat = Eval(scale, 4);
                int changed = 0, noise = 0;
                for (int i = 0; i < low.Length; i += 4)
                {
                    if (!low.AsSpan(i, 3).SequenceEqual(high.AsSpan(i, 3))) changed++;
                    if (!repeat.AsSpan(i, 3).SequenceEqual(high.AsSpan(i, 3))) noise++;
                }
                Console.WriteLine($"VSR {scale}x: Q1 vs Q4 changed {changed}/{high.Length / 4} RGB pixels, Q4 repeat changed {noise}");
                if (changed <= noise) throw new Exception("Cannot distinguish VSR quality from repeat variation.");
            }
        }
        finally { root.Delete(true); }
    }
}
