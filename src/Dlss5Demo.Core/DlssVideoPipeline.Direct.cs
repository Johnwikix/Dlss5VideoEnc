using System.Diagnostics;
using FFmpeg.AutoGen;

namespace Dlss5Demo.Core;

public static unsafe partial class DlssVideoPipeline
{
    // Without an enhancement stage the decoder's ref-counted frame can go directly
    // into libavfilter. Two-pass encoding reopens the input instead of caching RGBA.
    private static TranscodeResult RunDirect(string input, string output, TranscodeOptions options, VideoInfo video,
        IProgress<TranscodeProgress>? progress, CancellationToken token)
    {
        var profile = options.Video;
        PipelineLog.Info("DLSS NR 已关闭，跳过增强，直接使用解码帧。");
        if (video.IsHdr && profile.PreserveHdr && profile.VideoCodec is VideoCodec.H264 or VideoCodec.Mpeg4 or VideoCodec.Gif)
        {
            PipelineLog.Info("当前编码格式不保留 HDR，转为 BT.709 SDR。");
            profile = profile with { PreserveHdr = false };
            options = options with { Video = profile };
        }
        bool twoPass = profile.TwoPassEnabled && IsTwoPassSupported(profile);
        var clock = Stopwatch.StartNew();
        long total = options.MaxFrames is int limit ? Math.Min(limit, video.FrameCount > 0 ? video.FrameCount : limit) : video.FrameCount;
        var stats = twoPass ? Path.Combine(Path.GetTempPath(), $"dlss5-{Guid.NewGuid():N}") : null;
        PipelineLog.Info($"原生帧转码：{EncoderName(options)} · {profile.AudioCodec} · {(twoPass ? "两遍" : "单遍")}");
        try
        {
            if (twoPass) RunPass(1);
            var frames = RunPass(twoPass ? 2 : 0);
            clock.Stop();
            progress?.Report(new(frames, frames, frames / clock.Elapsed.TotalSeconds, clock.Elapsed));
            return new TranscodeResult
            {
                OutputPath = output, FramesProcessed = frames, OutputBytes = new FileInfo(output).Length,
                Elapsed = clock.Elapsed, AverageFps = frames / clock.Elapsed.TotalSeconds,
            };
        }
        finally
        {
            if (stats != null)
                foreach (var suffix in new[] { "", ".temp", ".mbtree", ".mbtree.temp", ".cutree", ".cutree.temp" })
                    try { File.Delete(stats + suffix); }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                    { PipelineLog.Info($"两遍编码日志清理失败：{error.Message}"); }
        }

        long RunPass(int pass)
        {
            token.ThrowIfCancellationRequested();
            if (pass != 0) PipelineLog.Info($"软件两遍编码：第 {pass} 遍");
            using var decoder = new FrameDecoder(input, options, video, false, token);
            if (!decoder.ReadFrame(default, native: true)) throw new InvalidDataException("输入视频未解码出任何画面。");
            var first = decoder.Current;
            var timeBase = decoder.TimeBase;
            var origin = first->pts == ffmpeg.AV_NOPTS_VALUE ? 0 : first->pts;
            var highDepth = profile.PreserveHdr && (video.IsHdr || video.PixelFormat.Contains("10", StringComparison.Ordinal));
            using var encoder = new RawVideoEncoder(input, output, options, video, video.Width, video.Height,
                highDepth, token, pass: pass, passLog: stats,
                native: first, sourceStream: decoder.VideoStream, originUs: Micros(origin, timeBase));
            long count = 0, next = 0;
            var reportAt = TimeSpan.Zero;
            var estimate = total > 0 ? total : (long)Math.Round(video.DurationSeconds * video.Fps);
            var rate = ParseRate(video.FrameRate);
            var duration = Math.Max(1, ffmpeg.av_rescale_q(1, new() { num = rate.den, den = rate.num }, timeBase));
            try
            {
                do
                {
                    var frame = decoder.Current;
                    frame->pts = frame->pts == ffmpeg.AV_NOPTS_VALUE ? next : frame->pts - origin;
                    if (frame->duration <= 0) frame->duration = duration;
                    next = frame->pts + frame->duration;
                    encoder.WriteNative(frame);
                    count++;
                    if (clock.Elapsed >= reportAt)
                    {
                        var elapsed = clock.Elapsed;
                        var done = twoPass && estimate > 0 ? (count + (pass == 2 ? estimate : 0)) / 2 : count;
                        progress?.Report(new(done, estimate, done / Math.Max(.001, elapsed.TotalSeconds), elapsed));
                        reportAt = elapsed + ProgressInterval;
                    }
                } while (decoder.ReadFrame(default, native: true));
                CheckDecodedFrameCount(count, total);
                encoder.Complete();
                return count;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested && pass != 1)
            {
                encoder.FinishCancelledOutput(output);
                throw;
            }
        }
    }

    private sealed class PreviewScaler : IDisposable
    {
        private SwsContext* _context;
        private AVFrame* _preview;

        internal ReadOnlySpan<byte> Convert(AVFrame* frame, ITranscodePreviewSink sink, out int width, out int height)
        {
            var ratio = sink.MaxFrameWidth > 0 && sink.MaxFrameHeight > 0
                ? Math.Min(1, Math.Min((double)sink.MaxFrameWidth / frame->width, (double)sink.MaxFrameHeight / frame->height))
                : 1;
            width = Math.Max(1, (int)(frame->width * ratio));
            height = Math.Max(1, (int)(frame->height * ratio));
            if (_preview == null)
            {
                _context = ffmpeg.sws_alloc_context();
                _preview = ffmpeg.av_frame_alloc();
                if (_context == null || _preview == null) throw new OutOfMemoryException();
                // 预览只需要快速下采样（与 TranscodePreviewBuffer 的最近邻策略一致），
                // 默认单线程高质量缩放会让无 NR 直转路径在预览开启时慢 3~4 倍。
                _context->flags = (uint)SwsFlags.SWS_POINT;
                _context->threads = 0;
                _preview->format = (int)AVPixelFormat.AV_PIX_FMT_RGBA;
                _preview->width = width;
                _preview->height = height;
                NativeVideo.Check(ffmpeg.av_frame_get_buffer(_preview, 1), "预览帧");
            }
            NativeVideo.Check(ffmpeg.sws_scale_frame(_context, _preview, frame), "预览转换");
            return new ReadOnlySpan<byte>(_preview->data[0], checked(width * height * 4));
        }

        public void Dispose()
        {
            var frame = _preview;
            ffmpeg.av_frame_free(&frame);
            if (_context != null) ffmpeg.sws_freeContext(_context);
        }
    }
}
