using System;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

internal static class RadCounterPatch
{
    internal static void Apply(ModuleDefinition core, ModuleDefinition bridge)
    {
        var rad = bridge.GetType("ForgeBridge.RadCounters");
        var receive = core.GetType("MatchManager").Methods.Single(m => m.Name == "OnMessageReceived" &&
            m.Parameters.Count == 1 && m.Parameters[0].ParameterType.Name == "GREToClientMessage");
        var update = core.GetType("GameManager").Methods.Single(m => m.Name == "Update" && m.Parameters.Count == 0);
        InsertObserver(receive, core.ImportReference(rad.Methods.Single(m => m.Name == "Observe")), withMessage: true);
        InsertObserver(update, core.ImportReference(rad.Methods.Single(m => m.Name == "Refresh")), withMessage: false);
        ApplyLayout(core, rad);
    }

    private static void InsertObserver(MethodDefinition method, MethodReference hook, bool withMessage)
    {
        var start = method.Body.Instructions[0];
        var il = method.Body.GetILProcessor();
        il.InsertBefore(start, il.Create(OpCodes.Ldarg_0));
        if (withMessage) il.InsertBefore(start, il.Create(OpCodes.Ldarg_1));
        il.InsertBefore(start, il.Create(OpCodes.Call, hook));
    }

    private static void ApplyLayout(ModuleDefinition core, TypeDefinition rad)
    {
        var pool = core.GetType("Assets.Core.DuelScene.DuelScene_CounterPool");
        var layout = pool.Methods.Single(m => m.Name == "Layout" && m.Parameters.Count == 0);
        var layoutCounts = core.ImportReference(rad.Methods.Single(m => m.Name == "LayoutCounts"));
        if (layout.Body.Instructions.Any(i => i.Operand is MethodReference call && call.FullName == layoutCounts.FullName))
            return;

        layout.Body.SimplifyMacros();
        var instructions = layout.Body.Instructions;
        var fields = instructions.Where(i => i.OpCode == OpCodes.Ldfld &&
            i.Operand is FieldReference f && f.DeclaringType.FullName == pool.FullName && f.Name == "_counters").ToArray();
        var sprites = instructions.Single(i => i.Operand is MethodReference call &&
            call.DeclaringType.Name == "ManaPoolSpriteTable" && call.Name == "GetSpritesForCounter");
        var visuals = instructions.Single(i => i.Operand is MethodReference call &&
            call.DeclaringType.Name == "ManaPoolButton" && call.Name == "SetVisuals" && call.Parameters.Count == 3);
        if (fields.Length != 2 || fields.Any(i => i.Previous.OpCode != OpCodes.Ldarg_0 &&
                (i.Previous.OpCode != OpCodes.Ldarg || i.Previous.Operand != layout.Body.ThisParameter)) ||
            sprites.Previous.OpCode != OpCodes.Ldloc || sprites.Previous.Operand is not VariableDefinition counter ||
            counter.VariableType.FullName != ((MethodReference)sprites.Operand).Parameters[0].ParameterType.FullName)
            throw new InvalidOperationException("Native avatar counter layout changed. Inspect DuelScene_CounterPool.Layout.");

        // Keep the supplemental entry in a local dictionary so the model and counter effects remain native.
        var counts = new VariableDefinition(layoutCounts.ReturnType);
        layout.Body.Variables.Add(counts);
        var il = layout.Body.GetILProcessor();
        var start = instructions[0];
        il.InsertBefore(start, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(start, il.Create(OpCodes.Call, layoutCounts));
        il.InsertBefore(start, il.Create(OpCodes.Stloc, counts));
        foreach (var field in fields)
        {
            field.Previous.OpCode = OpCodes.Nop;
            field.Previous.Operand = null;
            field.OpCode = OpCodes.Ldloc;
            field.Operand = counts;
        }
        il.InsertBefore(sprites, il.Create(OpCodes.Call, core.ImportReference(rad.Methods.Single(m => m.Name == "SpriteReference"))));
        il.InsertBefore(visuals, il.Create(OpCodes.Ldloc, counter));
        visuals.OpCode = OpCodes.Call;
        visuals.Operand = core.ImportReference(rad.Methods.Single(m => m.Name == "SetVisuals"));
        layout.Body.OptimizeMacros();
        Console.WriteLine("Patched Arena's native avatar counter row to lay out rad alongside its own counters.");
    }

}
