using Dlss5Demo.Core;

namespace Dlss5Demo.App;

/// <summary>无界面批处理模式：与 GUI 共用同一 Core 管线，供自动化验收。</summary>
internal static class Autorun
{
    public static async Task<int> RunAsync(string[] args)
    {
        try { return await ExecuteAsync(args); }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            PipelineLog.Info($"自动转码失败：{error.Message}");
            return 1;
        }
    }

    private static async Task<int> ExecuteAsync(string[] args)
    {
        var input = args[1];
        var output = args[2];
        int? maxFrames = null;
        var videoArgs = new TranscodeArguments();
        bool? requestedNr = null;
        var enableInterpolation = false;
        var gpuFrames = true;
        var gpuEnhancement = true;
        var gpuTemporal = true;
        var interpolationMultiplier = 2;
        var interpolationBackend = FrameInterpolationBackend.NvidiaOpticalFlow;
        var rifeModel = RifeModel.Lite;
        var scale = 1;
        var decodeMode = VideoDecodeMode.Auto;
        var decodeDevice = 0;
        var hdrMode = "auto";
        string? nrRuntime = null;
        string? nvidiaOption = null;
        var nr = new DlssNrOptions();
        for (var index = 3; index < args.Length; index++)
        {
            if (args[index].ToLowerInvariant() is "--temporal" or "--gpu-temporal" or "--continuous-history" or
                "--motion-guidance" or "--fine-motion" or "--nr-queue" or "--nr-runtime") nvidiaOption = args[index];
            if (videoArgs.TryApply(args[index], args.ElementAtOrDefault(index + 1)))
            {
                index++;
                continue;
            }
            if (NrArguments.TryApply(args[index], args.ElementAtOrDefault(index + 1), ref nr))
            {
                nvidiaOption = args[index];
                index++;
                continue;
            }
            if (args[index] == "--frames" && index + 1 < args.Length)
                maxFrames = int.Parse(args[++index]);
            else if (args[index] == "--two-pass")
                videoArgs.TwoPass = true;
            else if (args[index] == "--nr" && index + 1 < args.Length)
                requestedNr = args[++index] != "0";
            else if (args[index] == "--nr-runtime" && index + 1 < args.Length)
                nrRuntime = args[++index];
            else if (args[index] == "--sr" && index + 1 < args.Length)
                scale = RtxVideoSuperResolutionHost.NormalizeScale(int.Parse(args[++index]));
            else if (args[index] == "--interpolation-backend" && index + 1 < args.Length)
                interpolationBackend = FrameInterpolationBackends.Parse(args[++index]);
            else if (args[index] == "--rife-model" && index + 1 < args.Length)
                rifeModel = Enum.Parse<RifeModel>(args[++index], true);
            else if (args[index] == "--gpu-frames" && index + 1 < args.Length)
                gpuFrames = args[++index] != "0";
            else if (args[index] == "--gpu-temporal" && index + 1 < args.Length)
                gpuTemporal = args[++index] != "0";
            else if (args[index] == "--gpu-enhancement" && index + 1 < args.Length)
                gpuEnhancement = args[++index] != "0";
            else if (args[index] == "--interpolate" && index + 1 < args.Length)
                enableInterpolation = args[++index] != "0";
            else if (args[index] == "--interpolation-multiplier" && index + 1 < args.Length)
                interpolationMultiplier = int.Parse(args[++index]);
            else if (args[index] == "--decoder" && index + 1 < args.Length)
                decodeMode = VideoDecodeModes.Parse(args[++index]);
            else if (args[index] == "--decode-device" && index + 1 < args.Length)
                decodeDevice = int.Parse(args[++index]);
            else if (args[index] == "--hdr" && index + 1 < args.Length)
                hdrMode = args[++index].ToLowerInvariant();
            else throw new ArgumentException($"未知参数或缺少值：{args[index]}");
        }

        Console.OutputEncoding = System.Text.Encoding.UTF8;
        var progress = new Progress<TranscodeProgress>(update =>
            Console.WriteLine(
                $"进度 {update.FramesDone}/{update.TotalFrames} " +
                $"({update.FramesDone * 100.0 / Math.Max(update.TotalFrames, 1):F1}%) {update.Fps:F1} fps"));

        if (hdrMode is not ("auto" or "force" or "sdr")) throw new ArgumentException("--hdr 只能是 auto、force 或 sdr。");
        if (videoArgs.NrBackend != NrBackend.Nvidia && nvidiaOption != null)
            throw new ArgumentException($"{nvidiaOption} 仅适用于 NVIDIA NR。");
        var (profile, enableNr, decoder) = videoArgs.Resolve(output, requestedNr, decodeMode, hdrMode, enableInterpolation || scale > 1);
        var result = await DlssVideoPipeline.RunAsync(input, output, new TranscodeOptions
        {
            HostDllPath = DemoPaths.HostDllPath,
            RuntimeDllPath = enableNr && videoArgs.NrBackend == NrBackend.Nvidia ? NrRuntimeCatalog.ResolveArgument(nrRuntime) : "",
            LogPath = DemoPaths.LogPath,
            MaxFrames = maxFrames,
            EnableNr = enableNr, NrBackend = videoArgs.NrBackend,
            DecodeMode = decoder,
            DecodeDeviceIndex = decodeDevice,
            EnableInterpolation = enableInterpolation,
            UseGpuFramePipeline = gpuFrames,
            UseGpuEnhancementPipeline = gpuEnhancement,
            Dlss = nr with { UseGpuTemporalProcessing = gpuTemporal },
            InterpolationMultiplier = interpolationMultiplier,
            InterpolationBackend = interpolationBackend,
            InterpolationModel = rifeModel,
            SuperResolutionScale = scale,
            Video = profile,
            Quality = profile.Quality,
            VideoEncoder = VideoCodecNames.Encoder(profile),
        }, progress);
        Console.WriteLine(
            $"完成: {result.FramesProcessed} 帧，平均 {result.AverageFps:F1} fps，" +
            $"输出 {result.OutputBytes / (1024.0 * 1024.0):F1} MiB → {result.OutputPath}");
        if (enableInterpolation) Console.WriteLine($"补帧输出: {result.FramesProcessed * interpolationMultiplier} 帧（{interpolationMultiplier}×）");
        return 0;
    }
}
