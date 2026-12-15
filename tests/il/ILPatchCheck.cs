// Offline check of CustomSceneLoader.PatchBeginRoutine against the real 1.5.78 IL (no game needed):
// applies the patch with MonoMod to SceneLoad.<BeginRoutine>d__35::MoveNext and verifies that both inserted checks
// exist and lie outside every try/catch region (a leave into / br out of a handler is invalid IL).
using System; using System.Linq; using System.Reflection; using Mono.Cecil; using Mono.Cecil.Cil; using MonoMod.Cil;
class ILPatchCheck {
  static int Main(string[] a) {
    var asm = AssemblyDefinition.ReadAssembly(a[0]);
    var md = asm.MainModule.GetType("SceneLoad").NestedTypes.First(n => n.Name.StartsWith("<BeginRoutine>")).Methods.First(m => m.Name == "MoveNext");
    var mi = Assembly.LoadFrom(a[1]).GetType("Bilewater.World.CustomSceneLoader").GetMethod("PatchBeginRoutine", BindingFlags.NonPublic | BindingFlags.Static);
    int fails = 0, checks = 0;
    using (var ctx = new ILContext(md)) {
      ctx.Invoke(c => mi.Invoke(null, new object[] { c }));
      var ins = md.Body.Instructions; for (int i = 0; i < ins.Count; i++) ins[i].Offset = i;
      foreach (var i in ins) {
        var m = i.Operand as MethodReference;
        if (i.OpCode != OpCodes.Call || m == null || m.Name != "IsLoadingCustom") continue;
        checks++;
        foreach (var x in new[] { i, i.Next }) foreach (var eh in md.Body.ExceptionHandlers) {
          bool inTry = x.Offset >= eh.TryStart.Offset && x.Offset < eh.TryEnd.Offset;
          bool inH = x.Offset >= eh.HandlerStart.Offset && (eh.HandlerEnd == null || x.Offset < eh.HandlerEnd.Offset);
          if (inTry || inH) { Console.WriteLine("FAIL: #" + x.Offset + " " + x.OpCode + " is inside a " + (inTry ? "try" : "handler")); fails++; }
        }
      }
    }
    if (checks != 2) { Console.WriteLine("FAIL: expected 2 inserted checks, found " + checks); fails++; }
    Console.WriteLine(fails == 0 ? "IL PATCH OK (2 checks, outside all EH regions)" : fails + " FAILURES");
    return fails == 0 ? 0 : 1;
  }
}
