using Avalonia.Controls;
using Dlss5Demo.Core;

namespace Dlss5Demo.App.Views;

public partial class WorkbenchView
{
    private VideoCodec? _levelCodec;
    private int[] _levels = [0];
    private int SelectedLevel => LevelBox.SelectedIndex >= 0 && LevelBox.SelectedIndex < _levels.Length
        ? _levels[LevelBox.SelectedIndex] : 0;

    private void LoadLevels(VideoCodec codec, int selected)
    {
        if (_levelCodec != codec)
        {
            _levelCodec = codec;
            _levels = [0, .. EncoderConstraints.Levels(codec)];
            LevelBox.ItemsSource = _levels.Select(value => value == 0 ? "自动" : EncoderConstraints.LevelName(value)).ToArray();
        }
        LevelBox.SelectedIndex = Math.Max(0, Array.IndexOf(_levels, selected));
    }

    private void UpdateConstraintControls(VideoCapabilities caps, VideoCodec codec)
    {
        bool gif = codec == VideoCodec.Gif;
        bool hevc = codec == VideoCodec.H265;
        bool avc = codec == VideoCodec.H264;
        bool tenBit = caps.CanEncode(codec, (HardwareBackend)HardwareBox.SelectedIndex, tenBit: true);
        VideoPanel.IsVisible = !gif;
        GifPanel.IsVisible = gif;
        if (gif) return;

        ProfileBox.IsEnabled = LevelBox.IsEnabled = hevc || avc;
        foreach (var candidate in Enum.GetValues<CodecProfile>())
        {
            bool supported = EncoderConstraints.Supports(codec, candidate) && (candidate != CodecProfile.Main10 || tenBit);
            SetChoice(ProfileBox, (int)candidate, supported);
            if (!supported && ProfileBox.SelectedIndex == (int)candidate) ProfileBox.SelectedIndex = 0;
        }
        if (codec != _levelCodec) LoadLevels(codec, SelectedLevel);
        TierBox.IsEnabled = hevc;
        SetChoice(TierBox, (int)HevcTier.High, SelectedLevel >= 40);
        if (!hevc || SelectedLevel < 40 && TierBox.SelectedIndex == (int)HevcTier.High)
            TierBox.SelectedIndex = 0;

        var profile = (CodecProfile)ProfileBox.SelectedIndex;
        BFramesBox.IsEnabled = (avc || hevc) && profile != CodecProfile.Baseline;
        if (!BFramesBox.IsEnabled) BFramesBox.SelectedIndex = 0;
        bool restricted = profile != CodecProfile.Auto || SelectedLevel != 0 || TierBox.SelectedIndex > 0 ||
            BFramesBox.SelectedIndex > 0 || !string.IsNullOrWhiteSpace(GopBox.Text);
        ConstraintHint.Text = hevc
            ? "Main 为 8 位，Main 10 为 10 位。High Tier 需先选 Level 4.0 或更高。"
            : avc ? "Baseline 不使用 B 帧。级别需满足输出尺寸和帧率要求。"
            : "此编码格式由编码器自动选择规格与级别。";
        if (restricted && HardwareBox.SelectedIndex == (int)HardwareBackend.Nvidia)
            ConstraintHint.Text += " 手动设置编码限制时，超分或 RIFE 会保留增强效果，改用主机帧传输后交给 NVENC。";
    }

    private void UpdateScaleControls()
    {
        ScaleWidthBox.IsEnabled = ScaleBox.SelectedIndex is 4 or 5;
        ScaleHeightBox.IsEnabled = ScaleBox.SelectedIndex is 4 or 6;
        CropFields.IsEnabled = CropBox.IsChecked == true;
    }

    private (ScaleMode Mode, int Width, int Height) OutputScale() => ScaleBox.SelectedIndex switch
    {
        1 => (ScaleMode.FitWithin, 1920, 1080),
        2 => (ScaleMode.FitWithin, 2560, 1440),
        3 => (ScaleMode.FitWithin, 3840, 2160),
        4 => (ScaleMode.FitWithin, Int(ScaleWidthBox.Text), Int(ScaleHeightBox.Text)),
        5 => (ScaleMode.Width, Int(ScaleWidthBox.Text), 0),
        6 => (ScaleMode.Height, 0, Int(ScaleHeightBox.Text)),
        _ => (ScaleMode.None, 0, 0),
    };

    private bool ValidateEncodingFields()
    {
        bool Reject(int tab, TextBox field, string message)
        {
            OptionsTabs.SelectedIndex = tab;
            StatusText.Text = message;
            Avalonia.Threading.Dispatcher.UIThread.Post(() => { field.Focus(); field.SelectAll(); });
            return false;
        }

        if (VideoPanel.IsVisible && !string.IsNullOrWhiteSpace(GopBox.Text) && Int(GopBox.Text) is < 1 or > 1000)
            return Reject(0, GopBox, "关键帧间隔请输入 1–1000 的整数，留空为自动。");
        if (VideoBitrateBox.IsEnabled && Int(VideoBitrateBox.Text) is < 100 or > 1000000)
            return Reject(0, VideoBitrateBox, "视频目标码率请输入 100–1000000 kbps。");
        if (TrackNumberBox.IsEnabled && SelectedAudioTrack == 0)
            return Reject(1, TrackNumberBox, "请输入从 1 开始的音轨序号。");
        foreach (var field in new[] { ScaleWidthBox, ScaleHeightBox })
        {
            var value = Int(field.Text);
            if (field.IsEnabled && (value is < 16 or > 16384 || value % 2 != 0))
                return Reject(2, field, "自定义尺寸请输入 16–16384 之间的偶数。");
        }
        return true;
    }
}
