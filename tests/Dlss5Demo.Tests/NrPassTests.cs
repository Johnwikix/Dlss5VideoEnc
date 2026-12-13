using System.Text.Json;
using Dlss5Demo.App;
using Dlss5Demo.Core;

internal static class NrPassTests
{
    static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    internal static void Options()
    {
        var legacy = JsonSerializer.Deserialize("""{"DlssNrPreset":2,"DlssIntensity":5}""",
            AppSettingsContext.Default.AppSettings)!;
        legacy.UpgradeNrPresetDefault();
        Require(legacy.DlssIntensity == 5 && legacy.NrSecondPass.Intensity == 1, "Legacy NR intensity changed.");
        Require(!legacy.EnableNrSecondPass && legacy.NrWeightsB.Length == 0 && legacy.NrOutputGain == 1 &&
            legacy.DlssNrPreset == 2, "Legacy settings enabled extra work.");
        var options = new DlssNrOptions();
        Require(!NrArguments.TryApply("--nr-runtime", "a", ref options) && options.SecondPass == null, "Default pass changed.");
        NrArguments.TryApply("--nr-preset", "a", ref options);
        NrArguments.TryApply("--intensity", "5", ref options);
        NrArguments.TryApply("--local-struct", "1.2", ref options);
        NrArguments.TryApply("--skin", "0.8", ref options);
        NrArguments.TryApply("--style", "2", ref options);
        NrArguments.TryApply("--auto-mask", "1", ref options);
        Require(DlssNrHost.NormalizeOptions(options) is { Preset: DlssNrPreset.Legacy, Intensity: 5,
            LocalStructure: 1.2f, SkinStructure: .8f, Style: 2, UseAutoMask: true, SecondPass: null },
            "First pass arguments changed.");
        foreach (var (key, value) in new[] { ("--nr-pass3", "a"), ("--nr-pass2-style", "3"),
            ("--nr-pass2-intensity", "5.1"), ("--nr-pass2-mask", "true"), ("--nr-weights-b", "--nr-gain") })
        {
            try { NrArguments.TryApply(key, value, ref options); throw new Exception($"Accepted {key} {value}"); }
            catch (ArgumentException) { }
        }
        NrArguments.TryApply("--nr-pass2-intensity", "5", ref options);
        Require(DlssNrHost.NormalizeOptions(options).SecondPass?.Intensity == 5, "Second pass lost 5× intensity.");
        NrArguments.TryApply("--nr-pass2-intensity", "1.1", ref options);
        NrArguments.TryApply("--nr-pass2-tone", "1.3", ref options);
        NrArguments.TryApply("--nr-pass2", "b", ref options);
        NrArguments.TryApply("--nr-pass2-mask", "1", ref options);
        NrArguments.TryApply("--nr-gain", "1.5", ref options);
        var file = Path.Combine(Path.GetTempPath(), "set.diff");
        NrArguments.TryApply("--nr-weights-b", file, ref options);
        Require(options.SecondPass is { Preset: DlssNrPreset.Lightweight, Intensity: 1.1f, LocalTone: 1.3f, UseAutoMask: true } &&
            options.Intensity == 5 && options.LocalTone == 1 && options.OutputGain == 1.5f, "Independent pass options lost.");
        var settings = new AppSettings { EnableNrSecondPass = true, NrSecondPass = options.SecondPass!,
            NrWeightsB = options.WeightsB, NrOutputGain = options.OutputGain };
        var saved = JsonSerializer.Serialize(settings, AppSettingsContext.Default.AppSettings);
        var loaded = JsonSerializer.Deserialize(saved, AppSettingsContext.Default.AppSettings)!;
        Require(loaded.EnableNrSecondPass && loaded.NrSecondPass == options.SecondPass &&
            loaded.NrWeightsB == file && loaded.NrOutputGain == 1.5, "Second-pass settings changed on reload.");
        foreach (string invalid in new[] { "NaN", "Infinity", "2.01", "-1", "" })
        {
            try { NrArguments.TryApply("--nr-gain", invalid, ref options); throw new Exception("Invalid gain accepted."); }
            catch (ArgumentException) { }
        }
        NrArguments.TryApply("--nr-pass2", "off", ref options);
        try { DlssNrHost.NormalizeOptions(options); throw new Exception("B weights silently ignored for A."); }
        catch (ArgumentException) { }
        NrArguments.TryApply("--nr-pass2", "a", ref options);
        NrArguments.TryApply("--nr-pass3", "b", ref options);
        NrArguments.TryApply("--nr-pass3-intensity", "2.5", ref options);
        NrArguments.TryApply("--nr-pass4", "auto", ref options);
        var snapshot = DlssNrHost.NormalizeOptions(options);
        NrArguments.TryApply("--nr-pass3", "off", ref options);
        Require(options.AdditionalPasses.Length == 1 && snapshot.AdditionalPasses is
            [{ Preset: DlssNrPreset.Legacy }, { Preset: DlssNrPreset.Lightweight, Intensity: 2.5f },
                { Preset: DlssNrPreset.Auto }], "Ordered NR passes or snapshot lost.");
        Require(loaded.LoadAdditionalPasses().SequenceEqual(new[] { loaded.NrSecondPass }), "Old second pass not migrated.");
        loaded.NrAdditionalPasses = [];
        Require(loaded.LoadAdditionalPasses().Length == 0, "Deleted second pass restored from legacy settings.");
        try { NrArguments.TryApply("--nr-pass4", "a", ref options); throw new Exception("Gap accepted."); }
        catch (ArgumentException) { }
        for (int n = 3; n <= 128; n++)
            NrArguments.TryApply($"--nr-pass{n}", n % 2 == 0 ? "a" : "b", ref options);
        loaded.NrAdditionalPasses = options.AdditionalPasses;
        saved = JsonSerializer.Serialize(loaded, AppSettingsContext.Default.AppSettings);
        loaded = JsonSerializer.Deserialize(saved, AppSettingsContext.Default.AppSettings)!;
        Require(loaded.LoadAdditionalPasses().SequenceEqual(options.AdditionalPasses) &&
            loaded.LoadAdditionalPasses().Length == 127, "Multi-pass reload changed the chain.");
        Require(DlssNrHost.NormalizeOptions(new() { OutputGain = float.NaN }).OutputGain == 1, "Invalid gain.");
        var root = Directory.CreateTempSubdirectory("nr-weights-");
        try
        {
            var folder = root.CreateSubdirectory("nr_weights/test");
            File.WriteAllText(Path.Combine(folder.FullName, "WEIGHTS_CC_SMALL_FP8.00000000.diff"), "");
            File.WriteAllText(Path.Combine(folder.FullName, "WEIGHTS_HT.00000000.diff"), "");
            var choices = NrWeightFile.Discover([root.FullName, root.FullName], Path.Combine(root.FullName, "gone.diff"));
            Require(choices.Count == 3 && choices[0].FilePath == "" && choices.Any(w => w.Label == "test") &&
                choices.Any(w => w.Label.Contains("已缺失")), "B-only discovery or missing path changed.");
            var oldRuntime = Path.Combine(root.FullName, "v1", "runtime");
            var newRuntime = Path.Combine(root.FullName, "v2", "runtime");
            const string filename = "WEIGHTS_CC_SMALL_FP8.B363EDC9.diff";
            foreach (var set in new[] { "StrongB-FF7R-1250", "RealPhoto-R7-EMA500" })
            {
                var oldPath = Path.Combine(oldRuntime, "nr_weights", set, filename);
                var newPath = Path.Combine(newRuntime, "nr_weights", set, filename);
                Directory.CreateDirectory(Path.GetDirectoryName(newPath)!);
                File.WriteAllBytes(newPath, []);
                var id = NrWeightFile.ToSettingsId(oldPath, oldRuntime);
                Require(id == $"runtime/nr_weights/{set}/{filename}" &&
                    NrWeightFile.ResolveSettingsId(id, newRuntime) == newPath,
                    "A bundled weight selection did not follow the runtime on upgrade.");
            }
            Require(NrWeightFile.Discover([newRuntime], null).Count == 3, "Both packaged sets must be visible.");
            Require(NrWeightFile.ToSettingsId(file, oldRuntime) == file &&
                NrWeightFile.ResolveSettingsId(file, newRuntime) == file &&
                NrWeightFile.ResolveSettingsId(null, newRuntime) == "" &&
                NrWeightFile.ResolveSettingsId("runtime/nr_weights/../file.diff", newRuntime) == "",
                "External, empty or invalid weight selection changed.");
        }
        finally { root.Delete(true); }
    }

    internal static async Task Run(string video, string weights)
    {
        var root = Directory.CreateTempSubdirectory("nr-passes-");
        try { await RunInDirectory(root.FullName, video, weights); }
        finally { root.Delete(true); }
    }

    static async Task RunInDirectory(string root, string video, string weights)
    {
        string log = Path.Combine(root, "native.log");
        var plan = new DlssNrOptions { SecondPass = new NrPassOptions(), WeightsB = weights, OutputGain = 1.25f };
        Compare(log, plan);
        plan = plan with { AdditionalPasses = [new(), new() { Preset = DlssNrPreset.Legacy, Intensity = .5f }] };
        var options = new TranscodeOptions
        {
            HostDllPath = DemoPaths.HostDllPath, RuntimeDllPath = DemoPaths.RuntimeDllPath,
            LogPath = log, Dlss = plan, MaxFrames = 12
        };
        using var cancel = new CancellationTokenSource();
        try
        {
            await DlssVideoPipeline.RunAsync(video, Path.Combine(root, "cancel.mp4"), options,
                new InlineProgress(_ => cancel.Cancel()), cancel.Token).WaitAsync(TimeSpan.FromSeconds(45));
            throw new Exception("Three-pass run ignored cancellation.");
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        var restart = await DlssVideoPipeline.RunAsync(video, Path.Combine(root, "restart.mp4"), options)
            .WaitAsync(TimeSpan.FromSeconds(45));
        Require(restart.FramesProcessed == 12 && MediaProbe.Probe(restart.OutputPath).FrameCount == 12,
            "Cancellation affected three-pass restart or output frame count.");
        Console.WriteLine("PASS Three-pass cancellation, restart and frame count");
    }

    static unsafe void Compare(string log, DlssNrOptions plan)
    {
        const int w = 512, h = 288;
        var input = new byte[w * h * 4];
        for (int i = 0; i < input.Length; i += 4)
        {
            int x = i / 4 % w, y = i / 4 / w;
            input[i] = (byte)(x + y);
            input[i + 1] = (byte)(x / 3 + y * 2);
            input[i + 2] = (byte)(x / 16 * 37 + y);
            input[i + 3] = 255;
        }

        byte[] Eval(byte[] source, DlssNrOptions options, bool tiled = false)
        {
            using var host = DlssNrHost.Create(DemoPaths.HostDllPath, DemoPaths.RuntimeDllPath,
                log, w, h, options, tiling: tiled, tileWidth: 384, tileHeight: 288);
            var result = new byte[input.Length];
            fixed (byte* src = source, dst = result)
                Require(host.ProcessFrame(src, dst, true), "NR evaluation failed.");
            return result;
        }

        var a = new DlssNrOptions();
        var b = new DlssNrOptions { Preset = DlssNrPreset.Lightweight };
        var custom = b with { WeightsB = plan.WeightsB };
        var stock = Eval(input, b);
        var changed = Eval(input, custom);
        Require(!changed.SequenceEqual(stock), "Custom weights did not change B.");
        var ab = Eval(input, plan with { OutputGain = 1 });
        Require(ab.SequenceEqual(Eval(Eval(input, a), custom)), "A to B differs from two independent evaluations.");
        var third = new NrPassOptions { Preset = DlssNrPreset.Legacy, Style = 1, Intensity = .6f, LocalTone = 1.2f };
        var aba = Eval(ab, a with { Style = 1, Intensity = .6f, LocalTone = 1.2f });
        Require(aba.SequenceEqual(Eval(input, plan with { OutputGain = 1, AdditionalPasses = [new(), third] })),
            "A → B → A order or independent settings lost.");
        var abab = plan with { OutputGain = 1, AdditionalPasses = [new(), third, new()] };
        Require(Eval(aba, custom).SequenceEqual(Eval(input, abab)), "A → B → A → B ping-pong failed.");
        Require(Eval(input, abab with { OutputGain = 0 }, tiled: true).SequenceEqual(input), "Tiled multipass lost input.");
        Console.WriteLine("PASS Three and four independent passes match sequential GPU runs");
        var ba = Eval(input, custom with { SecondPass = new() { Preset = DlssNrPreset.Legacy } });
        Require(ba.SequenceEqual(Eval(changed, a)), "B to A differs from two independent evaluations.");
        var boosted = Eval(input, plan);
        Require(!boosted.SequenceEqual(ab), "Gain did not change pixels.");
        for (int k = 0; k < input.Length; k++)
        {
            float extra = (ab[k] - input[k]) * .25f;
            float limit = .5f * Math.Max(input[k], ab[k]);
            float expected = k % 4 == 3 ? input[k] : Math.Clamp(ab[k] + Math.Clamp(extra, -limit, limit), 0, 255);
            if (Math.Abs(boosted[k] - expected) > .51f) throw new Exception($"Gain mismatch at {k}.");
        }
        Require(Eval(input, plan with { OutputGain = 0 }, tiled: true).SequenceEqual(input),
            "Overlapping tiles overwrote source pixels.");
        var corrupt = Path.ChangeExtension(log, ".diff");
        File.WriteAllBytes(corrupt, new byte[32]);
        try { Eval(input, custom with { WeightsB = corrupt }); throw new Exception("Invalid weight file accepted."); }
        catch (InvalidOperationException e) when (e.Message.Contains("NRWD")) { }
        Require(Eval(input, b).SequenceEqual(stock), "Weights leaked after session teardown or failure.");
        Console.WriteLine("PASS B weights, A/B ordering, output gain, tiles, invalid files and stock restoration");
    }
}
