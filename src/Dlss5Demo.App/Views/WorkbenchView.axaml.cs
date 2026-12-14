using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Dlss5Demo.Core;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading.Channels;

namespace Dlss5Demo.App.Views;

/// <summary>
/// 工作台页：队列、参数、双路预览与转码执行。沿用改造前的控件语义与事件处理，
/// 只把窗口级职责（关闭保存、设置加载）上移到 <see cref="MainWindow"/> 与 <see cref="AppSession"/>。
/// </summary>
public partial class WorkbenchView : UserControl
{
    private CancellationTokenSource? _cancellationTokenSource;
    private string? _lastOutputPath;
    private TranscodePreviewBuffer? _previewBuffer;
    private VideoInfo? _activeVideo;

    /// <summary>内层管线任务：清理（NGX shutdown、ffmpeg 回收）完成即结束，不依赖 UI 线程。</summary>
    private Task? _pipelineTask;

    /// <summary>任务代数：旧任务的收尾 UI 写入不得覆盖新任务的状态。</summary>
    private int _runGeneration;

    private AppSession? _session;
    private bool _attached;
    private readonly LatestProgress _latestProgress = new();
    private readonly Stopwatch _previewRate = new();
    private int _renderedPreviewFrames;
    private bool _closed;
    private readonly PreviewSurface _sourceSurface;
    private readonly PreviewSurface _outputSurface;
    private readonly DispatcherTimer _previewRenderTimer;

    /// <summary>批量队列：顺序逐项转码，设置对整批共用。</summary>
    private readonly ObservableCollection<QueueItem> _queue = [];
    private QueueItem? _runningItem;
    private readonly Channel<(QueueItem Item, string Path)> _outputDirectoryRequests =
        Channel.CreateUnbounded<(QueueItem, string)>(new UnboundedChannelOptions
        {
            SingleReader = true,
            SingleWriter = true,
            // Signal the waiting launcher inline to avoid a thread-pool callback.
            AllowSynchronousContinuations = true,
        });

    /// <summary>当前管线任务；窗口关闭后用于等待 native 清理完成再退进程。</summary>
    public Task PipelineTask => _pipelineTask ?? Task.CompletedTask;

    public WorkbenchView()
    {
        InitializeComponent();
        DragDrop.SetAllowDrop(this, true);
        DragDrop.AddDragOverHandler(this, OnDragOver);
        DragDrop.AddDropHandler(this, OnDrop);
        QueueList.ItemsSource = _queue;
        _sourceSurface = new PreviewSurface(OriginalImage);
        _outputSurface = new PreviewSurface(ProcessedImage);
        _previewRenderTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _previewRenderTimer.Tick += RenderPreviewFrames;
        _previewRenderTimer.Start();
        SizeChanged += (_, _) => LogBox.Height = Bounds.Height < 750 ? 58 : 96;
        NrBackendBox.SelectionChanged += (_, _) => UpdateProcessingOrderHint();
        NrRuntimeBox.SelectionChanged += (_, _) => UpdateProcessingOrderHint();
        MotionGuidanceBox.PropertyChanged += (_, change) =>
        {
            if (change.Property.Name == nameof(CheckBox.IsChecked))
                FineMotionBox.IsEnabled = _capabilities?.FineFlow == true && MotionGuidanceBox.IsChecked == true;
        };
        InterpolationBackendBox.SelectionChanged += (_, _) => UpdateProcessingOrderHint();
        foreach (var box in new[] { CodecBox, ContainerBox, HardwareBox, RateControlBox, AudioBox, TrackModeBox })
            box.SelectionChanged += (_, _) => UpdateEncodingAvailability();
        foreach (var box in new[] { ProfileBox, LevelBox, TierBox, BFramesBox })
            box.SelectionChanged += (_, _) => UpdateEncodingAvailability();
        GopBox.TextChanged += (_, _) => UpdateEncodingAvailability();
        ScaleBox.SelectionChanged += (_, _) => UpdateScaleControls();
        CropBox.IsCheckedChanged += (_, _) => UpdateScaleControls();
        UpdateScaleControls();
        HdrBox.SelectionChanged += (_, _) => UpdateProcessingOrderHint();
        SuperResolutionBox.SelectionChanged += (_, _) => UpdateProcessingOrderHint();
        EnableInterpolationBox.PropertyChanged += (_, change) =>
        {
            if (change.Property.Name == nameof(CheckBox.IsChecked)) UpdateProcessingOrderHint();
        };
        EnableNrBox.PropertyChanged += (_, change) =>
        {
            if (change.Property.Name == nameof(CheckBox.IsChecked)) UpdateProcessingOrderHint();
        };
        NrBeforeSuperResolutionBox.PropertyChanged += (_, change) =>
        {
            if (change.Property.Name == nameof(CheckBox.IsChecked)) UpdateProcessingOrderHint();
        };
        AttachValueLabel(IntensitySlider, IntensityValue);
        AttachValueLabel(LocalToneSlider, LocalToneValue);
        AttachValueLabel(LocalStructSlider, LocalStructValue);
        AttachValueLabel(SkinSlider, SkinValue);
        AttachValueLabel(OutputGainSlider, OutputGainValue);
        PassBox.SelectionChanged += (_, _) =>
        {
            if (_loadingPass || PassBox.SelectedIndex < 0) return;
            SaveEditedPass();
            ShowPass(PassBox.SelectedIndex);
        };
        NrPresetBox.SelectionChanged += (_, _) =>
        {
            if (_loadingPass || NrPresetBox.SelectedIndex < 0) return;
            SaveEditedPass();
            RefreshPassList(_editingPass);
        };
        WeightsBox.SelectionChanged += (_, _) => ToolTip.SetTip(WeightsBox, SelectedWeights);
        RefreshPassList(0);
        QualitySlider.PropertyChanged += (_, args) =>
        {
            if (args.Property.Name == nameof(Slider.Value)) QualityValue.Text = ((int)QualitySlider.Value).ToString(CultureInfo.InvariantCulture);
        };

        // Thread startup can stall after the GPU pipeline releases its native session.
        new Thread(OpenOutputDirectories) { IsBackground = true, Name = "Output folder launcher" }.Start();
    }

    /// <summary>由外壳在 XAML 构造完成后注入共享会话：应用保存的设置并建立 NR 版本列表。</summary>
    internal void Attach(AppSession session)
    {
        if (_attached) throw new InvalidOperationException("工作台页只能初始化一次。");
        _attached = true;
        _session = session;
        ApplySettings();
        if (session.StartupWarning is { Length: > 0 } warning)
            Log("设置页指定的 NR 目录不可用，已回退到内置 runtime：" + warning);
        Log("DLSS 宿主: " + DemoPaths.HostDllPath);
        Log($"DLSS 运行库: {(NrRuntimeBox.SelectedItem as NrRuntimeInfo)?.DllPath ?? DemoPaths.RuntimeDllPath}" +
            (DemoPaths.RuntimeProfile is { } profile ? $" · GPU profile {profile}" : ""));
        _ = DetectCapabilitiesAsync();
        Log("FFmpeg: 进程内共享库（avformat/avcodec/avfilter），无外部 ffmpeg/ffprobe 子进程");
    }

    /// <summary>窗口关闭时停止预览、落盘设置并释放位图；幂等。</summary>
    internal void Shutdown()
    {
        if (_closed) return;
        _closed = true;
        _detection.Cancel();
        _detection.Dispose();
        _outputDirectoryRequests.Writer.Complete();
        _previewRenderTimer.Stop();
        if (_session is { } session)
        {
            CaptureInto(session.Settings);
            session.Save();
        }
        _cancellationTokenSource?.Cancel();
        _previewBuffer?.Dispose();
        _sourceSurface.Dispose();
        _outputSurface.Dispose();
    }

    /// <summary>把控件状态写回设置模型（保存于开始转码与窗口关闭时）。</summary>
    private void CaptureInto(AppSettings target)
    {
        target.NrPresetSettingsVersion = AppSettings.CurrentNrPresetSettingsVersion;
        target.NrBackend = SelectedNrBackend;
        target.EnableNr = EnableNrBox.IsChecked == true;
        target.NrRuntimeId = (NrRuntimeBox.SelectedItem as NrRuntimeInfo)?.Id ?? "";
        SaveEditedPass();
        var first = _passes[0];
        target.DlssNrPreset = (int)first.Preset;
        target.NrWeightsB = NrWeightFile.ToSettingsId(SelectedWeights, DemoPaths.RuntimeDir);
        target.NrAdditionalPasses = _passes.Skip(1).ToArray();
        target.EnableNrSecondPass = _passes.Count > 1;
        if (target.EnableNrSecondPass) target.NrSecondPass = _passes[1];
        target.NrOutputGain = OutputGainSlider.Value;
        target.DlssStyle = first.Style;
        target.DlssIntensity = first.Intensity;
        target.DlssLocalTone = first.LocalTone;
        target.DlssLocalStructure = first.LocalStructure;
        target.DlssSkinStructure = first.SkinStructure;
        target.DlssUseAutoMask = first.UseAutoMask;
        target.DlssMotionGuidance = MotionGuidanceBox.IsChecked == true;
        target.DlssFineMotion = FineMotionBox.IsChecked == true;
        target.DlssContinuousHistory = ContinuousHistoryBox.IsChecked == true;
        target.SuperResolutionIndex = SuperResolutionBox.SelectedIndex;
        target.NrBeforeSuperResolution = NrBeforeSuperResolutionBox.IsChecked == true;
        target.EnableInterpolation = EnableInterpolationBox.IsChecked == true;
        target.InterpolationMultiplierIndex = InterpolationMultiplierBox.SelectedIndex;
        target.InterpolationBackendIndex = InterpolationBackendBox.SelectedIndex;
        target.ContainerIndex = ContainerBox.SelectedIndex;
        target.CodecIndex = CodecBox.SelectedIndex;
        target.HardwareIndex = HardwareBox.SelectedIndex;
        target.DecodeModeIndex = DecodeModeBox.SelectedIndex;
        target.Profile = (CodecProfile)Math.Max(0, ProfileBox.SelectedIndex);
        target.Level = SelectedLevel;
        target.Tier = (HevcTier)Math.Max(0, TierBox.SelectedIndex);
        target.GopSize = Int(GopBox.Text);
        target.BFrames = BFramesBox.SelectedIndex - 1;
        target.ScaleWidth = Int(ScaleWidthBox.Text);
        target.ScaleHeight = Int(ScaleHeightBox.Text);
        target.VsrQuality = VsrQualityBox.SelectedIndex + 1;
        target.EncoderPresetIndex = EncoderPresetBox.SelectedIndex;
        target.AudioIndex = AudioBox.SelectedIndex;
        target.AudioTrack = SelectedAudioTrack;
        target.CopySubtitles = CopySubtitlesBox.IsChecked == true;
        target.Quality = (int)QualitySlider.Value;
        target.HdrIndex = HdrBox.SelectedIndex;
        target.FpsIndex = FpsBox.SelectedIndex;
        target.RateControlIndex = RateControlBox.SelectedIndex;
        target.VideoBitrateKbps = Int(VideoBitrateBox.Text);
        target.TwoPass = TwoPassBox.IsChecked == true;
        target.AudioBitrateKbps = Int(AudioBitrateBox.Text);
        target.AudioGainDb = Double(AudioGainBox.Text);
        target.ScaleIndex = ScaleBox.SelectedIndex;
        target.DenoiseIndex = DenoiseBox.SelectedIndex;
        target.DeinterlaceIndex = DeinterlaceBox.SelectedIndex;
        target.CropEnabled = CropBox.IsChecked == true;
        target.CropTop = Int(CropTopBox.Text);
        target.CropBottom = Int(CropBottomBox.Text);
        target.CropLeft = Int(CropLeftBox.Text);
        target.CropRight = Int(CropRightBox.Text);
        target.GifWidth = Int(GifWidthBox.Text);
        target.GifFps = Int(GifFpsBox.Text);
        target.GifMaxColors = Int(GifColorsBox.Text);
        target.GifDitherIndex = GifDitherBox.SelectedIndex;
    }

    /// <summary>恢复控件状态；索引夹到合法范围、Slider 由控件自身夹取，坏配置不致崩溃。</summary>
    private void ApplySettings()
    {
        var settings = _session!.Settings;
        Select(NrBackendBox, Enum.IsDefined(settings.NrBackend) ? (int)settings.NrBackend : 0);
        EnableNrBox.IsChecked = settings.EnableNr;
        _passes.Clear();
        _passes.Add(new NrPassOptions
        {
            Preset = (DlssNrPreset)settings.DlssNrPreset, Style = settings.DlssStyle,
            Intensity = (float)settings.DlssIntensity, LocalTone = (float)settings.DlssLocalTone,
            LocalStructure = (float)settings.DlssLocalStructure, SkinStructure = (float)settings.DlssSkinStructure,
            UseAutoMask = settings.DlssUseAutoMask,
        });
        _passes.AddRange(settings.LoadAdditionalPasses());
        RefreshPassList(0);
        OutputGainSlider.Value = settings.NrOutputGain;
        MotionGuidanceBox.IsChecked = settings.DlssMotionGuidance;
        FineMotionBox.IsChecked = settings.DlssFineMotion;
        FineMotionBox.IsEnabled = MotionGuidanceBox.IsChecked == true;
        ContinuousHistoryBox.IsChecked = settings.DlssContinuousHistory;
        Select(SuperResolutionBox, settings.SuperResolutionIndex);
        NrBeforeSuperResolutionBox.IsChecked = settings.NrBeforeSuperResolution;
        EnableInterpolationBox.IsChecked = settings.EnableInterpolation;
        Select(InterpolationMultiplierBox, settings.InterpolationMultiplierIndex);
        Select(InterpolationBackendBox, settings.InterpolationBackendIndex);
        Select(ContainerBox, settings.ContainerIndex);
        Select(CodecBox, settings.CodecIndex);
        Select(HardwareBox, settings.HardwareIndex);
        Select(DecodeModeBox, settings.DecodeModeIndex);
        Select(ProfileBox, Enum.IsDefined(settings.Profile) ? (int)settings.Profile : 0);
        LoadLevels((VideoCodec)CodecBox.SelectedIndex, settings.Level);
        Select(TierBox, Enum.IsDefined(settings.Tier) ? (int)settings.Tier : 0);
        GopBox.Text = settings.GopSize is >= 1 and <= 1000 ? settings.GopSize.ToString(CultureInfo.InvariantCulture) : "";
        Select(BFramesBox, settings.BFrames is >= 0 and <= 4 ? settings.BFrames + 1 : 0);
        ScaleWidthBox.Text = settings.ScaleWidth.ToString(CultureInfo.InvariantCulture);
        ScaleHeightBox.Text = settings.ScaleHeight.ToString(CultureInfo.InvariantCulture);
        Select(VsrQualityBox, settings.VsrQuality - 1);
        Select(EncoderPresetBox, settings.EncoderPresetIndex);
        Select(AudioBox, settings.AudioIndex);
        Select(TrackModeBox, settings.AudioTrack switch { -1 => 1, > 0 => 2, _ => 0 });
        TrackNumberBox.Text = Math.Max(1, settings.AudioTrack).ToString(CultureInfo.InvariantCulture);
        CopySubtitlesBox.IsChecked = settings.CopySubtitles;
        QualitySlider.Value = settings.Quality;
        Select(HdrBox, settings.HdrIndex);
        Select(FpsBox, settings.FpsIndex);
        Select(RateControlBox, settings.RateControlIndex);
        VideoBitrateBox.Text = settings.VideoBitrateKbps.ToString(CultureInfo.InvariantCulture);
        TwoPassBox.IsChecked = settings.TwoPass;
        AudioBitrateBox.Text = settings.AudioBitrateKbps.ToString(CultureInfo.InvariantCulture);
        AudioGainBox.Text = settings.AudioGainDb.ToString(CultureInfo.InvariantCulture);
        Select(ScaleBox, settings.ScaleIndex);
        Select(DenoiseBox, settings.DenoiseIndex);
        Select(DeinterlaceBox, settings.DeinterlaceIndex);
        CropBox.IsChecked = settings.CropEnabled;
        CropTopBox.Text = settings.CropTop > 0 ? settings.CropTop.ToString(CultureInfo.InvariantCulture) : "";
        CropBottomBox.Text = settings.CropBottom > 0 ? settings.CropBottom.ToString(CultureInfo.InvariantCulture) : "";
        CropLeftBox.Text = settings.CropLeft > 0 ? settings.CropLeft.ToString(CultureInfo.InvariantCulture) : "";
        CropRightBox.Text = settings.CropRight > 0 ? settings.CropRight.ToString(CultureInfo.InvariantCulture) : "";
        GifWidthBox.Text = settings.GifWidth.ToString(CultureInfo.InvariantCulture);
        GifFpsBox.Text = settings.GifFps.ToString(CultureInfo.InvariantCulture);
        GifColorsBox.Text = settings.GifMaxColors.ToString(CultureInfo.InvariantCulture);
        Select(GifDitherBox, settings.GifDitherIndex);
        RefreshNrRuntimes(settings.NrRuntimeId);
        UpdateProcessingOrderHint();
    }

    private static void Select(ComboBox box, int index)
        => box.SelectedIndex = box.ItemCount > 0 ? Math.Clamp(index, 0, box.ItemCount - 1) : -1;

    private void RefreshNrRuntimes_Click(object? sender, RoutedEventArgs e)
        => RefreshNrRuntimes((NrRuntimeBox.SelectedItem as NrRuntimeInfo)?.Id);

    /// <summary>设置页切换目录后由外壳调用：优先选中迁移重映射后的版本 ID。</summary>
    internal void OnNrRuntimeDirectoryChanged(string? preferredRuntimeId)
    {
        var current = (NrRuntimeBox.SelectedItem as NrRuntimeInfo)?.Id;
        RefreshNrRuntimes(preferredRuntimeId ?? current ?? _session?.Settings.NrRuntimeId);
        Log($"NR 运行库目录已切换：{NrRuntimeLocations.EffectiveDirectory}");
    }

    private void RefreshNrRuntimes(string? selectedId)
    {
        selectedId ??= string.Empty;
        var automatic = new NrRuntimeInfo("", DemoPaths.RuntimeDllPath, "自动 · 激活版优先，其次按显卡代际匹配");
        var entries = new List<NrRuntimeInfo> { automatic };
        entries.AddRange(NrRuntimeCatalog.Discover());
        var selected = entries.Find(item => string.Equals(item.Id, selectedId, StringComparison.OrdinalIgnoreCase));
        // 旧的内置激活版已移除。只有这个已知 ID 缺失时才回退到可用的自动版本。
        if (selected == null && selectedId.Equals("runtime/nvngx_dlssnr.dll", StringComparison.OrdinalIgnoreCase)
            && File.Exists(automatic.DllPath))
            selected = automatic;
        if (selected == null)
        {
            selected = new NrRuntimeInfo(selectedId, "", "已缺失 · " + selectedId);
            entries.Add(selected);
        }
        NrRuntimeBox.ItemsSource = entries;
        NrRuntimeBox.SelectedItem = selected;
        RefreshWeights((WeightsBox.SelectedItem as NrWeightFile)?.FilePath ??
            NrWeightFile.ResolveSettingsId(_session?.Settings.NrWeightsB, DemoPaths.RuntimeDir));
        UpdateProcessingOrderHint();
    }

    private string SelectedWeights => (WeightsBox.SelectedItem as NrWeightFile)?.FilePath ?? "";

    private void RefreshWeights(string? path)
    {
        var files = NrWeightFile.Discover(path);
        WeightsBox.ItemsSource = files;
        WeightsBox.SelectedItem = files.FirstOrDefault(f =>
            string.Equals(f.FilePath, path, StringComparison.OrdinalIgnoreCase)) ?? files[0];
    }

    private async void BrowseWeights_Click(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择 B 模型差分权重",
            FileTypeFilter = [new FilePickerFileType("NRWD 权重") { Patterns = ["*.diff"] }],
        });
        if (files.FirstOrDefault()?.TryGetLocalPath() is { Length: > 0 } path) RefreshWeights(path);
    }

    private void RenderPreviewFrames(object? sender, EventArgs e)
    {
        if (_latestProgress.TakeLatest() is { } progress && _runningItem != null && _cancellationTokenSource?.IsCancellationRequested != true)
            ApplyProgress(progress);
        using var frame = _previewBuffer?.TakeLatest();
        if (frame != null)
        {
            _sourceSurface.Update(frame.Source, frame.Width, frame.Height);
            _outputSurface.Update(frame.Processed, frame.Width, frame.Height);
            SourcePlaceholder.IsVisible = false;
            OutputPlaceholder.IsVisible = false;
            var duration = _activeVideo?.DurationSeconds ?? 0;
            PreviewTimeText.Text = $"{TimeSpan.FromSeconds(frame.PositionSeconds):hh\\:mm\\:ss} / {TimeSpan.FromSeconds(duration):hh\\:mm\\:ss}";
            PreviewProgress.Value = frame.TotalFrames > 0 ? Math.Clamp(frame.FramesDone * 100.0 / frame.TotalFrames, 0, 100) : 0;
            PreviewFrameText.Text = $"第 {frame.FramesDone} 帧 · 左右同步";
            _renderedPreviewFrames++;
            if (_previewRate.Elapsed.TotalSeconds >= 1)
            {
                PreviewFpsText.Text = $"预览 {_renderedPreviewFrames / _previewRate.Elapsed.TotalSeconds:0.0} fps";
                _renderedPreviewFrames = 0;
                _previewRate.Restart();
            }
        }
    }

    private void ApplyProgress(TranscodeProgress update)
    {
        Progress.Value = update.TotalFrames > 0 ? update.FramesDone * 100.0 / update.TotalFrames : 0;
        StatusText.Text = $"{update.FramesDone}/{update.TotalFrames} 帧 · {update.Fps:0.0} fps · {update.Elapsed.TotalSeconds:0.0}s";
        FramesText.Text = $"{update.FramesDone} 帧";
        SpeedText.Text = $"处理 {update.Fps:0.0} fps";
        _runningItem?.SetProgress(update.FramesDone, update.TotalFrames, update.Fps);
    }

    private void ResetPreview()
    {
        _previewBuffer?.Dispose();
        _previewBuffer = null;
        _sourceSurface.Dispose();
        _outputSurface.Dispose();
        _latestProgress.TakeLatest();
        SourcePlaceholder.IsVisible = true;
        OutputPlaceholder.IsVisible = true;
        PreviewProgress.Value = 0;
        PreviewTimeText.Text = "00:00:00 / 00:00:00";
        PreviewFrameText.Text = "等待转码";
        PreviewFpsText.Text = "预览 — fps";
        _renderedPreviewFrames = 0;
        _previewRate.Restart();
    }

    private static void AttachValueLabel(Slider slider, TextBlock label)
        => slider.PropertyChanged += (_, args) =>
        {
            if (args.Property.Name == nameof(Slider.Value)) label.Text = $"{slider.Value:0.0}×";
        };

    private void Log(string message)
    {
        Serilog.Log.Information("UI {Message}", message);
        var line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        Dispatcher.UIThread.Post(() =>
        {
            var existing = LogBox.Text ?? "";
            LogBox.Text = existing.Length > 50000 ? line : existing + (existing.Length == 0 ? "" : Environment.NewLine) + line;
        });
    }

    private static IReadOnlySet<string> VideoExtensions => VideoInputs.Extensions;

    /// <summary>接受的输入：视频 + 静态图（单帧 NR，输出 PNG/JPEG）。</summary>
    private static readonly HashSet<string> InputExtensions = new(VideoExtensions.Concat(StillImage.Extensions), StringComparer.OrdinalIgnoreCase);

    private List<string> GetDroppedVideoPaths(DragEventArgs e)
    {
        var paths = new List<string>();
        var files = e.DataTransfer.TryGetFiles();
        if (files is null)
            return paths;

        foreach (var file in files)
        {
            var path = file.TryGetLocalPath();
            if (!string.IsNullOrWhiteSpace(path) &&
                (_capabilities != null && CanAddImages ? InputExtensions : VideoExtensions).Contains(Path.GetExtension(path)))
                paths.Add(path);
        }
        return paths;
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        e.DragEffects = GetDroppedVideoPaths(e).Count > 0
            ? DragDropEffects.Copy
            : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        var paths = GetDroppedVideoPaths(e);
        if (paths.Count == 0)
        {
            StatusText.Text = "请拖入视频或图片文件（MP4 / MKV / MOV / TS / WebM / PNG / JPG…）。";
            Log("拖入内容不是受支持的视频/图片文件。");
            e.Handled = true;
            return;
        }

        AddFiles(paths);
        StatusText.Text = $"已接收 {paths.Count} 个拖入文件。";
        e.Handled = true;
    }

    /// <summary>入队新文件：去重后异步探测规格；运行中也可追加（队列会顺序捡到）。</summary>
    private void AddFiles(IEnumerable<string> paths)
    {
        var added = 0;
        var firstAdded = (QueueItem?)null;
        foreach (var raw in paths)
        {
            var path = raw.Trim().Trim('"');
            if (!File.Exists(path) || !InputExtensions.Contains(Path.GetExtension(path))) continue;
            if (!CanAddImages && StillImage.IsImageFile(path))
            {
                Log($"已跳过 {Path.GetFileName(path)}：{NrUnavailable.Text}");
                continue;
            }
            if (_queue.Any(item => string.Equals(item.InputPath, path, StringComparison.OrdinalIgnoreCase))) continue;
            var item = new QueueItem(path);
            _queue.Add(item);
            firstAdded ??= item;
            added++;
            ProbeItem(item);
        }
        if (added > 0)
        {
            Log($"已加入队列: {added} 个文件（共 {_queue.Count} 项）。");
            if (QueueList.SelectedItem is null) QueueList.SelectedItem = firstAdded;
        }
        UpdateQueueSummary();
    }

    private async void ProbeItem(QueueItem item)
    {
        try
        {
            var video = await Task.Run(() => MediaProbe.Probe(item.InputPath));
            if (_closed) return;
            item.SetProbe(video);
        }
        catch (Exception error)
        {
            if (_closed) return;
            item.SetProbeFailed(error.Message);
            Log($"探测失败 {item.FileName}: {error.Message}");
        }
        if (!_closed && QueueList.SelectedItem == item) ShowItemDetail();
    }

    /// <summary>队列摘要行 + 空态提示 + 清空按钮可用性。</summary>
    private void UpdateQueueSummary()
    {
        var pending = _queue.Count(item => item.State == QueueItemState.Waiting);
        var finished = _queue.Count(item => item.IsFinished);
        QueueSummaryText.Text = _queue.Count == 0
            ? "队列 0 项"
            : finished > 0 ? $"队列 {_queue.Count} 项 · 待处理 {pending} · 已结束 {finished}" : $"队列 {_queue.Count} 项 · 待处理 {pending}";
        QueueEmptyHint.IsVisible = _queue.Count == 0;
        ClearFinishedButton.IsEnabled = finished > 0;
        ResetFinishedButton.IsEnabled = finished > 0 && !CancelButton.IsEnabled;
    }

    private void QueueList_SelectionChanged(object? sender, SelectionChangedEventArgs e)
        => ShowItemDetail();

    /// <summary>详情卡显示选中队列项的探测规格与 HDR 说明。</summary>
    private void ShowItemDetail()
    {
        var item = QueueList.SelectedItem as QueueItem;
        OpenVideoFolderButton.IsEnabled = File.Exists(item?.InputPath);
        InfoText.Text = item == null ? "选择队列中的文件查看源信息" : "源 · " + item.Detail.Replace("\n", " · ");
        OutputInfoText.IsVisible = !string.IsNullOrEmpty(item?.OutputDetail);
        OutputInfoText.Text = "输出 · " + item?.OutputDetail;
        HdrSourceText.Text = item?.Video is { } video
            ? video.IsHdr
                ? $"HDR · {video.ColorTransfer}"
                : "SDR"
            : "";
    }

    private void RemoveItem_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.DataContext is not QueueItem item) return;
        if (item.State == QueueItemState.Running)
        {
            Log($"正在处理，无法移除: {item.FileName}（可点「取消」停止队列）");
            return;
        }
        var selected = QueueList.SelectedItem == item;
        _queue.Remove(item);
        if (selected) QueueList.SelectedItem = null;
        UpdateQueueSummary();
    }

    private void ClearFinished_Click(object? sender, RoutedEventArgs e)
    {
        var finished = _queue.Where(item => item.IsFinished).ToList();
        var selectedRemoved = QueueList.SelectedItem is QueueItem selected && finished.Contains(selected);
        foreach (var item in finished) _queue.Remove(item);
        if (selectedRemoved) QueueList.SelectedItem = null;
        if (finished.Count > 0) Log($"已清空 {finished.Count} 个已结束的队列项。");
        UpdateQueueSummary();
    }

    private void ResetFinished_Click(object? sender, RoutedEventArgs e)
    {
        if (CancelButton.IsEnabled) return;
        var finished = _queue.Where(item => item.IsFinished).ToList();
        if (finished.Count == 0) return;

        foreach (var item in finished) item.Reset();
        UpdateQueueSummary();
        Progress.Value = 0;
        QueueStatusText.Text = "";
        PipelineStatus.Text = "管线就绪 · 等待重新处理";
        StatusText.Text = $"已重置 {finished.Count} 项，点击「开始处理」重新转码。";
        Log($"已将 {finished.Count} 个已结束的队列项重置为待处理。");
    }

    private void OpenLatestOutput_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.DataContext is not QueueItem { CanOpenOutput: true, RevealPath: { } path } item) return;

        item.SetOpeningOutput(true);
        if (!_outputDirectoryRequests.Writer.TryWrite((item, path)))
            item.SetOpeningOutput(false);
    }

    private void OpenOutputDirectories()
    {
        var requests = _outputDirectoryRequests.Reader;
        while (requests.WaitToReadAsync().AsTask().GetAwaiter().GetResult())
        {
            while (requests.TryRead(out var request))
            {
                string? errorMessage = null;
                try
                {
                    if (!TryOpenOutputDirectory(request.Path))
                        errorMessage = $"输出目录不存在：{Path.GetDirectoryName(request.Path)}";
                }
                catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException or ArgumentException
                    or UnauthorizedAccessException or NotSupportedException)
                {
                    errorMessage = "无法打开输出目录：" + error.Message;
                }

                Dispatcher.UIThread.Post(() =>
                {
                    request.Item.SetOpeningOutput(false);
                    if (_closed || errorMessage is null) return;
                    StatusText.Text = errorMessage;
                    Log(errorMessage);
                });
            }
        }
    }

    private static bool TryOpenOutputDirectory(string path)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        Serilog.Log.Debug("请求打开输出目录: {Directory}", directory);
        if (directory is null || !Directory.Exists(directory)) return false;

        // Explorer splits unquoted paths containing commas. Keep a root's trailing
        // separator away from the closing quote by addressing the root as "\.".
        var argument = Path.EndsInDirectorySeparator(directory) ? Path.Combine(directory, ".") : directory;
        using var explorer = Process.Start(new ProcessStartInfo
        {
            // GetFolderPath calls into the shell, which can stall after NGX teardown.
            FileName = Path.GetFullPath(Path.Combine(Environment.SystemDirectory, "..", "explorer.exe")),
            Arguments = $"\"{argument}\"",
            UseShellExecute = false,
        });
        Serilog.Log.Debug("已启动资源管理器: {Directory}", directory);
        return true;
    }

    private async void Browse_Click(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not { } top) return;
        static FilePickerFileType Filter(string name, IEnumerable<string> extensions) =>
            new(name) { Patterns = extensions.Select(ext => "*" + ext).ToArray() };
        var video = Filter("视频文件", VideoExtensions);
        var files = await top.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = CanAddImages ? "选择输入视频或图片（可多选）" : "选择输入视频（可多选）",
            AllowMultiple = true,
            FileTypeFilter = CanAddImages
                ? [Filter("媒体文件", InputExtensions), video, Filter("图片文件", StillImage.Extensions)]
                : [video],
        });
        AddFiles(files.Select(file => file.TryGetLocalPath()).Where(path => path is { Length: > 0 })!);
    }

    private void OpenVideoFolder_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (!TryOpenContainingDirectory((QueueList.SelectedItem as QueueItem)?.InputPath))
                Log("目录不存在，请检查输入路径。");
        }
        catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException or ArgumentException or NotSupportedException or COMException)
        { Log("无法打开目录：" + error.Message); }
    }

    private static bool TryOpenContainingDirectory(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        var fullPath = Path.GetFullPath(path.Trim().Trim('"'));
        var directory = Path.GetDirectoryName(fullPath);
        if (directory == null || !Directory.Exists(directory)) return false;

        if (File.Exists(fullPath))
        {
            // Unicode shell item IDs avoid Explorer's command-line parsing
            // ambiguities for filenames containing commas and brackets.
            Marshal.ThrowExceptionForHR(SHParseDisplayName(fullPath, 0, out var item, 0, out _));
            try { Marshal.ThrowExceptionForHR(SHOpenFolderAndSelectItems(item, 0, 0, 0)); }
            finally { Marshal.FreeCoTaskMem(item); }
        }
        else Process.Start(new ProcessStartInfo(directory) { UseShellExecute = true })?.Dispose();
        return true;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHParseDisplayName(string name, nint bindContext, out nint item, uint attributesIn, out uint attributesOut);
    [DllImport("shell32.dll")]
    private static extern int SHOpenFolderAndSelectItems(nint item, uint count, nint children, uint flags);

    private DlssNrOptions CollectDlssOptions()
    {
        SaveEditedPass();
        var first = _passes[0];
        return new DlssNrOptions
        {
            Preset = first.Preset,
            AdditionalPasses = _passes.Skip(1).ToArray(),
            WeightsB = UsesB ? SelectedWeights : "",
            OutputGain = (float)OutputGainSlider.Value,
            Style = first.Style, Intensity = first.Intensity, LocalTone = first.LocalTone,
            LocalStructure = first.LocalStructure, SkinStructure = first.SkinStructure,
            UseAutoMask = first.UseAutoMask,
            MotionGuidance = MotionGuidanceBox.IsEnabled && MotionGuidanceBox.IsChecked == true,
            FineMotion = FineMotionBox.IsEnabled && FineMotionBox.IsChecked == true,
            ContinuousHistory = ContinuousHistoryBox.IsChecked == true,
            TemporalStabilization = ContinuousHistoryBox.IsChecked == true,
        };
    }

    private int SelectedAudioTrack => TrackModeBox.SelectedIndex switch
    {
        1 => -1, 2 => Int(TrackNumberBox.Text), _ => 0,
    };

    private VideoTranscodeOptions CollectVideoOptions()
    {
        var container = (VideoContainer)Math.Clamp(ContainerBox.SelectedIndex, 0, 4);
        var codec = container == VideoContainer.Gif ? VideoCodec.Gif : (VideoCodec)Math.Clamp(CodecBox.SelectedIndex, 0, 4);
        var hardware = (HardwareBackend)Math.Clamp(HardwareBox.SelectedIndex, 0, 3);
        var audio = container == VideoContainer.Gif ? AudioCodec.None : (AudioCodec)Math.Clamp(AudioBox.SelectedIndex, 0, 7);
        var preset = EncoderPresetBox.SelectedIndex switch { 0 => "p1", 1 => "p3", 3 => "p7", _ => "p5" };
        var fpsMode = InterpolationEnabled || FpsBox.SelectedIndex == 0 ? FpsMode.SameAsSource : FpsMode.Fixed;
        var fps = FpsBox.SelectedIndex switch
        {
            1 => 24, 3 => 60, 4 => 24000d / 1001, 5 => 25, 6 => 30000d / 1001,
            7 => 50, 8 => 60000d / 1001, 9 => 120, _ => 30,
        };
        var scale = OutputScale();
        bool gif = container == VideoContainer.Gif;
        var denoise = (DenoiseMode)Math.Clamp(DenoiseBox.SelectedIndex, 0, 3);
        var gifDither = GifDitherBox.SelectedItem is ComboBoxItem gifItem ? gifItem.Tag?.ToString() ?? "bayer" : "bayer";
        return new VideoTranscodeOptions
        {
            Container = container, VideoCodec = codec, HardwareBackend = hardware, AudioCodec = audio,
            Profile = gif ? CodecProfile.Auto : (CodecProfile)Math.Max(0, ProfileBox.SelectedIndex),
            Level = gif ? 0 : SelectedLevel, Tier = gif ? HevcTier.Auto : (HevcTier)Math.Max(0, TierBox.SelectedIndex),
            GopSize = gif ? 0 : Int(GopBox.Text), BFrames = gif ? -1 : BFramesBox.SelectedIndex - 1,
            AudioTrack = SelectedAudioTrack, CopySubtitles = CopySubtitlesBox.IsEnabled && CopySubtitlesBox.IsChecked == true,
            RateControl = RateControlBox.SelectedIndex == 1 ? RateControlMode.Bitrate : RateControlMode.Quality,
            Quality = (int)QualitySlider.Value, VideoBitrateKbps = Int(VideoBitrateBox.Text),
            AudioBitrateKbps = Math.Clamp(Int(AudioBitrateBox.Text), 32, 512), AudioGainDb = Double(AudioGainBox.Text),
            TwoPassEnabled = TwoPassBox.IsEnabled && TwoPassBox.IsChecked == true,
            EncoderPreset = preset, FpsMode = fpsMode, FpsValue = fps,
            ScaleMode = scale.Mode, ScaleWidth = scale.Width, ScaleHeight = scale.Height, Denoise = denoise,
            Deinterlace = (DeinterlaceMode)Math.Clamp(DeinterlaceBox.SelectedIndex, 0, 2),
            CropEnabled = CropBox.IsChecked == true, CropTop = Int(CropTopBox.Text), CropBottom = Int(CropBottomBox.Text),
            CropLeft = Int(CropLeftBox.Text), CropRight = Int(CropRightBox.Text), PreserveHdr = HdrBox.SelectedIndex != 2,
            ForceHdr = HdrBox.IsEnabled && HdrBox.SelectedIndex == 1, GifWidth = Math.Clamp(Int(GifWidthBox.Text), 64, 800),
            GifFps = Math.Clamp(Int(GifFpsBox.Text), 1, 30), GifMaxColors = Math.Clamp(Int(GifColorsBox.Text), 32, 256),
            GifDither = gifDither,
        };
    }

    private void RefreshExperimental_Click(object? sender, RoutedEventArgs e) => UpdateProcessingOrderHint();

    private void UpdateProcessingOrderHint()
    {
        var runtime = NrRuntimeBox.SelectedItem as NrRuntimeInfo;
        bool runtimeExists = File.Exists(runtime?.DllPath ?? DemoPaths.RuntimeDllPath);
        UpdateNrAvailability(runtimeExists);
        UpdateEncodingAvailability();
        var enabled = CollectSuperResolutionScale() > 1;
        VsrQualityBox.IsEnabled = enabled;
        var nrEnabled = NrEnabled;
        NrSettings.IsEnabled = nrEnabled;
        var interpolate = InterpolationEnabled;
        InterpolationMultiplierBox.IsEnabled = interpolate;
        InterpolationBackendBox.IsEnabled = interpolate;
        FpsBox.IsEnabled = !interpolate;
        GifFpsBox.IsEnabled = !interpolate;
        NrBeforeSuperResolutionBox.IsEnabled = enabled && nrEnabled;
        if (Experimental)
        {
            RuntimeBadge.Text = $"{SelectedNrBackend} NR · 实验";
            RuntimeBadge.Tone = "off";
            ProcessingOrderHint.Text = "实验性 NR 使用软件解码，仅处理 SDR，超分与补帧已暂停。";
            return;
        }
        RuntimeBadge.Text = !EnableNrBox.IsEnabled ? "NR · 不可用" : !nrEnabled ? "NR · 已关闭"
            : runtimeExists ? "NR 运行库 · 就绪" : "NR 运行库 · 缺失";
        RuntimeBadge.Tone = !nrEnabled ? "off" : runtimeExists ? "ready" : "missing";
        NrRuntimeHint.Text = runtimeExists
            ? "「自动」优先使用用户目录或根目录激活版，再按本机 RTX 代际匹配 nr\\ 下的版本。"
            : "所选 NR DLL 不存在。请放回文件后刷新，或选择其他版本。";
        ProcessingOrderHint.Text = !nrEnabled ? enabled ? "仅 RTX Video 超分 → 编码。NR、光流和历史累积已跳过。"
                : "NR 与超分均已关闭：直接转码，可在「画面」页配置输出滤镜。"
            : !enabled ? "超分已关闭：仅处理 DLSS NR。"
            : NrBeforeSuperResolutionBox.IsChecked == true
                ? "NR → 超分 → 编码。NR 在源分辨率处理，速度更快。"
                : "超分 → NR → 编码。NR 在放大后的分辨率处理，可对照更细的视觉效果，耗时增加。";
        if (interpolate) ProcessingOrderHint.Text += InterpolationBackendBox.SelectedIndex > 0 ? " 编码前启用 RIFE GPU 补帧（仅 SDR）。" : " 编码前启用 NVIDIA 光流补帧。";
        if (HdrBox.SelectedIndex == 1)
            ProcessingOrderHint.Text += interpolate && InterpolationBackendBox.SelectedIndex > 0
                ? " RIFE 保持 SDR 输出，跳过强制 HDR 映射。"
                : " SDR 源在补帧后通过驱动 RTX Video HDR 映射为 HDR10；HDR 源沿用原路径。";
    }

    private int CollectSuperResolutionScale()
    {
        if (SuperResolutionModule.IsEnabled && SuperResolutionBox.SelectedItem is ComboBoxItem item &&
            int.TryParse(item.Tag?.ToString(), out var scale))
            return RtxVideoSuperResolutionHost.NormalizeScale(scale);
        return 1;
    }

    private static int Int(string? text) => int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? Math.Max(0, value) : 0;
    private static double Double(string? text) => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? Math.Clamp(value, -30, 30) : 0;

    private static string ContainerExtension(VideoContainer container) => container switch
    {
        VideoContainer.Mkv => ".mkv", VideoContainer.Mov => ".mov", VideoContainer.Avi => ".avi",
        VideoContainer.Gif => ".gif", _ => ".mp4",
    };

    private async void Start_Click(object? sender, RoutedEventArgs e)
    {
        if (!_queue.Any(item => item.State == QueueItemState.Waiting))
        {
            StatusText.Text = _queue.Count == 0 ? "队列为空，请先添加视频或图片。" : "没有待处理项。点击「重置已完成」可重新转码。";
            return;
        }
        if (_capabilities == null) return;
        if (_checkingRife && InterpolationEnabled && InterpolationBackendBox.SelectedIndex > 0)
        {
            StatusText.Text = "正在检查 RIFE 提供程序，完成后可开始。也可以选择可用的光流补帧或关闭补帧。";
            return;
        }
        if (!NrEnabled && _queue.All(item => item.State != QueueItemState.Waiting || item.IsImage))
        {
            StatusText.Text = "图片增强需要可用且已启用的 DLSS NR。";
            return;
        }
        if (Experimental && ExperimentalNr.InstallationError(SelectedNrBackend) is { } reason)
        {
            OptionsTabs.SelectedIndex = 4;
            StatusText.Text = reason;
            UpdateProcessingOrderHint();
            return;
        }
        if (!ValidateEncodingFields()) return;
        var videoOptions = CollectVideoOptions();
        string runtimeDllPath;
        try { runtimeDllPath = NrEnabled && !Experimental ? NrRuntimeCatalog.Resolve((NrRuntimeBox.SelectedItem as NrRuntimeInfo)?.Id) : ""; }
        catch (FileNotFoundException error)
        {
            StatusText.Text = error.Message;
            RefreshNrRuntimes((NrRuntimeBox.SelectedItem as NrRuntimeInfo)?.Id);
            return;
        }

        // NGX 宿主是进程级单例状态：必须等上一任务完全清理（shutdown + ffmpeg 回收）
        // 后才能开新会话，否则并发 init/shutdown 会导致新任务速度异常甚至闪退。
        if (_pipelineTask is { } previous && !previous.IsCompleted)
        {
            _cancellationTokenSource?.Cancel();
            StatusText.Text = "正在停止上一任务…";
            Log("等待上一任务清理完成…");
            try { await previous; } catch { }
        }
        _cancellationTokenSource?.Dispose();
        _cancellationTokenSource = null;
        _pipelineTask = null;
        var generation = ++_runGeneration;

        // 队列开始即快照全部设置：整批共用同一配置，运行中改动控件不影响本批。
        var options = new TranscodeOptions
        {
            HostDllPath = DemoPaths.HostDllPath,
            RuntimeDllPath = runtimeDllPath,
            LogPath = DemoPaths.LogPath,
            EnableNr = NrEnabled, NrBackend = SelectedNrBackend,
            DecodeMode = Experimental ? VideoDecodeMode.Software : (VideoDecodeMode)Math.Clamp(DecodeModeBox.SelectedIndex, 0, 2),
            EnableInterpolation = InterpolationEnabled,
            InterpolationMultiplier = InterpolationMultiplierBox.SelectedIndex switch { 1 => 4, 2 => 6, _ => 2 },
            InterpolationBackend = InterpolationBackendBox.SelectedIndex > 0 ? FrameInterpolationBackend.Rife : FrameInterpolationBackend.NvidiaOpticalFlow,
            InterpolationModel = InterpolationBackendBox.SelectedIndex == 2 ? RifeModel.Full : RifeModel.Lite,
            VsrHostDllPath = DemoPaths.VsrHostDllPath, VsrRuntimeDllPath = DemoPaths.VsrRuntimeDllPath, VsrLogPath = DemoPaths.VsrLogPath,
            SuperResolutionScale = CollectSuperResolutionScale(), SuperResolutionQuality = VsrQualityBox.SelectedIndex + 1,
            NrBeforeSuperResolution = NrBeforeSuperResolutionBox.IsChecked == true,
            Dlss = Experimental ? new DlssNrOptions() : CollectDlssOptions(), Video = videoOptions, VideoEncoder = VideoCodecNames.Encoder(videoOptions),
            Quality = (int)QualitySlider.Value,
            CopyAudio = videoOptions.AudioCodec != AudioCodec.None, EnablePreviewFrames = true,
            PreviewFramesPerSecond = 60,
        };
        // 转码定参即落盘：之后即使闪退，配置也不丢（窗口关闭时还会再存一次）。
        if (_session is { } session)
        {
            CaptureInto(session.Settings);
            session.Save();
            session.IsProcessing = true;
        }
        var orderLabel = options.NrBackend != NrBackend.Nvidia ? $"{options.NrBackend} NR（实验）"
            : !options.EnableNr ? options.SuperResolutionScale <= 1 ? "直接转码" : $"RTX Video {options.SuperResolutionScale}×"
            : options.SuperResolutionScale <= 1 ? "DLSS NR"
            : options.NrBeforeSuperResolution ? $"DLSS NR → RTX Video {options.SuperResolutionScale}×"
            : $"RTX Video {options.SuperResolutionScale}× → DLSS NR";
        if (options.EnableInterpolation) orderLabel += $" → {options.InterpolationBackend} 补帧 {options.InterpolationMultiplier}×";
        var pendingCount = _queue.Count(item => item.State == QueueItemState.Waiting);
        Log($"开始队列: {pendingCount} 个待处理文件 · 设置按当前快照对整批生效 · {orderLabel} · {options.VideoEncoder}");
        if (options.EnableNr && options.NrBackend == NrBackend.Nvidia)
            Log($"光流运动矢量: {(options.Dlss.MotionGuidance ? "开启" : "关闭")} · NR 连续历史: {(options.Dlss.ContinuousHistory ? "开启" : "关闭")}");

        _cancellationTokenSource = new CancellationTokenSource();
        var token = _cancellationTokenSource.Token;
        var overwriteOutput = OverwriteOutputBox.IsChecked == true;
        StartButton.IsEnabled = false; CancelButton.IsEnabled = true; CompareButton.IsEnabled = false; Progress.Value = 0;
        OverwriteOutputBox.IsEnabled = false;
        UpdateQueueSummary();
        _pipelineTask = RunQueueAsync(options, orderLabel, overwriteOutput, generation, token);
        try { await _pipelineTask; }
        catch { /* 队列异常已在 RunQueueAsync 内按项消化 */ }
        finally
        {
            if (_session is { } current) current.IsProcessing = false;
            if (generation == _runGeneration)
            {
                StartButton.IsEnabled = true;
                CancelButton.IsEnabled = false;
                OverwriteOutputBox.IsEnabled = true;
                UpdateQueueSummary();
            }
        }
    }

    /// <summary>批量队列主循环：顺序处理 Waiting 项（Core 的 PipelineGate 保证全局串行），
    /// 单项失败标记后继续下一项；取消则当前项中止、剩余标「已跳过」。运行中新入队项会被顺序捡到。</summary>
    private async Task RunQueueAsync(TranscodeOptions batchOptions, string orderLabel, bool overwriteOutput, int generation, CancellationToken token)
    {
        var extension = ContainerExtension(batchOptions.Video.Container);
        int done = 0, failed = 0, skipped = 0, index = 0;
        while (!token.IsCancellationRequested)
        {
            var item = _queue.FirstOrDefault(entry => entry.State == QueueItemState.Waiting);
            if (item is null) break;
            index++;

            string output;
            var itemExtension = item.IsImage ? ".png" : extension;
            var previousOutput = item.LatestOutput;
            var replaceOutput = overwriteOutput && File.Exists(previousOutput)
                && string.Equals(Path.GetExtension(previousOutput), itemExtension, StringComparison.OrdinalIgnoreCase);
            try
            {
                output = replaceOutput ? previousOutput! : OutputFileNames.ForInput(item.InputPath, itemExtension);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                item.SetFailed("输出路径无效: " + error.Message);
                failed++;
                Log($"失败 ({index}): {item.FileName} · 输出路径无效: {error.Message.Split('\n')[0]}");
                UpdateQueueSummary();
                continue;
            }

            item.SetRunning();
            _runningItem = item;
            _activeVideo = item.Video;
            ResetPreview();
            _previewBuffer = new TranscodePreviewBuffer(960, 540);
            if (generation == _runGeneration)
            {
                Progress.Value = 0;
                PipelineStatus.Text = $"{orderLabel} 正在处理帧…";
                LivePreviewText.Text = "SYNC · 源帧与输出帧同步";
                var remaining = _queue.Count(entry => entry.State == QueueItemState.Waiting);
                QueueStatusText.Text = $"队列进行中 · 第 {index} 项 · 待处理 {remaining} · 成功 {done} · 失败 {failed}";
            }
            Log($"开始转码 ({index}): {item.FileName} → {Path.GetFileName(output)} · {batchOptions.VideoEncoder} · {orderLabel}");
            try
            {
                var options = batchOptions with { PreviewSink = _previewBuffer };
                var result = replaceOutput
                    ? await ReplaceOutputAsync(item.InputPath, output, options, _latestProgress, token)
                    : await DlssVideoPipeline.RunAsync(item.InputPath, output, options, _latestProgress, token);
                _lastOutputPath = result.OutputPath;
                _runningItem = null;
                item.SetDone(result, batchOptions.EnableInterpolation, batchOptions.InterpolationMultiplier);
                done++;
                if (!item.IsImage)
                {
                    // Read actual stream metadata only after a successful publish. A probe error must
                    // never turn a completed export into a failure or clear its last output path.
                    try { item.SetOutputDetail(await Task.Run(() => MediaProbe.Probe(result.OutputPath))); }
                    catch (Exception error) { Log($"无法读取输出规格 {item.FileName}: {error.Message}"); }
                    if (!_closed && QueueList.SelectedItem == item) ShowItemDetail();
                }
                if (generation == _runGeneration)
                {
                    Progress.Value = 100;
                    CompareButton.IsEnabled = File.Exists(result.OutputPath);
                    FramesText.Text = $"{result.FramesProcessed} 帧";
                    SpeedText.Text = $"处理 {result.AverageFps:0.0} fps";
                    OutputText.Text = $"{result.OutputBytes / 1048576.0:0.0} MiB";
                    StatusText.Text = $"完成 · {item.FileName} · {result.AverageFps:0.0} fps";
                    LivePreviewText.Text = "完成 · 停留在最后一帧";
                }
                Log($"完成 ({index}): {item.FileName} · {result.FramesProcessed} 帧 · {result.AverageFps:0.0} fps · {result.OutputBytes / 1048576.0:0.0} MiB");
            }
            catch (OperationCanceledException error)
            {
                var partialPath = (error as TranscodeCanceledException)?.OutputPath;
                item.SetCancelled(partialPath);
                StatusText.Text = partialPath == null ? "已取消" : $"已保留片段 · {Path.GetFileName(partialPath)}";
                LivePreviewText.Text = "已取消";
                if (partialPath != null) Log($"已保留片段: {partialPath}");
                Log($"已取消: {item.FileName} · 队列停止");
                break;
            }
            catch (Exception error)
            {
                item.SetFailed(error.Message);
                failed++;
                Log($"失败 ({index}): {item.FileName} · {error.Message.Split('\n')[0]}");
            }
            finally
            {
                _runningItem = null;
                UpdateQueueSummary();
            }
        }

        foreach (var pending in _queue.Where(entry => entry.State == QueueItemState.Waiting).ToList())
        {
            pending.SetSkipped();
            skipped++;
            Log($"已跳过: {pending.FileName}");
        }
        UpdateQueueSummary();
        if (generation == _runGeneration)
        {
            QueueStatusText.Text = $"队列结束 · 成功 {done} · 失败 {failed} · 跳过 {skipped}";
            PipelineStatus.Text = token.IsCancellationRequested ? "队列已取消"
                : failed == 0 && skipped == 0 && done > 0 ? "队列完成 · 全部成功"
                : done + failed + skipped == 0 ? "管线就绪" : $"队列结束 · 成功 {done} / 失败 {failed} / 跳过 {skipped}";
        }
        Log($"队列结束: 成功 {done} · 失败 {failed} · 跳过 {skipped}");
    }

    private async Task<TranscodeResult> ReplaceOutputAsync(string input, string output, TranscodeOptions options,
        IProgress<TranscodeProgress> progress, CancellationToken token)
    {
        // Write beside the destination so the completed file can replace it in one move.
        var directory = Path.Combine(Path.GetDirectoryName(output)!, ".dlss5-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var stagedPath = Path.Combine(directory, "output" + Path.GetExtension(output));
        var actualPath = stagedPath;
        bool keepStaged = false;
        try
        {
            var result = await DlssVideoPipeline.RunAsync(input, stagedPath, options, progress, token);
            actualPath = result.OutputPath;
            if (token.IsCancellationRequested && !StillImage.IsImageFile(input))
                throw new TranscodeCanceledException(actualPath, token);
            token.ThrowIfCancellationRequested();
            File.Move(actualPath, output, overwrite: true);
            return result with { OutputPath = output };
        }
        catch (TranscodeCanceledException cancelled)
        {
            actualPath = cancelled.OutputPath;
            string partialPath;
            try
            {
                partialPath = OutputFileNames.Available(output);
                File.Move(actualPath, partialPath);
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                keepStaged = true;
                Log($"片段移出临时目录失败，保留在 {actualPath}：{error.Message}");
                throw new TranscodeCanceledException(actualPath, token);
            }
            throw new TranscodeCanceledException(partialPath, token);
        }
        finally
        {
            if (!keepStaged)
            {
                try
                {
                    File.Delete(actualPath);
                    if (actualPath != stagedPath) File.Delete(stagedPath);
                    Directory.Delete(directory);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                {
                    Log($"无法清理临时输出目录 {directory}：{error.Message}");
                }
            }
        }
    }

    private void Cancel_Click(object? sender, RoutedEventArgs e) => RequestCancellation();

    internal void RequestCancellation()
    {
        StatusText.Text = "正在取消，等待处理结束…";
        _cancellationTokenSource?.Cancel();
    }

    private void Compare_Click(object? sender, RoutedEventArgs e)
    {
        if (_lastOutputPath is { } output && File.Exists(output))
        {
            LivePreviewText.Text = "输出已载入 · 预览保持与转码最后一帧同步";
            Log("输出已载入；双路画面保持在最近一次转码帧。");
        }
    }

    private void ClearLog_Click(object? sender, RoutedEventArgs e) => LogBox.Text = "";

    private sealed class LatestProgress : IProgress<TranscodeProgress>
    {
        private readonly object _gate = new();
        private TranscodeProgress? _latest;

        public void Report(TranscodeProgress progress)
        {
            lock (_gate) _latest = progress;
        }

        public TranscodeProgress? TakeLatest()
        {
            lock (_gate)
            {
                var progress = _latest;
                _latest = null;
                return progress;
            }
        }
    }

    private sealed class PreviewSurface : IDisposable
    {
        private readonly Image _image;
        private WriteableBitmap? _bitmap;
        private int _width;
        private int _height;

        public PreviewSurface(Image image) => _image = image;

        public unsafe void Update(ReadOnlySpan<byte> data, int width, int height)
        {
            if (width <= 0 || height <= 0 || data.Length < checked(width * height * 4)) return;
            if (_bitmap is null || _width != width || _height != height)
            {
                _bitmap?.Dispose();
                _bitmap = new WriteableBitmap(new PixelSize(width, height), new Vector(96, 96), PixelFormat.Rgba8888, AlphaFormat.Opaque);
                _width = width;
                _height = height;
                _image.Source = _bitmap;
            }
            using var locked = _bitmap.Lock();
            var sourceStride = width * 4;
            for (var y = 0; y < height; y++)
                data.Slice(y * sourceStride, sourceStride)
                    .CopyTo(new Span<byte>((void*)IntPtr.Add(locked.Address, y * locked.RowBytes), sourceStride));
            _image.InvalidateVisual();
        }

        public void Dispose()
        {
            _image.Source = null;
            _bitmap?.Dispose();
            _bitmap = null;
        }
    }
}
