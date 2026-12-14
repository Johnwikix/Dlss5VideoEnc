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
        args.TryApply("--profile", "main");
        args.TryApply("--level", "4.1");
        args.TryApply("--gop", "48");
        args.TryApply("--bframes", "2");
        args.TryApply("--audio-track", "all");
        args.TryApply("--fit", "1280x720");
        var (video, nr, mode) = args.Resolve("result.mkv", null, VideoDecodeMode.Auto, "auto", false);
        Require(!nr && mode == VideoDecodeMode.Software && video is
            { Container: VideoContainer.Mkv, VideoCodec: VideoCodec.H264, HardwareBackend: HardwareBackend.Software,
              Profile: CodecProfile.Main, Level: 41, GopSize: 48, BFrames: 2, AudioTrack: -1, Quality: 0, ScaleWidth: 1280, ScaleHeight: 720 }, "Incorrect CPU profile.");
        foreach (var (key, value) in new[] { ("--audio-track","0"), ("--gain","NaN"), ("--fit","1x2"), ("--audio","17"),
            ("--level","4.11"), ("--profile","77"), ("--gop","0"), ("--bframes","5") })
        {
            try { args.TryApply(key, value); throw new Exception("Accepted invalid " + key); }
            catch (ArgumentException) { }
        }
        foreach (var invalid in new[]
        {
            video with { Profile = CodecProfile.Main10 }, video with { Profile = CodecProfile.Baseline },
            video with { Tier = HevcTier.Main }, video with { VideoCodec = VideoCodec.H265, Level = 42 },
            video with { VideoCodec = VideoCodec.H265, Tier = HevcTier.High, Level = 31 },
        })
        {
            try { EncoderConstraints.Validate(invalid); throw new Exception("Accepted incompatible encoding settings."); }
            catch (ArgumentException) { }
        }
        var context = AppSettingsContext.Default.AppSettings;
        var settings = JsonSerializer.Deserialize("""{"AudioIndex":2,"CodecIndex":1,"FramesLimit":true}""", context)!;
        Require(!JsonSerializer.Serialize(settings, context).Contains("\"FramesLimit\""),
            "The removed workbench frame limit was persisted.");
        Require(settings is { AudioIndex: 2, AudioTrack: 0, CopySubtitles: false, Profile: CodecProfile.Auto, Level: 0, Tier: HevcTier.Auto, GopSize: 0, BFrames: -1 }, "Old audio settings changed.");
        settings.AudioTrack = -1;
        settings.CopySubtitles = true;
        settings.Profile = CodecProfile.Main10;
        settings.Level = 51;
        settings.Tier = HevcTier.High;
        settings.GopSize = 60;
        settings.BFrames = 0;
        Require(JsonSerializer.Deserialize(JsonSerializer.Serialize(settings, context), context)
            is { AudioIndex: 2, AudioTrack: -1, CopySubtitles: true, Profile: CodecProfile.Main10, Level: 51, Tier: HevcTier.High, GopSize: 60, BFrames: 0 }, "Audio settings were not persisted.");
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
            foreach (var (encoder, codec, requested, expected) in new[]
            {
                ("libx264", VideoCodec.H264, CodecProfile.Main, "Main,yuv420p,41"),
                ("libx265", VideoCodec.H265, CodecProfile.Main10, "Main 10,yuv420p10le,123"),
            })
            {
                var constrained = await DlssVideoPipeline.RunAsync(input, At(encoder + ".mkv"), options with
                {
                    VideoEncoder = encoder,
                    Video = profile with { VideoCodec = codec, Profile = requested, Level = 41,
                        Tier = codec == VideoCodec.H265 ? HevcTier.High : HevcTier.Auto, GopSize = 15, BFrames = 0 }
                });
                Require(Probe(constrained.OutputPath, "v:0", "stream=profile,pix_fmt,level") == expected,
                    encoder + " ignored profile, level or bit depth.");
                var stream = MediaProbe.Probe(constrained.OutputPath);
                Require(stream.Level == 41 && stream.ProfileName == expected.Split(',')[0] &&
                    (codec != VideoCodec.H265 || stream.Tier == HevcTier.High), "Incorrect output stream metadata.");
                var frames = Probe(constrained.OutputPath, "v:0", "frame=pict_type");
                Require(!frames.Contains('B') && frames.Count(c => c == 'I') >= 4, encoder + " ignored B-frame or GOP limits.");
            }
            var hdr = At("hdr.mp4");
            Run("ffmpeg", ["-v", "error", "-f", "lavfi", "-i", "testsrc2=s=320x180:r=24:d=0.5",
                "-pix_fmt", "yuv420p10le", "-c:v", "libx265", "-preset", "ultrafast", "-x265-params",
                "log-level=error:hdr10=1:repeat-headers=1:colorprim=bt2020:transfer=smpte2084:colormatrix=bt2020nc:" +
                "master-display=G(13250,34500)B(7500,3000)R(34000,16000)WP(15635,16450)L(8000000,5):max-cll=850,325", hdr]);
            var hdrOutput = await DlssVideoPipeline.RunAsync(hdr, At("hdr-output.mp4"), options with
            {
                VideoEncoder = "libx265",
                Video = profile with { Container = VideoContainer.Mp4, VideoCodec = VideoCodec.H265,
                    Profile = CodecProfile.Main10, Level = 41, PreserveHdr = true },
            });
            var metadata = Probe(hdrOutput.OutputPath, "v:0", "stream_side_data");
            Require(MediaProbe.Probe(hdrOutput.OutputPath) is { IsHdr: true, PixelFormat: "yuv420p10le",
                    ColorPrimaries: "bt2020", ColorTransfer: "smpte2084", ColorSpace: "bt2020nc" }
                && metadata.Contains("8000000/10000") && metadata.Contains("850,325"),
                "Lost HDR10 color tags, mastering display or light levels.");
            var fractional = await DlssVideoPipeline.RunAsync(input, At("fractional.mp4"), options with
            {
                Video = profile with { Container = VideoContainer.Mp4, ScaleMode = ScaleMode.Width, ScaleWidth = 256,
                    AudioCodec = AudioCodec.None, CopySubtitles = false, FpsMode = FpsMode.Fixed, FpsValue = 30000d / 1001 },
            });
            Require(Probe(fractional.OutputPath, "v:0", "stream=width,height,avg_frame_rate") == "256,144,30000/1001",
                "Custom width or fractional frame rate changed.");
            var bad = At("bad.mkv");
            try
            {
                await DlssVideoPipeline.RunAsync(input, bad, options with
                {
                    Video = profile with { Level = 30, ScaleMode = ScaleMode.Width, ScaleWidth = 1920 },
                });
                throw new Exception("Accepted an undersized Level for a resized output.");
            }
            catch (ArgumentException error) when (error.Message.Contains("Level"))
            {
                Require(!File.Exists(bad), "Level validation left an output.");
            }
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
            Console.WriteLine("PASS Native CPU profiles, levels, tiers, GOP, HDR10 metadata, fractional FPS, VFR, SAR, multilingual tracks, subtitle, failure cleanup, two-pass CFR and retry");
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
