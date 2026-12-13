using System.Buffers.Binary;
using System.Diagnostics;
using Dlss5Demo.Core;

internal static class DecoderFrameCountTests
{
    internal static async Task CancelOutputAsync()
    {
        var root = Directory.CreateTempSubdirectory("cancel-output-").FullName;
        try { await CheckCancelledClipsAsync(root); }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static async Task CheckCancelledClipsAsync(string root)
    {
        var input = Path.Combine(root, "source.mp4");
        Run("ffmpeg", ["-v", "error", "-f", "lavfi", "-i", "testsrc2=size=1280x720:rate=30",
            "-f", "lavfi", "-i", "sine=sample_rate=48000", "-t", "4", "-c:v", "libx264",
            "-preset", "ultrafast", "-c:a", "aac", input]);
        var profile = new VideoTranscodeOptions { VideoCodec = VideoCodec.H264, HardwareBackend = HardwareBackend.Software };
        var options = new TranscodeOptions { EnableNr = false, DecodeMode = VideoDecodeMode.Software,
            Video = profile, VideoEncoder = VideoCodecNames.Encoder(profile) };
        foreach (int delay in new[] { 9, 0, 17, 31 })
        {
            using var stop = new CancellationTokenSource();
            string output = Path.Combine(root, $"cancel-{delay}.mp4");
            var progress = new InlineProgress(p =>
            {
                if (p.FramesDone != 1) return;
                if (delay == 0) stop.Cancel();
                else stop.CancelAfter(delay);
            });
            try
            {
                var run = delay == 17 ? options with { Video = profile with { AudioCodec = AudioCodec.Aac } } : options;
                await DlssVideoPipeline.RunAsync(input, output, run, progress, stop.Token).WaitAsync(TimeSpan.FromSeconds(30));
                throw new Exception("Ignored cancellation");
            }
            catch (TranscodeCanceledException ex) when (stop.IsCancellationRequested)
            {
                Require(ex.OutputPath == output, "Wrong partial output path");
            }
            long frames = CountFrames(output);
            var video = MediaProbe.Probe(output);
            Require(frames is > 0 and < 120 && video.HasAudio && Math.Abs(video.DurationSeconds - frames / 30d) < .05,
                "Missing partial video, audio or incorrect duration.");
            Run("ffmpeg", ["-v", "error", "-xerror", "-i", output, "-f", "null", "-"]);
            Console.WriteLine($"PASS Cancel after {delay} ms, {frames} decodable frames with audio");
        }
        var restart = await DlssVideoPipeline.RunAsync(input, Path.Combine(root, "retry.mp4"), options with { MaxFrames = 12 });
        Require(CountFrames(restart.OutputPath) == 12, "Restart failed after cancellation.");
        // Two-pass cache preparation has reserved the output, but no final video frames exist yet.
        using var early = new CancellationTokenSource();
        string empty = Path.Combine(root, "empty.mp4");
        var twoPass = options with { Video = profile with { TwoPassEnabled = true, RateControl = RateControlMode.Bitrate } };
        try
        {
            await DlssVideoPipeline.RunAsync(input, empty, twoPass, new InlineProgress(_ => early.Cancel()), early.Token)
                .WaitAsync(TimeSpan.FromSeconds(30));
            throw new Exception("Two-pass cache ignored cancellation.");
        }
        catch (OperationCanceledException ex) when (early.IsCancellationRequested && ex is not TranscodeCanceledException) { }
        Require(!File.Exists(empty), "Early cancellation left a placeholder.");
        Console.WriteLine("PASS Restart and cancellation before encoding");
    }

    // An MP4 edit list can exclude a stored sample without changing nb_frames.
    // Exercise demux, decoder draining and the real transcode completion check.
    internal static async Task RunAsync(string? original = null)
    {
        string root = Path.Combine(Environment.CurrentDirectory, ".qa", "decoder-counts-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string seed = Path.Combine(root, "seed.mp4"), edited = Path.Combine(root, "editlist.mp4");
        Run("ffmpeg", ["-v", "error", "-y", "-f", "lavfi", "-i", "testsrc2=size=160x96:rate=60",
            "-frames:v", "24", "-c:v", "libx264", "-bf", "2", "-g", "60", "-movie_timescale", "60000", seed]);
        byte[] bytes = File.ReadAllBytes(seed);
        int elst = FindBox(bytes, "moov", "trak", "edts", "elst");
        Require(bytes[elst + 8] == 0 && BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(elst + 12)) == 1,
            "Fixture requires one version-0 edit-list entry.");
        uint duration = BinaryPrimitives.ReadUInt32BigEndian(bytes.AsSpan(elst + 16));
        BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(elst + 16), duration - 1000); // Exclude the last 1/60 s.
        File.WriteAllBytes(edited, bytes);
        Require(MediaProbe.Probe(edited).FrameCount == 24, "Stored sample count must remain 24.");
        Require(CountFrames(edited) == 23, "Edit list must present 23 frames through FFmpeg.");

        foreach (var mode in new[] { VideoDecodeMode.Software, VideoDecodeMode.Nvdec })
        {
            await Convert(edited, $"edited-{mode}", mode, 23);
            await Convert(seed, $"bframes-{mode}", mode, 24);
            await Convert(edited, $"limit-{mode}", mode, 5, limit: 5);
            await Convert(edited, $"long-limit-{mode}", mode, 23, limit: 100);
        }
        if (original != null)
        {
            long count = CountFrames(original);
            await Convert(original, "original-software", VideoDecodeMode.Software, count);
            await Convert(original, "original-nvdec", VideoDecodeMode.Nvdec, count);
        }
        byte[] broken = File.ReadAllBytes(seed);
        int mdat = FindBox(broken, "mdat");
        BinaryPrimitives.WriteUInt32BigEndian(broken.AsSpan(mdat + 8), int.MaxValue); // Invalid first H.264 NAL length.
        string corrupt = Path.Combine(root, "corrupt.mp4");
        File.WriteAllBytes(corrupt, broken);
        bool rejected = false;
        try { await Convert(corrupt, "corrupt-output", VideoDecodeMode.Software, 24); }
        catch (InvalidOperationException error) when (error.Message.Contains("解码")) { rejected = true; }
        Require(rejected, "Corrupt packets must still fail decoding, not be accepted as a count correction.");
        Console.WriteLine("PASS corrupt H.264 packets still fail decoding");
        Console.WriteLine("PASS MP4 edit-list counts, B-frame draining and explicit limits: " + root);

        async Task Convert(string input, string name, VideoDecodeMode mode, long expected, int? limit = null)
        {
            var profile = new VideoTranscodeOptions
            {
                VideoCodec = VideoCodec.H264, HardwareBackend = HardwareBackend.Software,
                AudioCodec = AudioCodec.None, EncoderPreset = "p1",
            };
            string output = Path.Combine(root, name + ".mp4");
            var progress = new CompletionProgress();
            var result = await DlssVideoPipeline.RunAsync(input, output, new TranscodeOptions
            {
                EnableNr = false, DecodeMode = mode, MaxFrames = limit,
                EnablePreviewFrames = false, Video = profile, VideoEncoder = VideoCodecNames.Encoder(profile),
            }, progress);
            Require(result.FramesProcessed == expected, $"{name}: expected {expected}, processed {result.FramesProcessed}.");
            Require(CountFrames(result.OutputPath) == expected, name + ": encoded frames differ from decoded frames.");
            Require(progress.Last?.FramesDone == expected && progress.Last.TotalFrames == expected,
                name + ": final progress must use the actual completed frame count.");
            Console.WriteLine($"PASS {name}: {expected} frames");
        }
    }

    private static int FindBox(byte[] data, params string[] path)
    {
        int start = 0, end = data.Length, found = -1;
        foreach (string name in path)
        {
            found = -1;
            for (int offset = start; offset + 8 <= end;)
            {
                int size = checked((int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset)));
                Require(size >= 8 && offset + size <= end, "Invalid fixture MP4 atom.");
                if (System.Text.Encoding.ASCII.GetString(data, offset + 4, 4) == name)
                { found = offset; start = offset + 8; end = offset + size; break; }
                offset += size;
            }
            Require(found >= 0, "Missing fixture MP4 atom: " + name);
        }
        return found;
    }

    internal static long CountFrames(string path) => long.Parse(Run("ffprobe",
        ["-v", "error", "-select_streams", "v:0", "-count_frames", "-show_entries", "stream=nb_read_frames", "-of", "csv=p=0", path]).Trim());

    private sealed class CompletionProgress : IProgress<TranscodeProgress>
    {
        internal TranscodeProgress? Last;
        public void Report(TranscodeProgress value) => Last = value;
    }

    internal static string Run(string executable, string[] arguments)
    {
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        string output = process.StandardOutput.ReadToEnd();
        Require(process.WaitForExit(60_000), executable + " timed out.");
        Require(process.ExitCode == 0, executable + ": " + error.GetAwaiter().GetResult());
        return output;
    }

    private static void Require(bool value, string message) { if (!value) throw new InvalidOperationException(message); }
}
