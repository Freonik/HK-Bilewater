// Unity-free tests of the core logic: pack loading/validation, gate naming (mirror of TransitionPoint.GetGatePosition),
// scene-name mapping, gate classification/entry selection, geometry, WAV parsing, settings JSON.
// Build + run: tests/core/run.sh
using System;
using System.Collections.Generic;
using System.Diagnostics;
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
        ModMenuTests();
        MapLayoutTests(packDir, args.Length > 1 ? args[1] : null);
        MapArtTests();
        MapSaveTests();
        FuzzRegressionTests();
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

    private static void ModMenuTests()
    {
        // HP scale options: standard list, hand-edited values stay selectable, bad values -> 1.
        float[] o = ModMenuLogic.ScaleOptions(1f);
        Eq(6, o.Length, "standard scale count");
        Eq(2, ModMenuLogic.ScaleIndex(o, 1f), "1.0 -> index 2");
        Eq(5, ModMenuLogic.ScaleIndex(o, 2f), "2.0 -> index 5");
        Eq(0.75f, ModMenuLogic.ScaleAt(o, 1), "index 1 -> 0.75");
        Eq(2f, ModMenuLogic.ScaleAt(o, 99), "index clamped high");
        Eq(0.5f, ModMenuLogic.ScaleAt(o, -3), "index clamped low");
        Eq(1f, ModMenuLogic.ScaleAt(null, 0), "null options -> 1");
        Eq(0, ModMenuLogic.ScaleIndex(new float[0], 1f), "empty options -> 0");
        string[] lab = ModMenuLogic.ScaleLabels(o);
        Eq("50%", lab[0], "label 0.5"); Eq("75%", lab[1], "label 0.75"); Eq("125%", lab[3], "label 1.25"); Eq("200%", lab[5], "label 2");
        float[] c = ModMenuLogic.ScaleOptions(3f);
        Eq(7, c.Length, "custom 3.0 added");
        Eq(3f, c[6], "custom value sorted last");
        Eq(6, ModMenuLogic.ScaleIndex(c, 3f), "custom value selected");
        Eq("300%", ModMenuLogic.ScaleLabels(c)[6], "custom label");
        Eq(7, ModMenuLogic.ScaleOptions(0.3f).Length, "custom 0.3 added");
        Eq(0.3f, ModMenuLogic.ScaleOptions(0.3f)[0], "custom 0.3 sorted first");
        Eq(6, ModMenuLogic.ScaleOptions(float.NaN).Length, "NaN treated as 1 (no extra option)");
        Eq(6, ModMenuLogic.ScaleOptions(-2f).Length, "negative treated as 1");
        Eq(2, ModMenuLogic.ScaleIndex(o, float.NaN), "NaN selects 100%");
        Eq(6, ModMenuLogic.ScaleOptions(1.0004f).Length, "within epsilon is standard");
        // Booleans.
        Eq(1, ModMenuLogic.BoolIndex(true), "true -> 1");
        Check(ModMenuLogic.BoolAt(1) && !ModMenuLogic.BoolAt(0) && !ModMenuLogic.BoolAt(5), "BoolAt");
        // Door position: auto has a single value; reset and restore within one menu session.
        Eq(1, ModMenuLogic.DoorValues(float.NaN, float.NaN).Length, "auto door: one value");
        Eq(0, ModMenuLogic.DoorIndex(float.NaN, 3f), "half NaN is auto");
        string[] dv = ModMenuLogic.DoorValues(120.5f, 7f);
        Eq(2, dv.Length, "custom door: two values");
        Eq("Custom 120.5, 7", dv[1], "custom door label");
        GlobalSettings g = new GlobalSettings { WaterwaysDoorX = 120.5f, WaterwaysDoorY = 7f };
        Eq(1, ModMenuLogic.DoorIndex(g.WaterwaysDoorX, g.WaterwaysDoorY), "custom door index");
        ModMenuLogic.ApplyDoor(g, 0, 120.5f, 7f);
        Check(float.IsNaN(g.WaterwaysDoorX) && float.IsNaN(g.WaterwaysDoorY), "reset door to auto");
        ModMenuLogic.ApplyDoor(g, 1, 120.5f, 7f);
        Check(g.WaterwaysDoorX == 120.5f && g.WaterwaysDoorY == 7f, "restore custom door");
        ModMenuLogic.ApplyDoor(g, 1, float.NaN, float.NaN);
        Check(float.IsNaN(g.WaterwaysDoorX), "index 1 without a custom position stays auto");
        ModMenuLogic.ApplyDoor(null, 0, 0f, 0f); // must not throw
        // Pack status line.
        Eq("Not loaded", ModMenuLogic.PackStatus(false, null, 0, false, false, 0), "status not loaded");
        Eq("Missing", ModMenuLogic.PackStatus(true, new List<string> { "Pack folder not found: 'x'." }, 0, false, false, 0), "status missing folder");
        Eq("Missing", ModMenuLogic.PackStatus(true, new List<string> { "pack.json not found in x" }, 0, false, false, 0), "status missing pack.json");
        Eq("2 errors", ModMenuLogic.PackStatus(true, new List<string> { "a", "b" }, 0, false, false, 0), "status errors");
        Eq("1 error", ModMenuLogic.PackStatus(true, new List<string> { "a" }, 0, false, false, 0), "status one error");
        Eq("No entry gate", ModMenuLogic.PackStatus(true, new List<string>(), 1, false, false, 5), "status no gate");
        Eq("Setup failed", ModMenuLogic.PackStatus(true, null, 0, true, false, 5), "status setup failed");
        Eq("OK, 24 rooms", ModMenuLogic.PackStatus(true, null, 0, true, true, 24), "status ok");
        Eq("OK, 1 room, 3 warnings", ModMenuLogic.PackStatus(true, null, 3, true, true, 1), "status ok + warnings");
        Check(ModMenuLogic.PackDescription("r", new List<string> { new string('x', 500) }, false).Length < 170, "long error shortened");
        Check(ModMenuLogic.PackDescription("C:/pack", null, true).Contains("C:/pack"), "ok description shows the root");
        Eq("abc", ModMenuLogic.Shorten("abc", 2), "Shorten tiny max");
        Eq("", ModMenuLogic.Shorten(null, 10), "Shorten null");
        // New setting: defaults true, survives JSON, missing in old files -> true.
        Check(new GlobalSettings().MapWithoutMapItem, "MapWithoutMapItem defaults to true");
        GlobalSettings old = JsonConvert.DeserializeObject<GlobalSettings>("{\"DebugLog\": true}");
        Check(old.MapWithoutMapItem && old.DebugLog, "old JSON without MapWithoutMapItem");
        GlobalSettings off = JsonConvert.DeserializeObject<GlobalSettings>(JsonConvert.SerializeObject(new GlobalSettings { MapWithoutMapItem = false, DebugTools = true, EnemyHpScale = 1.25f }));
        Check(!off.MapWithoutMapItem && off.DebugTools && off.EnemyHpScale == 1.25f, "menu settings JSON round trip");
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
    // ============================================================================================
    // Map (MapLayout, MapMarkers, MapArt, SaveData.visitedRooms)
    // ============================================================================================

    private static bool Near(float a, float b) { return Math.Abs(a - b) < 1e-3f; }

    private static void NoOverlap(MapLayout m, string what)
    {
        for (int i = 0; i < m.Rooms.Count; i++)
            for (int j = i + 1; j < m.Rooms.Count; j++)
                Check(!MapLayout.Overlaps(m.Rooms[i], m.Rooms[j]), what + ": " + m.Rooms[i].Name + " overlaps " + m.Rooms[j].Name);
    }

    private static LevelData Room(string name, float w, float h)
    {
        return new LevelData { Name = name, Width = w, Height = h };
    }

    private static void Gate(LevelData l, string name, float x, float y, string target, string entry)
    {
        l.Gates.Add(new GateData { Name = name, X = x, Y = y, TargetScene = target, EntryPoint = entry });
    }

    private static void MapLayoutTests(string samplePack, string generatedPack)
    {
        // ---- sample pack: Shadow_01 (padded to 29.2 wide, right1 at x 19.5) -> Shadow_02 left1 ----
        LoadedPack p = PackLoader.Load(samplePack);
        MapLayout m = MapLayout.Build(p.Levels, "Shadow_01");
        Eq(2, m.Rooms.Count, "sample: rooms laid out");
        MapRoom a = m.Get("Shadow_01"), b = m.Get("Shadow_02");
        Check(a != null && b != null, "sample: both rooms");
        if (a != null && b != null)
        {
            Check(Near(a.X, 0f) && Near(a.Y, 0f), "sample: entry at origin");
            // 0 + 19.5 + 2 - 0.5 = 21 would overlap the padded 29.2 wide room -> pushed right to 29.2 + 2.
            Check(Near(b.X, 31.2f) && Near(b.Y, 0f), "sample: Shadow_02 right of Shadow_01 after nudge (" + b.X + "," + b.Y + ")");
            Check(a.Reachable && b.Reachable, "sample: both reachable");
            Check(Any(m.Problems, "Shadow_02 overlapped Shadow_01"), "sample: overlap logged");
        }
        NoOverlap(m, "sample");
        Eq("Shadow_01", m.Entry, "sample: entry");

        // Markers of the sample plan: exit = Shadow_01/left1, boss + spring in Shadow_02.
        WorldPlan plan = WorldPlan.Build(p.Levels, "", "", "Waterways_01", WaterwaysEntrance_DoorName);
        List<MapMarker> mk = MapMarkers.Collect(plan);
        Check(mk.Exists(x => x.Kind == MapMarkerKind.Exit && x.Scene == "Shadow_01" && Near(x.X, 0.5f) && Near(x.Y, 4f)), "marker: exit at the entry gate");
        Check(mk.Exists(x => x.Kind == MapMarkerKind.Boss && x.Scene == "Shadow_02" && Near(x.X, 30f) && Near(x.Y, 10f)), "marker: boss");
        Eq(1, mk.FindAll(x => x.Kind == MapMarkerKind.Spring).Count, "marker: one spring (bench sprite)");
        Eq(0, MapMarkers.Collect(null).Count, "markers of a null plan");
        Eq(1, Benches.FindSprings(p.ByName["Shadow_02"]).Count, "FindSprings");
        Eq(0, Benches.FindSprings(null).Count, "FindSprings(null)");

        // ---- generated pack (extractor/make_test_pack.py): chain Shadow_01 -> Shadow_02 -> Shadow_18 ----
        if (generatedPack != null)
        {
            LoadedPack g = PackLoader.Load(generatedPack);
            Check(g.Ok, "generated pack loads");
            m = MapLayout.Build(g.Levels, "Shadow_01");
            Eq(3, m.Rooms.Count, "generated: rooms");
            MapRoom r1 = m.Get("Shadow_01"), r2 = m.Get("Shadow_02"), r18 = m.Get("Shadow_18");
            if (r1 != null && r2 != null && r18 != null)
            {
                // right1 (47.5, 5) -> left1 (0.5, 6.5): x = 47.5 + 2 - 0.5 = 49, y = 5 - 6.5 = -1.5
                Check(Near(r2.X, 49f) && Near(r2.Y, -1.5f), "generated: Shadow_02 (" + r2.X + "," + r2.Y + ")");
                // right1 (63.5, 6.5) -> left1 (0.5, 6.5): x = 49 + 63.5 + 2 - 0.5 = 114
                Check(Near(r18.X, 114f) && Near(r18.Y, -1.5f), "generated: Shadow_18 (" + r18.X + "," + r18.Y + ")");
                Check(r1.Reachable && r2.Reachable && r18.Reachable, "generated: all reachable");
            }
            Eq(0, m.Problems.Count, "generated: consistent layout, no notes (" + string.Join(" | ", m.Problems.ToArray()) + ")");
            NoOverlap(m, "generated");
            WorldPlan gp = WorldPlan.Build(g.Levels, "", "", "Waterways_01", WaterwaysEntrance_DoorName);
            List<MapMarker> gm = MapMarkers.Collect(gp);
            Check(gm.Exists(x => x.Kind == MapMarkerKind.Boss && x.Scene == "Shadow_18"), "generated: boss marker in Shadow_18");
            Check(gm.Exists(x => x.Kind == MapMarkerKind.Exit && x.Scene == "Shadow_01"), "generated: exit marker in Shadow_01");
        }
        else Check(false, "generated pack path missing (run tests/core/run.sh)");

        // ---- null / empty / one room ----
        Eq(0, MapLayout.Build(null, null).Rooms.Count, "null levels");
        Eq(0, MapLayout.Build(new List<LevelData>(), "x").Rooms.Count, "no levels");
        Eq(0, MapLayout.Build(new List<LevelData> { null, new LevelData() }, null).Rooms.Count, "null level / no name skipped");
        LevelData solo = Room("Solo", 40, 20);
        Gate(solo, "left1", 0.5f, 3f, "Aqueduct_04", "right1");   // external
        Gate(solo, "right1", 39.5f, 3f, "Solo", "left1");          // to itself
        solo.Gates.Add(null);
        m = MapLayout.Build(new List<LevelData> { solo }, "");
        Eq(1, m.Rooms.Count, "one room");
        Check(m.Rooms[0].Reachable && Near(m.Rooms[0].X, 0f), "one room at origin");
        Eq(0, m.Problems.Count, "one room, external/self gates: no notes");
        float[] bb = m.Bounds(null);
        Check(bb != null && Near(bb[2], 40f) && Near(bb[3], 20f), "bounds of one room");
        Check(m.Bounds(new HashSet<string>()) == null, "bounds of an empty visited set");
        Eq("Solo", m.Entry, "entry fallback to the first room");

        // ---- consistent cycle (square of four 40x20 rooms) ----
        LevelData A = Room("A", 40, 20), B = Room("B", 40, 20), C = Room("C", 40, 20), D = Room("D", 40, 20);
        Gate(A, "right1", 39.5f, 10f, "B", "left1");   Gate(B, "left1", 0.5f, 10f, "A", "right1");
        Gate(B, "bot1", 20f, 0.5f, "C", "top1");       Gate(C, "top1", 20f, 19.5f, "B", "bot1");
        Gate(C, "left1", 0.5f, 10f, "D", "right1");    Gate(D, "right1", 39.5f, 10f, "C", "left1");
        Gate(D, "top1", 20f, 19.5f, "A", "bot1");      Gate(A, "bot1", 20f, 0.5f, "D", "top1");
        List<LevelData> sq = new List<LevelData> { A, B, C, D };
        m = MapLayout.Build(sq, "A");
        MapRoom ma = m.Get("A"), mb = m.Get("B"), mc = m.Get("C"), md = m.Get("D");
        Check(Near(ma.X, 0f) && Near(mb.X, 41f) && Near(mb.Y, 0f), "cycle: B right of A (" + mb.X + "," + mb.Y + ")");
        Check(Near(md.X, 0f) && Near(md.Y, -21f), "cycle: D below A (" + md.X + "," + md.Y + ")");
        Check(Near(mc.X, 41f) && Near(mc.Y, -21f), "cycle: C below B (" + mc.X + "," + mc.Y + ")");
        Eq(0, m.Problems.Count, "cycle closes: no notes (" + string.Join(" | ", m.Problems.ToArray()) + ")");
        NoOverlap(m, "cycle");
        MapLayout m2 = MapLayout.Build(sq, "A");
        bool same = true;
        for (int i = 0; i < m.Rooms.Count; i++) same &= m.Rooms[i].X == m2.Rooms[i].X && m.Rooms[i].Y == m2.Rooms[i].Y && m.Rooms[i].Order == m2.Rooms[i].Order;
        Check(same, "layout is deterministic");

        // ---- inconsistent loop: D's top gate is far off -> reported, nothing moves, no overlap ----
        D.Gates[1].X = 5f; A.Gates[1].X = 35f;
        m = MapLayout.Build(sq, "A");
        Check(Any(m.Problems, "does not line up"), "inconsistent loop reported");
        NoOverlap(m, "inconsistent loop");
        D.Gates[1].X = 20f; A.Gates[1].X = 20f;

        // ---- one-way link: only B has a gate to A (A's left1 leads outside) ----
        LevelData A1 = Room("A1", 40, 20), B1 = Room("B1", 40, 20);
        Gate(A1, "left1", 0.5f, 5f, "Aqueduct_04", "right1");
        Gate(B1, "right1", 39.5f, 5f, "A1", "left1");
        m = MapLayout.Build(new List<LevelData> { A1, B1 }, "A1");
        MapRoom mb1 = m.Get("B1");
        // reverse placement: x = 0 + 0.5 - 2 - 39.5 = -41
        Check(mb1.Reachable && Near(mb1.X, -41f) && Near(mb1.Y, 0f), "one-way: B1 left of A1 (" + mb1.X + "," + mb1.Y + ")");
        NoOverlap(m, "one-way");
        // One-way link without a matching gate: B2 -> A2 with an unknown entry point and no gate back.
        LevelData A2 = Room("A2", 40, 20), B2 = Room("B2", 30, 20);
        Gate(B2, "top1", 15f, 19.5f, "A2", "nope");
        m = MapLayout.Build(new List<LevelData> { A2, B2 }, "A2");
        MapRoom mb2 = m.Get("B2");
        Check(mb2.Reachable && mb2.MaxY < 0f, "one-way, no match: B2 below A2 (" + mb2.X + "," + mb2.Y + ")");
        NoOverlap(m, "one-way no match");

        // ---- overlap resolution: two right gates of A3 lead to rooms that would land on the same spot ----
        LevelData A3 = Room("A3", 40, 40), B3 = Room("B3", 40, 40), C3 = Room("C3", 40, 40), E3 = Room("E3", 40, 40);
        Gate(A3, "right1", 39.5f, 5f, "B3", "left1");  Gate(B3, "left1", 0.5f, 5f, "A3", "right1");
        Gate(A3, "right2", 39.5f, 30f, "C3", "left1"); Gate(C3, "left1", 0.5f, 5f, "A3", "right2");
        Gate(A3, "door1", 20f, 3f, "E3", "door1");     Gate(E3, "door1", 20f, 3f, "A3", "door1");
        m = MapLayout.Build(new List<LevelData> { A3, B3, C3, E3 }, "A3");
        NoOverlap(m, "overlap resolution");
        Check(Any(m.Problems, "C3 overlapped B3"), "overlap logged");
        Check(m.Get("C3").X >= m.Get("B3").MaxX, "C3 pushed right past B3");
        Check(m.Get("E3").X >= m.Get("A3").MaxX, "door neighbour to the right");

        // ---- unreachable components go to a separate row below ----
        LevelData A4 = Room("A4", 40, 20), I4 = Room("I4", 30, 20), J4 = Room("J4", 30, 20), K4 = Room("K4", 30, 20);
        Gate(J4, "right1", 29.5f, 4f, "K4", "left1"); Gate(K4, "left1", 0.5f, 4f, "J4", "right1");
        Gate(I4, "left1", 0.5f, 4f, "Shadow_99", "right1"); // sealed / external
        m = MapLayout.Build(new List<LevelData> { A4, I4, J4, K4 }, "A4");
        MapRoom mi = m.Get("I4"), mj = m.Get("J4"), mk4 = m.Get("K4"), ma4 = m.Get("A4");
        Check(ma4.Reachable && !mi.Reachable && !mj.Reachable && !mk4.Reachable, "unreachable flags");
        Check(mi.MaxY <= ma4.Y - MapLayout.RowGap + 1e-3f && mj.MaxY <= ma4.Y - MapLayout.RowGap + 1e-3f, "separate row below the main map");
        Check(Near(mk4.X, mj.X + 31f) && Near(mk4.Y, mj.Y), "component keeps its own gate layout");
        Check(mi.Component != mj.Component && mj.Component == mk4.Component && ma4.Component == 0, "components");
        Check(Any(m.Problems, "not connected"), "unreachable rooms reported");
        NoOverlap(m, "unreachable row");

        // ---- unknown entry -> first room + note ----
        m = MapLayout.Build(new List<LevelData> { A4, I4 }, "Nope");
        Eq("A4", m.Entry, "unknown entry -> first room");
        Check(Any(m.Problems, "entry room 'Nope'"), "unknown entry reported");
    }

    private static void MapArtTests()
    {
        LevelData l = Room("Art", 20, 10);
        l.Colliders.Add(new ColliderData { Shape = "poly", Role = ColliderRole.Terrain, Points = new List<float[]> { new[] { 0f, 0f }, new[] { 20f, 0f }, new[] { 20f, 3f }, new[] { 0f, 3f } } });
        l.Colliders.Add(new ColliderData { Shape = "poly", Role = ColliderRole.Water, Trigger = true, Points = new List<float[]> { new[] { 2f, 3f }, new[] { 8f, 3f }, new[] { 8f, 5f }, new[] { 2f, 5f } } });
        l.Colliders.Add(new ColliderData { Shape = "poly", Role = ColliderRole.MaggotWater, Trigger = true, Points = new List<float[]> { new[] { 12f, 3f }, new[] { 18f, 3f }, new[] { 18f, 5f }, new[] { 12f, 5f } } });
        l.Colliders.Add(new ColliderData { Shape = "edge", Role = ColliderRole.Terrain, Points = new List<float[]> { new[] { 0f, 8f }, new[] { 20f, 8f } } });
        l.Colliders.Add(new ColliderData { Shape = "poly", Role = ColliderRole.Terrain, Points = null });
        MapImage img = MapArt.Render(l);
        Eq(40, img.Width, "art width (2 px/unit)");
        Eq(20, img.Height, "art height");
        Eq(40 * 20 * 4, img.Rgba.Length, "art buffer size");
        byte r, g, b, a;
        img.Get(20, 2, out r, out g, out b, out a);
        Check(r == MapArt.Solid[0] && a == 255, "terrain filled (row 0 = bottom)");
        img.Get(20, 13, out r, out g, out b, out a);
        Check(r == MapArt.Interior[0] && g == MapArt.Interior[1] && a == MapArt.Interior[3], "air = interior colour");
        img.Get(10, 9, out r, out g, out b, out a);
        Check(b > r && b > MapArt.Interior[2], "water tinted blue");
        img.Get(30, 9, out r, out g, out b, out a);
        Check(g > b && r > MapArt.Interior[0], "maggot water tinted green");
        img.Get(20, 16, out r, out g, out b, out a);
        Check(r == MapArt.Edge[0], "edge collider drawn");
        img.Get(0, 10, out r, out g, out b, out a);
        Check(r == MapArt.Border[0], "room border");
        MapImage big = MapArt.Render(Room("Big", 2000f, 100f));
        Check(big.Width <= MapArt.MaxDim && big.Height >= 4, "huge room clamped (" + big.Width + "x" + big.Height + ")");
        MapImage nul = MapArt.Render(null);
        Check(nul.Width > 0 && nul.Rgba.Length == nul.Width * nul.Height * 4, "null level renders a placeholder");
        LevelData far = Room("Far", 30, 20);
        far.Colliders.Add(new ColliderData { Shape = "poly", Role = ColliderRole.Terrain, Points = new List<float[]> { new[] { -1e6f, -1e6f }, new[] { 1e6f, -1e6f }, new[] { 0f, 1e6f } } });
        far.Colliders.Add(new ColliderData { Shape = "edge", Role = ColliderRole.Spikes, Points = new List<float[]> { new[] { float.NaN, 0f }, new[] { 1f, 1f } } });
        Check(MapArt.Render(far).Width == 60, "out-of-room and NaN geometry tolerated");
    }

    private static void MapSaveTests()
    {
        SaveData old = JsonConvert.DeserializeObject<SaveData>("{\"visitedTitle\": true, \"killedEnemies\": [\"x\"], \"groalDefeated\": true}");
        Check(old.visitedRooms != null && old.visitedRooms.Count == 0, "old save without visitedRooms -> empty set");
        SaveData nul = JsonConvert.DeserializeObject<SaveData>("{\"visitedRooms\": null, \"killedEnemies\": null}");
        Check(!nul.IsVisited("BW_Shadow_01"), "IsVisited on a null set");
        nul.MarkVisited("BW_Shadow_01");
        Check(nul.IsVisited("BW_Shadow_01"), "MarkVisited on a null set");
        nul.Repair();
        Check(nul.killedEnemies != null && nul.visitedRooms != null, "Repair");
        nul.MarkVisited(null); nul.MarkVisited("");
        Eq(1, nul.visitedRooms.Count, "null/empty names ignored");
        SaveData back = JsonConvert.DeserializeObject<SaveData>(JsonConvert.SerializeObject(nul));
        Check(back.IsVisited("BW_Shadow_01") && back.visitedRooms.Count == 1, "visitedRooms round trip");
        Check(!JsonConvert.SerializeObject(nul).Contains("Repair"), "helpers are not serialised");

        // breakable walls (World/Traps/BreakableWall.cs): old saves have no brokenWalls, null is repaired
        Check(old.brokenWalls != null && old.brokenWalls.Count == 0, "old save without brokenWalls -> empty set");
        SaveData nw = JsonConvert.DeserializeObject<SaveData>("{\"brokenWalls\": null}");
        Check(!nw.IsWallBroken("Shadow_02", "Breakable Wall"), "IsWallBroken on a null set");
        nw.MarkWallBroken("Shadow_02", "Breakable Wall");
        nw.MarkWallBroken("Shadow_02", null);
        Check(nw.IsWallBroken("Shadow_02", "Breakable Wall") && !nw.IsWallBroken("Shadow_03", "Breakable Wall"),
              "MarkWallBroken keyed scene|path");
        SaveData nwb = JsonConvert.DeserializeObject<SaveData>(JsonConvert.SerializeObject(nw));
        Check(nwb.brokenWalls.Count == 1 && nwb.brokenWalls.Contains("Shadow_02|Breakable Wall"), "brokenWalls round trip");
        SaveData nr = JsonConvert.DeserializeObject<SaveData>("{\"brokenWalls\": null}");
        nr.Repair();
        Check(nr.brokenWalls != null, "Repair brokenWalls");
    }

    // ---------------------------------------------------------------------------------------------- docs/FUZZ.md
    // One block per bug of docs/FUZZ.md ("Fixed" section); the saved repros in tests/fuzz/cases are also replayed by
    // tests/extractor/test_fuzz_regressions.py::test_saved_fuzz_case_fixed.
    private static LevelData Room(float w, float h) { return new LevelData { Name = "R", Width = w, Height = h }; }

    private static double TimeRender(LevelData l, float px, int md, out MapImage img)
    {
        MapArt.Render(l, px, md);   // JIT warm-up
        Stopwatch sw = Stopwatch.StartNew();
        img = MapArt.Render(l, px, md);
        return sw.Elapsed.TotalMilliseconds;
    }

    private static string TempPack(string name)
    {
        string d = Path.Combine(Path.GetTempPath(), "bw-core-fuzzreg-" + name + "-" + Guid.NewGuid().ToString("N").Substring(0, 8));
        Directory.CreateDirectory(d);
        return d;
    }

    private static void WritePack(string root, string[] scenes, string musicJson, Func<string, string> levelJson)
    {
        StringBuilder sc = new StringBuilder();
        foreach (string s in scenes) sc.Append(sc.Length > 0 ? "," : "").Append(JsonConvert.ToString(s));
        File.WriteAllText(Path.Combine(root, "pack.json"), "{\"format\":1,\"generator\":\"t\",\"scenes\":[" + sc + "],\"music\":" + (musicJson ?? "{}") + "}");
        foreach (string s in scenes)
        {
            string dir = Path.Combine(Path.Combine(root, "scenes"), s);
            Directory.CreateDirectory(dir);
            File.WriteAllText(Path.Combine(dir, "level.json"), levelJson(s));
        }
    }

    private static string Level(string name, string sprites, string music)
    {
        return "{\"name\":" + JsonConvert.ToString(name) + ",\"width\":40,\"height\":20,\"music\":" + (music == null ? "null" : JsonConvert.ToString(music))
               + ",\"sprites\":[" + sprites + "],\"colliders\":[],\"gates\":[{\"name\":\"left1\",\"x\":0.5,\"y\":3,\"w\":1,\"h\":4,"
               + "\"targetScene\":\"Aqueduct_04\",\"entryPoint\":\"right1\",\"respawnX\":2,\"respawnY\":1,\"respawnFacingRight\":true}],\"enemies\":[]}";
    }

    private static string Sprite(string png)
    {
        return "{\"png\":" + JsonConvert.ToString(png) + ",\"x\":1,\"y\":1,\"ppu\":64,\"pivotX\":0.5,\"pivotY\":0.5}";
    }

    private static void FuzzRegressionTests()
    {
        MapImage img;
        // Bug 1 (cases 23/24/25): far zig-zag edges froze MapArt.Render (9.5 s); now clipped + budgeted.
        LevelData zig = Room(29.2f, 16.6f);
        List<float[]> zz = new List<float[]>();
        for (int i = 0; i < 1500; i++) zz.Add(new[] { i % 2 == 0 ? 1e7f : -1e7f, 8f + (i % 7) });
        zig.Colliders.Add(new ColliderData { Shape = "edge", Role = "terrain", Points = zz });
        double ms = TimeRender(zig, 2f, 768, out img);
        Check(ms < 100, "bug 1: 1500-point zig-zag at +-1e7 renders in < 100 ms (" + ms.ToString("0.0") + " ms)");
        byte r, g, b, a;
        img.Get(img.Width / 2, (int)(10 * img.Scale), out r, out g, out b, out a);
        Check(r == MapArt.Edge[0] && g == MapArt.Edge[1], "bug 1: clipped zig-zag still drawn across the room");
        ms = TimeRender(zig, 40f, 2048, out img);
        Check(ms < 100, "bug 1: zig-zag at 40 px/unit, 2048 px in < 100 ms (" + ms.ToString("0.0") + " ms)");
        LevelData zig2 = Room(40f, 20f);
        List<float[]> z2 = new List<float[]>();
        for (int i = 0; i < 20000; i++) z2.Add(new[] { i % 2 == 0 ? 1e6f : -1e6f, (i * 7919 % 2000) / 100f });
        zig2.Colliders.Add(new ColliderData { Shape = "edge", Role = "terrain", Points = z2 });
        ms = TimeRender(zig2, 2f, 768, out img);
        Check(ms < 100, "bug 1: 20 000-point zig-zag at +-1e6 in < 100 ms (was 38 s; " + ms.ToString("0.0") + " ms)");
        Random rng = new Random(5);
        LevelData blob = Room(72f, 55f);
        List<float[]> bp = new List<float[]>();
        for (int i = 0; i < 50000; i++) bp.Add(new[] { (float)(rng.NextDouble() * 72), (float)(rng.NextDouble() * 55) });
        blob.Colliders.Add(new ColliderData { Shape = "poly", Role = "terrain", Points = bp });
        blob.Colliders.Add(new ColliderData { Shape = "poly", Role = "water", Points = bp });
        foreach (float px in new[] { 0.5f, 2f, 40f })
            foreach (int md in new[] { 768, 2048 })
            {
                ms = TimeRender(blob, px, md, out img);
                Check(ms < 100, "bug 1: 50 000-point random polygon (fill + water + outline) px=" + px + " max=" + md + " in < 100 ms (" + ms.ToString("0.0") + " ms)");
                Check(img.Simplified, "bug 1: absurd polygon reported as Simplified");
            }
        // Real-sized content is never simplified.
        LevelData normal = Room(120f, 40f);
        for (int k = 0; k < 40; k++)
        {
            List<float[]> poly = new List<float[]>();
            for (int i = 0; i < 64; i++)
            {
                double t = i * Math.PI * 2 / 64;
                poly.Add(new[] { (float)(3 + k * 2.9 + 1.4 * Math.Cos(t)), (float)(20 + 15 * Math.Sin(t)) });
            }
            normal.Colliders.Add(new ColliderData { Shape = "poly", Role = k % 3 == 0 ? "water" : "terrain", Points = poly });
        }
        img = MapArt.Render(normal, 2f, 768);
        Check(!img.Simplified, "bug 1: 40 ordinary polygons render without simplification");

        // Bug 11 (case 02): rectangles with corners beyond +-2^31 px were dropped (int overflow).
        foreach (float m in new[] { 1e9f, 1e10f, 1e12f, 1e20f, 3e38f })
        {
            LevelData big = Room(40f, 20f);
            big.Colliders.Add(new ColliderData { Shape = "poly", Role = "terrain", Points = new List<float[]> { new[] { -m, -m }, new[] { m, -m }, new[] { m, m }, new[] { -m, m } } });
            img = MapArt.Render(big);
            img.Get(img.Width / 2, img.Height / 2, out r, out g, out b, out a);
            Check(r == MapArt.Solid[0] && g == MapArt.Solid[1] && b == MapArt.Solid[2], "bug 11: room-covering terrain with corners at +-" + m + " is filled");
        }
        // Liang-Barsky helper.
        double x0 = -1e12, y0 = 5, x1 = 1e12, y1 = 5;
        Check(MapArt.ClipSegment(ref x0, ref y0, ref x1, ref y1, 0, 0, 10, 10) && x0 == 0 && x1 == 10 && y0 == 5 && y1 == 5, "ClipSegment clips a huge horizontal segment");
        x0 = -5; y0 = -5; x1 = -1; y1 = 20;
        Check(!MapArt.ClipSegment(ref x0, ref y0, ref x1, ref y1, 0, 0, 10, 10), "ClipSegment rejects a segment left of the box");

        // Bug 10 (case 01) + part of bug 7 (case 04): data size >= 2^31 (0xFFFFFFFF of streamed WAVs) is clamped.
        string err;
        short[] smp = { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10 };
        foreach (uint size in new uint[] { 0xFFFFFFFFu, 0x80000000u, 0xFFFFFFFEu, 1000u })
        {
            byte[] w = MakeWav(1, 1, 22050, 16, smp, false, false);
            BitConverter.GetBytes(size).CopyTo(w, w.Length - smp.Length * 2 - 4);
            WavData d = WavParser.Parse(w, out err);
            Check(d != null && d.Frames == smp.Length && d.Samples[9] == 10 / 32768f, "bug 10: data size 0x" + size.ToString("X8") + " clamped (" + err + ")");
        }
        byte[] huge = MakeWav(1, 1, 22050, 16, smp, false, false);
        BitConverter.GetBytes(0xFFFFFFF0u).CopyTo(huge, 16);   // fmt chunk size: the chunk walk stops, no data chunk
        Check(WavParser.Parse(huge, out err) == null && err == "no data chunk", "bug 10: oversized fmt chunk -> 'no data chunk' (" + err + ")");

        // Bug 12 (case 07) / bug 5: names that are not usable folders on Windows.
        foreach (string bad in new[] { "q|uote\"<>*?", "con", "NUL", "Con.txt", "nul .wav", "com1", "LPT9.png", "lpt\u00b9", "conin$",
                                       "Shadow_01.", "Shadow_01 ", " Shadow_01", "a*b", "a?b", "a<b", "a>b", "a|b", "a\"b", "a:b", "C:x",
                                       "x..y", "..", ".", "", null, "a\u0000b", "a\u007fb", "\u00a0x", "x\u3000", "a/b", "a\\b" })
            Check(!SceneNames.IsSafeName(bad), "bug 12: '" + bad + "' rejected");
        foreach (string good in new[] { "Shadow_01", "Organ_01", "com10", "console", ".hidden", "a.b", "Swamp Mosquito", "caf\u00e9" })
            Check(SceneNames.IsSafeName(good), "bug 12: '" + good + "' accepted");

        // Bugs 2 + 3 (cases 10, 15, 9): one bad sprite / music path drops that entry only, nothing escapes the pack.
        string root = TempPack("paths");
        try
        {
            string pack = Path.Combine(root, "pack");
            Directory.CreateDirectory(pack);
            File.WriteAllText(Path.Combine(root, "outside.png"), "x");
            File.WriteAllBytes(Path.Combine(root, "outside.wav"), MakeWav(1, 1, 22050, 16, smp, false, false));
            string[] bads = { "nul\u0000.png", "/etc/hostname", "../../../outside.png", "../../outside.png", "a|b.png", "a\"b.png",
                              "a<b.png", "a*b.png", "a?b.png", "C:\\x.png", "\\\\srv\\share\\x.png", "con.png", "sprites/nul.png",
                              "x.png.", "sprites//x.png", "./ok.png", "sprites/../ok.png", "", "tab\t.png" };
            StringBuilder sp = new StringBuilder(Sprite("ok.png"));
            foreach (string bad in bads) sp.Append(",").Append(Sprite(bad));
            WritePack(pack, new[] { "Shadow_01", "Shadow_02" }, "{\"area\":\"audio/area.wav\",\"boss\":\"../outside.wav\",\"abs\":" + JsonConvert.ToString(Path.Combine(root, "outside.wav")) + "}",
                      s => Level(s, s == "Shadow_01" ? sp.ToString() : Sprite("ok.png"), s == "Shadow_01" ? "../../../outside.wav" : "area"));
            Directory.CreateDirectory(Path.Combine(pack, "audio"));
            File.WriteAllBytes(Path.Combine(Path.Combine(pack, "audio"), "area.wav"), MakeWav(1, 1, 22050, 16, smp, false, false));
            foreach (string s in new[] { "Shadow_01", "Shadow_02" }) File.WriteAllText(Path.Combine(Path.Combine(Path.Combine(pack, "scenes"), s), "ok.png"), "png");
            LoadedPack p = PackLoader.Load(pack);
            Check(p.Ok, "bug 2: pack with bad sprite paths still loads (" + string.Join(" | ", p.Errors) + ")");
            Eq(2, p.Levels.Count, "bug 2: both scenes kept");
            if (p.Ok)
            {
                Eq(1, p.ByName["Shadow_01"].Sprites.Count, "bug 2/3: only the good sprite of Shadow_01 kept");
                Eq("ok.png", p.ByName["Shadow_01"].Sprites[0].Png, "bug 2/3: kept sprite");
                Check(Any(p.Warnings, "unsafe png path dropped"), "bug 2: dropped sprites reported");
                Check(p.ResolveMusic("boss", null) == null, "bug 3: music '../outside.wav' does not resolve");
                Check(p.ResolveMusic("abs", null) == null, "bug 3: absolute music path does not resolve");
                Check(p.ResolveMusic("../outside.wav", null) == null, "bug 3: raw '../' music path does not resolve");
                Check(p.ResolveMusic("../../../outside.wav", "Shadow_01") == null, "bug 3: level-relative escape does not resolve");
                string area = p.ResolveMusic("area", "Shadow_02");
                Check(area != null && PackPaths.IsInside(pack, area), "bug 3: in-pack music still resolves");
                Check(Any(p.Warnings, "Music 'boss'") && Any(p.Warnings, "Music 'abs'"), "bug 3: unsafe music reported");
            }
            Check(PackPaths.Resolve(pack, pack, "a/../../x") == null && PackPaths.Resolve(pack, pack, "scenes/Shadow_01/ok.png") != null, "PackPaths.Resolve");
            Check(!PackPaths.IsInside(pack, pack) && !PackPaths.IsInside(pack, pack + "x/y") && PackPaths.IsInside(pack, Path.Combine(pack, "y")), "PackPaths.IsInside");

            // Bug 12: an unusable scene name only skips that scene.
            string pack2 = Path.Combine(root, "pack2");
            Directory.CreateDirectory(pack2);
            WritePack(pack2, new[] { "Shadow_01", "con", "Shadow_02.", "q|u" }, null, s => Level(s, "", null));
            LoadedPack p2 = PackLoader.Load(pack2);
            Check(p2.Ok && p2.Levels.Count == 1 && p2.Levels[0].Name == "Shadow_01", "bug 12: unusable scene names skipped, pack loads");
            Check(Any(p2.Warnings, "Invalid scene name in pack.json: 'con'"), "bug 12: 'con' reported");
        }
        finally { try { Directory.Delete(root, true); } catch (Exception) { } }

        // Bug 13 (case 05): null gate list.
        GateData gl = new GateData { Name = "left1", X = 0.5f, Y = 5, TargetScene = "Aqueduct_04" };
        LevelData withGate = Room(40f, 20f); withGate.Name = "A"; withGate.Gates.Add(gl);
        WorldPlan plan = null;
        try { plan = WorldPlan.Build(new List<LevelData> { new LevelData { Name = "N", Width = 40, Height = 20, Gates = null }, withGate }, "", "", "W", "d"); }
        catch (Exception e) { Check(false, "bug 13: WorldPlan.Build threw " + e.GetType().Name); }
        Check(plan != null && plan.Ok && plan.EntryHkScene == "BW_A", "bug 13: null Gates skipped, entry found");
        try { plan = WorldPlan.Build(new List<LevelData> { new LevelData { Name = "N", Width = 40, Height = 20, Gates = null }, null, new LevelData { Name = null } }, "N", "x", "W", "d"); }
        catch (Exception e) { plan = null; Check(false, "bug 13: WorldPlan.Build threw " + e.GetType().Name); }
        Check(plan != null && !plan.Ok && plan.Problems.Count > 0, "bug 13: only null gate lists -> not Ok with a problem");

        // Bug 14 (case 03): two levels with the same name; the fallback picked the shadowed one's gate.
        LevelData lx1 = Room(40f, 20f); lx1.Name = "X";
        LevelData lx2 = Room(40f, 20f); lx2.Name = "X"; lx2.Gates.Add(new GateData { Name = "left1", X = 0.5f, Y = 5, TargetScene = "Aqueduct_04" });
        try { plan = WorldPlan.Build(new List<LevelData> { lx1, lx2 }, "", "", "W", "d"); }
        catch (Exception e) { plan = null; Check(false, "bug 14: WorldPlan.Build threw " + e.GetType().Name); }
        Check(plan != null && !plan.Ok && Any(plan.Problems, "listed twice"), "bug 14: duplicate name -> second level ignored, reported");
        LevelData ly1 = Room(40f, 20f); ly1.Name = "Y"; ly1.Gates.Add(new GateData { Name = "right1", X = 39.5f, Y = 5, TargetScene = "Aqueduct_04" });
        try { plan = WorldPlan.Build(new List<LevelData> { lx1, lx2, ly1 }, "", "", "W", "d"); }
        catch (Exception e) { plan = null; Check(false, "bug 14: WorldPlan.Build threw " + e.GetType().Name); }
        Check(plan != null && plan.Ok && plan.EntryHkScene == "BW_Y" && plan.Scenes.Count == 2, "bug 14: entry from a real level, shadowed duplicate unused");
    }
}
