using System.Runtime.InteropServices;

namespace Dlss5Demo.Core;

/// <summary>DLSS NR 外观参数（对应上游 dlss5tool 的公开设置）。</summary>
public sealed record DlssNrOptions
{
    /// <summary>NR model selected at feature creation. Defaults to the 310.8 legacy model; Auto follows the runtime.</summary>
    public DlssNrPreset Preset { get; init; } = DlssNrPreset.Legacy;
    /// <summary>Ordered passes after the first. Copied when normalizing a session.</summary>
    public NrPassOptions[] AdditionalPasses { get; init; } = [];
    public NrPassOptions? SecondPass
    {
        get => AdditionalPasses.FirstOrDefault();
        init => AdditionalPasses = value == null ? [] : [value, .. AdditionalPasses.Skip(1)];
    }
    /// <summary>Scale the final correction relative to the source, before temporal stabilization.</summary>
    public float OutputGain { get; init; } = 1;
    /// <summary>Optional NRWD v1 difference file for every B pass in this session.</summary>
    public string WeightsB { get; init; } = "";
    /// <summary>Keep SDR motion validation and correction history on the GPU when the host supports shared frames.</summary>
    public bool UseGpuTemporalProcessing { get; init; } = true;
    public const double MaximumStrength = 5;
    /// <summary>保留 NR 自身的连续帧历史；关闭时每帧重置 NR。</summary>
    public bool ContinuousHistory { get; init; } = true;
    /// <summary>在视频管线中累积可信的 NR 修正量，降低稳定区域闪烁。</summary>
    public bool TemporalStabilization { get; init; } = true;
    /// <summary>使用驱动光流向 NR 提供当前帧到上一帧的运动向量。</summary>
    public bool MotionGuidance { get; init; } = true;
    /// <summary>Request a finer driver-supported motion grid; costs more bandwidth than standard guidance.</summary>
    public bool FineMotion { get; init; }

    /// <summary>风格索引（0 起，由运行库定义）。</summary>
    public int Style { get; init; }

    /// <summary>增强强度 0..5，1.0 为默认；过高的局部参数会使模型外推失稳。</summary>
    public float Intensity { get; init; } = 1.0f;

    /// <summary>局部色调强度 0..5。</summary>
    public float LocalTone { get; init; } = 1.0f;

    /// <summary>局部结构强度 0..5。</summary>
    public float LocalStructure { get; init; } = 1.0f;

    /// <summary>皮肤结构强度 0..5（配合自动掩码生效）。</summary>
    public float SkinStructure { get; init; } = 0.5f;

    /// <summary>启用自动掩码（保护人脸/皮肤区域）。</summary>
    public bool UseAutoMask { get; init; }
}

public sealed record GpuAdapter
{
    public required string Description { get; init; }
    public uint VendorId { get; init; }
    public uint DeviceId { get; init; }
    public ulong DedicatedVideoMemory { get; init; }
    public bool IsNvidia => VendorId == 0x10DE;
}

/// <summary>
/// dlssnr_host_v2.dll（源自 https://github.com/banbanzhige/DLSS5Tool，MIT）的托管封装。
/// 一次 Init/CreateFeature，随后逐帧 Process；帧契约为 RGBA8、宽高与输入一致。
/// 该类非线程安全：所有调用须串行化。
/// </summary>
public sealed class DlssNrHost : IDisposable
{
    private const string DllName = "dlssnr_host_v2.dll";
    private const uint AdapterSoftware = 1u;
    private const uint AdapterD3D12Level11 = 2u;

    private IntPtr _library;
    private readonly int _width;
    private readonly int _height;
    private bool _disposed;
    private bool _motionGuidance;

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeAdapterInfo
    {
        public uint StructSize;
        public uint PreferenceIndex;
        public uint VendorId;
        public uint DeviceId;
        public uint SubsysId;
        public uint Revision;
        public uint Flags;
        public ulong DedicatedVideoMemory;
        public int LuidHigh;
        public uint LuidLow;
        public unsafe fixed byte Description[256]; // wchar_t[128]
    }

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int dlssnr_init(int width, int height, int preset,
        [MarshalAs(UnmanagedType.LPWStr)] string runtimePath,
        [MarshalAs(UnmanagedType.LPWStr)] string logPath);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int dlssnr_create_feature(int width, int height, int preset);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int dlssnr_configure_passes(float gain, int second, int style, float intensity,
        float tone, float structure, float skin, int mask, [MarshalAs(UnmanagedType.LPWStr)] string weights);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int dlssnr_append_pass(int preset, int style, float intensity,
        float tone, float structure, float skin, int mask);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void dlssnr_set_options(int preset, int style, float intensity,
        float localTone, float localStruct, float skinStruct, int useAutoMask,
        int uiCorrection, int guidanceMode, int depthConvention,
        float motionScaleX, float motionScaleY);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void dlssnr_configure_format(int formatId, int profileId);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void dlssnr_configure_tiling(int enabled, int tileWidth, int tileHeight);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void dlssnr_configure(int zeroGuidanceFastPath, int persistentBuffers,
        int mergedSubmission, int inFlight, int autoFallback);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern unsafe int dlssnr_process(void* color, void* motion, void* depth,
        void* output, int reset);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int dlssnr_capabilities();
    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int dlssnr_queue_capacity();
    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern unsafe int dlssnr_enqueue(void* color, void* motion, void* depth, int reset);
    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern unsafe int dlssnr_dequeue(void* output);

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern void dlssnr_shutdown();

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int dlssnr_gpu_frames_create();
    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int dlssnr_gpu_frames_info(int slot, int kind, out nint handle, out ulong allocation,
        out ulong bytes, out uint pitch, out ulong luid);
    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern int dlssnr_gpu_frames_next();
    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern int dlssnr_gpu_frames_process(int slot, int reset);
    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    internal static extern void dlssnr_gpu_frames_close();

    internal bool ProcessDeviceFrame(int slot, bool reset)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return dlssnr_gpu_frames_process(slot, reset || !_options.ContinuousHistory ? 1 : 0) != 0;
    }

    [DllImport(DllName, CallingConvention = CallingConvention.Cdecl)]
    private static extern unsafe int dlssnr_enumerate_adapters(NativeAdapterInfo* items, int capacity);

    private DlssNrHost(IntPtr library, int width, int height)
    {
        _library = library;
        _width = width;
        _height = height;
    }

    public int Width => _width;
    public int Height => _height;
    internal bool TemporalStabilization => _options.TemporalStabilization;
    internal bool MotionGuidance => _options.MotionGuidance;
    internal bool FineMotion => _options.FineMotion;
    internal bool UseGpuTemporalProcessing => _options.UseGpuTemporalProcessing;

    /// <summary>列出可用图形适配器（无需初始化 NGX）。用完即卸载宿主，进程退出不残留驱动线程。</summary>
    public static IReadOnlyList<GpuAdapter> EnumerateAdapters(string hostDllPath)
        => EnumerateHardware(hostDllPath).Where(a => a.IsNvidia).ToArray();

    internal static IReadOnlyList<GpuAdapter> EnumerateHardware(string hostDllPath)
    {
        var library = LoadHost(hostDllPath);
        try
        {
            var count = 0;
            var records = new List<GpuAdapter>();
            unsafe
            {
                count = dlssnr_enumerate_adapters(null, 0);
                if (count is < 0 or > 64)
                    throw new InvalidOperationException("DLSS 宿主返回了无效的适配器数量。");
                if (count == 0)
                    return Array.Empty<GpuAdapter>();
                var items = new NativeAdapterInfo[count];
                for (var index = 0; index < count; index++)
                    items[index].StructSize = (uint)sizeof(NativeAdapterInfo);
                fixed (NativeAdapterInfo* pointer = items)
                {
                    var returned = dlssnr_enumerate_adapters(pointer, count);
                    if (returned < 0)
                        throw new InvalidOperationException("DLSS 宿主无法枚举图形适配器。");
                    for (var index = 0; index < Math.Min(returned, count); index++)
                    {
                        var item = &pointer[index];
                        if ((item->Flags & AdapterSoftware) != 0 ||
                            (item->Flags & AdapterD3D12Level11) == 0)
                            continue;
                        records.Add(new GpuAdapter
                        {
                            Description = Marshal.PtrToStringUni((IntPtr)item->Description) ?? "",
                            VendorId = item->VendorId,
                            DeviceId = item->DeviceId,
                            DedicatedVideoMemory = item->DedicatedVideoMemory,
                        });
                    }
                }
            }
            return records;
        }
        finally
        {
            NativeLibrary.Free(library);
        }
    }

    /// <summary>
    /// 初始化 NGX 会话。runtimeDllPath 为 nvngx_dlssnr.dll 的完整路径（须与本机显卡系列匹配）。
    /// tiling=true 时启用分块评估（每块独立 reset，为静态图设计；小于 tile 的帧自动退化为单块全帧）。
    /// </summary>
    public static DlssNrHost Create(string hostDllPath, string runtimeDllPath, string logPath,
        int width, int height, DlssNrOptions options, bool hdr = false, string colorTransfer = "",
        bool tiling = false, int tileWidth = 6000, int tileHeight = 3000)
    {
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), "帧尺寸无效。");
        if (!File.Exists(hostDllPath))
            throw new FileNotFoundException("未找到 dlssnr_host_v2.dll。", hostDllPath);
        if (!File.Exists(runtimeDllPath))
            throw new FileNotFoundException(
                "未找到 nvngx_dlssnr.dll。请按显卡系列（RTX 30/40/50）下载对应版本并放入 runtime、mods，" +
                "或设置 DLSS5_NR_RUNTIME_DLL 指向匹配的 DLL。",
                runtimeDllPath);

        options = NormalizeOptions(options);
        if (options.WeightsB.Length != 0 && !File.Exists(options.WeightsB))
            throw new FileNotFoundException($"找不到 B 模型权重文件：{options.WeightsB}", options.WeightsB);
        PipelineLog.Info($"NR 运行库: {Path.GetFullPath(runtimeDllPath)}");
        var library = LoadHost(hostDllPath);
        try
        {
            // Native format state survives shutdown. Always set it so an SDR
            // job following an HDR job cannot be interpreted as RGBA16F.
            dlssnr_configure_format(hdr ? 1 : 0,
                hdr ? (colorTransfer.Equals("arib-std-b67", StringComparison.OrdinalIgnoreCase) ? 3 : 2) : 0);
            // Tiling state is also native-global: set both branches explicitly.
            dlssnr_configure_tiling(tiling ? 1 : 0, tileWidth, tileHeight);
            dlssnr_configure(1, 1, 1, 2, 1);
            // The model hint must be set before feature creation and retained
            // when motion guidance causes the native resources to be recreated.
            dlssnr_set_options((int)options.Preset, options.Style, options.Intensity,
                options.LocalTone, options.LocalStructure, options.SkinStructure,
                options.UseAutoMask ? 1 : 0, 0, 0, 2, 1.0f, 1.0f);
            if (dlssnr_init(width, height, (int)options.Preset, runtimeDllPath, logPath) == 0)
            {
                var tail = ReadLogTail(logPath, 1200);
                throw new InvalidOperationException(
                    "dlssnr_init 失败（D3D12 / NGX 初始化被拒绝）。dlss_run.log 末尾：\n" + tail);
            }
            if (options.SecondPass != null || options.OutputGain != 1 || options.WeightsB.Length != 0)
            {
                if (!NativeLibrary.TryGetExport(library, nameof(dlssnr_configure_passes), out _))
                    throw new NotSupportedException("当前 NR 宿主不支持双遍、输出增强或自定义权重，请更新 dlssnr_host_v2.dll。");
                var second = options.SecondPass is { Preset: not DlssNrPreset.Auto } p ? p : null;
                int configured = second == null ? 0 : 1;
                if (options.AdditionalPasses.Length > configured &&
                    !NativeLibrary.TryGetExport(library, nameof(dlssnr_append_pass), out _))
                    throw new NotSupportedException("当前 NR 宿主不支持此多遍配置，请更新 dlssnr_host_v2.dll。");
                if (dlssnr_configure_passes(options.OutputGain, (int?)second?.Preset ?? 0, second?.Style ?? 0,
                    second?.Intensity ?? 1, second?.LocalTone ?? 1, second?.LocalStructure ?? 1,
                    second?.SkinStructure ?? .5f, second?.UseAutoMask == true ? 1 : 0, options.WeightsB) == 0)
                    throw new InvalidOperationException("NR 配置失败，请检查 B 权重与运行库是否匹配。\n" + ReadLogTail(logPath, 900));
                for (int i = configured; i < options.AdditionalPasses.Length; i++)
                {
                    var pass = options.AdditionalPasses[i];
                    if (dlssnr_append_pass((int)pass.Preset, pass.Style, pass.Intensity, pass.LocalTone,
                        pass.LocalStructure, pass.SkinStructure, pass.UseAutoMask ? 1 : 0) == 0)
                        throw new InvalidOperationException($"NR 第 {i + 2} 遍配置失败，请检查模型和运行库。");
                }
            }
            if (dlssnr_create_feature(width, height, (int)options.Preset) == 0)
            {
                var tail = ReadLogTail(logPath, 1200);
                throw new InvalidOperationException("创建 Feature 18 失败，请检查运行库及可用显存，或减少 NR 遍数。dlss_run.log 末尾：\n" + tail);
            }
            PipelineLog.Info($"NGX NR 会话已创建: {width}×{height} hdr={hdr} tiling={tiling}");
            PipelineLog.Info($"NR 模型预设: {options.Preset} ({(int)options.Preset})");
            for (int i = 0; i < options.AdditionalPasses.Length; i++)
            {
                var pass = options.AdditionalPasses[i];
                PipelineLog.Info($"NR 第 {i + 2} 遍: {pass.Preset} · 强度 {pass.Intensity} · 色调 {pass.LocalTone} · 结构 {pass.LocalStructure}");
            }
            if (options.OutputGain != 1) PipelineLog.Info($"NR 输出增强: {options.OutputGain}×");
            if (options.WeightsB.Length != 0) PipelineLog.Info($"NR B 权重已加载: {options.WeightsB}");
            PipelineLog.Info($"NR 连续历史: {options.ContinuousHistory}; 光流运动矢量: {options.MotionGuidance}; 修正量累积: {options.TemporalStabilization}");
            return new DlssNrHost(library, width, height) { _options = options };
        }
        catch
        {
            try { dlssnr_shutdown(); } catch { /* 尽力清理 */ }
            NativeLibrary.Free(library);
            throw;
        }
    }

    private DlssNrOptions _options = new();

    /// <summary>更新第一遍外观。更改模型、权重、后续遍次或输出增强需要重建会话。</summary>
    public void UpdateOptions(DlssNrOptions options)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        options = NormalizeOptions(options);
        if (options.Preset != _options.Preset || !options.AdditionalPasses.SequenceEqual(_options.AdditionalPasses) ||
            options.OutputGain != _options.OutputGain || options.WeightsB != _options.WeightsB)
            throw new InvalidOperationException("更改 NR 模型、后续遍次、输出增强或权重需要重新创建 NR 会话。");
        _options = options;
        dlssnr_set_options((int)options.Preset, options.Style, options.Intensity,
            options.LocalTone, options.LocalStructure, options.SkinStructure,
            options.UseAutoMask ? 1 : 0, 0, _motionGuidance ? 1 : 0, 2, 1.0f, 1.0f);
    }

    internal void ConfigureMotionGuidance(bool enabled)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _motionGuidance = enabled;
        // The native zero-guidance fast path deliberately ignores motion data.
        // Switching it off recreates resources before the first video frame.
        dlssnr_configure(enabled ? 0 : 1, 1, 1, 2, 1);
        UpdateOptions(_options);
    }

    internal unsafe bool ProcessVideoFrame(byte* color, float* motion, byte* output, bool reset)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return dlssnr_process(color, motion, null, output, reset || !_options.ContinuousHistory ? 1 : 0) != 0;
    }

    internal int QueueCapacity
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            try { return (dlssnr_capabilities() & 2) != 0 ? Math.Clamp(dlssnr_queue_capacity(), 1, 16) : 1; }
            catch (EntryPointNotFoundException) { return 1; }
        }
    }

    // Both methods must be called by the same stage owner. Native enqueue copies
    // all CPU inputs before returning; dequeue waits for the oldest GPU fence.
    internal unsafe bool EnqueueVideoFrame(byte* color, float* motion, bool reset)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return dlssnr_enqueue(color, motion, null, reset || !_options.ContinuousHistory ? 1 : 0) != 0;
    }

    internal unsafe bool DequeueVideoFrame(byte* output)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return dlssnr_dequeue(output) != 0;
    }

    internal static DlssNrOptions NormalizeOptions(DlssNrOptions options)
    {
        var preset = Enum.IsDefined(options.Preset) ? options.Preset : DlssNrPreset.Legacy;
        var additional = options.AdditionalPasses.Length == 0 ? options.AdditionalPasses
            : Array.ConvertAll(options.AdditionalPasses, pass => pass.Normalize());
        var weights = string.IsNullOrWhiteSpace(options.WeightsB) ? "" : Path.GetFullPath(options.WeightsB.Trim());
        if (weights.Length != 0 && preset == DlssNrPreset.Legacy && additional.All(p => p.Preset == DlssNrPreset.Legacy))
            throw new ArgumentException("自定义 B 权重需要至少一遍使用 B 或自动预设。");
        if (weights.Length != 0 && !Path.GetExtension(weights).Equals(".diff", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("请选择解压后的 B 模型 .diff 文件。");
        return options with
        {
            Preset = preset, AdditionalPasses = additional, WeightsB = weights,
            OutputGain = Math.Min(2, NormalizeStrength(options.OutputGain, 1)),
            Intensity = NormalizeStrength(options.Intensity, 1),
            LocalTone = NormalizeStrength(options.LocalTone, 1),
            LocalStructure = NormalizeStrength(options.LocalStructure, 1),
            SkinStructure = NormalizeStrength(options.SkinStructure, .5f),
        };
    }

    internal static float NormalizeStrength(float value, float fallback) =>
        float.IsFinite(value) ? Math.Clamp(value, 0f, (float)DlssNrOptions.MaximumStrength) : fallback;

    /// <summary>
    /// 处理一帧（RGBA8，行长 width*4）。零引导路径：motion/depth 传空。
    /// reset 置位时清除 DLSS 时序历史（首帧或切镜后使用）。
    /// </summary>
    public unsafe bool ProcessFrame(byte* colorRgba8, byte* outputRgba8, bool reset)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return dlssnr_process(colorRgba8, null, null, outputRgba8, reset || !_options.ContinuousHistory ? 1 : 0) != 0;
    }

    /// <summary>处理一帧 RGBA16F，缓冲区按 Half 位模式排列。</summary>
    public unsafe bool ProcessFrame(ushort* colorRgba16F, ushort* outputRgba16F, bool reset)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return dlssnr_process(colorRgba16F, null, null, outputRgba16F, reset || !_options.ContinuousHistory ? 1 : 0) != 0;
    }

    private static IntPtr LoadHost(string hostDllPath)
    {
        var resolved = Path.GetFullPath(hostDllPath);
        // 显式按路径加载一次；后续 DllImport 按模块名复用已加载实例。
        return NativeLibrary.Load(resolved);
    }

    private static string ReadLogTail(string path, int limit)
    {
        try
        {
            if (!File.Exists(path))
                return "(无日志)";
            using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var length = stream.Length;
            if (length > limit)
                stream.Seek(-limit, SeekOrigin.End);
            using var reader = new StreamReader(stream);
            return reader.ReadToEnd();
        }
        catch (Exception error)
        {
            return $"(读取日志失败: {error.Message})";
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        try { dlssnr_shutdown(); } catch { /* 关闭阶段尽力而为 */ }
        PipelineLog.Info("NGX NR 会话已释放。");
        if (_library != IntPtr.Zero)
        {
            NativeLibrary.Free(_library);
            _library = IntPtr.Zero;
        }
    }
}
