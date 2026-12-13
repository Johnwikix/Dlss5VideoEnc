using FFmpeg.AutoGen;

namespace Dlss5Demo.Core;

public static unsafe partial class DlssVideoPipeline
{
    // One demuxer and one pending packet regardless of the number of selected streams.
    private sealed class AudioTrack : IDisposable
    {
        private AVFormatContext* _input;
        private readonly AVFormatContext* _output;
        private AVPacket* _pending;
        private readonly Dictionary<int, int> _outputs = [];
        private readonly Dictionary<int, AudioEncoderSession> _encoders = [];
        private long _originUs;
        private bool _ready, _eof;

        private AudioTrack(AVFormatContext* output) => _output = output;

        internal static AudioTrack? TryAttach(string path, AVFormatContext* output, TranscodeOptions options,
            VideoInfo video, int pass, long? originUs = null)
        {
            var profile = options.Video;
            if (profile.Container == VideoContainer.Gif || pass == 1) return null;
            var audio = options.CopyAudio && profile.AudioCodec != AudioCodec.None;
            if ((!audio || (!video.HasAudio && profile.AudioTrack <= 0)) && !profile.CopySubtitles) return null;
            var tracks = new AudioTrack(output);
            try
            {
                tracks.Open(path, profile, audio, originUs);
                return tracks;
            }
            catch { tracks.Dispose(); throw; }
        }

        private void Open(string path, VideoTranscodeOptions profile, bool audio, long? originUs)
        {
            AVFormatContext* input = null;
            NativeVideo.Check(ffmpeg.avformat_open_input(&input, path, null, null), "打开音轨源");
            _input = input;
            NativeVideo.Check(ffmpeg.avformat_find_stream_info(input, null), "读取音轨信息");
            _pending = ffmpeg.av_packet_alloc();
            if (_pending == null) throw new OutOfMemoryException();
            var video = ffmpeg.av_find_best_stream(input, AVMediaType.AVMEDIA_TYPE_VIDEO, -1, -1, null, 0);
            _originUs = originUs ?? (video >= 0 ? Micros(input->streams[video]->start_time, input->streams[video]->time_base) : 0);
            var best = ffmpeg.av_find_best_stream(input, AVMediaType.AVMEDIA_TYPE_AUDIO, -1, -1, null, 0);
            int ordinal = 0;
            for (int i = 0; i < input->nb_streams; i++)
            {
                var stream = input->streams[i];
                var type = stream->codecpar->codec_type;
                if (type == AVMediaType.AVMEDIA_TYPE_AUDIO)
                {
                    ordinal++;
                    if (!audio || (profile.AudioTrack == 0 ? best != i : profile.AudioTrack > 0 && ordinal != profile.AudioTrack))
                        continue;
                }
                else if (type != AVMediaType.AVMEDIA_TYPE_SUBTITLE || !profile.CopySubtitles) continue;

                var target = ffmpeg.avformat_new_stream(_output, null);
                if (target == null) throw new OutOfMemoryException();
                _outputs.Add(i, target->index);
                target->disposition = stream->disposition;
                NativeVideo.Check(ffmpeg.av_dict_copy(&target->metadata, stream->metadata, 0), "轨道元数据");
                ffmpeg.av_dict_set(&target->metadata, "DURATION", null, 0);
                if (type == AVMediaType.AVMEDIA_TYPE_AUDIO && profile.AudioCodec != AudioCodec.Copy)
                {
                    var session = new AudioEncoderSession();
                    _encoders.Add(i, session);
                    session.Open(stream, target, _output, profile);
                }
                else
                {
                    if (ffmpeg.avformat_query_codec(_output->oformat, stream->codecpar->codec_id, ffmpeg.FF_COMPLIANCE_NORMAL) == 0)
                        throw new NotSupportedException(type == AVMediaType.AVMEDIA_TYPE_SUBTITLE
                            ? $"输出容器不支持 {ffmpeg.avcodec_get_name(stream->codecpar->codec_id)} 字幕，请改用 MKV 或关闭字幕复制。"
                            : $"输出容器不支持复制 {ffmpeg.avcodec_get_name(stream->codecpar->codec_id)}，请改用 MKV 或转为 AAC。");
                    NativeVideo.Check(ffmpeg.avcodec_parameters_copy(target->codecpar, stream->codecpar), "轨道参数复制");
                    target->codecpar->codec_tag = 0;
                    target->time_base = stream->time_base;
                }
            }
            if (audio && (profile.AudioTrack > ordinal || ordinal > 0 && profile.AudioTrack == 0 && best < 0))
                throw new InvalidDataException($"无法选择音轨 {profile.AudioTrack}，输入共 {ordinal} 条音轨。");
            if (_outputs.Count == 0) _eof = true;
            PipelineLog.Info($"附加轨道：{_outputs.Count} 条，重编码 {_encoders.Count} 条。");
        }

        internal void PumpTo(long targetUs, bool final = false)
        {
            while (!_eof)
            {
                if (!_ready)
                {
                    var result = ffmpeg.av_read_frame(_input, _pending);
                    if (result == ffmpeg.AVERROR_EOF) { _eof = true; return; }
                    NativeVideo.Check(result, "读取附加轨道");
                    if (!_outputs.ContainsKey(_pending->stream_index))
                    {
                        // Sparse subtitles or a short audio track must not scan the entire
                        // remaining video while the encoder is still on the first GOP.
                        var skipped = _input->streams[_pending->stream_index];
                        bool ahead = skipped->codecpar->codec_type == AVMediaType.AVMEDIA_TYPE_VIDEO &&
                            _pending->dts != ffmpeg.AV_NOPTS_VALUE &&
                            Micros(_pending->dts, skipped->time_base) - _originUs > targetUs + (final ? 1_000_000 : 0);
                        ffmpeg.av_packet_unref(_pending);
                        if (ahead) return;
                        continue;
                    }
                    _ready = true;
                }
                int index = _pending->stream_index;
                var source = _input->streams[index];
                var stamp = _pending->pts == ffmpeg.AV_NOPTS_VALUE ? _pending->dts : _pending->pts;
                if (stamp != ffmpeg.AV_NOPTS_VALUE && Micros(stamp, source->time_base) - _originUs >= targetUs) return;
                var offset = ffmpeg.av_rescale_q(_originUs, ffmpeg.av_get_time_base_q(), source->time_base);
                if (_pending->pts != ffmpeg.AV_NOPTS_VALUE) _pending->pts -= offset;
                if (_pending->dts != ffmpeg.AV_NOPTS_VALUE) _pending->dts -= offset;
                if (_encoders.TryGetValue(index, out var encoder)) encoder.Send(_pending);
                else
                {
                    var output = _output->streams[_outputs[index]];
                    ffmpeg.av_packet_rescale_ts(_pending, source->time_base, output->time_base);
                    _pending->stream_index = output->index;
                    NativeVideo.Check(ffmpeg.av_interleaved_write_frame(_output, _pending), "写入复制轨道");
                }
                ffmpeg.av_packet_unref(_pending);
                _ready = false;
            }
        }

        internal void Finish(long boundUs)
        {
            PumpTo(boundUs, final: true);
            foreach (var encoder in _encoders.Values) encoder.Send(null);
        }

        public void Dispose()
        {
            foreach (var encoder in _encoders.Values) encoder.Dispose();
            _encoders.Clear();
            var packet = _pending;
            var input = _input;
            _pending = null;
            _input = null;
            ffmpeg.av_packet_free(&packet);
            ffmpeg.avformat_close_input(&input);
        }
    }

    private sealed class AudioEncoderSession : IDisposable
    {
        private AVCodecContext* _decoder, _encoder;
        private AVFilterGraph* _graph;
        private AVFilterContext* _source, _sink;
        private AVFrame* _decoded, _filtered;
        private AVPacket* _packet;
        private AVFormatContext* _output;
        private AVStream* _target;
        private double _gain;

        internal void Open(AVStream* source, AVStream* target, AVFormatContext* output, VideoTranscodeOptions profile)
        {
            _output = output;
            _target = target;
            _gain = profile.AudioGainDb;
            var decoder = ffmpeg.avcodec_find_decoder(source->codecpar->codec_id);
            var name = AudioEncoder(profile.AudioCodec);
            var codec = ffmpeg.avcodec_find_encoder_by_name(name);
            if (decoder == null || codec == null) throw new NotSupportedException($"缺少音频解码器或编码器 {name}。");
            _decoder = ffmpeg.avcodec_alloc_context3(decoder);
            _encoder = ffmpeg.avcodec_alloc_context3(codec);
            _packet = ffmpeg.av_packet_alloc();
            _decoded = ffmpeg.av_frame_alloc();
            _filtered = ffmpeg.av_frame_alloc();
            if (_decoder == null || _encoder == null || _decoded == null || _filtered == null || _packet == null)
                throw new OutOfMemoryException();
            NativeVideo.Check(ffmpeg.avcodec_parameters_to_context(_decoder, source->codecpar), "音频解码参数");
            _decoder->pkt_timebase = source->time_base;
            NativeVideo.Check(ffmpeg.avcodec_open2(_decoder, decoder, null), "打开音频解码器");
            _encoder->sample_rate = _decoder->sample_rate;
            void* rates = null;
            int count = 0;
            NativeVideo.Check(ffmpeg.avcodec_get_supported_config(null, codec, AVCodecConfig.AV_CODEC_CONFIG_SAMPLE_RATE,
                0, &rates, &count), "查询采样率");
            if (rates != null && !new ReadOnlySpan<int>(rates, count).Contains(_encoder->sample_rate))
                _encoder->sample_rate = 48000;
            _encoder->time_base = new() { num = 1, den = _encoder->sample_rate };
            void* formats = null;
            NativeVideo.Check(ffmpeg.avcodec_get_supported_config(null, codec, AVCodecConfig.AV_CODEC_CONFIG_SAMPLE_FORMAT,
                0, &formats, &count), "查询采样格式");
            _encoder->sample_fmt = formats == null ? AVSampleFormat.AV_SAMPLE_FMT_FLTP : *(AVSampleFormat*)formats;
            if (name == "flac") _encoder->sample_fmt = AVSampleFormat.AV_SAMPLE_FMT_S32;
            if (_decoder->ch_layout.order == AVChannelOrder.AV_CHANNEL_ORDER_UNSPEC)
                ffmpeg.av_channel_layout_default(&_encoder->ch_layout, _decoder->ch_layout.nb_channels);
            else NativeVideo.Check(ffmpeg.av_channel_layout_copy(&_encoder->ch_layout, &_decoder->ch_layout), "复制声道布局");
            _encoder->bit_rate = Math.Clamp(profile.AudioBitrateKbps, 32, 512) * 1000L;
            if ((output->oformat->flags & ffmpeg.AVFMT_GLOBALHEADER) != 0)
                _encoder->flags |= ffmpeg.AV_CODEC_FLAG_GLOBAL_HEADER;
            NativeVideo.Check(ffmpeg.avcodec_open2(_encoder, codec, null), $"打开音频编码器 {name}");
            target->time_base = _encoder->time_base;
            NativeVideo.Check(ffmpeg.avcodec_parameters_from_context(target->codecpar, _encoder), "音频流参数");
        }

        private void CreateGraph()
        {
            _graph = ffmpeg.avfilter_graph_alloc();
            if (_graph == null) throw new OutOfMemoryException();
            _graph->nb_threads = 1;
            _source = ffmpeg.avfilter_graph_alloc_filter(_graph, ffmpeg.avfilter_get_by_name("abuffer"), "audio_in");
            _sink = ffmpeg.avfilter_graph_alloc_filter(_graph, ffmpeg.avfilter_get_by_name("abuffersink"), "audio_out");
            if (_source == null || _sink == null) throw new OutOfMemoryException();
            var tb = _decoder->pkt_timebase;
            byte* layout = stackalloc byte[256];
            NativeVideo.Check(ffmpeg.av_channel_layout_describe(&_decoded->ch_layout, layout, 256), "输入声道布局");
            var args = $"time_base={tb.num}/{tb.den}:sample_rate={_decoded->sample_rate}:sample_fmt={ffmpeg.av_get_sample_fmt_name((AVSampleFormat)_decoded->format)}:channel_layout={PtrToString(layout)}";
            NativeVideo.Check(ffmpeg.avfilter_init_str(_source, args), "配置音频输入");
            NativeVideo.Check(ffmpeg.avfilter_init_str(_sink, null), "配置音频输出");
            NativeVideo.Check(ffmpeg.av_channel_layout_describe(&_encoder->ch_layout, layout, 256), "声道布局");
            var gain = _gain.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
            BindGraph(_graph, _source, _sink, $"volume={gain}dB,aformat=sample_fmts={ffmpeg.av_get_sample_fmt_name(_encoder->sample_fmt)}:sample_rates={_encoder->sample_rate}:channel_layouts={PtrToString(layout)}");
            if (_encoder->frame_size > 0) ffmpeg.av_buffersink_set_frame_size(_sink, (uint)_encoder->frame_size);
        }

        internal void Send(AVPacket* packet)
        {
            NativeVideo.Check(ffmpeg.avcodec_send_packet(_decoder, packet), "音频解码提交");
            int result;
            while ((result = ffmpeg.avcodec_receive_frame(_decoder, _decoded)) >= 0)
            {
                if (_decoded->ch_layout.order == AVChannelOrder.AV_CHANNEL_ORDER_UNSPEC)
                    ffmpeg.av_channel_layout_default(&_decoded->ch_layout, _decoded->ch_layout.nb_channels);
                if (_graph == null) CreateGraph();
                NativeVideo.Check(ffmpeg.av_buffersrc_add_frame(_source, _decoded), "提交音频滤镜");
                Drain();
            }
            if (result != NativeVideo.Again && result != ffmpeg.AVERROR_EOF) NativeVideo.Check(result, "音频解码");
            if (packet != null) return;
            if (_graph != null)
            {
                NativeVideo.Check(ffmpeg.av_buffersrc_add_frame(_source, null), "音频滤镜 EOF");
                Drain();
            }
            Encode(null);
        }

        private void Drain()
        {
            int result;
            while ((result = ffmpeg.av_buffersink_get_frame(_sink, _filtered)) >= 0)
            {
                _filtered->pts = ffmpeg.av_rescale_q(_filtered->pts, _sink->inputs[0]->time_base, _encoder->time_base);
                Encode(_filtered);
                ffmpeg.av_frame_unref(_filtered);
            }
            if (result != NativeVideo.Again && result != ffmpeg.AVERROR_EOF) NativeVideo.Check(result, "音频滤镜输出");
        }

        private void Encode(AVFrame* frame)
        {
            NativeVideo.Check(ffmpeg.avcodec_send_frame(_encoder, frame), "音频编码提交");
            int result;
            while ((result = ffmpeg.avcodec_receive_packet(_encoder, _packet)) >= 0)
            {
                ffmpeg.av_packet_rescale_ts(_packet, _encoder->time_base, _target->time_base);
                _packet->stream_index = _target->index;
                NativeVideo.Check(ffmpeg.av_interleaved_write_frame(_output, _packet), "写音频包");
            }
            if (result != NativeVideo.Again && result != ffmpeg.AVERROR_EOF) NativeVideo.Check(result, "音频编码输出");
        }

        public void Dispose()
        {
            var graph = _graph;
            var decoded = _decoded;
            var filtered = _filtered;
            var packet = _packet;
            var decoder = _decoder;
            var encoder = _encoder;
            ffmpeg.avfilter_graph_free(&graph);
            ffmpeg.av_frame_free(&decoded);
            ffmpeg.av_frame_free(&filtered);
            ffmpeg.av_packet_free(&packet);
            ffmpeg.avcodec_free_context(&decoder);
            ffmpeg.avcodec_free_context(&encoder);
        }
    }
}
