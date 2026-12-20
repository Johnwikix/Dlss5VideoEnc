using FFmpeg.AutoGen;
using System.Runtime.InteropServices;

namespace Dlss5Demo.Core;

/// <summary>只加载 runtime 中一套 ABI 匹配的共享库，句柄保持到进程结束。</summary>
internal static unsafe class NativeVideo
{
    private static readonly Lazy<nint[]> Libraries = new(() =>
    {
        string[] names = ["avutil-61.dll", "swresample-7.dll", "swscale-10.dll", "avcodec-63.dll", "avformat-63.dll", "avfilter-12.dll"];
        var handles = new nint[names.Length];
        for (int i = 0; i < names.Length; i++) handles[i] = NativeLibrary.Load(File.Exists(Path.Combine(DemoPaths.RuntimeDir, names[i]))
            ? Path.Combine(DemoPaths.RuntimeDir, names[i]) : Path.Combine(AppContext.BaseDirectory, names[i]));
        ffmpeg.RootPath = File.Exists(Path.Combine(DemoPaths.RuntimeDir, "avutil-61.dll")) ? DemoPaths.RuntimeDir : AppContext.BaseDirectory;
        return handles;
    });
    private static readonly av_log_set_callback_callback LogCallback = Log;

    private static unsafe void Log(void* context, int level, string format, byte* arguments)
    {
        // 自定义回调不会自动应用 av_log_set_level，必须先过滤级别，
        // 避免 FFmpeg 的 debug/verbose 日志（每片数千行）拖慢转码并刷爆日志文件。
        if (level > ffmpeg.av_log_get_level()) return;
        try
        {
            byte* line = stackalloc byte[1024];
            var prefix = 1;
            ffmpeg.av_log_format_line(context, level, format, arguments, line, 1024, &prefix);
            var message = Marshal.PtrToStringUTF8((nint)line)?.Trim();
            if (!string.IsNullOrEmpty(message)) PipelineLog.Info("[ffmpeg] " + message);
        }
        catch
        {
            // FFmpeg 日志不得反向影响解码/滤镜线程（GUI 进程没有有效 stderr）。
        }
    }

    internal static void Initialize()
    {
        _ = Libraries.Value;
        _ = ffmpeg.av_version_info();
        // 与旧 ffmpeg.exe 子进程的 -loglevel error 对齐，避免 libavfilter 的 info 级日志泄漏到控制台。
        // 必须接管日志输出：GUI（WinExe）进程的 stderr 不可用，默认回调写 stderr 会在
        // FFmpeg 报告错误时触发 UCRT 无效参数终止整个进程。
        ffmpeg.av_log_set_callback(LogCallback);
        ffmpeg.av_log_set_level(ffmpeg.AV_LOG_ERROR);
    }
    internal static void Check(int result, string action)
    {
        if (result >= 0) return;
        byte* error = stackalloc byte[512];
        ffmpeg.av_strerror(result, error, 512);
        throw new InvalidOperationException($"{action}: {Marshal.PtrToStringUTF8((nint)error)} ({result})");
    }
    internal const int Again = -11;
}

internal abstract class InterpolationFrameStream : Stream
{
    internal abstract void Complete();
    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
