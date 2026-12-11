using OsuRender.Core.Audio;
using OsuRender.Core.Beatmaps;
using OsuRender.Core.Library;
using OsuRender.Core.Replays;
using OsuRender.Core.Simulation;
using OsuRender.Core.Skinning;
using Xunit;
using Xunit.Abstractions;

namespace OsuRender.Tests;

public class SkinAndAudioTests
{
    private readonly ITestOutputHelper _output;

    public SkinAndAudioTests(ITestOutputHelper output) => _output = output;

    private static string GetOsuPath() =>
        Environment.GetEnvironmentVariable("OSU_PATH") ?? @"A:\osu!";

    [Fact]
    public void Library_AutoDetectsAndListsSkinsAndReplays()
    {
        string detected = OsuLibrary.DetectOsuPath();
        _output.WriteLine($"Auto-detected osu! path: {detected}");
        if (!Directory.Exists(GetOsuPath())) return;

        Assert.False(string.IsNullOrEmpty(detected));
        var lib = new OsuLibrary();
        lib.Load(detected);
        _output.WriteLine($"Skins: {lib.Skins.Count}, Replays: {lib.Replays.Count}");
        Assert.NotEmpty(lib.Skins);
        Assert.NotEmpty(lib.Replays);
    }

    [Fact]
    public void SkinLoader_LoadsRealSkinsWithoutErrors()
    {
        string osuPath = GetOsuPath();
        if (!Directory.Exists(osuPath)) return;

        var skins = OsuLibrary.ListSkins(osuPath).Take(4).ToList();
        Assert.True(skins.Count >= 3);

        foreach (var skinName in skins)
        {
            string dir = Path.Combine(osuPath, "Skins", skinName);
            var skin = SkinLoader.LoadSkin(dir);
            _output.WriteLine($"Loaded skin '{skinName}' (ini name='{skin.Config.Name}'): {skin.Textures.Count} texture keys");
            Assert.NotNull(skin.GetTexture("hitcircle"));
            Assert.NotNull(skin.GetTexture("approachcircle"));
            Assert.NotNull(skin.GetTexture("cursor"));
            Assert.NotNull(skin.GetTexture($"{skin.Config.HitCirclePrefix}-1"));
        }
    }

    [Fact]
    public void AudioMixer_MixesMusicAndHitsounds_DtDurationIsOnePointFiveFaster()
    {
        string osuPath = GetOsuPath();
        if (!Directory.Exists(osuPath)) return;

        var lib = new OsuLibrary();
        lib.Load(osuPath);
        var replayEntry = lib.Replays.FirstOrDefault(r => r.BeatmapPath != null && r.Mods == Mods.None)
                          ?? lib.Replays.First(r => r.BeatmapPath != null);

        var map = BeatmapParser.ParseFile(replayEntry.BeatmapPath!);
        var replay = ReplayParser.ParseFile(replayEntry.FilePath);
        var diffNm = DifficultyMods.PrepareBeatmapForMods(map, Mods.None);
        var simNm = HitSimulator.Simulate(map, replay, diffNm);

        string? skinDir = lib.Skins.Count > 0 ? Path.Combine(osuPath, "Skins", lib.Skins[0]) : null;
        var mixNm = AudioMixer.Mix(map, simNm, Mods.None, diffNm.PreemptMs, skinDir, 0.7f, 0.7f, true);

        var mapDt = BeatmapParser.ParseFile(replayEntry.BeatmapPath!);
        var diffDt = DifficultyMods.PrepareBeatmapForMods(mapDt, Mods.DoubleTime);
        var simDt = HitSimulator.Simulate(mapDt, replay, diffDt);
        var mixDt = AudioMixer.Mix(mapDt, simDt, Mods.DoubleTime, diffDt.PreemptMs, skinDir, 0.7f, 0.7f, true);

        double expectedDtMs = mixNm.DurationRealMs / 1.5;
        double diffMs = Math.Abs(mixDt.DurationRealMs - expectedDtMs);

        _output.WriteLine($"Map: {map.DisplayTitle}");
        _output.WriteLine($"NM audio: {mixNm.DurationRealMs:F1} ms ({mixNm.Samples.Length} floats)");
        _output.WriteLine($"DT audio: {mixDt.DurationRealMs:F1} ms (expected {expectedDtMs:F1} ms, diff={diffMs:F1} ms)");

        Assert.True(mixNm.Samples.Length > MixedAudio.SampleRate * 10);
        Assert.True(diffMs <= 60.0, $"DT duration mismatch: {diffMs:F1} ms");
    }
}
