using System.Runtime.Intrinsics.X86;

namespace Dlss5Demo.Core;

/// <summary>
/// NVOFA and input history are ordered independently from NR and correction
/// history. The HDR host path can hand prepared device buffers to a second
/// stage. Each frame keeps its buffers until the ordered pipeline releases it.
/// </summary>
internal sealed unsafe class GpuNrProcessor : IDisposable
{
    private readonly List<IDisposable> _owned = [];
    private readonly DlssNrHost _host;
    private readonly int _width, _height;
    private readonly bool _hdr;
    private readonly int _rowBytes;
    private readonly bool _history;
    private readonly int _fused = Fma.IsSupported ? 1 : 0;
    private readonly float _weight;
    private CudaVideoContext _cuda = null!;
    private NvidiaOpticalFlow _flow = null!;
    private CudaVideoContext.SharedBuffer[,] _shared = null!;
    private InputPreparation? _preparation;
    private MotionBuffers _serialMotion;
    private nint _reset, _previousInput, _currentInput, _previousResidual, _nextResidual;
    private nint _staging, _resetHost;
    private bool _nativeCreated, _disposed;
    private long _frames;
    private readonly PipelineStageMetrics _metrics = new("GPU NR", "input", "nvofa", "prepare", "nr", "history_output", "guidance");

    private readonly record struct MotionBuffers(nint Vectors, nint Rejected, nint Errors);
    private readonly record struct PreparedInput(nint Color, MotionBuffers Motion);
    private sealed record InputPreparation(CudaVideoContext Cuda, PreparedInput[] Inputs, nint Staging, nint Reset);

    internal bool PreparesAhead => _preparation != null;

    internal static GpuNrProcessor? TryCreate(DlssNrHost host, int width, int height, bool hdr, double fps, int frameCapacity = 0)
    {
        if (!host.MotionGuidance || !host.UseGpuTemporalProcessing) return null;
        var processor = new GpuNrProcessor(host, width, height, hdr, fps);
        try
        {
            processor.Initialize(frameCapacity);
            PipelineLog.Info($"光流/历史显存管线（{(hdr ? "RGBA16F" : "RGBA8")}）：CUDA 灰度 → NVOFA → CUDA 运动验证 → 共享显存 NR → CUDA 历史累积。");
            return processor;
        }
        catch (Exception error) when (error is EntryPointNotFoundException or DllNotFoundException or InvalidOperationException)
        {
            processor.Dispose();
            PipelineLog.Info($"光流/历史显存管线不可用，沿用兼容路径：{error.Message}");
            return null;
        }
        catch
        {
            processor.Dispose();
            throw;
        }
    }

    private GpuNrProcessor(DlssNrHost host, int width, int height, bool hdr, double fps)
    {
        _host = host; _width = width; _height = height; _history = host.TemporalStabilization;
        _hdr = hdr;
        _rowBytes = checked(width * (hdr ? 8 : 4));
        double seconds = double.IsFinite(fps) && fps > 0 ? 1 / fps : 1 / 60.0;
        _weight = seconds <= .25 ? (float)Math.Exp(-seconds / .12) : 0;
    }

    private T Own<T>(T value) where T : IDisposable { _owned.Add(value); return value; }
    private nint Device(long bytes) => Own(new CudaVideoContext.DeviceAllocation(_cuda, checked((nuint)bytes))).Data;

    private void Initialize(int frameCapacity)
    {
        _cuda = Own(new CudaVideoContext(0)); _cuda.InitializeTemporal();
        _host.ConfigureMotionGuidance(true);
        int count = DlssNrHost.dlssnr_gpu_frames_create();
        if (count is < 1 or > 16) throw new InvalidOperationException("NR 宿主未提供共享显存帧。");
        _nativeCreated = true;
        _shared = new CudaVideoContext.SharedBuffer[count, 3];
        for (int slot = 0; slot < count; slot++) for (int kind = 0; kind < 3; kind++)
        {
            if (DlssNrHost.dlssnr_gpu_frames_info(slot, kind, out var handle, out var allocation, out var bytes, out var pitch, out var luid) == 0)
                throw new InvalidOperationException("NR 共享显存布局不可用。");
            _shared[slot, kind] = Own(new CudaVideoContext.SharedBuffer(_cuda, handle, allocation, bytes, pitch, luid));
        }
        _flow = Own(NvidiaOpticalFlow.TryCreate(_width, _height, _hdr, _host.FineMotion ? 1 : 4, deviceOnly: true)
            ?? throw new InvalidOperationException("NVOFA 设备路径不可用。"));
        long pixels = checked((long)_width * _height);
        _reset = Device(4);
        _resetHost = Own(new CudaVideoContext.PinnedAllocation(_cuda, 4)).Data;
        if (_history)
        {
            _previousInput = Device(pixels * 16); _currentInput = Device(pixels * 16);
            _previousResidual = Device(pixels * 16); _nextResidual = Device(pixels * 16);
        }
        if (_hdr && _history && _flow.GridSize == 1 && frameCapacity >= 3)
            TryEnablePreparation(frameCapacity, pixels);
        if (!PreparesAhead)
            _serialMotion = new(Device(pixels * 8), Device(pixels), _history ? Device(pixels * 4) : 0);
    }

    private void TryEnablePreparation(int capacity, long pixels)
    {
        var resources = new List<IDisposable>();
        try
        {
            // The primary context is shared with NR. Each stage uses its own stream.
            var cuda = new CudaVideoContext(_cuda.DeviceId);
            resources.Add(cuda);
            cuda.InitializeTemporal();
            nint Allocate(long bytes)
            {
                var buffer = new CudaVideoContext.DeviceAllocation(cuda, checked((nuint)bytes));
                resources.Add(buffer);
                return buffer.Data;
            }
            long colorBytes = checked((long)_rowBytes * _height);
            var staging = new CudaVideoContext.PinnedAllocation(cuda, checked((nuint)colorBytes));
            resources.Add(staging);
            nint reset = Allocate(4);
            var inputs = new PreparedInput[capacity];
            // Each CPU frame slot owns the corresponding color, motion and
            // validation data until NR finishes with it. One allocation covers
            // all its device planes and keeps the float planes aligned.
            for (var slot = 0; slot < inputs.Length; slot++)
            {
                var color = Allocate(colorBytes + pixels * 13);
                var vectors = color + (nint)colorBytes;
                var errors = vectors + (nint)(pixels * 8);
                var rejected = errors + (nint)(pixels * 4);
                inputs[slot] = new(color, new(vectors, rejected, errors));
            }
            var preparation = new InputPreparation(cuda, inputs, staging.Data, reset);
            _owned.AddRange(resources);
            _preparation = preparation;
        }
        catch (InvalidOperationException error)
        {
            PipelineLog.Info($"HDR 光流和 NR 沿用串行显存路径：{error.Message}");
        }
        finally
        {
            if (_preparation == null && ReleaseResources(resources, null) is { } error)
                throw new InvalidOperationException("HDR 光流准备资源清理失败。", error);
        }
        if (PreparesAhead)
            PipelineLog.Info($"HDR 光流与 NR 重叠执行：{capacity} 个有界帧槽，光流和 NR 分别按序处理。");
    }

    internal bool PrepareAhead(int frameSlot, byte* input, bool first)
    {
        var preparation = _preparation!;
        var prepared = preparation.Inputs[frameSlot];
        long stamp = _metrics.Start();
        preparation.Cuda.UploadRgbaRows(input, preparation.Staging, prepared.Color, _rowBytes, _rowBytes, _height);
        _metrics.Record(0, stamp);
        // The history reset readback joins the preparation stream before the
        // FIFO hands these buffers to the NR stream.
        return PrepareMotion(preparation.Cuda, prepared.Color, _rowBytes, prepared.Motion, preparation.Reset, first);
    }

    internal void ProcessPrepared(int frameSlot, bool reset, byte* output)
    {
        int slot = NextSlot();
        var prepared = _preparation!.Inputs[frameSlot];
        var color = _shared[slot, 0];
        _cuda.CopyDeviceRows(prepared.Color, _rowBytes, color.Data, color.Pitch, _rowBytes, _height);
        _cuda.SetDeviceFlag(_reset, reset ? 1u : 0u);
        var stamp = RenderPrepared(slot, prepared.Motion, reset);
        DownloadResult(slot, output, stamp);
    }

    internal void Process(byte* input, byte* output)
    {
        int slot = NextSlot();
        var color = _shared[slot, 0];
        EnsureStaging();
        long stamp = _metrics.Start();
        _cuda.UploadRgbaRows(input, _staging, color.Data, color.Pitch, _rowBytes, _height);
        _metrics.Record(0, stamp);
        stamp = ProcessShared(slot);
        DownloadResult(slot, output, stamp);
        _frames++;
    }

    private void EnsureStaging()
    {
        if (_staging == 0)
            _staging = Own(new CudaVideoContext.PinnedAllocation(_cuda, checked((nuint)_rowBytes * (nuint)_height))).Data;
    }

    private void DownloadResult(int slot, byte* output, long stamp)
    {
        EnsureStaging();
        var result = _shared[slot, 2];
        _cuda.DownloadRgbaRows(result.Data, result.Pitch, _staging, output, _rowBytes, _height);
        _metrics.Record(4, stamp);
    }

    internal void ProcessDevice(CudaVideoFrame input, CudaVideoFrame output)
    {
        if (_hdr || input.Width != _width || input.Height != _height || output.Width != _width || output.Height != _height)
            throw new ArgumentException("NR 设备帧需要同尺寸的 8 位像素。");
        int slot = NextSlot();
        var color = _shared[slot, 0]; var result = _shared[slot, 2];
        long stamp = _metrics.Start();
        _cuda.SwapRedBlue(input.Data, input.Pitch, color.Data, color.Pitch, _width, _height);
        _metrics.Record(0, stamp);
        stamp = ProcessShared(slot);
        _cuda.SwapRedBlue(result.Data, result.Pitch, output.Data, output.Pitch, _width, _height);
        _metrics.Record(4, stamp); _frames++;
    }

    private int NextSlot()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int slot = DlssNrHost.dlssnr_gpu_frames_next();
        if (slot < 0 || slot >= _shared.GetLength(0)) throw new InvalidOperationException("NR 共享显存槽不可用。");
        return slot;
    }

    private long ProcessShared(int slot)
    {
        var color = _shared[slot, 0];
        bool reset = PrepareMotion(_cuda, color.Data, color.Pitch, _serialMotion, _reset, _frames == 0);
        return RenderPrepared(slot, _serialMotion, reset);
    }

    private bool PrepareMotion(CudaVideoContext cuda, nint color, int pitch, MotionBuffers motion, nint resetFlag, bool first)
    {
        long stamp = _metrics.Start();
        var flow = _flow.CalculateDevice(cuda, color, pitch, first);
        _metrics.Record(1, stamp); stamp = _metrics.Start();
        cuda.TemporalExpand(flow, motion.Vectors, motion.Rejected, _width, _height);
        bool reset;
        if (_history)
        {
            reset = cuda.TemporalPrepare(color, pitch, _previousInput, _currentInput, motion.Vectors, motion.Errors,
                resetFlag, _resetHost, _width, _height, !first, _fused, _hdr);
            (_previousInput, _currentInput) = (_currentInput, _previousInput);
        }
        else { reset = first; cuda.SetDeviceFlag(resetFlag, reset ? 1u : 0u); }
        if (reset) _flow.ResetHistory();
        _metrics.Record(2, stamp);
        return reset;
    }

    private long RenderPrepared(int slot, MotionBuffers motion, bool reset)
    {
        var color = _shared[slot, 0]; var halfMotion = _shared[slot, 1]; var result = _shared[slot, 2];
        long stamp = _metrics.Start();
        _cuda.TemporalReliability(motion.Vectors, motion.Rejected, motion.Errors, halfMotion.Data, halfMotion.Pitch, _reset, _width, _height, _history);
        _metrics.Record(5, stamp); stamp = _metrics.Start();
        if (!_host.ProcessDeviceFrame(slot, reset)) throw new InvalidOperationException("NR 显存帧处理失败。");
        _metrics.Record(3, stamp); stamp = _metrics.Start();
        if (_history)
        {
            _cuda.TemporalAccumulate(color.Data, color.Pitch, result.Data, result.Pitch, _previousResidual, _nextResidual,
                motion.Vectors, motion.Errors, _reset, _width, _height, _weight, _fused, _hdr);
            (_previousResidual, _nextResidual) = (_nextResidual, _previousResidual);
        }
        return stamp;
    }

    internal void ReportMetrics(long frames) => _metrics.Report(frames);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Exception? failure = null;
        if (_preparation != null)
            try { _preparation.Cuda.FinishTemporal(); } catch (Exception error) { failure = error; }
        if (_cuda != null)
            try { _cuda.FinishTemporal(); } catch (Exception error) { failure ??= error; }
        // Unmap CUDA imports before closing their D3D12 exporters. Continue
        // releasing other owners even if a device failure affects one of them.
        failure = ReleaseResources(_owned, failure);
        if (_nativeCreated)
            try { DlssNrHost.dlssnr_gpu_frames_close(); } catch (Exception error) { failure ??= error; }
        if (failure != null) throw new InvalidOperationException("GPU NR 清理失败。", failure);
    }

    private static Exception? ReleaseResources(List<IDisposable> resources, Exception? failure)
    {
        for (var i = resources.Count - 1; i >= 0; i--)
            try { resources[i].Dispose(); } catch (Exception error) { failure ??= error; }
        return failure;
    }
}
