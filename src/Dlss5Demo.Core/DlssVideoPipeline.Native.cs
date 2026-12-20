using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace Dlss5Demo.Core;

/// <summary>
/// 进程内编码与封装：原 ffmpeg.exe 子进程的等价实现（libavfilter/libavcodec/libavformat）。
/// rawvideo 帧 → 滤镜链 → 编码器 → 封装 + 源文件音轨（直拷或重编码）。
/// </summary>
public static unsafe partial class DlssVideoPipeline
{
    private static bool TrySetOpt(void* obj, string name, string value)
        => obj != null && ffmpeg.av_opt_set(obj, name, value, 0) >= 0;

    private static string? PtrToString(byte* pointer)
        => pointer == null ? null : Marshal.PtrToStringUTF8((nint)pointer);

    private static AVRational ParseRate(string text)
    {
        var parts = (text ?? "").Split('/');
        if (parts.Length == 2
            && int.TryParse(parts[0], out var num) && num > 0
            && int.TryParse(parts[1], out var den) && den > 0)
            return new() { num = num, den = den };
        return int.TryParse(parts[0], out var single) && single > 0
            ? new() { num = single, den = 1 }
            : new() { num = 30, den = 1 };
    }

    private static AVColorPrimaries PrimariesFromName(string name) => name switch
    {
        "bt709" => AVColorPrimaries.AVCOL_PRI_BT709,
        "bt470m" => AVColorPrimaries.AVCOL_PRI_BT470M,
        "bt470bg" => AVColorPrimaries.AVCOL_PRI_BT470BG,
        "smpte170m" => AVColorPrimaries.AVCOL_PRI_SMPTE170M,
        "smpte240m" => AVColorPrimaries.AVCOL_PRI_SMPTE240M,
        "film" => AVColorPrimaries.AVCOL_PRI_FILM,
        "bt2020" => AVColorPrimaries.AVCOL_PRI_BT2020,
        "smpte428" => AVColorPrimaries.AVCOL_PRI_SMPTE428,
        "smpte431" => AVColorPrimaries.AVCOL_PRI_SMPTE431,
        "smpte432" => AVColorPrimaries.AVCOL_PRI_SMPTE432,
        "jedec-p22" => AVColorPrimaries.AVCOL_PRI_JEDEC_P22,
        _ => AVColorPrimaries.AVCOL_PRI_UNSPECIFIED,
    };

    private static AVColorTransferCharacteristic TransferFromName(string name) => name switch
    {
        "bt709" => AVColorTransferCharacteristic.AVCOL_TRC_BT709,
        "gamma22" => AVColorTransferCharacteristic.AVCOL_TRC_GAMMA22,
        "gamma28" => AVColorTransferCharacteristic.AVCOL_TRC_GAMMA28,
        "smpte170m" => AVColorTransferCharacteristic.AVCOL_TRC_SMPTE170M,
        "smpte240m" => AVColorTransferCharacteristic.AVCOL_TRC_SMPTE240M,
        "linear" => AVColorTransferCharacteristic.AVCOL_TRC_LINEAR,
        "log100" => AVColorTransferCharacteristic.AVCOL_TRC_LOG,
        "iec61966-2-4" => AVColorTransferCharacteristic.AVCOL_TRC_IEC61966_2_4,
        "bt1361e" => AVColorTransferCharacteristic.AVCOL_TRC_BT1361_ECG,
        "iec61966-2-1" => AVColorTransferCharacteristic.AVCOL_TRC_IEC61966_2_1,
        "bt2020-10" => AVColorTransferCharacteristic.AVCOL_TRC_BT2020_10,
        "bt2020-12" => AVColorTransferCharacteristic.AVCOL_TRC_BT2020_12,
        "smpte2084" => AVColorTransferCharacteristic.AVCOL_TRC_SMPTE2084,
        "arib-std-b67" => AVColorTransferCharacteristic.AVCOL_TRC_ARIB_STD_B67,
        _ => AVColorTransferCharacteristic.AVCOL_TRC_UNSPECIFIED,
    };

    private static AVColorSpace ColorSpaceFromName(string name) => name switch
    {
        "rgb" or "gbr" => AVColorSpace.AVCOL_SPC_RGB,
        "bt709" => AVColorSpace.AVCOL_SPC_BT709,
        "fcc" => AVColorSpace.AVCOL_SPC_FCC,
        "bt470bg" => AVColorSpace.AVCOL_SPC_BT470BG,
        "smpte170m" => AVColorSpace.AVCOL_SPC_SMPTE170M,
        "smpte240m" => AVColorSpace.AVCOL_SPC_SMPTE240M,
        "ycgco" => AVColorSpace.AVCOL_SPC_YCGCO,
        "bt2020nc" or "bt2020_ncl" => AVColorSpace.AVCOL_SPC_BT2020_NCL,
        "bt2020c" or "bt2020_cl" => AVColorSpace.AVCOL_SPC_BT2020_CL,
        "smpte2085" => AVColorSpace.AVCOL_SPC_SMPTE2085,
        _ => AVColorSpace.AVCOL_SPC_UNSPECIFIED,
    };

    private static AVColorRange ColorRangeFromName(string name) => name switch
    {
        "tv" or "mpeg" or "limited" => AVColorRange.AVCOL_RANGE_MPEG,
        "pc" or "jpeg" or "full" => AVColorRange.AVCOL_RANGE_JPEG,
        _ => AVColorRange.AVCOL_RANGE_UNSPECIFIED,
    };

    private static string EncoderName(TranscodeOptions options)
        => string.IsNullOrWhiteSpace(options.VideoEncoder) ? VideoCodecNames.Encoder(options.Video) : options.VideoEncoder;

    /// <summary>目标像素格式（等价旧 VideoEncoderArguments 的 -pix_fmt 选择）。</summary>
    private static string TargetPixelFormat(TranscodeOptions options, VideoInfo video, bool hdr, bool mappedHdr)
    {
        var encoder = EncoderName(options);
        if (encoder == "gif") return "pal8";
        if (options.Video.VideoCodec == VideoCodec.H265 && options.Video.Profile != CodecProfile.Auto)
            return options.Video.Profile == CodecProfile.Main10 ? HdrEncoderFormat(encoder) : SdrEncoderFormat(encoder);
        // The mapper consumes SDR, so hdr alone misses its 10-bit output.
        if ((hdr || mappedHdr) && options.Video.VideoCodec is VideoCodec.H265 or VideoCodec.Av1 or VideoCodec.Vp9)
            return HdrEncoderFormat(encoder);
        return SdrEncoderFormat(encoder);
    }

    internal static string HdrEncoderFormat(string encoder) =>
        encoder.EndsWith("_nvenc", StringComparison.Ordinal) || encoder.EndsWith("_qsv", StringComparison.Ordinal)
            || encoder.EndsWith("_amf", StringComparison.Ordinal) ? "p010le" : "yuv420p10le";

    internal static string SdrEncoderFormat(string encoder) =>
        encoder.EndsWith("_qsv", StringComparison.Ordinal) || encoder.EndsWith("_amf", StringComparison.Ordinal)
            ? "nv12" : "yuv420p";

    private static AVFilterContext* CreateBufferSource(AVFilterGraph* graph, int width, int height,
        AVPixelFormat format, AVRational timeBase, AVRational frameRate, AVRational sar = default,
        AVColorSpace colorspace = AVColorSpace.AVCOL_SPC_UNSPECIFIED, AVColorRange range = AVColorRange.AVCOL_RANGE_UNSPECIFIED)
    {
        var filter = ffmpeg.avfilter_get_by_name("buffer");
        if (filter == null) throw new InvalidOperationException("avfilter 缺少 buffer 源。");
        var context = ffmpeg.avfilter_graph_alloc_filter(graph, filter, "in");
        if (context == null) throw new OutOfMemoryException();
        // 显式传入 colorspace/range：否则 NVDEC 的 p010le/nv12 在自动插入 swscale 转为
        // zscale 支持的平面格式时，会把 full range (pc) 误压成 limited (tv)，造成黑位抬高发灰。
        var args = $"video_size={Math.Max(width, 1)}x{Math.Max(height, 1)}:pix_fmt={(int)format}" +
                   $":time_base={timeBase.num}/{timeBase.den}:pixel_aspect={Math.Max(1, sar.num)}/{Math.Max(1, sar.den)}" +
                   $":frame_rate={frameRate.num}/{frameRate.den}";
        if (colorspace != AVColorSpace.AVCOL_SPC_UNSPECIFIED) args += $":colorspace={(int)colorspace}";
        if (range != AVColorRange.AVCOL_RANGE_UNSPECIFIED) args += $":range={(int)range}";
        if (ffmpeg.avfilter_init_str(context, args) < 0)
            throw new InvalidOperationException($"buffer 源初始化失败：{args}");
        return context;
    }

    private static AVFilterContext* CreateBufferSink(AVFilterGraph* graph)
    {
        var filter = ffmpeg.avfilter_get_by_name("buffersink");
        if (context_null(filter)) throw new InvalidOperationException("avfilter 缺少 buffersink。");
        var context = ffmpeg.avfilter_graph_alloc_filter(graph, filter, "out");
        if (context_null(context)) throw new OutOfMemoryException();
        if (ffmpeg.avfilter_init_str(context, null) < 0)
            throw new InvalidOperationException("buffersink 初始化失败。");
        return context;

        static bool context_null(void* p) => p == null;
    }

    /// <summary>把 buffersrc/buffersink 绑定到滤镜串两端并配置（ffmpeg 官方 filtering 示例的绑定方式）。</summary>
    private static void BindGraph(AVFilterGraph* graph, AVFilterContext* source, AVFilterContext* sink, string description)
    {
        var outputs = ffmpeg.avfilter_inout_alloc();
        var inputs = ffmpeg.avfilter_inout_alloc();
        if (outputs == null || inputs == null) throw new OutOfMemoryException();
        try
        {
            outputs->name = ffmpeg.av_strdup("in");
            outputs->filter_ctx = source;
            outputs->pad_idx = 0;
            outputs->next = null;
            inputs->name = ffmpeg.av_strdup("out");
            inputs->filter_ctx = sink;
            inputs->pad_idx = 0;
            inputs->next = null;
            var result = ffmpeg.avfilter_graph_parse_ptr(graph, description, &inputs, &outputs, null);
            if (result < 0) NativeVideo.Check(result, "滤镜图解析（" + description + "）");
            NativeVideo.Check(ffmpeg.avfilter_graph_config(graph, null), "滤镜图配置");
        }
        finally
        {
            ffmpeg.avfilter_inout_free(&inputs);
            ffmpeg.avfilter_inout_free(&outputs);
        }
    }

    /// <summary>配置视频编码器（等价旧 VideoEncoderArguments 的选项映射 + 两通 flags）。</summary>
    private static void ConfigureVideoEncoder(AVCodecContext* encoder, AVCodec* codec, TranscodeOptions options,
        VideoInfo video, VideoInfo outputVideo, AVFilterLink* sinkLink, AVFormatContext* format,
        AVRational frameRate, bool hdr, bool mappedHdr, int pass, string? passLog)
    {
        var name = EncoderName(options);
        var profile = options.Video;
        var quality = Math.Clamp(profile.Quality > 0 ? profile.Quality : options.Quality, 0, 51);

        encoder->thread_count = 0;
        encoder->width = sinkLink->w;
        encoder->height = sinkLink->h;
        var sar = sinkLink->sample_aspect_ratio;
        encoder->sample_aspect_ratio = sar.num <= 0 || sar.den <= 0 ? new() { num = 1, den = 1 } : sar;
        encoder->framerate = frameRate;
        encoder->time_base = new() { num = frameRate.den, den = frameRate.num };
        encoder->pix_fmt = name == "gif"
            ? AVPixelFormat.AV_PIX_FMT_PAL8
            : ffmpeg.av_get_pix_fmt(TargetPixelFormat(options, video, hdr, mappedHdr));

        if ((format->oformat->flags & ffmpeg.AVFMT_GLOBALHEADER) != 0)
            encoder->flags |= ffmpeg.AV_CODEC_FLAG_GLOBAL_HEADER;

        if (name.EndsWith("_nvenc", StringComparison.Ordinal))
        {
            TrySetOpt(encoder->priv_data, "preset", string.IsNullOrWhiteSpace(profile.EncoderPreset) ? "p5" : profile.EncoderPreset);
            TrySetOpt(encoder->priv_data, "tune", "hq");
            TrySetOpt(encoder->priv_data, "rc", profile.RateControl == RateControlMode.Bitrate ? "vbr" : "constqp");
            if (profile.RateControl == RateControlMode.Bitrate)
                encoder->bit_rate = Math.Max(100, profile.VideoBitrateKbps) * 1000L;
            else
            {
                TrySetOpt(encoder->priv_data, "cq", quality.ToString());
                encoder->bit_rate = 0;
            }
        }
        else if (name.EndsWith("_qsv", StringComparison.Ordinal) || name.EndsWith("_amf", StringComparison.Ordinal))
        {
            if (profile.RateControl == RateControlMode.Quality)
            {
                encoder->bit_rate = 0;
                if (name.EndsWith("_qsv", StringComparison.Ordinal)) encoder->global_quality = Math.Max(1, quality);
                else
                {
                    TrySetOpt(encoder->priv_data, "rc", "cqp");
                    TrySetOpt(encoder->priv_data, "qp_i", quality.ToString());
                    TrySetOpt(encoder->priv_data, "qp_p", quality.ToString());
                }
            }
            if (profile.RateControl == RateControlMode.Bitrate)
                encoder->bit_rate = Math.Max(100, profile.VideoBitrateKbps) * 1000L;
        }
        else if (name != "gif")
        {
            if (name == "libsvtav1")
                TrySetOpt(encoder->priv_data, "preset", profile.EncoderPreset switch { "p1" => "12", "p3" => "9", "p7" => "4", _ => "7" });
            else if (name == "libvpx-vp9")
                TrySetOpt(encoder->priv_data, "cpu-used", profile.EncoderPreset switch { "p1" => "5", "p3" => "4", "p7" => "1", _ => "2" });
            else if (name is "libx264" or "libx265")
                TrySetOpt(encoder->priv_data, "preset", SoftwarePreset(profile.EncoderPreset));
            if (profile.RateControl == RateControlMode.Bitrate)
                encoder->bit_rate = Math.Max(100, profile.VideoBitrateKbps) * 1000L;
            else if (name == "mpeg4")
            {
                encoder->flags |= ffmpeg.AV_CODEC_FLAG_QSCALE;
                encoder->global_quality = ffmpeg.FF_QP2LAMBDA * (2 + quality * 29 / 51);
            }
            else
            {
                encoder->bit_rate = 0;
                TrySetOpt(encoder->priv_data, "crf", quality.ToString());
            }
        }

        if (profile.PreserveHdr && (video.IsHdr || profile.ForceHdr))
        {
            encoder->color_primaries = PrimariesFromName(string.IsNullOrWhiteSpace(outputVideo.ColorPrimaries) ? "bt2020" : outputVideo.ColorPrimaries);
            encoder->color_trc = TransferFromName(string.IsNullOrWhiteSpace(outputVideo.ColorTransfer) ? "smpte2084" : outputVideo.ColorTransfer);
            encoder->colorspace = ColorSpaceFromName(string.IsNullOrWhiteSpace(outputVideo.ColorSpace) ? "bt2020nc" : outputVideo.ColorSpace);
            if (!string.IsNullOrWhiteSpace(outputVideo.ColorRange))
                encoder->color_range = ColorRangeFromName(outputVideo.ColorRange);
        }
        else if (video.IsHdr)
        {
            encoder->color_primaries = AVColorPrimaries.AVCOL_PRI_BT709;
            encoder->color_trc = AVColorTransferCharacteristic.AVCOL_TRC_BT709;
            encoder->colorspace = AVColorSpace.AVCOL_SPC_BT709;
            encoder->color_range = AVColorRange.AVCOL_RANGE_MPEG;
        }

        if (profile.HasEncoderConstraints)
        {
            EncoderConstraints.CheckDimensions(profile, encoder->width, encoder->height, ffmpeg.av_q2d(frameRate));
            SetEncoderConstraints(encoder, name, profile);
        }

        if (pass is 1 or 2)
        {
            encoder->flags |= pass == 1 ? ffmpeg.AV_CODEC_FLAG_PASS1 : ffmpeg.AV_CODEC_FLAG_PASS2;
            if (passLog == null || !TrySetOpt(encoder->priv_data, name == "libx265" ? "x265-stats" : "stats", passLog))
                throw new NotSupportedException($"无法设置 {name} 两遍编码统计文件。");
        }
    }

    private static void SetEncoderConstraints(AVCodecContext* encoder, string name, VideoTranscodeOptions o)
    {
        void Set(string key, string value) =>
            NativeVideo.Check(ffmpeg.av_opt_set(encoder->priv_data, key, value, 0), $"{name} 不支持 {key}={value}");

        if (o.GopSize > 0) encoder->gop_size = o.GopSize;
        if (o.BFrames >= 0 || o.Profile == CodecProfile.Baseline)
            encoder->max_b_frames = Math.Max(0, o.BFrames);
        if (o.Profile != CodecProfile.Auto)
        {
            Set("profile", name == "h264_amf" && o.Profile == CodecProfile.Baseline
                ? "constrained_baseline" : o.Profile.ToString().ToLowerInvariant());
            // x264 treats profile as a ceiling. Enable the defining coding tool
            // even with a speed preset that would otherwise signal a lower profile.
            if (name == "libx264" && o.Profile == CodecProfile.High) Set("8x8dct", "1");
            if (name == "libx264" && o.Profile == CodecProfile.Main) Set("coder", "1");
        }
        if (name == "libx265")
        {
            var parameters = new List<string>();
            if (o.Level > 0) parameters.Add("level-idc=" + EncoderConstraints.LevelName(o.Level));
            if (o.Tier != HevcTier.Auto) parameters.Add("high-tier=" + (o.Tier == HevcTier.High ? "1" : "0"));
            if (parameters.Count != 0) Set("x265-params", string.Join(':', parameters));
        }
        else
        {
            if (o.Level > 0)
            {
                if (name.EndsWith("_qsv", StringComparison.Ordinal))
                    encoder->level = o.VideoCodec == VideoCodec.H265 ? o.Level * 3 : o.Level;
                else Set("level", EncoderConstraints.LevelName(o.Level));
            }
            if (o.Tier != HevcTier.Auto)
                Set(name == "hevc_amf" ? "profile_tier" : "tier", o.Tier.ToString().ToLowerInvariant());
        }
        PipelineLog.Info($"编码限制：{name} · Profile {o.Profile} · Level {(o.Level == 0 ? "Auto" : EncoderConstraints.LevelName(o.Level))} · Tier {o.Tier} · GOP {o.GopSize} · B {o.BFrames}");
    }

    private static AVFormatContext* CreateOutputFormat(string outputPath, VideoTranscodeOptions profile, int pass)
    {
        AVFormatContext* format = null;
        var result = pass == 1
            ? ffmpeg.avformat_alloc_output_context2(&format, null, "null", null)
            : ffmpeg.avformat_alloc_output_context2(&format, null, null, outputPath);
        if (result < 0 || format == null)
            NativeVideo.Check(result, pass == 1 ? "null 封装" : $"输出封装（{outputPath}）");
        if (pass != 1 && profile.Container is VideoContainer.Mp4 or VideoContainer.Mov)
            TrySetOpt(format->priv_data, "movflags", "+faststart");
        if (profile.Container == VideoContainer.Gif)
            TrySetOpt(format->priv_data, "loop", Math.Max(0, profile.GifLoop)
                .ToString(System.Globalization.CultureInfo.InvariantCulture));
        return format;
    }

    private static void OpenOutput(AVFormatContext* format, string outputPath, bool openFile = true)
    {
        if (openFile && (format->oformat->flags & ffmpeg.AVFMT_NOFILE) == 0)
            NativeVideo.Check(ffmpeg.avio_open(&format->pb, outputPath, ffmpeg.AVIO_FLAG_WRITE), "创建输出文件");
        NativeVideo.Check(ffmpeg.avformat_write_header(format, null), "写入文件头");
    }

    private static void AttachHdrMetadata(AVStream* stream, TranscodeOptions options, VideoInfo video, bool mappedHdr)
    {
        if (!options.Video.PreserveHdr || !(video.IsHdr || options.Video.ForceHdr) || mappedHdr) return;
        ffmpeg.av_dict_set(&stream->metadata, "master-display",
            "G(13250,34500)B(7500,3000)R(34000,16000)WP(15635,16450)L(10000000,1)", 0);
        ffmpeg.av_dict_set(&stream->metadata, "max-cll", "1000,400", 0);
    }

    private static void CopyDisplayMetadata(AVCodecParameters* input, AVCodecParameters* output, bool hdr)
    {
        for (int i = 0; i < input->nb_coded_side_data; i++)
        {
            var data = input->coded_side_data + i;
            if (data->type != AVPacketSideDataType.AV_PKT_DATA_DISPLAYMATRIX &&
                !(hdr && data->type is AVPacketSideDataType.AV_PKT_DATA_MASTERING_DISPLAY_METADATA
                    or AVPacketSideDataType.AV_PKT_DATA_CONTENT_LIGHT_LEVEL)) continue;
            if (ffmpeg.av_packet_side_data_get(output->coded_side_data, output->nb_coded_side_data, data->type) != null) continue;
            var copy = ffmpeg.av_packet_side_data_new(&output->coded_side_data, &output->nb_coded_side_data,
                data->type, data->size, 0);
            if (copy == null) throw new OutOfMemoryException();
            Buffer.MemoryCopy(data->data, copy->data, data->size, data->size);
        }
    }

    private static long Micros(long timestamp, AVRational timeBase)
        => timestamp == ffmpeg.AV_NOPTS_VALUE ? 0
            : ffmpeg.av_rescale_q(timestamp, timeBase, ffmpeg.av_get_time_base_q());

    /// <summary>
    /// rawvideo 帧 → 滤镜 → 编码 → 封装的进程内实现，替代 ffmpeg-encode 子进程。
    /// 以 Stream 形式接收逐帧像素，Complete() 冲刷滤镜图、编码器与音轨。
    /// </summary>
    private sealed unsafe class RawVideoEncoder : Stream
    {
        private readonly string _input;
        private readonly TranscodeOptions _options;
        private readonly VideoInfo _video;
        private readonly VideoInfo _outputVideo;
        private readonly bool _mappedHdr;
        private readonly CancellationToken _token;
        private readonly long _frameBytes;
        private readonly AVPixelFormat _rawFormat;

        private AVFormatContext* _format;
        private AVFilterGraph* _graph;
        private AVFilterContext* _src, _sink;
        private AVCodecContext* _codec;
        private AVFrame* _raw, _filtered;
        private AVPacket* _packet;
        private AVStream* _stream;
        private AudioTrack? _audio;
        private long _frames, _lastVideoUs;
        private bool _completed, _disposed, _hasVideoPacket;

        internal long OutputFrames => _frames;

        internal RawVideoEncoder(string input, string output, TranscodeOptions options, VideoInfo video,
            int rawWidth, int rawHeight, bool hdr, CancellationToken token,
            string? rawInputPath = null, int pass = 0, string? passLog = null)
            : this(input, output, options, video, rawWidth, rawHeight, hdr, token, null, null, 0, pass, passLog, rawInputPath) { }

        internal RawVideoEncoder(string input, string output, TranscodeOptions options, VideoInfo video,
            int rawWidth, int rawHeight, bool hdr, CancellationToken token, AVFrame* native,
            AVStream* sourceStream, long originUs, int pass, string? passLog, string? rawInputPath = null)
        {
            var sourceTimeBase = sourceStream == null ? default : sourceStream->time_base;
            _input = input;
            _options = options;
            _video = video;
            _token = token;
            _mappedHdr = NeedsDriverHdr(options, video);
            _outputVideo = _mappedHdr ? DriverHdrOutputVideo(video) : video;
            var rawFormatName = _mappedHdr ? "x2bgr10le" : hdr ? "rgba64le" : "rgba";
            _rawFormat = native == null ? ffmpeg.av_get_pix_fmt(rawFormatName) : (AVPixelFormat)native->format;
            _preview = native != null && options.EnablePreviewFrames && pass != 1 ? options.PreviewSink : null;
            var bpp = rawFormatName == "rgba64le" ? 8 : 4;
            _frameBytes = checked((long)rawWidth * rawHeight * bpp);
            _rawInputPath = rawInputPath;
            NativeVideo.Initialize();
            try
            {
                var sourceRate = options.EnableInterpolation
                    ? ParseRate(VulkanFrameInterpolation.OutputRate(video, options.InterpolationMultiplier))
                    : ParseRate(video.FrameRate);
                var name = EncoderName(options);
                var filters = BuildFilterChain(options.Video, _outputVideo, options.EnableInterpolation, _mappedHdr);
                if (options.Video.Container != VideoContainer.Gif)
                    filters = string.IsNullOrEmpty(filters)
                        ? "format=" + TargetPixelFormat(options, video, hdr, _mappedHdr)
                        : filters + ",format=" + TargetPixelFormat(options, video, hdr, _mappedHdr);
                if (string.IsNullOrEmpty(filters)) filters = "null";

                if (native != null)
                {
                    if (options.Video.Container != VideoContainer.Gif && ((rawWidth | rawHeight) % 2 != 0 || options.Video.CropEnabled))
                        filters += ",pad=ceil(iw/2)*2:ceil(ih/2)*2";
                    if (video.IsHdr && !hdr)
                        filters = HdrToSdrFilter(video) + "," + filters;
                }
                _graph = ffmpeg.avfilter_graph_alloc();
                if (_graph == null) throw new OutOfMemoryException();
                _src = CreateBufferSource(_graph, rawWidth, rawHeight, _rawFormat,
                    native != null ? sourceTimeBase : new() { num = sourceRate.den, den = sourceRate.num }, sourceRate,
                    native == null ? default : native->sample_aspect_ratio,
                    native == null ? AVColorSpace.AVCOL_SPC_UNSPECIFIED : native->colorspace,
                    native == null ? AVColorRange.AVCOL_RANGE_UNSPECIFIED : native->color_range);
                _sink = CreateBufferSink(_graph);
                BindGraph(_graph, _src, _sink, filters);

                var frameRate = FrameRateFor(options, sourceRate);
                var codec = ffmpeg.avcodec_find_encoder_by_name(name);
                if (codec == null) throw new NotSupportedException($"编码器不存在：{name}");
                _format = CreateOutputFormat(output, options.Video, pass);
                _codec = ffmpeg.avcodec_alloc_context3(codec);
                if (_codec == null) throw new OutOfMemoryException();
                ConfigureVideoEncoder(_codec, codec, options, video, _outputVideo, _sink->inputs[0],
                    _format, frameRate, hdr, _mappedHdr, pass, passLog);
                if (native != null)
                {
                    if (options.Video.FpsMode == FpsMode.SameAsSource && name != "gif" && name != "mpeg4"
                        && options.Video.Container != VideoContainer.Avi)
                        _codec->time_base = sourceTimeBase;
                    _codec->flags |= ffmpeg.AV_CODEC_FLAG_FRAME_DURATION;
                    if (video.IsHdr && hdr)
                    {
                        // Some sources signal static HDR metadata only in the first decoded SEI.
                        // Reference it before opening the encoder, which owns its copy until close.
                        for (int i = 0; i < native->nb_side_data; i++)
                        {
                            var data = native->side_data[i];
                            if (data->type is AVFrameSideDataType.AV_FRAME_DATA_MASTERING_DISPLAY_METADATA
                                or AVFrameSideDataType.AV_FRAME_DATA_CONTENT_LIGHT_LEVEL)
                                NativeVideo.Check(ffmpeg.av_frame_side_data_clone(&_codec->decoded_side_data,
                                    &_codec->nb_decoded_side_data, data, 0), "复制 HDR10 静态元数据");
                        }
                    }
                    else if (video.IsHdr)
                    {
                        _codec->color_primaries = AVColorPrimaries.AVCOL_PRI_BT709;
                        _codec->color_trc = AVColorTransferCharacteristic.AVCOL_TRC_BT709;
                        _codec->colorspace = AVColorSpace.AVCOL_SPC_BT709;
                        _codec->color_range = AVColorRange.AVCOL_RANGE_MPEG;
                    }
                    else if (!video.IsHdr)
                    {
                        _codec->color_primaries = native->color_primaries;
                        _codec->color_trc = native->color_trc;
                        _codec->colorspace = native->colorspace;
                        _codec->color_range = native->color_range;
                    }
                }
                NativeVideo.Check(ffmpeg.avcodec_open2(_codec, codec, null), $"编码器打开（{name}）");

                _stream = ffmpeg.avformat_new_stream(_format, null);
                if (_stream == null) throw new OutOfMemoryException();
                _stream->time_base = _codec->time_base;
                NativeVideo.Check(ffmpeg.avcodec_parameters_from_context(_stream->codecpar, _codec), "视频流参数");
                if (sourceStream == null) AttachHdrMetadata(_stream, options, video, _mappedHdr);
                else CopyDisplayMetadata(sourceStream->codecpar, _stream->codecpar, video.IsHdr && hdr);
                _stream->avg_frame_rate = frameRate;

                _audio = AudioTrack.TryAttach(input, _format, options, video, pass, native != null ? originUs : null);
                OpenOutput(_format, output, openFile: pass != 1);

                _raw = ffmpeg.av_frame_alloc();
                _filtered = ffmpeg.av_frame_alloc();
                _packet = ffmpeg.av_packet_alloc();
                if (_raw == null || _filtered == null || _packet == null) throw new OutOfMemoryException();
                if (native != null) return;
                _raw->format = (int)_rawFormat;
                _raw->width = rawWidth;
                _raw->height = rawHeight;
                NativeVideo.Check(ffmpeg.av_frame_get_buffer(_raw, 0), "编码输入帧缓冲");
            }
            catch { Dispose(); throw; }
        }

        private readonly string? _rawInputPath;

        private static AVRational FrameRateFor(TranscodeOptions options, AVRational sourceRate)
        {
            var profile = options.Video;
            if (profile.Container == VideoContainer.Gif)
                return new() { num = Math.Clamp(profile.GifFps, 1, 30), den = 1 };
            if (!options.EnableInterpolation && profile.FpsMode != FpsMode.SameAsSource && profile.FpsValue > 0)
                return ffmpeg.av_d2q(profile.FpsValue, 1_001_000);
            return sourceRate;
        }

        public override bool CanWrite => !_disposed;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();

        private readonly ITranscodePreviewSink? _preview;
        private readonly PreviewScaler _before = new(), _after = new();
        private long _previewAt;
        private long _inputEnd;
        private AVFrame* _lastFiltered;
        private long _published;

        internal void WriteNative(AVFrame* frame)
        {
            _token.ThrowIfCancellationRequested();
            if (frame->format != (int)_rawFormat || frame->width != _video.Width || frame->height != _video.Height)
                throw new InvalidDataException("视频中途改变分辨率或像素格式，请分段处理。");
            _frames++;
            _inputEnd = frame->pts + frame->duration;
            frame->pict_type = AVPictureType.AV_PICTURE_TYPE_NONE;
            if (_preview != null)
                NativeVideo.Check(ffmpeg.av_frame_replace(_raw, frame), "保留预览源帧");
            NativeVideo.Check(ffmpeg.av_buffersrc_add_frame_flags(_src, frame,
                (int)AvBuffersrcFlag.AV_BUFFERSRC_FLAG_KEEP_REF), "原生帧滤镜提交");
            DrainGraph();
        }

        private void PublishNativePreview(bool final = false)
        {
            if (_preview == null) return;
            if (!final)
            {
                if (_lastFiltered == null) _lastFiltered = ffmpeg.av_frame_alloc();
                if (_lastFiltered == null) throw new OutOfMemoryException();
                NativeVideo.Check(ffmpeg.av_frame_replace(_lastFiltered, _filtered), "保留预览输出帧");
                if (Environment.TickCount64 < _previewAt) return;
            }
            if (_lastFiltered == null || _published == _frames) return;
            _published = _frames;
            _previewAt = Environment.TickCount64 + 1000 / Math.Clamp(_options.PreviewFramesPerSecond, 1, 60);
            var source = _before.Convert(_raw, _preview, out int w, out int h);
            var target = _after.Convert(_lastFiltered, _preview, out int tw, out int th);
            _preview.Publish(source, w, h, target, tw, th, _frames, _options.MaxFrames ?? _video.FrameCount, _video.Fps);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (_completed || _disposed) throw new InvalidOperationException("编码器已关闭。");
            _token.ThrowIfCancellationRequested();
            if (buffer.Length != _frameBytes)
                throw new ArgumentException($"帧大小不符：期望 {_frameBytes} 字节，收到 {buffer.Length}。");
            NativeVideo.Check(ffmpeg.av_frame_make_writable(_raw), "编码输入帧");
            _raw->pts = _frames++;
            _raw->duration = 1;
            var bytesPerRow = (int)_frameBytes / _raw->height;
            fixed (byte* source = buffer)
            {
                var destination = (byte*)_raw->data[0];
                for (var y = 0; y < _raw->height; y++)
                    Buffer.MemoryCopy(source + y * bytesPerRow, destination + y * _raw->linesize[0], bytesPerRow, bytesPerRow);
            }
            NativeVideo.Check(ffmpeg.av_buffersrc_add_frame_flags(_src, _raw,
                (int)AvBuffersrcFlag.AV_BUFFERSRC_FLAG_KEEP_REF), "滤镜提交");
            DrainGraph();
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (offset != 0 || count != buffer.Length) throw new NotSupportedException("仅支持整帧写入。");
            Write(buffer.AsSpan(offset, count));
        }

        public override void Flush() { }

        private void DrainGraph()
        {
            int result;
            while ((result = ffmpeg.av_buffersink_get_frame(_sink, _filtered)) >= 0)
            {
                try
                {
                    PublishNativePreview();
                    var sinkTimeBase = _sink->inputs[0]->time_base;
                    _filtered->pts = ffmpeg.av_rescale_q(_filtered->pts, sinkTimeBase, _codec->time_base);
                    if (_filtered->duration > 0)
                        _filtered->duration = ffmpeg.av_rescale_q(_filtered->duration, sinkTimeBase, _codec->time_base);
                    NativeVideo.Check(ffmpeg.avcodec_send_frame(_codec, _filtered), "编码提交");
                }
                finally { ffmpeg.av_frame_unref(_filtered); }
                DrainPackets();
            }
            if (result != NativeVideo.Again && result != ffmpeg.AVERROR_EOF)
                NativeVideo.Check(result, "滤镜输出");
        }

        private void DrainPackets()
        {
            int result;
            while ((result = ffmpeg.avcodec_receive_packet(_codec, _packet)) >= 0)
            {
                WriteVideoPacket(_packet);
                ffmpeg.av_packet_unref(_packet);
            }
            if (result != NativeVideo.Again && result != ffmpeg.AVERROR_EOF)
                NativeVideo.Check(result, "编码输出");
        }

        private void WriteVideoPacket(AVPacket* packet)
        {
            if (packet->duration <= 0)
                packet->duration = Math.Max(1, ffmpeg.av_rescale_q(1, new() { num = _codec->framerate.den, den = _codec->framerate.num }, _codec->time_base));
            var end = Micros(packet->pts != ffmpeg.AV_NOPTS_VALUE ? packet->pts + Math.Max(1, packet->duration) : 0, _codec->time_base);
            if (end > _lastVideoUs) _lastVideoUs = end;
            ffmpeg.av_packet_rescale_ts(packet, _codec->time_base, _stream->time_base);
            packet->stream_index = _stream->index;
            NativeVideo.Check(ffmpeg.av_interleaved_write_frame(_format, packet), "写视频包");
            _hasVideoPacket = true;
            _audio?.PumpTo(_lastVideoUs);
        }

        internal void FinishCancelledOutput(string path)
        {
            if (_frames == 0) return;
            Complete();
            if (_hasVideoPacket) throw new TranscodeCanceledException(path, _token);
        }

        /// <summary>冲刷滤镜图、编码器与音轨并写 trailer。之后不得再写入。</summary>
        internal void Complete()
        {
            if (_completed) return;
            _completed = true;
            NativeVideo.Check(ffmpeg.av_buffersrc_close(_src, _inputEnd > 0 ? _inputEnd : _frames, 0), "滤镜 EOF");
            DrainGraph();
            NativeVideo.Check(ffmpeg.avcodec_send_frame(_codec, null), "编码器 EOF");
            DrainPackets();
            PublishNativePreview(final: true);
            if (!_hasVideoPacket) throw new InvalidDataException("滤镜或编码器未输出任何画面。");
            _audio?.Finish(_lastVideoUs);
            NativeVideo.Check(ffmpeg.av_write_trailer(_format), "写文件尾");
            if (_format->pb != null) NativeVideo.Check(ffmpeg.avio_closep(&_format->pb), "关闭输出文件");
        }

        internal void RunFromRawFile()
        {
            if (_rawInputPath == null) throw new InvalidOperationException("未配置 raw 文件输入。");
            var buffer = new byte[(int)_frameBytes];
            using (var stream = new FileStream(_rawInputPath, FileMode.Open, FileAccess.Read, FileShare.Read))
                while (stream.Read(buffer) == buffer.Length)
                {
                    _token.ThrowIfCancellationRequested();
                    Write(buffer);
                }
            Complete();
        }

        protected override void Dispose(bool disposing)
        {
            if (_disposed) return;
            _disposed = true;
            var graph = _graph; var format = _format; var codec = _codec;
            var raw = _raw; var filtered = _filtered; var packet = _packet;
            _graph = null; _format = null; _codec = null;
            _raw = null; _filtered = null; _packet = null;
            var last = _lastFiltered;
            ffmpeg.av_frame_free(&last);
            _before.Dispose();
            _after.Dispose();
            _audio?.Dispose();
            ffmpeg.av_packet_free(&packet);
            ffmpeg.av_frame_free(&raw);
            ffmpeg.av_frame_free(&filtered);
            ffmpeg.avcodec_free_context(&codec);
            if (graph != null) ffmpeg.avfilter_graph_free(&graph);
            if (format != null)
            {
                if (format->pb != null) ffmpeg.avio_closep(&format->pb);
                ffmpeg.avformat_free_context(format);
            }
            base.Dispose(disposing);
        }
    }

    /// <summary>把已编码的中间文件（.nut）视频流与源文件音轨封装为最终输出，替代 encodedInput 封装 pass。</summary>
    private static void RemuxEncoded(string input, string output, TranscodeOptions options, VideoInfo video,
        string encodedPath, long? frameLimit)
    {
        NativeVideo.Initialize();
        AVFormatContext* encoded = null;
        AVFormatContext* format = null;
        AudioTrack? audio = null;
        var packet = ffmpeg.av_packet_alloc();
        try
        {
            if (packet == null) throw new OutOfMemoryException();
            NativeVideo.Check(ffmpeg.avformat_open_input(&encoded, encodedPath, null, null), "打开已编码中间文件");
            NativeVideo.Check(ffmpeg.avformat_find_stream_info(encoded, null), "中间文件流信息");
            var encodedIndex = ffmpeg.av_find_best_stream(encoded, AVMediaType.AVMEDIA_TYPE_VIDEO, -1, -1, null, 0);
            NativeVideo.Check(encodedIndex, "中间文件视频流");
            var encodedStream = encoded->streams[encodedIndex];

            format = CreateOutputFormat(output, options.Video, pass: 0);
            var outStream = ffmpeg.avformat_new_stream(format, null);
            if (outStream == null) throw new OutOfMemoryException();
            NativeVideo.Check(ffmpeg.avcodec_parameters_copy(outStream->codecpar, encodedStream->codecpar), "视频流参数复制");
            // 跨容器（NUT→MP4 等）不能沿用源容器 codec_tag，清零让封装器自选。
            outStream->codecpar->codec_tag = 0;
            outStream->time_base = encodedStream->time_base;
            var mappedHdr = NeedsDriverHdr(options, video);
            if (options.Video.PreserveHdr && (video.IsHdr || options.Video.ForceHdr))
            {
                var outputVideo = mappedHdr ? DriverHdrOutputVideo(video) : video;
                outStream->codecpar->color_primaries = PrimariesFromName(string.IsNullOrWhiteSpace(outputVideo.ColorPrimaries) ? "bt2020" : outputVideo.ColorPrimaries);
                outStream->codecpar->color_trc = TransferFromName(string.IsNullOrWhiteSpace(outputVideo.ColorTransfer) ? "smpte2084" : outputVideo.ColorTransfer);
                outStream->codecpar->color_space = ColorSpaceFromName(string.IsNullOrWhiteSpace(outputVideo.ColorSpace) ? "bt2020nc" : outputVideo.ColorSpace);
                if (!string.IsNullOrWhiteSpace(outputVideo.ColorRange))
                    outStream->codecpar->color_range = ColorRangeFromName(outputVideo.ColorRange);
            }
            else if (video.IsHdr)
            {
                // HDR→SDR：GPU 编码封装（VSR/RIFE 中间文件）不会沿用源标签，统一写 BT.709。
                outStream->codecpar->color_primaries = AVColorPrimaries.AVCOL_PRI_BT709;
                outStream->codecpar->color_trc = AVColorTransferCharacteristic.AVCOL_TRC_BT709;
                outStream->codecpar->color_space = AVColorSpace.AVCOL_SPC_BT709;
                outStream->codecpar->color_range = AVColorRange.AVCOL_RANGE_MPEG;
            }
            AttachHdrMetadata(outStream, options, video, mappedHdr);
            outStream->avg_frame_rate = encodedStream->avg_frame_rate;

            audio = AudioTrack.TryAttach(input, format, options, video, pass: 0);
            OpenOutput(format, output);

            long written = 0, videoEndUs = 0;
            int result;
            while ((result = ffmpeg.av_read_frame(encoded, packet)) >= 0)
            {
                try
                {
                    if (packet->stream_index != encodedIndex) continue;
                    if (frameLimit is { } limit && written >= limit) break;
                    var end = Micros(packet->pts != ffmpeg.AV_NOPTS_VALUE
                        ? packet->pts + Math.Max(packet->duration, 0) : 0, encodedStream->time_base);
                    if (end > videoEndUs) videoEndUs = end;
                    ffmpeg.av_packet_rescale_ts(packet, encodedStream->time_base, outStream->time_base);
                    packet->stream_index = outStream->index;
                    NativeVideo.Check(ffmpeg.av_interleaved_write_frame(format, packet), "写视频包");
                    written++;
                    audio?.PumpTo(videoEndUs);
                }
                finally { ffmpeg.av_packet_unref(packet); }
            }
            if (result < 0 && result != ffmpeg.AVERROR_EOF) NativeVideo.Check(result, "读中间文件");
            audio?.Finish(videoEndUs);
            NativeVideo.Check(ffmpeg.av_write_trailer(format), "写文件尾");
        }
        finally
        {
            audio?.Dispose();
            ffmpeg.av_packet_free(&packet);
            if (format != null)
            {
                if (format->pb != null) ffmpeg.avio_closep(&format->pb);
                ffmpeg.avformat_free_context(format);
            }
            ffmpeg.avformat_close_input(&encoded);
        }
    }

}
