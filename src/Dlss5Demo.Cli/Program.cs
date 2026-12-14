using System.Diagnostics;
using Dlss5Demo.Core;

if (RtxVideoWorker.TryServe(args)) return 0;

try { return await RunAsync(args); }
catch (Exception error) { Console.Error.WriteLine(error.Message); return 1; }

static async Task<int> RunAsync(string[] args)
{
    // 位置参数全部视为输入（文件或目录；目录展开受支持扩展名的视频）。
    // 输出统一用 --output（仅单输入）或 --output-dir（多输入，默认源文件同目录）自动命名。
    // 每个 flag 都带一个值：预扫描时成对跳过，避免 flag 值被误认成输入路径。
    var positional = new List<string>();
    for (var index = 0; index < args.Length; index++)
    {
        if (args[index].StartsWith("--", StringComparison.Ordinal)) { index++; continue; }
        positional.Add(args[index]);
    }
    int? maxFrames = null;
    var options = new DlssNrOptions();
    var videoArgs = new TranscodeArguments();
    var superResolutionScale = 1;
    var superResolutionQuality = 4;
    var previewEnabled = true;
    var nrFirst = true;
    bool? requestedNr = null;
    var enableInterpolation = false;
    var gpuFrames = true;
    var gpuEnhancement = true;
    var interpolationMultiplier = 2;
    var interpolationBackend = FrameInterpolationBackend.NvidiaOpticalFlow;
    var rifeModel = RifeModel.Lite;
    var nrQueue = true;
    var gpuVsrEncoding = true;
    var decodeMode = VideoDecodeMode.Auto;
    var decodeDevice = 0;
    var hdrMode = "auto";
    var imageFormat = "png";
    string? nrRuntime = null;
    string? nvidiaOption = null;
    string? outputOverride = null;
    string? outputDir = null;

    for (var index = 0; index < args.Length; index++)
    {
        var key = args[index].ToLowerInvariant();
        if (!key.StartsWith("--", StringComparison.Ordinal)) continue;
        if (index + 1 == args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
            throw new ArgumentException($"{key} 缺少参数。");
        if (args[index].ToLowerInvariant() is "--temporal" or "--gpu-temporal" or "--continuous-history" or
            "--motion-guidance" or "--fine-motion" or "--nr-queue" or "--nr-runtime") nvidiaOption = args[index];
        if (videoArgs.TryApply(key, args[index + 1]))
        {
            index++;
            continue;
        }
        if (NrArguments.TryApply(key, args[index + 1], ref options))
        {
            nvidiaOption = args[index];
            index++;
            continue;
        }
        switch (key)
        {
            case "--frames": maxFrames = int.Parse(args[++index]); break;
            case "--temporal": options = options with { TemporalStabilization = args[++index] != "0" }; break;
            case "--gpu-temporal": options = options with { UseGpuTemporalProcessing = args[++index] != "0" }; break;
            case "--continuous-history": options = options with { ContinuousHistory = args[++index] != "0" }; break;
            case "--motion-guidance": options = options with { MotionGuidance = args[++index] != "0" }; break;
            case "--fine-motion": options = options with { FineMotion = args[++index] != "0" }; break;
            case "--two-pass": videoArgs.TwoPass = args[++index] switch { "1" => true, "0" => false, _ => throw new ArgumentException("--two-pass 需要 0 或 1。") }; break;
            case "--sr": superResolutionScale = RtxVideoSuperResolutionHost.NormalizeScale(int.Parse(args[++index])); break;
            case "--sr-quality": superResolutionQuality = Math.Clamp(int.Parse(args[++index]), 1, 4); break;
            case "--preview": previewEnabled = args[++index] != "0"; break;
            case "--nr-before-sr": nrFirst = args[++index] != "0"; break;
            case "--nr": requestedNr = args[++index] != "0"; break;
            case "--nr-runtime": nrRuntime = args[++index]; break;
            case "--interpolation-backend": interpolationBackend = FrameInterpolationBackends.Parse(args[++index]); break;
            case "--rife-model": rifeModel = Enum.Parse<RifeModel>(args[++index], true); break;
            case "--gpu-frames": gpuFrames = args[++index] != "0"; break;
            case "--gpu-enhancement": gpuEnhancement = args[++index] != "0"; break;
            case "--interpolate": enableInterpolation = args[++index] != "0"; break;
            case "--interpolation-multiplier": interpolationMultiplier = int.Parse(args[++index]); break;
            case "--nr-queue": nrQueue = args[++index] != "0"; break;
            case "--sr-gpu-encode": gpuVsrEncoding = args[++index] != "0"; break;
            case "--decoder": decodeMode = VideoDecodeModes.Parse(args[++index]); break;
            case "--decode-device": decodeDevice = int.Parse(args[++index]); break;
            case "--hdr": hdrMode = args[++index].ToLowerInvariant(); break;
            case "--image-format": imageFormat = args[++index].ToLowerInvariant(); break;
            case "--output": outputOverride = args[++index]; break;
            case "--output-dir": outputDir = args[++index]; break;
            default: throw new ArgumentException($"未知参数 {key}。");
        }
    }

    if (hdrMode is not ("auto" or "force" or "sdr"))
        throw new ArgumentException("--hdr 只能是 auto、force 或 sdr。");
    if (imageFormat is not ("png" or "jpg" or "jpeg"))
        throw new ArgumentException("--image-format 只能是 png 或 jpg。");

    var inputs = ExpandInputs(positional);
    if (inputs.Count == 0)
    {
        Console.WriteLine("用法: Dlss5TestCli <输入文件|目录>... [--output 输出(单输入)] [--output-dir 输出目录] [flags]");
        Console.WriteLine("NR 后端: --nr-backend nvidia|amd|intel（AMD RDNA4 / Intel Arc 140V / B570 / B580 实验性，SDR 单遍）");
        Console.WriteLine("纯 CPU: --cpu 1 --encoder libx264 --quality 19 --preset p5 --container mkv --fit 1920x1080 --fps 30");
        Console.WriteLine("编码约束: --profile auto|baseline|main|high|main10 --level 4.1 --tier auto|main|high --gop 120 --bframes 3");
        Console.WriteLine("码率: --bitrate 4000 --two-pass 1 · 音轨: --audio-track default|all|序号 --audio copy|aac|mp3|opus|vorbis|flac|ac3|none --audio-bitrate 192 --gain 0 --subtitles 1");
        Console.WriteLine("NR 模型: --nr-preset auto|a|b（默认 a；a=310.8 旧模型，b=310.9.16 轻量模型）");
        Console.WriteLine("NR 输出增强 --nr-gain 0..2 · 自定义 B 权重 --nr-weights-b 文件.diff");
        Console.WriteLine("模型强度 --intensity 0..5 · --nr-pass2-intensity 0..5");
        Console.WriteLine("从第 2 遍连续编号，如 --nr-pass2 b --nr-pass3 a --nr-pass3-style 1。预设可选 auto|a|b，off 截止到上一遍。");
        Console.WriteLine("--nr-pass2-tone 0..5 · --nr-pass2-structure 0..5 · --nr-pass2-skin 0..5 · --nr-pass2-mask 0|1");
        Console.WriteLine("示例: Dlss5TestCli a.mp4 b.mkv --frames 60 · Dlss5TestCli F:\\Captures --output-dir F:\\Out");
        return 1;
    }

    Console.OutputEncoding = System.Text.Encoding.UTF8;
    PipelineLog.Sink = message => Console.WriteLine($"[pipeline] {message}");
    Console.WriteLine($"输入: {inputs.Count} 个文件（批量模式，顺序处理）");
    if (outputOverride != null && (inputs.Count != 1 || outputDir != null))
        throw new ArgumentException("--output 仅用于单个输入，不能与 --output-dir 同用。");
    if (videoArgs.NrBackend != NrBackend.Nvidia && nvidiaOption != null)
        throw new ArgumentException($"{nvidiaOption} 仅适用于 NVIDIA NR。");
    var (profile, enableNr, decoder) = videoArgs.Resolve(outputOverride, requestedNr, decodeMode, hdrMode, enableInterpolation || superResolutionScale > 1);
    var encoder = VideoCodecNames.Encoder(profile);
    Console.WriteLine($"编码器: {encoder} · 解码: {decoder} · NR: {enableNr}");
    var runtimeDllPath = enableNr && videoArgs.NrBackend == NrBackend.Nvidia ? NrRuntimeCatalog.ResolveArgument(nrRuntime) : "";
    if (videoArgs.NrBackend != NrBackend.Nvidia)
        Console.WriteLine($"实验性 NR: {videoArgs.NrBackend} · {ExperimentalNr.DirectoryFor(videoArgs.NrBackend)}");
    else
    {
        Console.WriteLine($"宿主: {DemoPaths.HostDllPath}");
        Console.WriteLine($"运行库: {runtimeDllPath}");
        Console.WriteLine($"运行库配置: {DemoPaths.RuntimeProfile ?? "default"}");
    }

    if (enableNr && videoArgs.NrBackend == NrBackend.Nvidia)
    {
        var adapters = DlssNrHost.EnumerateAdapters(DemoPaths.HostDllPath);
        foreach (var adapter in adapters)
            Console.WriteLine($"适配器: {adapter.Description} ({adapter.DedicatedVideoMemory / (1024 * 1024)} MiB)");
        if (adapters.Count == 0)
            throw new InvalidOperationException("未检测到可用于 DLSS 的 NVIDIA D3D12 GPU。");
    }

    // Ctrl+C：取消当前文件并跳过剩余项（NGX 管线全局串行，取消后仍逐项收尾清理）。
    using var batchCancellation = new CancellationTokenSource();
    Console.CancelKeyPress += (_, eventArgs) =>
    {
        eventArgs.Cancel = true;
        Console.WriteLine("\n收到 Ctrl+C，正在取消当前文件并跳过剩余项…");
        batchCancellation.Cancel();
    };

    var extension = "." + profile.Container.ToString().ToLowerInvariant();
    var previewSink = new CountingPreviewSink();
    var transcodeOptions = new TranscodeOptions
    {
        HostDllPath = DemoPaths.HostDllPath,
        RuntimeDllPath = runtimeDllPath,
        LogPath = DemoPaths.LogPath,
        Dlss = options,
        EnableNr = enableNr, NrBackend = videoArgs.NrBackend,
        DecodeMode = decoder,
        DecodeDeviceIndex = decodeDevice,
        EnableInterpolation = enableInterpolation,
        UseGpuFramePipeline = gpuFrames,
        UseGpuEnhancementPipeline = gpuEnhancement,
        InterpolationMultiplier = interpolationMultiplier,
        InterpolationBackend = interpolationBackend,
        InterpolationModel = rifeModel,
        VideoEncoder = encoder,
        Quality = profile.Quality,
        MaxFrames = maxFrames,
        SuperResolutionScale = superResolutionScale,
        SuperResolutionQuality = superResolutionQuality,
        NrBeforeSuperResolution = nrFirst,
        UseAsyncNrQueue = nrQueue,
        UseGpuVsrEncoding = gpuVsrEncoding,
        EnablePreviewFrames = previewEnabled,
        PreviewSink = previewSink,
        Video = profile,
    };

    var batchStopwatch = Stopwatch.StartNew();
    int done = 0, failed = 0, skipped = 0;
    for (var index = 0; index < inputs.Count; index++)
    {
        var input = inputs[index];
        var name = Path.GetFileName(input);
        if (batchCancellation.IsCancellationRequested)
        {
            Console.WriteLine($"[{index + 1}/{inputs.Count}] 跳过: {name}");
            skipped++;
            continue;
        }
        Console.WriteLine($"\n[{index + 1}/{inputs.Count}] 输入: {input}");
        string output;
        try
        {
            output = ResolveOutput(input);
            Console.WriteLine($"输出: {output}");
            var video = MediaProbe.Probe(input);
            if (StillImage.IsImageFile(input))
                Console.WriteLine($"图片: {video.Codec} {video.Width}x{video.Height}（静态图，单帧 NR）");
            else
                Console.WriteLine(
                    $"视频: {video.Codec} {video.Width}x{video.Height} {video.PixelFormat} @{video.FrameRate} " +
                    $"{video.FrameCount} 帧 / {video.DurationSeconds:F2}s，音频 {(video.HasAudio ? video.AudioCodec : "无")}");
        }
        catch (Exception error)
        {
            failed++;
            Console.WriteLine($"[失败] {name}: 准备失败 - {error.Message.Split('\n')[0]}");
            continue;
        }

        try
        {
            var progress = new Progress<TranscodeProgress>(update =>
            {
                Console.WriteLine(
                    $"  [{name}] 进度 {update.FramesDone}/{update.TotalFrames} " +
                    $"({update.FramesDone * 100.0 / Math.Max(update.TotalFrames, 1):F1}%) " +
                    $"{update.Fps:F1} fps，已用 {update.Elapsed.TotalSeconds:F1}s");
            });
            var result = await DlssVideoPipeline.RunAsync(input, output, transcodeOptions, progress, batchCancellation.Token);
            done++;
            Console.WriteLine(
                $"完成: {result.FramesProcessed} 帧，平均 {result.AverageFps:F1} fps，" +
                $"耗时 {result.Elapsed.TotalSeconds:F1}s，输出 {result.OutputBytes / (1024.0 * 1024.0):F1} MiB → {result.OutputPath}");
            if (enableInterpolation)
                Console.WriteLine($"补帧输出: {result.FramesProcessed * interpolationMultiplier} 帧（{interpolationMultiplier}×；处理速度按源帧统计）");
        }
        catch (OperationCanceledException error)
        {
            skipped += inputs.Count - index - 1;
            if (error is TranscodeCanceledException clip) Console.WriteLine($"已保留片段：{clip.OutputPath}");
            Console.WriteLine($"[取消] {name} · 队列停止");
            break;
        }
        catch (Exception error)
        {
            failed++;
            Console.WriteLine($"[失败] {name}: {error.Message.Split('\n')[0]}");
        }
    }

    batchStopwatch.Stop();
    Console.WriteLine($"\n批量结束: 成功 {done} / 失败 {failed} / 跳过 {skipped} · 总耗时 {batchStopwatch.Elapsed.TotalSeconds:F1}s");
    Console.WriteLine($"同步预览: {previewSink.Pairs} 对帧，尺寸不一致 {previewSink.MismatchedSizes} 次");
    DlssVideoPipeline.ReleaseGpuResources();
    return batchCancellation.IsCancellationRequested ? 130 : failed > 0 ? 1 : 0;

    static List<string> ExpandInputs(List<string> positional)
    {
        var inputs = new List<string>();
        foreach (var candidate in positional)
        {
            var path = candidate.Trim().Trim('"');
            if (Directory.Exists(path))
            {
                inputs.AddRange(Directory.EnumerateFiles(path, "*", SearchOption.TopDirectoryOnly)
                    .Where(file => VideoCatalog.InputExtensions.Contains(Path.GetExtension(file)))
                    .OrderBy(file => file, StringComparer.OrdinalIgnoreCase));
            }
            else
            {
                inputs.Add(path);
            }
        }
        return inputs;
    }

    string ResolveOutput(string input)
    {
        if (inputs.Count == 1 && !string.IsNullOrWhiteSpace(outputOverride))
            return OutputFileNames.Available(outputOverride);
        var outputExtension = StillImage.IsImageFile(input)
            ? (imageFormat is "jpg" or "jpeg" ? ".jpg" : ".png")
            : extension;
        if (string.IsNullOrWhiteSpace(outputDir)) return OutputFileNames.ForInput(input, outputExtension);
        Directory.CreateDirectory(outputDir);
        return OutputFileNames.ForInput(Path.Combine(outputDir, Path.GetFileName(input)), outputExtension);
    }
}

sealed class CountingPreviewSink : ITranscodePreviewSink
{
    public int MaxFrameWidth => 960;
    public int MaxFrameHeight => 540;
    public long Pairs { get; private set; }
    public long MismatchedSizes { get; private set; }

    public void Publish(ReadOnlySpan<byte> sourceRgba, int sourceWidth, int sourceHeight,
        ReadOnlySpan<byte> processedRgba, int processedWidth, int processedHeight,
        long framesDone, long totalFrames, double sourceFps)
    {
        Pairs++;
        if (sourceRgba.Length != sourceWidth * sourceHeight * 4 ||
            processedRgba.Length != processedWidth * processedHeight * 4)
            MismatchedSizes++;
    }

    public void Publish(ReadOnlySpan<byte> sourceRgba, ReadOnlySpan<byte> processedRgba,
        int width, int height, long framesDone, long totalFrames, double sourceFps)
        => Publish(sourceRgba, width, height, processedRgba, width, height,
            framesDone, totalFrames, sourceFps);
}

file static class VideoCatalog
{
    /// <summary>目录展开接受的全部输入：视频 + 静态图（单帧 NR，输出 PNG/JPEG）。</summary>
    public static readonly HashSet<string> InputExtensions =
        new(VideoInputs.Extensions.Concat(StillImage.Extensions), StringComparer.OrdinalIgnoreCase);
}
