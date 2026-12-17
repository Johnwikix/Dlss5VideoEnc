using System.Diagnostics;

namespace Dlss5Demo.Core;

/// <summary>NVIDIA remains the default. Third-party implementations always require an explicit selection.</summary>
public enum NrBackend { Nvidia, Amd, Intel }

public static class ExperimentalNr
{
    private static bool AllowRepoLookup =>
        !DemoPaths.IsPackaged && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DLSS5_RUNTIME_DIR"));

    private static string? EnvRoot => Environment.GetEnvironmentVariable("DLSS5_EXPERIMENTAL_NR_DIR");

    private static string VendorFolder(NrBackend backend) => backend.ToString().ToLowerInvariant();

    public static string DirectoryFor(NrBackend backend) =>
        ResolveDirectory(backend, EnvRoot, DemoPaths.DataDir, AppContext.BaseDirectory, DemoPaths.RuntimeDir, AllowRepoLookup);

    internal static string BinaryDirectory(NrBackend backend) =>
        ResolveBinaryDirectory(backend, EnvRoot, DemoPaths.DataDir, AppContext.BaseDirectory, DemoPaths.RuntimeDir, AllowRepoLookup);

    public static bool UsesBundledAssets(NrBackend backend)
    {
        if (backend == NrBackend.Nvidia) return false;
        string resolved = Path.GetFullPath(DirectoryFor(backend));
        if (MissingAssetFile(resolved, backend) != null) return false;
        foreach (string candidate in BundledDirectories(backend, AppContext.BaseDirectory, DemoPaths.RuntimeDir, AllowRepoLookup))
        {
            if (string.Equals(resolved, Path.GetFullPath(candidate), StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    internal static string ResolveDirectory(
        NrBackend backend,
        string? envRoot,
        string dataDir,
        string baseDir,
        string runtimeDir,
        bool allowRepoLookup = false)
    {
        string vendor = VendorFolder(backend);
        string? configured = envRoot?.Trim().Trim('"');
        if (!string.IsNullOrWhiteSpace(configured))
            return Path.Combine(Path.GetFullPath(configured), vendor);

        string external = Path.Combine(Path.GetFullPath(dataDir), "experimental-nr", vendor);
        if (backend == NrBackend.Nvidia) return external;
        if (MissingAssetFile(external, backend) == null) return external;

        foreach (string candidate in BundledDirectories(backend, baseDir, runtimeDir, allowRepoLookup))
        {
            if (MissingAssetFile(candidate, backend) == null)
                return Path.GetFullPath(candidate);
        }
        return external;
    }

    internal static string ResolveBinaryDirectory(
        NrBackend backend,
        string? envRoot,
        string dataDir,
        string baseDir,
        string runtimeDir,
        bool allowRepoLookup = false)
    {
        if (backend != NrBackend.Nvidia)
        {
            foreach (string candidate in BundledDirectories(backend, baseDir, runtimeDir, allowRepoLookup))
            {
                if (HasWorkerFiles(candidate, backend))
                    return Path.GetFullPath(candidate);
            }
        }
        string vendor = VendorFolder(backend);
        string? configured = envRoot?.Trim().Trim('"');
        string root = !string.IsNullOrWhiteSpace(configured)
            ? configured
            : Path.Combine(dataDir, "experimental-nr");
        return Path.Combine(Path.GetFullPath(root), vendor);
    }

    private static IEnumerable<string> BundledDirectories(NrBackend backend, string baseDir, string runtimeDir, bool allowRepoLookup)
    {
        string vendor = VendorFolder(backend);
        yield return Path.Combine(baseDir, "experimental-nr", vendor);
        yield return Path.Combine(runtimeDir, "experimental-nr", vendor);
        if (!allowRepoLookup) yield break;
        for (var current = new DirectoryInfo(Path.GetFullPath(baseDir)); current != null; current = current.Parent)
        {
            if (File.Exists(Path.Combine(current.FullName, "Dlss5VideoEnc.sln")))
            {
                yield return Path.Combine(current.FullName, "runtime", "experimental-nr", vendor);
                yield break;
            }
        }
    }

    private static string? MissingWorkerFile(string binaryDir, NrBackend backend)
    {
        string[] workerFiles = backend == NrBackend.Amd
            ? ["nr-worker.exe", "LmxxfNrRuntime.dll", "shaders/native_codec_encode.hlsl", "shaders/native_codec_decode.hlsl"]
            : ["nr-worker.exe", "libxmx.dll", "gemm_coopmat.spv"];
        foreach (var file in workerFiles)
            if (!File.Exists(Path.Combine(binaryDir, file))) return file;
        return null;
    }

    private static bool HasWorkerFiles(string binaryDir, NrBackend backend) =>
        MissingWorkerFile(binaryDir, backend) == null;

    private static string? MissingAssetFile(string assetDir, NrBackend backend)
    {
        if (backend == NrBackend.Intel)
        {
            const string model = "mlxw/dlssnr-logical.safetensors";
            return File.Exists(Path.Combine(assetDir, model)) ? null : model;
        }
        const string assets = "native-game-tiled-assets";
        foreach (var file in new[] { "HIP/SHA256SUMS", "noise.f32" })
            if (!File.Exists(Path.Combine(assetDir, assets, file))) return $"{assets}/{file}";
        if (!File.Exists(Path.Combine(assetDir, assets, "block0-ffn.f16")) && !File.Exists(Path.Combine(assetDir, assets, "block0-ffn.f32")))
            return $"{assets}/block0-ffn.f16 或 .f32";
        return null;
    }

    public static string? InstallationError(NrBackend backend, bool includeDirectory = true)
    {
        if (backend == NrBackend.Nvidia) return null;
        string root = DirectoryFor(backend), binary = BinaryDirectory(backend);
        string Missing(string item, string directory) =>
            $"实验性 {(backend == NrBackend.Amd ? "AMD" : "Intel")} NR 缺少 {item}" + (includeDirectory ? $"，请检查 {directory}" : "");
        if (MissingWorkerFile(binary, backend) is { } missingWorker)
            return Missing(missingWorker, binary);
        if (MissingAssetFile(root, backend) is { } missingAsset)
            return Missing(missingAsset, root);
        return null;
    }

    internal static void Validate(TranscodeOptions options)
    {
        if (options.NrBackend == NrBackend.Nvidia) return;
        if (!Enum.IsDefined(options.NrBackend) || !options.EnableNr || options.EnableInterpolation ||
            options.SuperResolutionScale > 1 || options.Video.ForceHdr || options.Video.TwoPassEnabled ||
            options.DecodeMode == VideoDecodeMode.Nvdec || options.Dlss.AdditionalPasses.Length != 0 ||
            !string.IsNullOrEmpty(options.RuntimeDllPath) || !string.IsNullOrEmpty(options.Dlss.WeightsB))
            throw new ArgumentException("实验性 NR 仅支持 SDR 单遍、软件解码，不支持 NVIDIA NR 运行库、附加权重、超分、补帧及强制 HDR。");
        if (options.NrWorkerExecutablePath == null && InstallationError(options.NrBackend) is { } error)
            throw new FileNotFoundException(error);
    }
}

/// <summary>One offline worker per source. No video path, output handle or model is sent over the pipe.</summary>
internal sealed class ExperimentalNrWorker : IDisposable
{
    private readonly Process _process = new();
    private readonly CancellationToken _token;
    private readonly CancellationTokenRegistration _cancel;
    private readonly Timer _watchdog;
    private readonly Stream _input, _output;
    private readonly int _bytes;
    private readonly int _timeout;
    private readonly NrBackend _backend;
    private string _diagnostic = "";
    private readonly TaskCompletionSource _stderrClosed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _readingErrors;
    private volatile bool _timedOut;
    private bool _finished;

    internal ExperimentalNrWorker(TranscodeOptions options, int width, int height, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        _backend = options.NrBackend;
        _token = token;
        _timeout = options.NrWorkerTimeoutMs;
        if (width < 1 || height < 1 || (long)width * height > 3840 * 2160)
            throw new NotSupportedException("实验性 NR 当前最多支持 3840×2160 像素。");
        if (_backend == NrBackend.Amd && (width > 2560 || height > 1080 || (long)width * height > 1920 * 1080))
            throw new NotSupportedException("AMD NR 输入限宽 2560、高 1080，且不超过 1920×1080 像素。");
        _bytes = checked(width * height * 4);
        string exe = options.NrWorkerExecutablePath ?? Path.Combine(ExperimentalNr.BinaryDirectory(_backend), "nr-worker.exe");
        _process.StartInfo = new ProcessStartInfo(exe)
        {
            WorkingDirectory = Path.GetDirectoryName(exe)!,
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, CreateNoWindow = true,
            ArgumentList = { "--nr-worker-v1", _backend.ToString(), width.ToString(), height.ToString() },
        };
        _process.StartInfo.Environment["DLSS5_NR_ASSET_DIR"] = ExperimentalNr.DirectoryFor(_backend);
        // libxmx otherwise prefers compatible discrete adapters over integrated ones.
        if (_backend == NrBackend.Intel) _process.StartInfo.Environment["XMX_DEVICE"] = "140V";
        if (_backend == NrBackend.Amd)
        {
            var env = _process.StartInfo.Environment;
            env["DLSS5_HOT_RELOAD"] = env["DLSS5_MULTI_PASS_HOTKEY"] = "0";
            env["DLSS5_MULTI_PASS"] = env["DLSS5_CODEC_SRGB"] = "1";
        }
        _process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data == null) { _stderrClosed.TrySetResult(); return; }
            if (!string.IsNullOrWhiteSpace(e.Data)) Volatile.Write(ref _diagnostic, e.Data[..Math.Min(e.Data.Length, 1024)]);
        };
        _watchdog = new Timer(_ => { _timedOut = true; Abort(); });
        try
        {
            _process.Start();
            _process.BeginErrorReadLine();
            _readingErrors = true;
            _cancel = token.Register(Abort);
            _input = _process.StandardInput.BaseStream;
            _output = _process.StandardOutput.BaseStream;
            _watchdog.Change(_timeout, Timeout.Infinite);
            Expect(_backend == NrBackend.Amd ? 'A' : 'I');
            _watchdog.Change(Timeout.Infinite, Timeout.Infinite);
            PipelineLog.Info($"实验性 NR：{_backend}，RGBA8 {width}×{height}，独立进程。");
        }
        catch (Exception error)
        {
            try { throw Failure(error); }
            finally { Dispose(); }
        }
    }

    private void Expect(char expected)
    {
        if (_output.ReadByte() != expected) throw new IOException("进程意外退出或返回了错误的协议标识。");
    }

    private Exception Failure(Exception error)
    {
        if (_token.IsCancellationRequested) return new OperationCanceledException(_token);
        if (_timedOut) return new TimeoutException($"实验性 {_backend} NR 响应超时，已停止工作进程。", error);
        // stdout EOF can precede delivery of the last asynchronous stderr line.
        // Bound the wait even if a broken worker leaves a pipe open.
        if (_readingErrors) _stderrClosed.Task.Wait(1000);
        if (_token.IsCancellationRequested) return new OperationCanceledException(_token);
        var detail = Volatile.Read(ref _diagnostic);
        return new InvalidOperationException($"实验性 {_backend} NR 失败：{(detail.Length == 0 ? error.Message : detail)}", error);
    }

    internal void ProcessFrame(ReadOnlySpan<byte> source, Span<byte> result)
    {
        if (source.Length != _bytes || result.Length != _bytes) throw new ArgumentException("NR 帧尺寸不符。");
        _token.ThrowIfCancellationRequested();
        _watchdog.Change(_timeout, Timeout.Infinite);
        try
        {
            _input.WriteByte((byte)'F');
            _input.Write(source);
            _input.Flush();
            Expect('D');
            _output.ReadExactly(result);
        }
        catch (IOException error)
        {
            Abort();
            throw Failure(error);
        }
        finally { _watchdog.Change(Timeout.Infinite, Timeout.Infinite); }
    }

    internal void Complete()
    {
        _token.ThrowIfCancellationRequested();
        _watchdog.Change(_timeout, Timeout.Infinite);
        try
        {
            _input.WriteByte((byte)'Q');
            _input.Flush();
            Expect('Q');
            if (!_process.WaitForExit(_timeout) || _process.ExitCode != 0)
                throw new IOException("NR 工作进程未正常退出。");
            _finished = true;
        }
        catch (IOException error) { throw Failure(error); }
        finally { _watchdog.Change(Timeout.Infinite, Timeout.Infinite); }
    }

    internal void Abort()
    {
        try { if (!_process.HasExited) _process.Kill(); }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception) { }
    }

    public void Dispose()
    {
        _cancel.Dispose();
        _watchdog.Dispose();
        if (!_finished) Abort();
        try { _process.WaitForExit(3000); }
        catch (InvalidOperationException) { }
        _process.Dispose();
    }
}
