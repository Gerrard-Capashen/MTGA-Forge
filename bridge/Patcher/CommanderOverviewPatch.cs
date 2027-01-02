using System;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;
using Mono.Cecil.Rocks;

internal static class CommanderOverviewPatch
{
    internal static void Apply(ModuleDefinition core, ModuleDefinition bridge)
    {
        try { ApplyHooks(core, bridge); }
        catch (Exception error) when (error is InvalidOperationException or NullReferenceException or
            ArgumentException or IndexOutOfRangeException or System.Collections.Generic.KeyNotFoundException)
        {
            throw new InvalidOperationException(
                "The installed Arena assemblies do not match the Commander battlefield patch. " +
                "Use a compatible Arena build or update the patch for this build.", error);
        }
    }

    private static void ApplyHooks(ModuleDefinition core, ModuleDefinition bridge)
    {
        var update = core.GetType("Wotc.Mtga.DuelScene.PlayerFocusController_Quadrant")
            .Methods.Single(method => method.Name == "Update" && method.Parameters.Count == 1);
        var request = bridge.GetType("ForgeBridge.NativeFourPlayerOverview")
            .Methods.Single(method => method.Name == "Request");
        var table = bridge.GetType("ForgeBridge.CommanderTable");
        ApplyTable(core, table, update);
        ApplyTurnLabel(core, bridge);
        ApplyHoverBounds(core, bridge.GetType("ForgeBridge.CommanderNavigation"));
        ApplyUndoCleanup(core, bridge.GetType("ForgeBridge.CommanderNavigation"));
        ApplyDecisionStatus(core, bridge.GetType("ForgeBridge.CommanderDecisionStatus"));
        ApplyVersus(core, bridge.GetType("ForgeBridge.CommanderVersus"));
        if (update.Body.Instructions.Any(i => i.Operand is MethodReference method && method.FullName == request.FullName))
            return;

        var keyCalls = update.Body.Instructions.Where(i => i.OpCode == OpCodes.Call &&
            i.Operand is MethodReference method && method.Name == "KeyWasReleasedThisFrame").ToArray();
        if (keyCalls.Length != 2 || !update.Body.Instructions.Any(i =>
            i.Operand is FieldReference field && field.Name == "VIEW_ALL_POSITION"))
            throw new InvalidOperationException("Native overview path changed. Inspect PlayerFocusController_Quadrant.Update.");

        var focusedSeat = update.DeclaringType.Fields.Single(field => field.Name == "_focusPlayerId" &&
            field.FieldType.MetadataType == MetadataType.UInt32);
        var il = update.Body.GetILProcessor();
        var loadController = il.Create(OpCodes.Ldarg_0);
        var loadSeat = il.Create(OpCodes.Ldfld, focusedSeat);
        il.InsertAfter(keyCalls[1], loadController);
        il.InsertAfter(loadController, loadSeat);
        il.InsertAfter(loadSeat, il.Create(OpCodes.Call, core.ImportReference(request)));
        ApplyNavigation(core, bridge.GetType("ForgeBridge.CommanderNavigation"), update, focusedSeat, keyCalls[0]);
        Console.WriteLine("Patched the native quadrant overview input predicate.");
    }

    private static void ApplyDecisionStatus(ModuleDefinition core, TypeDefinition status)
    {
        var method = core.GetType("MatchManager").Methods.Single(m => m.Name == "OnMessageReceived");
        var hook = core.ImportReference(status.Methods.Single(m => m.Name == "Observe"));
        if (method.Body.Instructions.Any(i => i.Operand is MethodReference call && call.FullName == hook.FullName))
            return;
        var il = method.Body.GetILProcessor();
        var start = method.Body.Instructions[0];
        foreach (var step in new[]
        {
            il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Ldarg_1), il.Create(OpCodes.Call, hook),
            il.Create(OpCodes.Brfalse, start), il.Create(OpCodes.Ret)
        }) il.InsertBefore(start, step);
    }

    private static void ApplyUndoCleanup(ModuleDefinition core, TypeDefinition navigation)
    {
        var method = core.GetType("Wotc.Mtga.DuelScene.Interactions.WorkflowController")
            .Methods.Single(m => m.Name == "OnRequestSubmit");
        var hook = core.ImportReference(navigation.Methods.Single(m => m.Name == "WorkflowCleanupType"));
        if (method.Body.Instructions.Any(i => i.Operand is MethodReference call && call.FullName == hook.FullName))
            return;

        // Use the native cancel cleanup branch while preserving the Undo message sent to Forge.
        var type = method.Body.Instructions.Single(i => i.Operand is MethodReference call && call.Name == "get_Type");
        var il = method.Body.GetILProcessor();
        il.InsertAfter(type, il.Create(OpCodes.Call, hook));
    }

    private static void ApplyVersus(ModuleDefinition core, TypeDefinition versus)
    {
        var method = core.GetType("VSScreen").Methods.Single(m => m.Name == "OnGameFound" && m.Parameters.Count == 0);
        var hook = core.ImportReference(versus.Methods.Single(m => m.Name == "Prepare"));
        if (method.Body.Instructions.Any(i => i.Operand is MethodReference call && call.FullName == hook.FullName)) return;
        var ready = method.Body.Instructions.Single(i => i.Operand is MethodReference call &&
            call.Name == "Ready" && call.DeclaringType.Name == "VSScreenAnimator");
        var il = method.Body.GetILProcessor();
        il.InsertBefore(ready, il.Create(OpCodes.Ldarg_0));
        il.InsertBefore(ready, il.Create(OpCodes.Call, hook));
    }

    private static void ApplyHoverBounds(ModuleDefinition core, TypeDefinition navigation)
    {
        var type = core.GetType("CardHoverController");
        var method = type.Methods.Single(m => m.Name == "LayoutNow" && m.Parameters.Count == 1);
        var hook = core.ImportReference(navigation.Methods.Single(m => m.Name == "KeepHoverOnScreen"));
        if (method.Body.Instructions.Any(i => i.Operand is MethodReference call && call.FullName == hook.FullName))
            return;

        var point = method.Body.Instructions.Single(i => i.OpCode == OpCodes.Call &&
            i.Operand is MethodReference ctor && ctor.Name == ".ctor" && ctor.DeclaringType.FullName == "MovementSystem.IdealPoint");
        var goal = method.Body.Variables.Single(v => v.VariableType.FullName == "MovementSystem.IdealPoint");
        var preview = type.Methods.Single(m => m.Name == "get_HoverCardCopy");
        var camera = type.Fields.Single(f => f.Name == "_camera");
        var il = method.Body.GetILProcessor();
        var next = point.Next;
        foreach (var step in new[]
        {
            il.Create(OpCodes.Ldloc, goal), il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Call, preview),
            il.Create(OpCodes.Ldarg_0), il.Create(OpCodes.Ldfld, camera),
            il.Create(OpCodes.Call, hook), il.Create(OpCodes.Stloc, goal)
        }) il.InsertBefore(next, step);
    }

    private static void ApplyTurnLabel(ModuleDefinition core, ModuleDefinition bridge)
    {
        var method = core.GetType("Wotc.Mtga.DuelScene.Interactions.PassButtonDataProvider")
            .Methods.Single(m => m.Name == "GetLocKey");
        var label = core.ImportReference(bridge.GetType("ForgeBridge.CommanderTurnLabel")
            .Methods.Single(m => m.Name == "Relabel"));
        if (method.Body.Instructions.Any(i => i.Operand is MethodReference call && call.FullName == label.FullName))
            return;
        var il = method.Body.GetILProcessor();
        foreach (var ret in method.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToList())
        {
            ret.OpCode = OpCodes.Call;
            ret.Operand = label;
            il.InsertAfter(ret, il.Create(OpCodes.Ret));
        }
    }

    private static void ApplyNavigation(ModuleDefinition core, TypeDefinition navigation, MethodDefinition update,
        FieldDefinition focusedSeat, Instruction zoomKey)
    {
        MethodReference Hook(string name) => core.ImportReference(navigation.Methods.Single(method => method.Name == name));
        var controller = update.DeclaringType;
        var mode = controller.Fields.Single(field => field.Name == "_focusMode");
        var single = Convert.ToInt32(mode.FieldType.Resolve().Fields.Single(field => field.Name == "Single").Constant);
        var focus = controller.Methods.Single(method => method.Name == "FocusPlayer_Internal" && method.Parameters.Count == 1);
        var visibility = controller.Methods.Single(method => method.Name == "UpdatePlayersAndBattlefield");
        var updateIl = update.Body.GetILProcessor();
        var first = update.Body.Instructions[0];
        var selected = new VariableDefinition(core.TypeSystem.UInt32);
        update.Body.Variables.Add(selected);
        update.Body.InitLocals = true;
        foreach (var step in new[]
        {
            updateIl.Create(OpCodes.Call, Hook("TakeSeat")),
            updateIl.Create(OpCodes.Stloc, selected),
            updateIl.Create(OpCodes.Ldloc, selected),
            updateIl.Create(OpCodes.Brfalse, first),
            updateIl.Create(OpCodes.Ldarg_0),
            updateIl.Create(OpCodes.Ldc_I4, single),
            updateIl.Create(OpCodes.Stfld, mode),
            updateIl.Create(OpCodes.Ldarg_0),
            updateIl.Create(OpCodes.Ldloc, selected),
            updateIl.Create(OpCodes.Stfld, focusedSeat),
            updateIl.Create(OpCodes.Ldarg_0),
            updateIl.Create(OpCodes.Ldloc, selected),
            updateIl.Create(OpCodes.Call, focus),
            updateIl.Create(OpCodes.Ldarg_0),
            updateIl.Create(OpCodes.Call, visibility),
            updateIl.Create(OpCodes.Ret)
        }) updateIl.InsertBefore(first, step);

        updateIl.InsertAfter(zoomKey, updateIl.Create(OpCodes.Call, Hook("AllowNativeNavigation")));
        var direction = controller.Methods.Single(method => method.Name == "TryGetNavigationDirection");
        var arrowKey = direction.Body.Instructions.Single(i => i.Operand is MethodReference m && m.Name == "KeyWasReleasedThisFrame");
        direction.Body.GetILProcessor().InsertAfter(arrowKey, Instruction.Create(OpCodes.Call, Hook("AllowNativeNavigation")));

        var followTurn = controller.Methods.Single(method => method.Name == "FocusPlayer" && method.Parameters.Count == 1);
        var followIl = followTurn.Body.GetILProcessor();
        var followEntry = followTurn.Body.Instructions[0];
        followIl.InsertBefore(followEntry, followIl.Create(OpCodes.Call, Hook("get_HasFocus")));
        followIl.InsertBefore(followEntry, followIl.Create(OpCodes.Brfalse, followEntry));
        followIl.InsertBefore(followEntry, followIl.Create(OpCodes.Ret));

        var focusIl = focus.Body.GetILProcessor();
        var position = focus.Body.Instructions.Single(i => i.OpCode == OpCodes.Stfld &&
            i.Operand is FieldReference field && field.Name == "Position" &&
            field.DeclaringType.FullName == "MovementSystem.IdealPoint");
        focusIl.InsertBefore(position, focusIl.Create(OpCodes.Ldarg_1));
        focusIl.InsertBefore(position, focusIl.Create(OpCodes.Call, Hook("FocusPosition")));

        var stack = core.GetType("InteractionSystem.GameInteractionSystem").Methods.Single(method =>
            method.Name == "OnStackClicked" && method.Parameters.Count == 2);
        var drag = stack.DeclaringType.Methods.Single(method =>
            method.Name == "CanBeginDrag" && method.Parameters.Count == 1);
        var dragIl = drag.Body.GetILProcessor();
        var dragEntry = drag.Body.Instructions[0];
        dragIl.InsertBefore(dragEntry, dragIl.Create(OpCodes.Call, Hook("AllowsGameplay")));
        dragIl.InsertBefore(dragEntry, dragIl.Create(OpCodes.Brtrue, dragEntry));
        dragIl.InsertBefore(dragEntry, dragIl.Create(OpCodes.Ldc_I4_0));
        dragIl.InsertBefore(dragEntry, dragIl.Create(OpCodes.Ret));
        var stackIl = stack.Body.GetILProcessor();
        var stackEntry = stack.Body.Instructions[0];
        stackIl.InsertBefore(stackEntry, stackIl.Create(OpCodes.Ldarg_1));
        stackIl.InsertBefore(stackEntry, stackIl.Create(OpCodes.Ldarg_2));
        stackIl.InsertBefore(stackEntry, stackIl.Create(OpCodes.Call, Hook("InspectStack")));
        stackIl.InsertBefore(stackEntry, stackIl.Create(OpCodes.Brfalse, stackEntry));
        stackIl.InsertBefore(stackEntry, stackIl.Create(OpCodes.Ret));
        Console.WriteLine("Patched native Commander focus, frame fitting and stack examination.");
    }

    private static void ApplyTable(ModuleDefinition core, TypeDefinition table, MethodDefinition update)
    {
        var overview = table.Methods.Single(method => method.Name == "OverviewPosition");
        if (update.Body.Instructions.Any(i => i.Operand is MethodReference method && method.FullName == overview.FullName))
            return;

        var position = update.Body.Instructions.Single(i => i.OpCode == OpCodes.Ldsfld &&
            i.Operand is FieldReference field && field.Name == "VIEW_ALL_POSITION" &&
            field.FieldType.FullName == "UnityEngine.Vector3");
        var offsets = core.GetType("Wotc.Mtga.DuelScene.QuadrantOffsetCalculator").Methods.Single(method =>
            method.Name == "GetRelativeOffset" && method.IsStatic && method.Parameters.Count == 1 &&
            method.Parameters[0].ParameterType.MetadataType == MetadataType.UInt32 &&
            method.ReturnType.FullName == "UnityEngine.Vector3" && method.HasBody);
        var exits = offsets.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToArray();
        if (exits.Length == 0) throw new InvalidOperationException("Native quadrant offset return path changed.");
        var start = core.GetType("GameManager").Methods.Single(method =>
            method.Name == "Start" && !method.IsStatic && method.Parameters.Count == 0 && method.HasBody);
        var mode = update.DeclaringType.Fields.Single(field => field.Name == "_focusMode" && field.FieldType.Resolve().IsEnum);
        var all = Convert.ToInt32(mode.FieldType.Resolve().Fields.Single(field => field.Name == "All" && field.HasConstant).Constant);

        var updateIl = update.Body.GetILProcessor();
        updateIl.InsertAfter(position, updateIl.Create(OpCodes.Call, core.ImportReference(overview)));
        var updateEntry = update.Body.Instructions[0];
        updateIl.InsertBefore(updateEntry, updateIl.Create(OpCodes.Ldarg_0));
        updateIl.InsertBefore(updateEntry, updateIl.Create(OpCodes.Ldfld, mode));
        updateIl.InsertBefore(updateEntry, updateIl.Create(OpCodes.Ldc_I4, all));
        updateIl.InsertBefore(updateEntry, updateIl.Create(OpCodes.Ceq));
        updateIl.InsertBefore(updateEntry, updateIl.Create(OpCodes.Call,
            core.ImportReference(table.Methods.Single(method => method.Name == "ObserveOverview"))));

        var offsetIl = offsets.Body.GetILProcessor();
        var adjust = core.ImportReference(table.Methods.Single(method => method.Name == "SeatOffset"));
        foreach (var end in exits)
        {
            // Branches to the original return must also load the seat argument.
            end.OpCode = OpCodes.Ldarg_0;
            var call = offsetIl.Create(OpCodes.Call, adjust);
            offsetIl.InsertAfter(end, call);
            offsetIl.InsertAfter(call, offsetIl.Create(OpCodes.Ret));
        }
        offsets.Body.MaxStackSize = Math.Max(2, offsets.Body.MaxStackSize);
        ApplyNearSeat(core, table);

        var startIl = start.Body.GetILProcessor();
        var first = start.Body.Instructions[0];
        startIl.InsertBefore(first, startIl.Create(OpCodes.Ldarg_0));
        startIl.InsertBefore(first, startIl.Create(OpCodes.Call,
            core.ImportReference(table.Methods.Single(method => method.Name == "Install"))));
        Console.WriteLine("Patched the native Commander table camera, seat offsets, and name anchors.");
    }

    private static void ApplyNearSeat(ModuleDefinition core, TypeDefinition table)
    {
        MethodReference Hook(string name) => core.ImportReference(table.Methods.Single(method => method.Name == name));
        var register = core.GetType("BattlefieldCardHolder").Methods.Single(method =>
            method.Name == "RegisterPlayer" && method.Parameters.Count == 1);
        register.Body.SimplifyMacros();
        var instructions = register.Body.Instructions;
        var localPlayer = instructions.Single(i => i.Operand is MethodReference method && method.Name == "get_IsLocalPlayer");
        var isLocal = localPlayer.Next.Operand as VariableDefinition;
        if (localPlayer.Next.OpCode != OpCodes.Stloc || isLocal == null)
            throw new InvalidOperationException("Native battlefield player registration changed.");
        var uses = instructions.Where(i => i.OpCode == OpCodes.Ldloc && i.Operand == isLocal).ToArray();
        var registerRegions = instructions.Single(i => i.Operand is MethodReference method &&
            method.Name == ".ctor" && method.DeclaringType.Name == "PlayerBattlefieldRegions");
        // Four template choices, the roster's real locality, then four region attack orientations.
        if (uses.Length != 9 || instructions.IndexOf(uses[8]) >= instructions.IndexOf(registerRegions))
            throw new InvalidOperationException("Native battlefield locality inputs changed.");
        var registerIl = register.Body.GetILProcessor();
        foreach (var use in uses.Where((_, index) => index != 4))
        {
            var player = registerIl.Create(OpCodes.Ldarg_1);
            registerIl.InsertAfter(use, player);
            registerIl.InsertAfter(player, registerIl.Create(OpCodes.Call, Hook("UsesNearBattlefield")));
        }
        register.Body.OptimizeMacros();

        var regions = core.GetType("Wotc.Mtga.DuelScene.Battlefield.PlayerBattlefieldRegions");
        var setOffset = regions.Methods.Single(method => method.Name == "SetLayoutOffset");
        var offsetIl = setOffset.Body.GetILProcessor();
        var entry = setOffset.Body.Instructions[0];
        foreach (var instruction in new[]
        {
            offsetIl.Create(OpCodes.Ldarg_1), offsetIl.Create(OpCodes.Ldarg_0),
            offsetIl.Create(OpCodes.Ldfld, regions.Fields.Single(field => field.Name == "PlayerId")),
            offsetIl.Create(OpCodes.Call, Hook("BattlefieldOffset")),
            offsetIl.Create(OpCodes.Starg, setOffset.Parameters[0])
        }) offsetIl.InsertBefore(entry, instruction);

        var avatar = core.GetType("Wotc.Mtga.DuelScene.AvatarLayout_Quadrant").Methods.Single(method =>
            method.Name == "GetOriginalPosition");
        var avatarIl = avatar.Body.GetILProcessor();
        foreach (var end in avatar.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToArray())
        {
            end.OpCode = OpCodes.Ldarg_1;
            var adjust = avatarIl.Create(OpCodes.Call, Hook("NearAvatarPosition"));
            avatarIl.InsertAfter(end, adjust);
            avatarIl.InsertAfter(adjust, avatarIl.Create(OpCodes.Ret));
        }

        var zone = core.GetType("Wotc.Mtga.DuelScene.ZoneLayoutMediator").Methods.Single(method =>
            method.Name == "PositionCardHolder");
        var setPosition = zone.Body.Instructions.Single(i => i.Operand is MethodReference method &&
            method.Name == "set_position" && method.DeclaringType.FullName == "UnityEngine.Transform");
        var zoneIl = zone.Body.GetILProcessor();
        zoneIl.InsertBefore(setPosition, zoneIl.Create(OpCodes.Ldarg_1));
        zoneIl.InsertBefore(setPosition, zoneIl.Create(OpCodes.Ldarg_2));
        zoneIl.InsertBefore(setPosition, zoneIl.Create(OpCodes.Call, Hook("NearZonePosition")));

        var zoneCounts = core.GetType("Wotc.Mtga.DuelScene.ZoneCounts.ZoneCountViewBuilder").Methods.Single(method =>
            method.Name == "GetPrefabPath" && method.Parameters.Count == 1 && method.Parameters[0].ParameterType.Name == "GREPlayerNum");
        var countIl = zoneCounts.Body.GetILProcessor();
        var countEntry = zoneCounts.Body.Instructions[0];
        countIl.InsertBefore(countEntry, countIl.Create(OpCodes.Ldarg_1));
        countIl.InsertBefore(countEntry, countIl.Create(OpCodes.Call, Hook("ZoneCountPresentation")));
        countIl.InsertBefore(countEntry, countIl.Create(OpCodes.Starg, zoneCounts.Parameters[0]));

        ApplyTransfers(core, table.Module.GetType("ForgeBridge.CommanderTransfers"));
        ApplyHandRendererRestore(core, table.Module.GetType("ForgeBridge.RendererSuppression"));
    }

    private static void ApplyTransfers(ModuleDefinition core, TypeDefinition transfers)
    {
        MethodReference Hook(string name) => core.ImportReference(transfers.Methods.Single(m => m.Name == name));
        var zoneEvent = core.GetType("ZoneTransferUXEvent");
        var resolve = zoneEvent.Methods.Single(m => m.Name == "SetToZoneOverride");
        var setter = resolve.Body.Instructions.Single(i => i.Operand is MethodReference method && method.Name == "set_ToZone");
        var resolveIl = resolve.Body.GetILProcessor();
        resolveIl.InsertBefore(setter, resolveIl.Create(OpCodes.Ldarg_0));
        resolveIl.InsertBefore(setter, resolveIl.Create(OpCodes.Call, Hook("PreserveDestination")));

        var transfer = zoneEvent.Methods.Single(m => m.Name == "MoveCard");
        var capture = transfer.Body.GetILProcessor();
        var entry = transfer.Body.Instructions[0];
        foreach (var instruction in new[]
        {
            capture.Create(OpCodes.Ldarg_0),
            capture.Create(OpCodes.Ldarg_0),
            capture.Create(OpCodes.Ldfld, zoneEvent.Fields.Single(f => f.Name == "_cardView")),
            capture.Create(OpCodes.Ldarg_0),
            capture.Create(OpCodes.Ldfld, zoneEvent.Fields.Single(f => f.Name == "_cardHolderProvider")),
            capture.Create(OpCodes.Call, Hook("Capture"))
        }) capture.InsertBefore(entry, instruction);

        var move = core.GetType("CardHolderBase").Methods.Single(method =>
            method.Name == "MoveSpline" && method.Parameters.Count == 4);
        var moveIl = move.Body.GetILProcessor();
        var goal = move.Body.Instructions.Single(i => i.Operand is MethodReference method && method.Name == "AddPermanentGoal");
        // The native spline is on the stack immediately before the final events argument.
        var events = goal.Previous;
        var movement = move.DeclaringType.Fields.Single(field => field.Name == "_splineMovementSystem");
        foreach (var instruction in new[]
        {
            moveIl.Create(OpCodes.Ldarg_0),
            moveIl.Create(OpCodes.Ldarg_1),
            moveIl.Create(OpCodes.Ldarg_2),
            moveIl.Create(OpCodes.Ldarg_S, move.Parameters[3]),
            moveIl.Create(OpCodes.Ldarg_0),
            moveIl.Create(OpCodes.Ldfld, movement),
            moveIl.Create(OpCodes.Call, Hook("Fit"))
        }) moveIl.InsertBefore(events, instruction);
        move.Body.MaxStackSize = Math.Max(10, move.Body.MaxStackSize);
    }

    private static void ApplyHandRendererRestore(ModuleDefinition core, TypeDefinition suppression)
    {
        var updateParts = core.GetType("BASE_CDC").Methods.Single(m => m.Name == "UpdateParts" &&
            m.Parameters.Count == 2 && m.Parameters[0].ParameterType.Name == "ICardDataAdapter");
        var restore = core.ImportReference(suppression.Methods.Single(m => m.Name == "RestoreLocalHand"));
        var il = updateParts.Body.GetILProcessor();
        foreach (var exit in updateParts.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToArray())
        {
            // Reuse the original instruction so existing branches to the return also run the hook.
            exit.OpCode = OpCodes.Ldarg_0;
            var model = il.Create(OpCodes.Ldarg_1);
            var call = il.Create(OpCodes.Call, restore);
            il.InsertAfter(exit, model);
            il.InsertAfter(model, call);
            il.InsertAfter(call, il.Create(OpCodes.Ret));
        }
        updateParts.Body.MaxStackSize = Math.Max(updateParts.Body.MaxStackSize, 2);
    }
}
