using Avalonia.Controls;
using Dlss5Demo.Core;

namespace Dlss5Demo.App.Views;

public partial class WorkbenchView
{
    private VideoCapabilities? _capabilities;
    private readonly CancellationTokenSource _detection = new();
    private bool _updatingAvailability;
    private bool _checkingRife;
    private NrBackend SelectedNrBackend => NrBackendBox.SelectedIndex switch
    {
        1 => NrBackend.Amd, 2 => NrBackend.Intel, _ => NrBackend.Nvidia,
    };
    private bool Experimental => SelectedNrBackend != NrBackend.Nvidia;
    private bool CanAddImages => Experimental || EnableNrBox.IsEnabled;
    private bool NrEnabled => Experimental || EnableNrBox.IsEnabled && EnableNrBox.IsChecked == true;
    private bool InterpolationEnabled => InterpolationModule.IsEnabled && EnableInterpolationBox.IsChecked == true;

    private async Task DetectCapabilitiesAsync()
    {
        StartButton.IsEnabled = AddButton.IsEnabled = false;
        GpuHint.Text = "正在检测显卡、驱动和编码器…";
        RuntimeBadge.Text = "正在检测 GPU";
        var token = _detection.Token;
        VideoCapabilities capabilities;
        try
        {
            capabilities = await Task.Run(() => VideoCapabilities.Detect(token), token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return; }
        catch (Exception error)
        {
            Log($"显卡检测失败，保留软件路径：{error.Message}");
            capabilities = new VideoCapabilities();
        }
        if (_closed) return;
        _checkingRife = capabilities.RifeLite || capabilities.RifeFull;
        ApplyCapabilities(capabilities);
        StartButton.IsEnabled = AddButton.IsEnabled = true;
        var inputOverride = Environment.GetEnvironmentVariable("DLSS5_INPUT");
        if (!string.IsNullOrWhiteSpace(inputOverride)) AddFiles([inputOverride]);
        Log($"显卡：{GpuHint.Text} · 编码器：{string.Join(", ", capabilities.Encoders)}");

        // Windows ML catalog servicing can take a minute. Other functions are already usable.
        if (!_checkingRife) return;
        bool available = await Task.Run(VideoCapabilities.HasRifeProvider);
        if (_closed || !ReferenceEquals(_capabilities, capabilities)) return;
        _checkingRife = false;
        if (!available)
            Log("Windows ML 未找到 NVIDIA TensorRT RTX 提供程序，已禁用 RIFE。");
        ApplyCapabilities(available ? capabilities : capabilities with { RifeLite = false, RifeFull = false });
    }

    private static void SetModule(Control module, bool available)
    {
        module.IsEnabled = available;
        module.Opacity = available ? 1 : .55;
    }

    private static void SetChoice(ComboBox box, int index, bool available)
    {
        if (box.Items[index] is ComboBoxItem option) option.IsEnabled = available;
    }

    private void ApplyCapabilities(VideoCapabilities caps)
    {
        if (!caps.RifeLite && !caps.RifeFull) _checkingRife = false;
        _capabilities = caps;
        var names = caps.Adapters.Length == 0 ? "未检测到可用显卡" : string.Join("、", caps.Adapters);
        var missing = new List<string>();
        if (!caps.HasRtx) missing.Add("NVIDIA DLSS NR");
        if (!caps.Nvdec) missing.Add("NVDEC");
        if (!caps.Vsr) missing.Add("RTX Video 超分");
        if (!caps.DriverHdr) missing.Add("驱动 HDR");
        if (!caps.Vulkan) missing.Add("光流补帧");
        if (!caps.RifeFull && !caps.RifeLite) missing.Add("RIFE");
        GpuHint.Text = missing.Count == 0 ? names : $"{names} · 不可用：{string.Join("、", missing)}";
        if (_checkingRife) GpuHint.Text += " · 正在检查 RIFE 提供程序…";
        SetModule(SuperResolutionModule, caps.Vsr);
        if (!caps.Vsr) SuperResolutionBox.SelectedIndex = 0;
        SetModule(InterpolationModule, caps.CanInterpolate);
        var backends = new[] { caps.Vulkan, caps.RifeLite, caps.RifeFull };
        for (int i = 0; i < backends.Length; i++)
            SetChoice(InterpolationBackendBox, i, backends[i] && (i == 0 || !_checkingRife));
        if (!caps.CanInterpolate) EnableInterpolationBox.IsChecked = false;
        else if (InterpolationBackendBox.SelectedIndex < 0 || !backends[InterpolationBackendBox.SelectedIndex])
            InterpolationBackendBox.SelectedIndex = Array.IndexOf(backends, true);
        SetChoice(DecodeModeBox, 1, caps.Nvdec);
        if (!caps.Nvdec) DecodeModeBox.SelectedIndex = 2;
        DecodeModeBox.IsEnabled = caps.Nvdec;
        MotionGuidanceBox.IsEnabled = caps.OpticalFlow;
        FineMotionBox.IsEnabled = caps.FineFlow && MotionGuidanceBox.IsChecked == true;
        UpdateProcessingOrderHint();
    }

    private void UpdateEncodingAvailability()
    {
        if (_capabilities is not { } caps || _updatingAvailability) return;
        _updatingAvailability = true;
        try
        {
            bool gif = ContainerBox.SelectedIndex == (int)VideoContainer.Gif;
            CodecBox.IsEnabled = AudioBox.IsEnabled = CopySubtitlesBox.IsEnabled = !gif;
            var audio = (AudioCodec)AudioBox.SelectedIndex;
            TrackModeBox.IsEnabled = !gif && audio != AudioCodec.None;
            TrackNumberBox.IsEnabled = TrackModeBox.IsEnabled && TrackModeBox.SelectedIndex == 2;
            AudioGainBox.IsEnabled = !gif && audio is not (AudioCodec.None or AudioCodec.Copy);
            AudioBitrateBox.IsEnabled = AudioGainBox.IsEnabled && audio != AudioCodec.Flac;
            QualitySlider.IsEnabled = !gif && RateControlBox.SelectedIndex == 0;
            VideoBitrateBox.IsEnabled = !gif && RateControlBox.SelectedIndex == 1;
            RateControlBox.IsEnabled = !gif;
            var codec = gif ? VideoCodec.Gif : (VideoCodec)CodecBox.SelectedIndex;
            QualityPanel.IsVisible = RateControlBox.SelectedIndex == 0;
            BitratePanel.IsVisible = !QualityPanel.IsVisible;
            bool hardware = false;
            foreach (var backend in Enum.GetValues<HardwareBackend>())
            {
                bool supported = caps.CanEncode(codec, backend);
                SetChoice(HardwareBox, (int)backend, backend == HardwareBackend.Software || supported);
                hardware |= backend != HardwareBackend.Software && supported;
            }
            if (!caps.CanEncode(codec, (HardwareBackend)HardwareBox.SelectedIndex))
                HardwareBox.SelectedIndex = 0;
            HardwareBox.IsEnabled = hardware;
            UpdateConstraintControls(caps, codec);
            bool rife = InterpolationEnabled && InterpolationBackendBox.SelectedIndex > 0;
            bool forceHdr = !Experimental && caps.DriverHdr && !rife &&
                !(codec == VideoCodec.H265 && ProfileBox.SelectedIndex == (int)CodecProfile.Main) &&
                caps.CanEncode(codec, (HardwareBackend)HardwareBox.SelectedIndex, tenBit: true);
            SetChoice(HdrBox, 1, forceHdr);
            if (!Experimental && !forceHdr && HdrBox.SelectedIndex == 1) HdrBox.SelectedIndex = 0;
            HdrBox.IsEnabled = !gif && !Experimental;
            TwoPassBox.IsEnabled = !Experimental && HardwareBox.SelectedIndex == 0 && RateControlBox.SelectedIndex == 1 &&
                codec is VideoCodec.H264 or VideoCodec.H265;
            EncoderPresetBox.IsEnabled = !gif && codec != VideoCodec.Mpeg4 && HardwareBox.SelectedIndex is 0 or 1;
        }
        finally { _updatingAvailability = false; }
    }

    private void UpdateNrAvailability(bool runtimeExists)
    {
        if (_capabilities is not { } caps) return;
        bool hardware = caps.HasRtx && File.Exists(DemoPaths.HostDllPath);
        bool available = hardware && runtimeExists;
        SetModule(NrModule, hardware);
        EnableNrBox.IsEnabled = available;
        NrModule.IsVisible = !Experimental;
        ExperimentalPanel.IsVisible = Experimental;
        ExperimentalDecoder.IsVisible = Experimental;
        DecodeModeBox.IsVisible = !Experimental;
        SetModule(SuperResolutionModule, !Experimental && caps.Vsr);
        SetModule(InterpolationModule, !Experimental && caps.CanInterpolate);
        if (Experimental)
        {
            ExperimentalDirectory.Text = ExperimentalNr.DirectoryFor(SelectedNrBackend);
            ExperimentalStatus.Text = ExperimentalNr.InstallationError(SelectedNrBackend, includeDirectory: false)
                ?? (ExperimentalNr.UsesBundledAssets(SelectedNrBackend)
                    ? "已内置组件与模型。开始处理时验证显卡和驱动。"
                    : "已找到外部组件与模型。开始处理时验证显卡和驱动。");
        }
        AddButton.Content = CanAddImages ? "添加视频/图片" : "添加视频";
        QueueEmptyHint.Text = CanAddImages ? "将视频或图片拖到这里，或点击「添加视频/图片」"
            : "将视频拖到这里，或点击「添加视频」";
        NrUnavailable.IsVisible = !available;
        NrUnavailable.Text = !hardware ? "DLSS NR 和图片增强需要 NVIDIA RTX 显卡及 NR 宿主。"
            : "缺少 NR 运行库，请选择有效版本或在设置页更改目录。";
        NrSettings.Opacity = hardware && !available ? .55 : 1;
    }
}
