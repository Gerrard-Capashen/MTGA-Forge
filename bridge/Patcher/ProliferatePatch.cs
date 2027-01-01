using System;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

internal static class ProliferatePatch
{
    internal static void Apply(ModuleDefinition core, ModuleDefinition bridgeModule)
    {
        var bridge = bridgeModule.GetType("ForgeBridge.ProliferateSelection");
        var workflow = core.GetType("Wotc.Mtga.DuelScene.Interactions.SelectN.SelectionWorkflow");
        var autoSubmit = workflow.Methods.Single(m => m.Name == "CanAutoSubmit" && m.Parameters.Count == 1);
        var requiresConfirmation = core.ImportReference(bridge.Methods.Single(m => m.Name == "RequiresConfirmation"));
        var il = autoSubmit.Body.GetILProcessor();
        var start = autoSubmit.Body.Instructions[0];
        foreach (var instruction in new[]
        {
            il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Call, requiresConfirmation),
            il.Create(OpCodes.Brfalse, start), il.Create(OpCodes.Ldc_I4_0), il.Create(OpCodes.Ret)
        }) il.InsertBefore(start, instruction);

        var buttons = workflow.Methods.Single(m => m.Name == "SetButtons" && m.Parameters.Count == 0);
        var update = buttons.Body.Instructions.Single(i => i.Operand is MethodReference m && m.Name == "OnUpdateButtons");
        var relabel = core.ImportReference(bridge.Methods.Single(m => m.Name == "Relabel"));
        il = buttons.Body.GetILProcessor();
        il.InsertBefore(update, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(update, il.Create(OpCodes.Call, relabel));
        Console.WriteLine("Patched native Proliferate selection to wait for explicit confirmation.");
    }
}
