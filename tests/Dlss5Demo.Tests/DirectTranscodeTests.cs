using Dlss5Demo.App;
using Dlss5Demo.Core;
using System.Text.Json;
using static DecoderFrameCountTests;

internal static class DirectTranscodeTests
{
    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    internal static void Options()
    {
        var args = new TranscodeArguments();
        args.TryApply("--cpu", "1");
        args.TryApply("--encoder", "libx264");
        args.TryApply("--quality", "0");
        args.TryApply("--audio-track", "all");
        args.TryApply("--fit", "1280x720");
        var (video, nr, mode) = args.Resolve("result.mkv", null, VideoDecodeMode.Auto, "auto", false);
        Require(!nr && mode == VideoDecodeMode.Software && video is
            { Container: VideoContainer.Mkv, VideoCodec: VideoCodec.H264, HardwareBackend: HardwareBackend.Software,
              AudioTrack: -1, Quality: 0, ScaleWidth: 1280, ScaleHeight: 720 }, "Incorrect CPU profile.");
        foreach (var (key, value) in new[] { ("--audio-track","0"), ("--gain","NaN"), ("--fit","1x2"), ("--audio","17") })
        {
            try { args.TryApply(key, value); throw new Exception("Accepted invalid " + key); }
            catch (ArgumentException) { }
        }
        var context = AppSettingsContext.Default.AppSettings;
        var settings = JsonSerializer.Deserialize("""{"AudioIndex":2,"CodecIndex":1}""", context)!;
        Require(settings is { AudioIndex: 2, AudioTrack: 0, CopySubtitles: false }, "Old audio settings changed.");
        settings.AudioTrack = -1;
        settings.CopySubtitles = true;
        Require(JsonSerializer.Deserialize(JsonSerializer.Serialize(settings, context), context)
            is { AudioIndex: 2, AudioTrack: -1, CopySubtitles: true }, "Audio settings were not persisted.");
    }

    internal static async Task RunAsync()
    {
        string root = Directory.CreateTempSubdirectory("direct-").FullName;
        try
        {
            string At(string file) => Path.Combine(root, file);
            string input = At("VFR 多音轨.mkv");
            File.WriteAllText(At("test.srt"), "1\n00:00:00,150 --> 00:00:01,000\nTest\n");
            Run("ffmpeg", ["-v", "error", "-f", "lavfi", "-i", "testsrc2=size=320x180:rate=30:duration=3",
                "-f", "lavfi", "-i", "sine=sample_rate=44100:duration=3", "-itsoffset", "0.25",
                "-f", "lavfi", "-i", "sine=frequency=777:sample_rate=48000:duration=2.6", "-i", At("test.srt"),
                "-map", "0:v", "-map", "1:a", "-map", "2:a", "-map", "3:s",
                "-metadata:s:a:0", "language=eng", "-metadata:s:a:1", "language=jpn",
                "-vf", "select='lt(n,30)+gte(n,30)*not(mod(n,2))',setsar=4/3", "-fps_mode", "vfr",
                "-c:v", "libx264", "-c:a", "pcm_s16le", "-c:s", "srt", input]);
            var profile = new VideoTranscodeOptions
            {
                Container = VideoContainer.Mkv, HardwareBackend = HardwareBackend.Software, VideoCodec = VideoCodec.H264,
                AudioTrack = -1, AudioCodec = AudioCodec.Aac, CopySubtitles = true, EncoderPreset = "p1",
            };
            var options = new TranscodeOptions { EnableNr = false, DecodeMode = VideoDecodeMode.Software,
                VideoEncoder = "libx264", Video = profile };
            var result = await DlssVideoPipeline.RunAsync(input, At("all.mkv"), options);
            string Probe(string path, string stream, string fields) => Run("ffprobe", ["-v", "error", "-select_streams",
                stream, "-show_entries", fields, "-of", "csv=p=0", path]).Trim();
            string Times(string path) => Probe(path, "v:0", "frame=pts_time").Replace(",", "").Replace("\r", "").Replace("\n\n", "\n");
            Require(result.FramesProcessed == 60 && Times(input) == Times(result.OutputPath), "VFR timestamps changed.");
            Require(Probe(result.OutputPath, "v:0", "stream=sample_aspect_ratio") == "4:3", "SAR changed.");
            Require(MediaProbe.Probe(result.OutputPath) is { AudioTrackCount: 2, SubtitleCount: 1, AudioCodec: "aac" },
                "Lost tracks.");
            Require(Probe(result.OutputPath, "a:1", "stream=start_time:stream_tags=language") == "0.250000,jpn",
                "Language or audio delay changed.");
            Run("ffmpeg", ["-v", "error", "-xerror", "-i", result.OutputPath, "-map", "0:v", "-map", "0:a", "-f", "null", "-"]);
            var bad = At("bad.mkv");
            try
            {
                await DlssVideoPipeline.RunAsync(input, bad, options with { Video = profile with { AudioTrack = 3 } });
                throw new Exception("Missing audio track silently accepted.");
            }
            catch (InvalidDataException) { Require(!File.Exists(bad), "Failed transcode left an output."); }
            var retry = await DlssVideoPipeline.RunAsync(input, bad, options with
            {
                MaxFrames = 30,
                Video = profile with { AudioTrack = 2, AudioCodec = AudioCodec.Opus, CopySubtitles = false,
                    FpsMode = FpsMode.Fixed, FpsValue = 24, TwoPassEnabled = true, RateControl = RateControlMode.Bitrate,
                    VideoBitrateKbps = 800, ScaleMode = ScaleMode.FitWithin, ScaleWidth = 256, ScaleHeight = 144 },
            });
            Require(retry.FramesProcessed == 30 && CountFrames(bad) == 24 &&
                MediaProbe.Probe(bad) is { AudioTrackCount: 1, SubtitleCount: 0, AudioCodec: "opus", Width: 256, Height: 144 },
                "Retry, source limit, resampling, scaling or fixed frame rate failed.");
            var stereo = At("stereo.mp4");
            Run("ffmpeg", ["-v", "error", "-i", input, "-map", "0:v", "-map", "0:a:0", "-c:v", "copy",
                "-ac", "2", "-c:a", "aac", stereo]);
            var opus = await DlssVideoPipeline.RunAsync(stereo, At("stereo.mkv"), options with
            {
                Video = profile with { AudioCodec = AudioCodec.Opus, AudioGainDb = -3 }
            });
            Require(Probe(opus.OutputPath, "a:0", "stream=sample_rate,channels") == "48000,2",
                "AAC stereo to 48 kHz Opus conversion failed.");
            Console.WriteLine("PASS Native CPU VFR, SAR, multilingual tracks, subtitle, failure cleanup, two-pass CFR and retry");
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
