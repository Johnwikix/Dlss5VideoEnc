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
