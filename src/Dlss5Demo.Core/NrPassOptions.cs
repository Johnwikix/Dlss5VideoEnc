using System.Globalization;

namespace Dlss5Demo.Core;

public sealed record NrWeightFile(string FilePath, string Label)
{
    private const string RuntimePrefix = "runtime/nr_weights/";
    public override string ToString() => Label;

    // MSIX version changes and portable moves both change the installation directory.
    public static string ToSettingsId(string path, string runtimeDirectory)
    {
        if (string.IsNullOrEmpty(path)) return "";
        var prefix = Path.Combine(runtimeDirectory, "nr_weights") + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? RuntimePrefix + path[prefix.Length..].Replace('\\', '/') : path;
    }

    public static string ResolveSettingsId(string? id, string runtimeDirectory)
    {
        if (string.IsNullOrEmpty(id)) return "";
        if (!id.StartsWith(RuntimePrefix, StringComparison.OrdinalIgnoreCase)) return id;
        var relative = id[RuntimePrefix.Length..];
        if (relative.Contains('\\') || relative.Contains(':') ||
            relative.Split('/').Any(part => part is "" or "." or "..")) return "";
        return Path.Combine(runtimeDirectory, "nr_weights", relative.Replace('/', Path.DirectorySeparatorChar));
    }

    public static IReadOnlyList<NrWeightFile> Discover(string? selected)
    {
        var roots = DemoPaths.EnumerateOverrideDirectories().Append(DemoPaths.RuntimeDir);
        if (NrRuntimeLocations.UserDirectory is { Length: > 0 } custom) roots = roots.Append(custom);
        return Discover(roots, selected);
    }

    internal static IReadOnlyList<NrWeightFile> Discover(IEnumerable<string> roots, string? selected)
    {
        var paths = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        var search = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 1,
            AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
        foreach (var root in roots)
        {
            var folder = Path.Combine(root, "nr_weights");
            if (!Directory.Exists(folder)) continue;
            try
            {
                foreach (var file in Directory.EnumerateFiles(folder, "WEIGHTS_CC_SMALL_FP8.*.diff", search))
                    paths.Add(file);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            { PipelineLog.Info($"跳过不可读的权重目录 {folder}：{e.Message}"); }
        }
        if (!string.IsNullOrWhiteSpace(selected)) paths.Add(selected);
        var files = new List<NrWeightFile> { new("", "内置权重") };
        foreach (string path in paths)
        {
            var name = Path.GetFileName(path).StartsWith("WEIGHTS_CC_SMALL_FP8.", StringComparison.OrdinalIgnoreCase)
                ? Path.GetFileName(Path.GetDirectoryName(path)) : Path.GetFileName(path);
            files.Add(new(path, (File.Exists(path) ? "" : "已缺失 · ") + name));
        }
        return files;
    }
}

/// <summary>One NGX feature with its own look and frame history.</summary>
public sealed record NrPassOptions
{
    public DlssNrPreset Preset { get; init; } = DlssNrPreset.Lightweight;
    public int Style { get; init; }
    public float Intensity { get; init; } = 1;
    public float LocalTone { get; init; } = 1;
    public float LocalStructure { get; init; } = 1;
    public float SkinStructure { get; init; } = .5f;
    public bool UseAutoMask { get; init; }

    internal NrPassOptions Normalize() => this with
    {
        Preset = Enum.IsDefined(Preset) ? Preset : throw new ArgumentException("NR 请选择自动、A 或 B。"),
        Style = Math.Clamp(Style, 0, 2),
        Intensity = DlssNrHost.NormalizeStrength(Intensity, 1),
        LocalTone = DlssNrHost.NormalizeStrength(LocalTone, 1),
        LocalStructure = DlssNrHost.NormalizeStrength(LocalStructure, 1),
        SkinStructure = DlssNrHost.NormalizeStrength(SkinStructure, .5f),
    };
}

/// <summary>Shared CLI and --autorun arguments. Numbered passes must be supplied without gaps.</summary>
public static class NrArguments
{
    public static bool TryApply(string key, string? value, ref DlssNrOptions options)
    {
        string Arg() => !string.IsNullOrWhiteSpace(value) && !value.StartsWith("--", StringComparison.Ordinal)
            ? value : throw new ArgumentException($"{key} 缺少参数。");
        // Keep the original first pass CLI clamping and non-finite fallback in NormalizeOptions.
        float Strength() => float.TryParse(Arg(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
            || float.TryParse(Arg(), NumberStyles.Float, CultureInfo.CurrentCulture, out n) ? n :
            throw new ArgumentException($"{key} 请输入数值。");
        float Number(double max) => float.TryParse(Arg(), NumberStyles.Float, CultureInfo.InvariantCulture,
            out var n) && float.IsFinite(n) && n >= 0 && n <= max ? n :
            throw new ArgumentException($"{key} 请输入 0 到 {max} 之间的数值。");
        switch (key)
        {
            case "--nr-preset": options = options with { Preset = DlssNrPresets.Parse(Arg()) }; return true;
            case "--style":
                if (!int.TryParse(Arg(), out int style)) throw new ArgumentException("--style 请输入整数。");
                options = options with { Style = style };
                return true;
            case "--intensity": options = options with { Intensity = Strength() }; return true;
            case "--local-tone": options = options with { LocalTone = Strength() }; return true;
            case "--local-struct": options = options with { LocalStructure = Strength() }; return true;
            case "--skin": options = options with { SkinStructure = Strength() }; return true;
            case "--auto-mask": options = options with { UseAutoMask = Arg() == "1" }; return true;
            case "--nr-gain": options = options with { OutputGain = Number(2) }; return true;
            case "--nr-weights-b": options = options with { WeightsB = Path.GetFullPath(Arg()) }; return true;
        }
        const string prefix = "--nr-pass";
        if (!key.StartsWith(prefix, StringComparison.Ordinal)) return false;
        var suffix = key[prefix.Length..];
        int split = suffix.IndexOf('-');
        var number = split < 0 ? suffix : suffix[..split];
        if (!int.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out int n) || n < 2 ||
            n - 2 > options.AdditionalPasses.Length)
            throw new ArgumentException($"{key} 无效，请从第 2 遍起连续指定 NR 遍次。");
        int index = n - 2;
        var passes = options.AdditionalPasses;
        var pass = index < passes.Length ? passes[index] : new NrPassOptions();
        switch (split < 0 ? "" : suffix[split..])
        {
            case "":
                if (Arg().Equals("off", StringComparison.OrdinalIgnoreCase))
                {
                    options = options with { AdditionalPasses = passes[..index] };
                    return true;
                }
                pass = pass with { Preset = DlssNrPresets.Parse(Arg()) };
                break;
            case "-style":
                pass = pass with { Style = Arg() switch { "0" => 0, "1" => 1, "2" => 2,
                    _ => throw new ArgumentException("NR 风格只能为 0、1 或 2。") } };
                break;
            case "-intensity": pass = pass with { Intensity = Number(DlssNrOptions.MaximumStrength) }; break;
            case "-tone": pass = pass with { LocalTone = Number(DlssNrOptions.MaximumStrength) }; break;
            case "-structure": pass = pass with { LocalStructure = Number(DlssNrOptions.MaximumStrength) }; break;
            case "-skin": pass = pass with { SkinStructure = Number(DlssNrOptions.MaximumStrength) }; break;
            case "-mask":
                pass = pass with { UseAutoMask = Arg() switch { "0" => false, "1" => true,
                    _ => throw new ArgumentException("NR 自动掩码只能为 0 或 1。") } };
                break;
            default: throw new ArgumentException($"未知的 NR 参数 {key}。");
        }
        var updated = new NrPassOptions[Math.Max(passes.Length, index + 1)];
        passes.CopyTo(updated, 0);
        updated[index] = pass.Normalize();
        options = options with { AdditionalPasses = updated };
        return true;
    }
}
