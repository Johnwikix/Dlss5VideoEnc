using Dlss5Demo.App;
using Dlss5Demo.Core;
using System.Text.Json;
using static DecoderFrameCountTests;

internal static class ExperimentalNrTests
{
    private const string Behavior = "DLSS5_TEST_NR_BEHAVIOR";

    // Only the test apphost speaks this synthetic protocol. No external models or GPU required.
    internal static void Serve(string[] args)
    {
        string? mode = Environment.GetEnvironmentVariable(Behavior);
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        if (mode == "diagnostic")
        {
            output.WriteByte((byte)'?');
            output.Flush();
            Thread.Sleep(100);
            Console.Error.WriteLine("adapter startup failed");
            return;
        }
        var pixels = new byte[checked(int.Parse(args[2]) * int.Parse(args[3]) * 4)];
        output.WriteByte(mode == "bad" ? (byte)'?' : (byte)args[1][0]);
        int frames = 0;
        while (input.ReadByte() == 'F')
        {
            input.ReadExactly(pixels);
            if (mode == "stall") Thread.Sleep(30000);
            if (mode == "exit" && frames++ == 1) Environment.Exit(23);
            for (int i = 0; i < pixels.Length; i++) pixels[i] ^= 255;
            output.WriteByte((byte)'D');
            output.Write(pixels);
        }
        output.WriteByte(mode == "drain" ? (byte)'?' : (byte)'Q');
    }

    internal static void Settings()
    {
        var context = AppSettingsContext.Default.AppSettings;
        var settings = JsonSerializer.Deserialize("{}", context)!;
        if (settings.NrBackend != NrBackend.Nvidia) throw new Exception("Old NR settings changed");
        foreach (var backend in new[] { NrBackend.Intel, NrBackend.Amd })
        {
            settings.NrBackend = backend;
            if (JsonSerializer.Deserialize(JsonSerializer.Serialize(settings, context), context)!.NrBackend != backend)
                throw new Exception("Experimental NR selection lost");
            var args = new TranscodeArguments();
            args.TryApply("--nr-backend", backend.ToString().ToLowerInvariant());
            var (video, enabled, _) = args.Resolve("result.mp4", null, VideoDecodeMode.Auto, "auto", false);
            if (!enabled || video.HardwareBackend != HardwareBackend.Software) throw new Exception("Unexpected NR defaults");
            try { args.Resolve("result.mp4", false, VideoDecodeMode.Auto, "auto", false); throw new Exception("Accepted --nr 0"); }
            catch (ArgumentException) { }
        }
    }

    internal static void Resolution()
    {
        string root = Directory.CreateTempSubdirectory("experimental-nr-resolve-").FullName;
        try
        {
            static void Touch(string path)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, []);
            }
            static void SeedWorkers(string dir, NrBackend backend)
            {
                string[] files = backend == NrBackend.Amd
                    ? ["nr-worker.exe", "LmxxfNrRuntime.dll", "shaders/native_codec_encode.hlsl", "shaders/native_codec_decode.hlsl"]
                    : ["nr-worker.exe", "libxmx.dll", "gemm_coopmat.spv"];
                foreach (var file in files) Touch(Path.Combine(dir, file));
            }
            static void SeedAssets(string dir, NrBackend backend)
            {
                if (backend == NrBackend.Intel)
                    Touch(Path.Combine(dir, "mlxw/dlssnr-logical.safetensors"));
                else
                {
                    Touch(Path.Combine(dir, "native-game-tiled-assets/HIP/SHA256SUMS"));
                    Touch(Path.Combine(dir, "native-game-tiled-assets/noise.f32"));
                    Touch(Path.Combine(dir, "native-game-tiled-assets/block0-ffn.f16"));
                }
            }

            string baseDir = Path.Combine(root, "app");
            string runtimeDir = Path.Combine(baseDir, "runtime");
            string dataDir = Path.Combine(root, "data");
            string envDir = Path.Combine(root, "env");
            Directory.CreateDirectory(runtimeDir);
            Directory.CreateDirectory(dataDir);
            Directory.CreateDirectory(envDir);

            // 1. Bundled workers + models under runtimeDir\experimental-nr\{amd,intel}
            foreach (var backend in new[] { NrBackend.Amd, NrBackend.Intel })
            {
                string vendor = backend.ToString().ToLowerInvariant();
                string bundled = Path.Combine(runtimeDir, "experimental-nr", vendor);
                SeedWorkers(bundled, backend);
                SeedAssets(bundled, backend);
                string actualDir = ExperimentalNr.ResolveDirectory(backend, null, dataDir, baseDir, runtimeDir);
                string actualBin = ExperimentalNr.ResolveBinaryDirectory(backend, null, dataDir, baseDir, runtimeDir);
                if (!string.Equals(actualDir, Path.GetFullPath(bundled), StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(actualBin, Path.GetFullPath(bundled), StringComparison.OrdinalIgnoreCase))
                    throw new Exception($"Bundled {backend} resolution failed: dir={actualDir} bin={actualBin}");

                // 3. Complete external dataDir overrides bundled models while signed bundled workers still win.
                string extVendor = Path.Combine(dataDir, "experimental-nr", vendor);
                SeedAssets(extVendor, backend);
                string overDir = ExperimentalNr.ResolveDirectory(backend, null, dataDir, baseDir, runtimeDir);
                string overBin = ExperimentalNr.ResolveBinaryDirectory(backend, null, dataDir, baseDir, runtimeDir);
                if (!string.Equals(overDir, Path.GetFullPath(extVendor), StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(overBin, Path.GetFullPath(bundled), StringComparison.OrdinalIgnoreCase))
                    throw new Exception($"External override failed for {backend}: dir={overDir} bin={overBin}");

                // 4. Explicit envRoot pointing to an empty directory must NOT fall back to bundled models.
                string envResolved = ExperimentalNr.ResolveDirectory(backend, envDir, dataDir, baseDir, runtimeDir);
                string expectedEnv = Path.GetFullPath(Path.Combine(envDir, vendor));
                if (!string.Equals(envResolved, expectedEnv, StringComparison.OrdinalIgnoreCase))
                    throw new Exception($"Explicit env override fell back for {backend}: {envResolved}");
            }

            // 2. Dev repo lookup (allowRepoLookup=true) finds repo\runtime\experimental-nr when bin\runtime has none.
            string repoRoot = Path.Combine(root, "repo");
            string repoBin = Path.Combine(repoRoot, "src", "App", "bin", "x64", "Release");
            string repoBinRuntime = Path.Combine(repoBin, "runtime");
            Directory.CreateDirectory(repoBinRuntime);
            Touch(Path.Combine(repoRoot, "Dlss5VideoEnc.sln"));
            string repoIntel = Path.Combine(repoRoot, "runtime", "experimental-nr", "intel");
            SeedWorkers(repoIntel, NrBackend.Intel);
            SeedAssets(repoIntel, NrBackend.Intel);

            string devDir = ExperimentalNr.ResolveDirectory(NrBackend.Intel, null, Path.Combine(root, "empty-data"), repoBin, repoBinRuntime, allowRepoLookup: true);
            string devBin = ExperimentalNr.ResolveBinaryDirectory(NrBackend.Intel, null, Path.Combine(root, "empty-data"), repoBin, repoBinRuntime, allowRepoLookup: true);
            if (!string.Equals(devDir, Path.GetFullPath(repoIntel), StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(devBin, Path.GetFullPath(repoIntel), StringComparison.OrdinalIgnoreCase))
                throw new Exception($"Dev repo lookup failed: dir={devDir} bin={devBin}");

            string isolatedDir = ExperimentalNr.ResolveDirectory(NrBackend.Intel, null, Path.Combine(root, "empty-data"), repoBin, repoBinRuntime, allowRepoLookup: false);
            if (string.Equals(isolatedDir, Path.GetFullPath(repoIntel), StringComparison.OrdinalIgnoreCase))
                throw new Exception("Isolated lookup leaked to repo runtime");
        }
        finally { Directory.Delete(root, true); }
    }

    internal static async Task RunAsync()
    {
        string root = Directory.CreateTempSubdirectory("experimental-nr-").FullName;
        string At(string name) => Path.Combine(root, name);
        var old = Environment.GetEnvironmentVariable(Behavior);
        try
        {
            var options = new TranscodeOptions
            {
                NrBackend = NrBackend.Intel, VideoEncoder = "libx264", NrWorkerTimeoutMs = 5000,
                NrWorkerExecutablePath = Path.ChangeExtension(typeof(ExperimentalNrTests).Assembly.Location, ".exe"),
                Video = new() { HardwareBackend = HardwareBackend.Software, VideoCodec = VideoCodec.H264,
                    AudioCodec = AudioCodec.Aac, EncoderPreset = "p1" },
            };
            string input = At("source.mp4");
            Run("ffmpeg", ["-v", "error", "-f", "lavfi", "-i", "color=black:s=320x180:r=24:d=1,drawbox=color=white:t=fill:enable=gte(t\\,0.5)",
                "-f", "lavfi", "-i", "sine=d=1:r=48000", "-c:v", "libx264", "-c:a", "aac", input]);
            var pixels = Enumerable.Repeat((byte)73, 64 * 64 * 4).ToArray();
            StillImageCodec.Encode(At("source.png"), pixels, 64, 64, true, 19);
            foreach (var mode in new[] { "diagnostic", "bad", "exit", "drain", "stall", "cancel" })
            {
                Environment.SetEnvironmentVariable(Behavior, mode == "cancel" ? "stall" : mode);
                using var cancellation = new CancellationTokenSource();
                if (mode == "cancel") cancellation.CancelAfter(600);
                var output = At(mode + ".mp4");
                try
                {
                    await DlssVideoPipeline.RunAsync(input, output, options with
                        { NrWorkerTimeoutMs = mode == "stall" ? 1000 : 5000 }, cancellationToken: cancellation.Token);
                    throw new Exception("NR worker incorrectly succeeded: " + mode);
                }
                catch (OperationCanceledException) when (mode == "cancel") { }
                catch (TimeoutException) when (mode == "stall") { }
                catch (InvalidOperationException error) when (mode == "diagnostic" && error.Message.Contains("adapter startup failed")) { }
                catch (InvalidOperationException error) when (mode is "bad" or "exit" or "drain" && error.Message.Contains("NR")) { }
                if (File.Exists(output)) throw new Exception("Incomplete NR output remained: " + mode);
                Console.WriteLine("PASS isolated worker " + mode);
            }
            Environment.SetEnvironmentVariable(Behavior, null);
            foreach (var backend in new[] { NrBackend.Amd, NrBackend.Intel })
            {
                var request = options with { NrBackend = backend };
                var result = await DlssVideoPipeline.RunAsync(input, At(backend + ".mp4"), request);
                if (result.FramesProcessed != 24 || CountFrames(result.OutputPath) != 24 ||
                    MediaProbe.Probe(result.OutputPath).AudioTrackCount != 1) throw new Exception("Lost frames/audio");
                var brightness = Run("ffmpeg", ["-v", "error", "-i", result.OutputPath, "-an",
                    "-vf", "signalstats,metadata=mode=print:key=lavfi.signalstats.YAVG:file=-", "-f", "null", "-"])
                    .Split('\n').Where(line => line.StartsWith("lavfi.signalstats.YAVG="))
                    .Select(line => double.Parse(line.Split('=')[1], System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                if (brightness.Length != 24 || brightness.Take(12).Any(y => y < 220) || brightness.Skip(12).Any(y => y > 30))
                    throw new Exception("Worker output was bypassed or reordered");
                var limited = await DlssVideoPipeline.RunAsync(input, At(backend + "-limit.mp4"), request with { MaxFrames = 3 });
                if (CountFrames(limited.OutputPath) != 3) throw new Exception("Frame limit ignored");
                var image = await DlssVideoPipeline.RunAsync(At("source.png"), At(backend + ".png"), request);
                var rgba = StillImageCodec.Decode(image.OutputPath).Rgba;
                for (int i = 0; i < pixels.Length; i++)
                    if (rgba[i] != (i % 4 == 3 ? 73 : 182)) throw new Exception("Incorrect RGB or alpha");
                Console.WriteLine($"PASS {backend} test transport: retry, EOF, audio, frame limit, RGBA");
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable(Behavior, old);
            Directory.Delete(root, true);
        }
    }
}
