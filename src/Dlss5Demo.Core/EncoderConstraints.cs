using System.Globalization;

namespace Dlss5Demo.Core;

public enum CodecProfile { Auto, Baseline, Main, High, Main10 }
public enum HevcTier { Auto, Main, High }

/// <summary>Restrictions shared by the workbench, command line and native encoder.</summary>
public static class EncoderConstraints
{
    // AVC limits use 16x16 macroblocks, HEVC limits use luma samples.
    private readonly record struct LevelLimit(int Value, int Picture, long PerSecond);
    private static readonly LevelLimit[] Avc =
    [
        new(30, 1620, 40500), new(31, 3600, 108000), new(32, 5120, 216000),
        new(40, 8192, 245760), new(41, 8192, 245760), new(42, 8704, 522240),
        new(50, 22080, 589824), new(51, 36864, 983040), new(52, 36864, 2073600),
        new(60, 139264, 4177920), new(61, 139264, 8355840), new(62, 139264, 16711680),
    ];
    private static readonly LevelLimit[] Hevc =
    [
        new(30, 552960, 16588800), new(31, 983040, 33177600),
        new(40, 2228224, 66846720), new(41, 2228224, 133693440),
        new(50, 8912896, 267386880), new(51, 8912896, 534773760), new(52, 8912896, 1069547520),
        new(60, 35651584, 1069547520), new(61, 35651584, 2139095040), new(62, 35651584, 4278190080),
    ];

    private static LevelLimit[] Limits(VideoCodec codec) => codec switch
    {
        VideoCodec.H264 => Avc, VideoCodec.H265 => Hevc, _ => [],
    };

    public static IEnumerable<int> Levels(VideoCodec codec) => Limits(codec).Select(x => x.Value);
    public static string LevelName(int level) => (level / 10m).ToString("0.0", CultureInfo.InvariantCulture);

    public static bool Supports(VideoCodec codec, CodecProfile profile) => profile == CodecProfile.Auto || codec switch
    {
        VideoCodec.H264 => profile is CodecProfile.Baseline or CodecProfile.Main or CodecProfile.High,
        VideoCodec.H265 => profile is CodecProfile.Main or CodecProfile.Main10,
        _ => false,
    };

    public static void Validate(VideoTranscodeOptions o)
    {
        if (!Supports(o.VideoCodec, o.Profile))
            throw new ArgumentException($"{o.VideoCodec} 不支持 Profile {o.Profile}。");
        if (o.Level != 0 && !Levels(o.VideoCodec).Contains(o.Level))
            throw new ArgumentException($"{o.VideoCodec} 不支持 Level {LevelName(o.Level)}。");
        if (!Enum.IsDefined(o.Tier) || o.Tier != HevcTier.Auto && o.VideoCodec != VideoCodec.H265)
            throw new ArgumentException("Tier 仅适用于 HEVC。");
        if (o.Tier == HevcTier.High && o.Level < 40)
            throw new ArgumentException("HEVC High Tier 需要明确选择 4.0 或更高的 Level。");
        if (o.Profile == CodecProfile.Main && o.VideoCodec == VideoCodec.H265 && o.ForceHdr)
            throw new ArgumentException("HDR10 需要 HEVC Main 10 或自动 Profile。");
        if (o.GopSize is < 0 or > 1000 || o.BFrames is < -1 or > 4)
            throw new ArgumentException("关键帧间隔为 1–1000，B 帧上限为 0–4。");
        if (o.BFrames >= 0 && o.VideoCodec is not (VideoCodec.H264 or VideoCodec.H265))
            throw new ArgumentException("B 帧上限仅适用于 H.264 和 HEVC。");
        if (o.Profile == CodecProfile.Baseline && o.BFrames > 0)
            throw new ArgumentException("Baseline 不支持 B 帧。");
        if (o.VideoCodec == VideoCodec.Gif && o.GopSize > 0)
            throw new ArgumentException("GIF 不支持设置关键帧间隔。");
    }

    internal static void CheckDimensions(VideoTranscodeOptions o, int width, int height, double fps)
    {
        if (o.Level == 0) return;
        var limit = Limits(o.VideoCodec).Single(x => x.Value == o.Level);
        long size = o.VideoCodec == VideoCodec.H264
            ? ((width + 15L) / 16) * ((height + 15L) / 16) : (long)width * height;
        if (size > limit.Picture || size * fps > limit.PerSecond + .01)
            throw new ArgumentException($"{width}×{height} @ {fps:0.###} fps 超出 {o.VideoCodec} Level {LevelName(o.Level)}，请提高级别或选择自动。");
    }
}
