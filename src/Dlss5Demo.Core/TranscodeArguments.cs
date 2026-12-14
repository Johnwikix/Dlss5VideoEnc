using System.Globalization;

namespace Dlss5Demo.Core;

/// <summary>Shared options for CLI and the desktop --autorun entry point.</summary>
public sealed class TranscodeArguments
{
    private VideoTranscodeOptions _profile = new();
    private string? _encoder;
    private VideoContainer? _container;
    private bool _cpu;
    public bool TwoPass { get; set; }
    public NrBackend NrBackend { get; private set; }

    public bool TryApply(string key, string? value)
    {
        string Arg() => !string.IsNullOrWhiteSpace(value) && !value.StartsWith("--", StringComparison.Ordinal)
            ? value.ToLowerInvariant() : throw new ArgumentException($"{key} 缺少参数。");
        int Number(int min, int max) => int.TryParse(Arg(), out int n) && n >= min && n <= max ? n :
            throw new ArgumentException($"{key} 需要 {min} 到 {max} 的整数。");
        double Decimal(double min, double max) => double.TryParse(Arg(), NumberStyles.Float, CultureInfo.InvariantCulture,
            out double n) && n >= min && n <= max ? n : throw new ArgumentException($"{key} 需要 {min} 到 {max} 的数值。");
        T Choice<T>() where T : struct, Enum => Enum.GetNames<T>().Any(x => x.Equals(Arg(), StringComparison.OrdinalIgnoreCase))
            ? Enum.Parse<T>(Arg(), true) : throw new ArgumentException($"{key} 可选 {string.Join(", ", Enum.GetNames<T>())}。");

        switch (key)
        {
            case "--nr-backend": NrBackend = Choice<NrBackend>(); break;
            case "--cpu": _cpu = Number(0, 1) == 1; break;
            case "--encoder": _encoder = Arg(); break;
            case "--container": _container = Choice<VideoContainer>(); break;
            case "--profile": _profile = _profile with { Profile = Choice<CodecProfile>() }; break;
            case "--level":
                if (Arg() == "auto") _profile = _profile with { Level = 0 };
                else if (decimal.TryParse(Arg(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var level)
                    && level is >= 3 and <= 6.2m && level * 10 == decimal.Truncate(level * 10))
                    _profile = _profile with { Level = (int)(level * 10) };
                else throw new ArgumentException("--level 需要 auto 或 4.1 等编码级别。");
                break;
            case "--tier": _profile = _profile with { Tier = Choice<HevcTier>() }; break;
            case "--gop": _profile = _profile with { GopSize = Arg() == "auto" ? 0 : Number(1, 1000) }; break;
            case "--bframes": _profile = _profile with { BFrames = Arg() == "auto" ? -1 : Number(0, 4) }; break;
            case "--quality": _profile = _profile with { Quality = Number(0, 51) }; break;
            case "--preset":
                if (Arg() is not ("p1" or "p3" or "p5" or "p7")) throw new ArgumentException("--preset 可选 p1、p3、p5、p7。");
                _profile = _profile with { EncoderPreset = Arg() };
                break;
            case "--bitrate": _profile = _profile with { RateControl = RateControlMode.Bitrate, VideoBitrateKbps = Number(100, 1000000) }; break;
            case "--audio": _profile = _profile with { AudioCodec = Choice<AudioCodec>() }; break;
            case "--audio-track":
                _profile = _profile with { AudioTrack = Arg() switch { "all" => -1, "default" => 0, _ => Number(1, 65535) } };
                break;
            case "--audio-bitrate": _profile = _profile with { AudioBitrateKbps = Number(32, 512) }; break;
            case "--gain": _profile = _profile with { AudioGainDb = Decimal(-30, 30) }; break;
            case "--subtitles": _profile = _profile with { CopySubtitles = Number(0, 1) == 1 }; break;
            case "--fps": _profile = _profile with { FpsMode = FpsMode.Fixed, FpsValue = Decimal(1, 240) }; break;
            case "--fit":
                var dimensions = Arg().Split('x');
                if (dimensions.Length != 2 || !int.TryParse(dimensions[0], out int w) || !int.TryParse(dimensions[1], out int h)
                    || w is < 16 or > 16384 || h is < 16 or > 16384)
                    throw new ArgumentException("--fit 需要 宽x高（16 到 16384）。");
                _profile = _profile with { ScaleMode = ScaleMode.FitWithin, ScaleWidth = w, ScaleHeight = h };
                break;
            default: return false;
        }
        return true;
    }

    public (VideoTranscodeOptions Profile, bool Nr, VideoDecodeMode Decoder) Resolve(
        string? output, bool? nr, VideoDecodeMode decoder, string hdr, bool enhanced)
    {
        if (_cpu && (nr == true || decoder == VideoDecodeMode.Nvdec || enhanced || hdr == "force"))
            throw new ArgumentException("--cpu 1 与 RTX 增强、强制 NVDEC 或强制 HDR 不兼容。");
        bool experimental = NrBackend != NrBackend.Nvidia;
        if (experimental && (_cpu || nr == false || decoder == VideoDecodeMode.Nvdec || enhanced || hdr == "force" || TwoPass))
            throw new ArgumentException("实验性 NR 不能与 --cpu 1、--nr 0、NVDEC、超分、补帧、强制 HDR 或两遍编码同时使用。");
        // Explicit NR bypass must not load the optional host even to enumerate adapters.
        bool rtx = !experimental && !_cpu && nr != false && DetectRtx();
        bool preferNvenc = rtx || (!_cpu && nr == false && File.Exists(DemoPaths.HostDllPath));
        bool useNr = experimental || (nr ?? (rtx && File.Exists(DemoPaths.RuntimeDllPath)));
        var extension = Path.GetExtension(output)?.TrimStart('.');
        var inferred = Enum.TryParse<VideoContainer>(extension, true, out var container) && Enum.IsDefined(container)
            ? container : (VideoContainer?)null;
        if (_container != null && inferred != null && _container != inferred)
            throw new ArgumentException("--container 和输出扩展名不一致。");
        container = _container ?? inferred ?? (_encoder == "gif" ? VideoContainer.Gif : VideoContainer.Mp4);
        var encoder = _encoder ?? (container == VideoContainer.Gif ? "gif" : TwoPass && hdr != "force"
            ? "libx264" : preferNvenc && !TwoPass && VideoCapabilities.CanOpenNvenc() ? "hevc_nvenc" : "libx265");
        var profile = FindEncoder(encoder) with
        {
            Container = container, ForceHdr = hdr == "force", PreserveHdr = hdr != "sdr",
            TwoPassEnabled = TwoPass, RateControl = TwoPass ? RateControlMode.Bitrate : _profile.RateControl,
            VideoBitrateKbps = TwoPass && _profile.RateControl != RateControlMode.Bitrate ? 2500 : _profile.VideoBitrateKbps,
        };
        if ((container == VideoContainer.Gif) != (profile.VideoCodec == VideoCodec.Gif))
            throw new ArgumentException("GIF 容器和编码器需要同时使用。");
        if (profile.AudioGainDb != 0 && profile.AudioCodec is AudioCodec.Copy or AudioCodec.None)
            throw new ArgumentException("--gain 需要指定 --audio aac 等音频编码器。");
        if (_cpu && profile.HardwareBackend != HardwareBackend.Software)
            throw new ArgumentException("--cpu 1 需要软件编码器。");
        if (TwoPass && (profile.HardwareBackend != HardwareBackend.Software || profile.VideoCodec is not (VideoCodec.H264 or VideoCodec.H265)))
            throw new ArgumentException("两遍编码需要 libx264 或 libx265。");
        if (_cpu || (!preferNvenc && decoder == VideoDecodeMode.Auto)) decoder = VideoDecodeMode.Software;
        EncoderConstraints.Validate(profile);
        return (profile, useNr, decoder);
    }

    private VideoTranscodeOptions FindEncoder(string name)
    {
        foreach (var backend in Enum.GetValues<HardwareBackend>())
            foreach (var codec in Enum.GetValues<VideoCodec>())
            {
                var profile = _profile with { HardwareBackend = backend, VideoCodec = codec };
                if (VideoCodecNames.Encoder(profile) == name) return profile;
            }
        throw new ArgumentException($"不支持的视频编码器 {name}。");
    }

    private static bool DetectRtx()
    {
        try { return File.Exists(DemoPaths.HostDllPath) && DlssNrHost.EnumerateHardware(DemoPaths.HostDllPath).Any(VideoCapabilities.IsRtx); }
        catch (Exception ex) { PipelineLog.Info($"无法检测 RTX，使用软件默认值：{ex.Message}"); return false; }
    }
}
