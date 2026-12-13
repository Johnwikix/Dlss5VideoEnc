using Avalonia.Interactivity;
using Dlss5Demo.Core;

namespace Dlss5Demo.App.Views;

public partial class WorkbenchView
{
    // One editor for all passes. Only the active pass has controls and subscriptions.
    private readonly List<NrPassOptions> _passes = [new() { Preset = DlssNrPreset.Legacy }];
    private int _editingPass;
    private bool _loadingPass;
    private bool UsesB => _passes.Any(p => p.Preset != DlssNrPreset.Legacy);

    private void SaveEditedPass()
    {
        _passes[_editingPass] = new NrPassOptions
        {
            Preset = (DlssNrPreset)NrPresetBox.SelectedIndex,
            Style = StyleBox.SelectedIndex,
            Intensity = (float)IntensitySlider.Value,
            LocalTone = (float)LocalToneSlider.Value,
            LocalStructure = (float)LocalStructSlider.Value,
            SkinStructure = (float)SkinSlider.Value,
            UseAutoMask = AutoMaskBox.IsChecked == true,
        };
    }

    private void RefreshPassList(int index)
    {
        _loadingPass = true;
        try
        {
            PassBox.ItemsSource = _passes.Select((p, i) =>
            {
                var model = p.Preset switch { DlssNrPreset.Legacy => "A", DlssNrPreset.Lightweight => "B", _ => "自动" };
                return $"第 {i + 1} 遍 · {model}  /  共 {_passes.Count} 遍";
            }).ToArray();
            PassBox.SelectedIndex = index;
        }
        finally { _loadingPass = false; }
        ShowPass(index);
    }

    private void ShowPass(int index)
    {
        _editingPass = index;
        var pass = _passes[index];
        _loadingPass = true;
        try
        {
            Select(NrPresetBox, (int)pass.Preset);
            Select(StyleBox, pass.Style);
            IntensitySlider.Value = pass.Intensity;
            LocalToneSlider.Value = pass.LocalTone;
            LocalStructSlider.Value = pass.LocalStructure;
            SkinSlider.Value = pass.SkinStructure;
            AutoMaskBox.IsChecked = pass.UseAutoMask;
            MovePassUpButton.IsEnabled = index > 0;
            MovePassDownButton.IsEnabled = index + 1 < _passes.Count;
            RemovePassButton.IsEnabled = _passes.Count > 1;
            WeightsSettings.IsEnabled = UsesB;
        }
        finally { _loadingPass = false; }
    }

    private void AddPass_Click(object? sender, RoutedEventArgs e)
    {
        SaveEditedPass();
        _passes.Add(new NrPassOptions());
        RefreshPassList(_passes.Count - 1);
    }

    private void RemovePass_Click(object? sender, RoutedEventArgs e)
    {
        if (_passes.Count == 1) return;
        _passes.RemoveAt(_editingPass);
        RefreshPassList(Math.Min(_editingPass, _passes.Count - 1));
    }

    private void MovePassUp_Click(object? sender, RoutedEventArgs e) => MovePass(-1);
    private void MovePassDown_Click(object? sender, RoutedEventArgs e) => MovePass(1);

    private void MovePass(int direction)
    {
        int next = _editingPass + direction;
        if (next < 0 || next >= _passes.Count) return;
        SaveEditedPass();
        (_passes[next], _passes[_editingPass]) = (_passes[_editingPass], _passes[next]);
        RefreshPassList(next);
    }
}
