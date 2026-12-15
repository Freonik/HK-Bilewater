// Unity-free tests of the core logic: pack loading/validation, gate naming (mirror of TransitionPoint.GetGatePosition),
// scene-name mapping, gate classification/entry selection, geometry, WAV parsing, settings JSON.
// Build + run: tests/core/run.sh
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Bilewater.Core;
using Bilewater.Pack;
using Bilewater.World;
using Newtonsoft.Json;

public static class CoreTests
{
    private static int failures, checks;

    private static void Check(bool ok, string what)
    {
        checks++;
        if (!ok) { failures++; Console.WriteLine("FAIL: " + what); }
    }

    private static void Eq<T>(T expected, T actual, string what)
    {
        Check(EqualityComparer<T>.Default.Equals(expected, actual), what + " (expected '" + expected + "', got '" + actual + "')");
    }

    private static bool Any(List<string> list, string part)
    {
        foreach (string s in list) if (s.Contains(part)) return true;
        return false;
    }

    public static int Main(string[] args)
    {
        string packDir = args.Length > 0 ? args[0] : Path.Combine(Path.GetDirectoryName(typeof(CoreTests).Assembly.Location), "sample_pack");
        GateNameTests();
        SceneNameTests();
        PackTests(packDir);
        MissingPackTests();
        GeometryTests();
        WavTests(packDir);
        SettingsTests();
        Console.WriteLine(failures == 0 ? "ALL " + checks + " CHECKS PASSED" : failures + " of " + checks + " CHECKS FAILED");
        return failures == 0 ? 0 : 1;
    }

    private static void GateNameTests()
    {
        // TransitionPoint.GetGatePosition (IL): "top" -> 0, "right" -> 1, "left" -> 2, "bot" -> 3, "door"/isADoor -> 4, else 5.
        Eq(GatePos.Top, GateNames.FromName("top1"), "top1");
        Eq(GatePos.Right, GateNames.FromName("right2"), "right2");
        Eq(GatePos.Left, GateNames.FromName("left1"), "left1");
        Eq(GatePos.Bottom, GateNames.FromName("bot1"), "bot1");
        Eq(GatePos.Bottom, GateNames.FromName("bottom1"), "bottom1");
        Eq(GatePos.Door, GateNames.FromName("door1"), "door1");
        Eq(GatePos.Door, GateNames.FromName("door_dreamReturn"), "door_dreamReturn");
        Eq(GatePos.Unknown, GateNames.FromName("gate"), "gate");
        Eq(GatePos.Door, GateNames.FromName("gate", true), "gate + isADoor");
        Eq(GatePos.Top, GateNames.FromName("top_left"), "order: top before left");
        Eq(GatePos.Right, GateNames.FromName("rightleft"), "order: right before left");
        Eq(GatePos.Unknown, GateNames.FromName("Left1"), "case-sensitive like String.Contains");
        Eq(GatePos.Unknown, GateNames.FromName(null), "null name");
        Eq(GatePos.Door, GateNames.FromName(WaterwaysEntrance_DoorName), "Waterways door name is a door");
        // Unknown names get a position prefix that HK recognises.
        GateData g = new GateData { Name = "exit", X = 0.5f, Y = 10f };
        Eq("left_exit", GateNames.ObjectName(g, 40f, 30f), "unknown name near left edge");
        g = new GateData { Name = "exit", X = 39.5f, Y = 10f };
        Eq("right_exit", GateNames.ObjectName(g, 40f, 30f), "unknown name near right edge");
        g = new GateData { Name = "exit", X = 20f, Y = 29.5f };
        Eq("top_exit", GateNames.ObjectName(g, 40f, 30f), "unknown name near top");
        g = new GateData { Name = "exit", X = 20f, Y = 0.5f };
        Eq("bot_exit", GateNames.ObjectName(g, 40f, 30f), "unknown name near bottom");
        g = new GateData { Name = "exit", X = 20f, Y = 15f };
        Eq("door_exit", GateNames.ObjectName(g, 40f, 30f), "unknown name mid-room");
        foreach (string n in new[] { "left_exit", "right_exit", "top_exit", "bot_exit", "door_exit" })
            Check(GateNames.FromName(n) != GatePos.Unknown, n + " is classifiable");
        Eq("right1", GateNames.ObjectName(new GateData { Name = "right1", X = 0f, Y = 0f }, 40f, 30f), "valid names are kept");
        // Arrival offsets push the hero towards the inner edge of wide side gates only.
        Eq(0f, GateNames.ArrivalOffsetX(GatePos.Left, 1f), "narrow left gate offset");
        Eq(1.5f, GateNames.ArrivalOffsetX(GatePos.Left, 6f), "wide left gate offset");
        Eq(-1.5f, GateNames.ArrivalOffsetX(GatePos.Right, 6f), "wide right gate offset");
        Eq(0f, GateNames.ArrivalOffsetX(GatePos.Door, 6f), "door offset");
        Eq(0f, GateNames.ArrivalOffsetY(GatePos.Top, 2f), "short top gate y offset");
        Eq(-3f, GateNames.ArrivalOffsetY(GatePos.Top, 8f), "tall top gate y offset");
        Eq(0f, GateNames.ArrivalOffsetY(GatePos.Bottom, 4f), "short bottom gate y offset");
        Eq(2f, GateNames.ArrivalOffsetY(GatePos.Bottom, 8f), "tall bottom gate y offset");
        Eq(0f, GateNames.ArrivalOffsetY(GatePos.Left, 8f), "side gate y offset");
        // Benches
        Eq("A/RestBench", Benches.Key("A/RestBench/Sprite"), "bench key");
        Eq(null, Benches.Key("Fake Bench Collapser/RestBench"), "fake bench ignored");
        Eq(null, Benches.Key("Rock"), "no bench");
        Eq(null, Benches.Key(null), "null path");
    }

    // Same literal as WaterwaysEntrance.DoorName (that class needs Unity, so it is not compiled here).
    private const string WaterwaysEntrance_DoorName = "door_bilewater";

    private static void SceneNameTests()
    {
        Eq("BW_Shadow_01", SceneNames.ToHk("Shadow_01"), "ToHk");
        Eq("Shadow_01", SceneNames.ToSilksong("BW_Shadow_01"), "ToSilksong");
        Eq(null, SceneNames.ToSilksong("Waterways_01"), "vanilla -> null");
        Check(SceneNames.IsBw("BW_Shadow_18"), "IsBw");
        Check(!SceneNames.IsBw("BW_"), "bare prefix is not a scene");
        Check(!SceneNames.IsBw("Waterways_01"), "vanilla not BW");
        Check(!SceneNames.IsBw(null), "null not BW");
        Check(!SceneNames.IsBw("bw_Shadow_01"), "prefix is case-sensitive");
        Check(SceneNames.IsSafeName("Shadow_01"), "safe name");
        Check(!SceneNames.IsSafeName("../evil"), "path traversal rejected");
        Check(!SceneNames.IsSafeName("a/b"), "slash rejected");
        Check(!SceneNames.IsSafeName(""), "empty rejected");
    }

    private static void PackTests(string dir)
    {
        LoadedPack p = PackLoader.Load(dir);
        foreach (string e in p.Errors) Console.WriteLine("  pack error: " + e);
        Check(p.Ok, "sample pack loads");
        Eq(2, p.Levels.Count, "valid levels");
        if (p.Levels.Count != 2) return;
        Eq("Shadow_01", p.Levels[0].Name, "order kept");
        Check(Any(p.Warnings, "Shadow_Missing: level.json missing"), "missing level reported");
        Check(Any(p.Warnings, "Invalid scene name in pack.json: '../evil'"), "unsafe scene name reported");
        Check(Any(p.Warnings, "Shadow_Broken: level.json is not valid JSON"), "broken JSON reported");
        Check(Any(p.Warnings, "missing_boss.wav"), "missing music reported");
        Check(Any(p.Warnings, "differs from its folder"), "name mismatch reported");

        LevelData s1 = p.ByName["Shadow_01"];
        Eq(PackLoader.MinWidth, s1.Width, "narrow room padded");
        Eq(40f, s1.Height, "height kept");
        Eq(1, s1.Sprites.Count, "sprite with missing PNG dropped");
        Eq(5, s1.Colliders.Count, "2 invalid colliders dropped");
        Check(s1.Colliders.Exists(c => c.Role == ColliderRole.Other), "unknown role -> other");
        Eq(1, s1.Enemies.Count, "invalid enemy dropped");
        Check(p.HasMaggots, "maggot colliders detected");
        Eq("Shadow_02", p.ByName["Shadow_02"].Name, "level renamed to folder name");

        string area = p.ResolveMusic("area", null);
        Check(area != null && area.EndsWith("area.wav"), "area music resolves from pack root");
        Eq(area, p.ResolveMusic(p.ByName["Shadow_02"].Music, "Shadow_02"), "level music key 'area'");
        Eq(null, p.ResolveMusic("boss", null), "missing boss music -> null");

        // ---- default plan ----
        WorldPlan plan = WorldPlan.Build(p.Levels, "", "", "Waterways_01", WaterwaysEntrance_DoorName);
        foreach (string s in plan.Problems) Console.WriteLine("  plan: " + s);
        Check(plan.Ok, "plan ok");
        Eq("BW_Shadow_01", plan.EntryHkScene, "entry scene = Shadow_01");
        Eq("left1", plan.EntryGateObject, "entry gate = first gate with a non-Shadow target");
        ScenePlan a = plan.ByHk["BW_Shadow_01"];
        Eq(6, a.Gates.Count, "all gates planned");
        GatePlan g0 = a.Gates[0], g1 = a.Gates[1], g2 = a.Gates[2], g3 = a.Gates[3], g4 = a.Gates[4], g5 = a.Gates[5];
        Eq(GateKind.Entry, g0.Kind, "left1 is the entry");
        Eq("Waterways_01", g0.TargetScene, "entry -> Waterways");
        Eq(WaterwaysEntrance_DoorName, g0.TargetEntry, "entry -> door");
        Eq(GatePos.Left, g0.Position, "entry position");
        Eq(GateKind.Internal, g1.Kind, "right1 internal");
        Eq("BW_Shadow_02", g1.TargetScene, "right1 target");
        Eq("left1", g1.TargetEntry, "right1 entry");
        Eq(GateKind.Sealed, g2.Kind, "top1 to a scene outside the pack is sealed");
        Eq(null, g2.TargetScene, "sealed has no target");
        Eq("door_weird", g3.ObjectName, "unknown name renamed (mid-room after padding)");
        Eq(GatePos.Door, g3.Position, "renamed gate position");
        Eq(GateKind.Internal, g3.Kind, "weird internal");
        Eq("door1", g3.TargetEntry, "weird -> door1");
        Eq("right1_2", g4.ObjectName, "duplicate renamed");
        Eq(GatePos.Right, g4.Position, "duplicate keeps its position keyword");
        Eq(GateKind.Sealed, g5.Kind, "gate to its own scene sealed");
        ScenePlan b = plan.ByHk["BW_Shadow_02"];
        Eq("right1", b.Gates[0].TargetEntry, "Shadow_02 left1 -> right1");
        Eq(GateKind.Internal, b.Gates[1].Kind, "door1 internal via fallback");
        Eq("right1", b.Gates[1].TargetEntry, "door1 unknown entry -> gate that leads back");
        Check(Any(plan.Problems, "duplicate gate name"), "duplicate reported");

        // ---- settings override ----
        plan = WorldPlan.Build(p.Levels, "Shadow_02", "door1", "Waterways_01", WaterwaysEntrance_DoorName);
        Eq("BW_Shadow_02", plan.EntryHkScene, "EntryScene setting");
        Eq("door1", plan.EntryGateObject, "EntryGate setting");
        Eq(GateKind.Entry, plan.ByHk["BW_Shadow_02"].Gates[1].Kind, "door1 now entry");
        Eq(GateKind.Sealed, plan.ByHk["BW_Shadow_01"].Gates[0].Kind, "old entry sealed (target not in pack)");

        plan = WorldPlan.Build(p.Levels, "Nope", "nogate", "Waterways_01", WaterwaysEntrance_DoorName);
        Eq("BW_Shadow_01", plan.EntryHkScene, "bad EntryScene -> default");
        Check(Any(plan.Problems, "EntryScene 'Nope'"), "bad EntryScene reported");
        Check(Any(plan.Problems, "EntryGate 'nogate'"), "bad EntryGate reported");

        // Fallback: no gate with a non-Shadow target -> first gate of the first scene.
        LevelData only = new LevelData { Name = "Shadow_05", Width = 40, Height = 20 };
        only.Gates.Add(new GateData { Name = "left1", X = 0.5f, Y = 3f, TargetScene = "Shadow_06", EntryPoint = "right1" });
        plan = WorldPlan.Build(new List<LevelData> { only }, "", "", "Waterways_01", WaterwaysEntrance_DoorName);
        Eq("BW_Shadow_05", plan.EntryHkScene, "fallback scene");
        Eq("left1", plan.EntryGateObject, "fallback gate");
        // No gates at all.
        plan = WorldPlan.Build(new List<LevelData> { new LevelData { Name = "Shadow_07", Width = 40, Height = 20 } }, "", "", "W", "d");
        Check(!plan.Ok, "no gates -> plan not ok");
        plan = WorldPlan.Build(new List<LevelData>(), "", "", "W", "d");
        Check(!plan.Ok, "no levels -> plan not ok");
    }

    private static void MissingPackTests()
    {
        LoadedPack p = PackLoader.Load(Path.Combine(Path.GetTempPath(), "bw-no-such-pack-" + Guid.NewGuid()));
        Check(!p.Ok && p.Errors.Count == 1 && p.Errors[0].Contains("Pack folder not found"), "missing pack folder");
        p = PackLoader.Load(null);
        Check(!p.Ok, "null pack path");
        string tmp = Path.Combine(Path.GetTempPath(), "bw-pack-" + Guid.NewGuid());
        Directory.CreateDirectory(tmp);
        try
        {
            p = PackLoader.Load(tmp);
            Check(!p.Ok && p.Errors[0].Contains("pack.json not found"), "no pack.json");
            File.WriteAllText(Path.Combine(tmp, "pack.json"), "{\"format\": 2, \"scenes\": [\"Shadow_01\"]}");
            p = PackLoader.Load(tmp);
            Check(!p.Ok && p.Errors[0].Contains("format 2"), "wrong format");
            File.WriteAllText(Path.Combine(tmp, "pack.json"), "{\"format\": 1, \"scenes\": []}");
            p = PackLoader.Load(tmp);
            Check(!p.Ok && p.Errors[0].Contains("no scenes"), "empty scene list");
            File.WriteAllText(Path.Combine(tmp, "pack.json"), "not json");
            p = PackLoader.Load(tmp);
            Check(!p.Ok && p.Errors[0].Contains("not valid JSON"), "bad pack.json");
            File.WriteAllText(Path.Combine(tmp, "pack.json"), "{\"format\": 1, \"scenes\": [\"Shadow_01\"], \"music\": null}");
            p = PackLoader.Load(tmp);
            Check(!p.Ok && p.Errors[0].Contains("No usable scene"), "no usable scene");
            Check(p.ResolveMusic("area", null) == null, "ResolveMusic without music map");
        }
        finally { Directory.Delete(tmp, true); }
    }

    private static void GeometryTests()
    {
        List<float[]> sq = new List<float[]> { new[] { 0f, 0f }, new[] { 4f, 0f }, new[] { 4f, 4f }, new[] { 0f, 4f } };
        Check(Geometry.Contains(sq, 2f, 2f), "inside square");
        Check(!Geometry.Contains(sq, 5f, 2f), "outside square");
        List<float[]> l = new List<float[]> { new[] { 0f, 0f }, new[] { 4f, 0f }, new[] { 4f, 1f }, new[] { 1f, 1f }, new[] { 1f, 4f }, new[] { 0f, 4f } };
        Check(Geometry.Contains(l, 0.5f, 3f), "inside L");
        Check(!Geometry.Contains(l, 3f, 3f), "in the notch of L");
        Check(!Geometry.Contains(new List<float[]> { new[] { 0f, 0f }, new[] { 1f, 1f } }, 0.5f, 0.5f), "2 points never contain");
        float[] bb = Geometry.Bounds(l);
        Check(bb[0] == 0f && bb[1] == 0f && bb[2] == 4f && bb[3] == 4f, "bounds");
        float[] lim = Geometry.CameraCentreLimits(new[] { 0f, 0f, 100f, 50f }, 100f, 50f);
        Check(Math.Abs(lim[0] - 14.6f) < 1e-4 && Math.Abs(lim[2] - 85.4f) < 1e-4 && Math.Abs(lim[1] - 8.3f) < 1e-4 && Math.Abs(lim[3] - 41.7f) < 1e-4, "camera limits of a big box");
        lim = Geometry.CameraCentreLimits(new[] { 40f, 10f, 60f, 20f }, 100f, 50f);
        Check(lim[0] == 50f && lim[2] == 50f && lim[1] == 15f && lim[3] == 15f, "small box -> fixed centre");
        lim = Geometry.CameraCentreLimits(new[] { 0f, 0f, 20f, 10f }, 100f, 50f);
        Check(lim[0] >= 14.6f && lim[1] >= 8.3f, "centre clamped into the scene");
    }

    private static byte[] MakeWav(int format, int channels, int rate, int bits, short[] samples, bool extensible, bool oddChunk)
    {
        MemoryStream ms = new MemoryStream();
        BinaryWriter w = new BinaryWriter(ms);
        w.Write(Encoding.ASCII.GetBytes("RIFF")); w.Write(0); w.Write(Encoding.ASCII.GetBytes("WAVE"));
        if (oddChunk) { w.Write(Encoding.ASCII.GetBytes("junk")); w.Write(3); w.Write(new byte[] { 1, 2, 3, 0 }); }
        w.Write(Encoding.ASCII.GetBytes("fmt "));
        w.Write(extensible ? 40 : 16);
        w.Write((short)(extensible ? 0xFFFE : format)); w.Write((short)channels); w.Write(rate);
        w.Write(rate * channels * bits / 8); w.Write((short)(channels * bits / 8)); w.Write((short)bits);
        if (extensible)
        {
            w.Write((short)22); w.Write((short)bits); w.Write(3);
            w.Write((short)format); w.Write(new byte[14]);
        }
        w.Write(Encoding.ASCII.GetBytes("data")); w.Write(samples.Length * 2);
        foreach (short s in samples) w.Write(s);
        w.Flush();
        byte[] b = ms.ToArray();
        int riff = b.Length - 8;
        b[4] = (byte)riff; b[5] = (byte)(riff >> 8); b[6] = (byte)(riff >> 16); b[7] = (byte)(riff >> 24);
        return b;
    }

    private static void WavTests(string packDir)
    {
        string err;
        WavData d = WavParser.Parse(MakeWav(1, 1, 44100, 16, new short[] { 0, 16384, -32768, 32767 }, false, false), out err);
        Check(d != null, "mono wav parses (" + err + ")");
        if (d != null)
        {
            Eq(1, d.Channels, "mono channels"); Eq(44100, d.SampleRate, "rate"); Eq(4, d.Frames, "frames");
            Check(d.Samples[1] == 0.5f && d.Samples[2] == -1f && Math.Abs(d.Samples[3] - 0.99997f) < 1e-4, "sample values");
        }
        d = WavParser.Parse(MakeWav(1, 2, 48000, 16, new short[] { 1, 2, 3, 4, 5, 6 }, true, true), out err);
        Check(d != null && d.Channels == 2 && d.Frames == 3 && d.Samples.Length == 6, "stereo extensible with odd chunk (" + err + ")");
        Check(WavParser.Parse(MakeWav(3, 1, 44100, 16, new short[] { 1 }, false, false), out err) == null && err.Contains("not PCM"), "float format rejected");
        Check(WavParser.Parse(MakeWav(1, 1, 44100, 24, new short[] { 1, 2, 3 }, false, false), out err) == null && err.Contains("16-bit"), "24 bit rejected");
        Check(WavParser.Parse(new byte[] { 1, 2, 3 }, out err) == null, "garbage rejected");
        Check(WavParser.Parse(null, out err) == null, "null rejected");
        byte[] good = MakeWav(1, 1, 22050, 16, new short[] { 1, 2, 3, 4, 5, 6, 7, 8 }, false, false);
        byte[] cut = new byte[good.Length - 5];
        Array.Copy(good, cut, cut.Length);
        d = WavParser.Parse(cut, out err);
        Check(d != null && d.Frames == 5, "truncated data tolerated (" + err + ")");
        d = WavParser.Parse(File.ReadAllBytes(Path.Combine(packDir, "audio/area.wav")), out err);
        Check(d != null && d.Frames == 441 && d.SampleRate == 22050, "sample pack wav with LIST chunk (" + err + ")");
    }

    private static void SettingsTests()
    {
        GlobalSettings gs = new GlobalSettings();
        Check(float.IsNaN(gs.WaterwaysDoorX) && float.IsNaN(gs.WaterwaysDoorY), "door position defaults to auto");
        Eq("Waterways_01", gs.WaterwaysScene, "default Waterways scene");
        string json = JsonConvert.SerializeObject(gs, Formatting.Indented);
        GlobalSettings back = JsonConvert.DeserializeObject<GlobalSettings>(json);
        Check(float.IsNaN(back.WaterwaysDoorX), "NaN survives JSON round trip: " + json.Replace("\n", " "));
        back = JsonConvert.DeserializeObject<GlobalSettings>("{\"WaterwaysDoorX\": 120.5, \"WaterwaysDoorY\": 7}");
        Check(back.WaterwaysDoorX == 120.5f && back.WaterwaysDoorY == 7f, "hand-written door position");
        SaveData sd = new SaveData();
        sd.killedEnemies.Add("BW_Shadow_01|a");
        sd.killedEnemies.Add("BW_Shadow_01|a");
        SaveData sd2 = JsonConvert.DeserializeObject<SaveData>(JsonConvert.SerializeObject(sd));
        Check(sd2.killedEnemies.Count == 1 && sd2.killedEnemies.Contains("BW_Shadow_01|a"), "SaveData HashSet round trip");
    }
}
