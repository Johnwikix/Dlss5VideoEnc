using System.Runtime.InteropServices;
using FFmpeg.AutoGen;
using Microsoft.Windows.AI.MachineLearning;

namespace Dlss5Demo.Core;

/// <summary>Capabilities of this installation, independent of a particular source file.</summary>
public sealed record VideoCapabilities
{
    public string[] Adapters { get; init; } = [];
    public string[] Encoders { get; init; } = [];
    public string[] TenBitEncoders { get; init; } = [];
    public bool HasRtx { get; init; }
    public bool Nvdec { get; init; }
    public bool OpticalFlow { get; init; }
    public bool FineFlow { get; init; }
    public bool Vsr { get; init; }
    public bool DriverHdr { get; init; }
    public bool Vulkan { get; init; }
    public bool RifeLite { get; init; }
    public bool RifeFull { get; init; }
    public bool CanInterpolate => Vulkan || RifeLite || RifeFull;

    public bool CanEncode(VideoCodec codec, HardwareBackend backend, bool tenBit = false)
    {
        if (backend != HardwareBackend.Software && codec is not (VideoCodec.H264 or VideoCodec.H265 or VideoCodec.Av1))
            return false;
        return (tenBit ? TenBitEncoders : Encoders).Contains(VideoCodecNames.Encoder(new() { VideoCodec = codec, HardwareBackend = backend }));
    }

    internal static bool HasBackend(IEnumerable<GpuAdapter> devices, HardwareBackend backend) => backend switch
    {
        HardwareBackend.Nvidia => devices.Any(a => a.IsNvidia),
        HardwareBackend.Intel => devices.Any(a => a.VendorId == 0x8086),
        HardwareBackend.Amd => devices.Any(a => a.VendorId == 0x1002),
        _ => true,
    };

    internal static bool IsRtx(GpuAdapter adapter) => adapter.IsNvidia &&
        adapter.Description.Contains("RTX", StringComparison.OrdinalIgnoreCase);

    // Called on a worker thread. Opening the actual encoder distinguishes driver support
    // from an encoder name merely being present in the bundled FFmpeg build.
    public static VideoCapabilities Detect(CancellationToken ct = default, bool verifyProviders = false)
    {
        NativeVideo.Initialize();
        IReadOnlyList<GpuAdapter> devices = [];
        Try("DXGI", () => { devices = DlssNrHost.EnumerateHardware(DemoPaths.HostDllPath); return true; });
        bool rtx = devices.Any(IsRtx);
        bool nvidia = HasBackend(devices, HardwareBackend.Nvidia);
        var encoders = new List<string>();
        var tenBit = new List<string>();
        foreach (var backend in Enum.GetValues<HardwareBackend>())
        {
            // FFmpeg can still work without the optional NR host.
            if (devices.Count != 0 && !HasBackend(devices, backend)) continue;
            foreach (var codec in Enum.GetValues<VideoCodec>())
            {
                ct.ThrowIfCancellationRequested();
                if (backend != HardwareBackend.Software && codec > VideoCodec.Av1) continue;
                string name = VideoCodecNames.Encoder(new() { VideoCodec = codec, HardwareBackend = backend });
                if (!Try(name, () => CheckEncoder(name, backend, false))) continue;
                encoders.Add(name);
                if (codec is VideoCodec.H265 or VideoCodec.Av1 or VideoCodec.Vp9 &&
                    Try(name + " 10-bit", () => CheckEncoder(name, backend, true)))
                    tenBit.Add(name);
            }
        }
        bool probeNvidia = nvidia || devices.Count == 0;
        bool decode = probeNvidia && Try("NVDEC", CheckNvdec);
        int grid = 0;
        bool flow = rtx && Try("光流", () =>
        {
            using var session = NvidiaOpticalFlow.TryCreate(640, 360, false);
            grid = session?.GridSize ?? 0;
            return session != null;
        });
        bool hdr = (rtx || devices.Count == 0) && Try("RTX HDR", () =>
        {
            using var session = new DriverHdrMapper(640, 360);
            session.Write(new byte[session.FrameBytes], Stream.Null);
            return true;
        });
        bool liteModel = File.Exists(Path.Combine(DemoPaths.RuntimeDir, "rife_v4.25_lite_v2.onnx"));
        bool fullModel = File.Exists(Path.Combine(DemoPaths.RuntimeDir, "rife_v4.25_v2.onnx"));
        bool rife = (liteModel || fullModel) && (rtx || (devices.Count == 0 && decode)) &&
            OperatingSystem.IsWindowsVersionAtLeast(10, 0, 26100) &&
            (!verifyProviders || HasRifeProvider());
        bool vulkan = probeNvidia && Try("Vulkan 补帧", () =>
        {
            var sample = new VideoInfo { Width = 320, Height = 192, FrameRate = "24/1", Codec = "rawvideo", PixelFormat = "rgba" };
            VulkanFrameInterpolation.ValidateAsync(new(), sample, false, ct).GetAwaiter().GetResult();
            return true;
        });
        bool vsr = (rtx || devices.Count == 0) && File.Exists(DemoPaths.VsrHostDllPath) && File.Exists(DemoPaths.VsrRuntimeDllPath)
            && Try("RTX Video", () =>
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                try
                {
                    using var worker = RtxVideoWorker.Create(DemoPaths.VsrHostDllPath, DemoPaths.VsrRuntimeDllPath,
                        Path.Combine(DemoPaths.DataDir, "vsr-probe.log"), 512, 288, 2, 4, false, 1, "", timeout.Token);
                    using var registration = timeout.Token.Register(worker.Abort);
                    worker.ProcessFrame(0, false);
                    return true;
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return false; }
            });
        return new VideoCapabilities
        {
            Adapters = devices.Select(a => a.Description).Distinct().ToArray(), Encoders = encoders.ToArray(),
            TenBitEncoders = tenBit.ToArray(),
            HasRtx = rtx, Nvdec = decode, OpticalFlow = flow, FineFlow = grid == 1,
            Vsr = vsr, DriverHdr = hdr, Vulkan = vulkan,
            RifeLite = rife && liteModel, RifeFull = rife && fullModel,
        };
    }

    public static bool HasRifeProvider()
    {
        try
        {
            return ExecutionProviderCatalog.GetDefault().FindAllProviders().Any(p =>
                p.Name.Equals("NvTensorRTRTXExecutionProvider", StringComparison.OrdinalIgnoreCase));
        }
        catch (Exception error)
        {
            PipelineLog.Info($"Windows ML 检测失败：{error.Message}");
            return false;
        }
    }

    private static bool Try(string name, Func<bool> check)
    {
        try { return check(); }
        catch (Exception error) when (error is not OperationCanceledException)
        {
            PipelineLog.Info($"{name} 检测失败：{error.Message}");
            return false;
        }
    }

    private static unsafe bool CheckNvdec()
    {
        if (!NativeLibrary.TryLoad("nvcuvid.dll", typeof(VideoCapabilities).Assembly,
                DllImportSearchPath.System32, out var library)) return false;
        NativeLibrary.Free(library);
        AVBufferRef* device = null;
        try { return ffmpeg.av_hwdevice_ctx_create(&device, AVHWDeviceType.AV_HWDEVICE_TYPE_CUDA, "0", null, 0) >= 0; }
        finally { ffmpeg.av_buffer_unref(&device); }
    }

    internal static bool CanOpenNvenc()
    {
        NativeVideo.Initialize();
        return Try("hevc_nvenc", () => CheckEncoder("hevc_nvenc", HardwareBackend.Nvidia, false));
    }

    private static unsafe bool CheckEncoder(string name, HardwareBackend backend, bool tenBit)
    {
        var codec = ffmpeg.avcodec_find_encoder_by_name(name);
        if (codec == null) return false;
        var format = ffmpeg.av_get_pix_fmt(tenBit
            ? DlssVideoPipeline.HdrEncoderFormat(name) : DlssVideoPipeline.SdrEncoderFormat(name));
        if (backend == HardwareBackend.Software)
        {
            if (!tenBit) return true;
            void* formats = null;
            int count = 0;
            if (ffmpeg.avcodec_get_supported_config(null, codec, AVCodecConfig.AV_CODEC_CONFIG_PIX_FORMAT,
                    0, &formats, &count) < 0) return false;
            return formats == null || new ReadOnlySpan<AVPixelFormat>(formats, count).Contains(format);
        }
        var context = ffmpeg.avcodec_alloc_context3(codec);
        if (context == null) return false;
        try
        {
            context->width = 640;
            context->height = 360;
            context->time_base = new() { num = 1, den = 30 };
            context->framerate = new() { num = 30, den = 1 };
            context->pix_fmt = format;
            context->bit_rate = 2_000_000;
            return ffmpeg.avcodec_open2(context, codec, null) >= 0;
        }
        finally { ffmpeg.avcodec_free_context(&context); }
    }
}
