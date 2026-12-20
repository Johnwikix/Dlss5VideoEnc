namespace Dlss5Demo.Core;

public static partial class DlssVideoPipeline
{
    internal static TranscodeOptions NormalizeHdrOptions(TranscodeOptions options)
    {
        if (options.EnableInterpolation && options.InterpolationBackend == FrameInterpolationBackend.Rife
            && options.Video.ForceHdr)
        {
            PipelineLog.Info("RIFE 仅支持 SDR 输出：跳过强制 HDR 映射，使用 SDR 编码。");
            return options with { Video = options.Video with { ForceHdr = false } };
        }
        return options;
    }

    internal static bool NeedsDriverHdr(TranscodeOptions options, VideoInfo source)
        => !source.IsHdr && options.Video.PreserveHdr && options.Video.ForceHdr
           && !(options.EnableInterpolation && options.InterpolationBackend == FrameInterpolationBackend.Rife);

    private static void ValidateDriverHdrOutput(TranscodeOptions options, VideoInfo source)
    {
        if (!NeedsDriverHdr(options, source)) return;
        var encoder = string.IsNullOrWhiteSpace(options.VideoEncoder) ? VideoCodecNames.Encoder(options.Video) : options.VideoEncoder;
        if (options.Video.Container == VideoContainer.Gif || options.Video.VideoCodec == VideoCodec.H264
            || encoder is not ("hevc_nvenc" or "av1_nvenc" or "libx265" or "libsvtav1"
                or "hevc_qsv" or "av1_qsv" or "hevc_amf" or "av1_amf" or "libvpx-vp9"))
            throw new NotSupportedException("驱动 RTX Video HDR 需要 HEVC、AV1 或 VP9 10-bit 编码，不能输出 H.264/GIF。");
    }

    private static string NormalizeColorTag(string value, string fallback)
        => string.IsNullOrWhiteSpace(value)
           || value.Equals("unknown", StringComparison.OrdinalIgnoreCase)
           || value.Equals("unspecified", StringComparison.OrdinalIgnoreCase)
            ? fallback : value;

    /// <summary>
    /// HDR (PQ/HLG) 源到 SDR BT.709 8-bit 的色调映射滤镜链。
    /// 显式给出输入色彩属性，不依赖 buffer 源或帧标签，避免 zscale 因未知色彩空间拒绝转换。
    /// 使用 BT.2408 漫反射白基准（npl=203）、mobius:desat=0:param=0.6（禁用 FFmpeg tonemap
    /// 过激的高光去饱和并推后滚降拐点让高光更利落）与 sRGB 编码曲线（iec61966-2-1，比 BT.709
    /// 相机 OETF 暗部更扎实），输出标记回 BT.709 以兼容 SDR 播放器。
    /// </summary>
    internal static string HdrToSdrFilter(VideoInfo video, bool rgba = false)
    {
        var transfer = NormalizeColorTag(video.ColorTransfer, "smpte2084");
        var primaries = NormalizeColorTag(video.ColorPrimaries, "bt2020");
        var matrix = NormalizeColorTag(video.ColorSpace, "bt2020nc");
        var range = video.ColorRange is "pc" or "jpeg" or "full" ? "full" : "limited";
        var output = rgba
            ? "zscale=matrix=gbr:transfer=iec61966-2-1:primaries=bt709:range=full,setparams=color_trc=bt709,format=rgba"
            : "zscale=matrix=bt709:transfer=iec61966-2-1:primaries=bt709:range=tv,setparams=color_trc=bt709,format=yuv420p";
        return $"zscale=matrixin={matrix}:transferin={transfer}:primariesin={primaries}:rangein={range}" +
               $":matrix={matrix}:transfer=linear:primaries={primaries}:range=full:npl=203," +
               "format=gbrpf32le," +
               "zscale=matrix=bt709:transfer=linear:primaries=bt709:range=full," +
               "tonemap=mobius:desat=0:param=0.6," +
               output;
    }

    private static VideoInfo DriverHdrOutputVideo(VideoInfo source) => source with
    {
        PixelFormat = "x2bgr10le", ColorPrimaries = "bt2020", ColorTransfer = "smpte2084",
        ColorSpace = "bt2020nc", ColorRange = "tv",
    };
}
