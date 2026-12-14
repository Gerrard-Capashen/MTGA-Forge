using System;
using System.IO;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

// Usage: Patcher <ManagedDir>
// Always patches from <name>.dll.orig -> <name>.dll so it is idempotent.
// Patches applied to Core.dll:
//   1. Bootstrap.Awake: replace call Coroutine_GameStartup() with ForgeBridge.LocalStartup.Run(Bootstrap)
//   2. WrapperDeckUtilities.TryImportDeck: rewrite the import text first (ForgeBridge.DeckImport)
//   3. DeckFormatUtil.GetBestFormat: imported decks get the narrowest Forge-defined format (ForgeBridge.DeckFormats)
//   4. InitConfig.GetBootstrapConfig: no BI tracker, Backtrace, Steam, Unity Services
//   5. ManifestMetadataProvider(): no manifest pointer request to Wizards' CDN
//   6. AssetLoader: art of generated cards (art id 9,000,000+) from ForgeBridge.CardArt
//   6c. SettingsMenu.Open: ForgeBridge.SettingsTweaks.Apply (options menu without log out / privacy entries)
//   6d. ProfileDetailsPanel: no set collection entry (ForgeBridge.ProfileTweaks; UpdateSetCollectionBadge and SetCollectionClicked emptied)
//   6f. ZoneTransferGroup.Update: faster stagger for big draws (ForgeBridge.DrawTweaks)
//   6l. UXEventQueue.Update + SplineMovementSystem.UpdateMovement: animation queue fast-forwards with a backlog of stack events (ForgeBridge.QueueTweaks)
//   6g. TooltipSystem.Tooltip.SetAndSizeTextRect: tooltips are not shown in capitals (ForgeBridge.TooltipTweaks)
//   6k. VSScreen.SetPlayerNames: the versus screen's opponent avatar tinted the same way (ForgeBridge.AvatarTint.ApplyVs)
//   6i. DuelScene_AvatarView.Init: Enraged Sparky / Sparky Unleashed portraits tinted (ForgeBridge.AvatarTint)
//   6e3. DeckViewUtilities.SortDeckViewInfo: decks saved in the played format first (ForgeBridge.DeckOrder)
//   6e4. FindMatchBladeView.UpdateViewFromSelection: the Momir Basic queue picks the Momir deck itself (ForgeBridge.MomirDeck)
//   6h. PromptTextProvider.GetPromptText(Prompt): prompts with Forge's own wording (ForgeBridge.PromptText)
//   6e. NavBarController.UpdateButtons: no Packs / Store / Mastery tabs or currency counters (ForgeBridge.NavTweaks)
// and to AK.Wwise.Unity.API.dll:
//   7. AkUnitySoundEngine.InitCommunication: no Wwise profiler socket
if (args.Length > 1 && (args[0] == "identity" || args[0] == "unityconnect" || args[0] == "bootlogo" || args[0] == "loadingbg" || args[0] == "check-bridge" || args[0] == "audit-bridge" || args[0] == "textures")) return Tools.Run(args);
var managed = args[0];
var resolver = new DefaultAssemblyResolver();
resolver.AddSearchDirectory(managed);

var bridge = ModuleDefinition.ReadModule(Path.Combine(managed, "ForgeBridge.dll"));
var bridgeRun = bridge.GetType("ForgeBridge.LocalStartup").Methods.Single(m => m.Name == "Run");

var corePath = Path.Combine(managed, "Core.dll");
var coreOrig = corePath + ".orig";
if (!File.Exists(coreOrig)) File.Copy(corePath, coreOrig);

var core = ModuleDefinition.ReadModule(coreOrig, new ReaderParameters { AssemblyResolver = resolver });

var bootstrap = core.GetType("Bootstrap");
var awake = bootstrap.Methods.Single(m => m.Name == "Awake");
var il = awake.Body.GetILProcessor();
var target = awake.Body.Instructions.Single(i =>
    i.OpCode == OpCodes.Call && i.Operand is MethodReference mr && mr.Name == "Coroutine_GameStartup");
target.Operand = core.ImportReference(bridgeRun);
Console.WriteLine("patched Bootstrap.Awake -> " + bridgeRun.FullName);
var commanderExit = core.ImportReference(bridgeRun.DeclaringType.Methods.Single(m => m.Name == "ExitMatch"));
var exitScene = core.GetType("MatchSceneManager").Methods.Single(m => m.Name == "OnExitMatchScene" &&
    m.ReturnType.FullName == "System.Collections.IEnumerator");
var exitIl = exitScene.Body.GetILProcessor();
var exitReturn = exitScene.Body.Instructions.Single(i => i.OpCode == OpCodes.Ret);
exitReturn.OpCode = OpCodes.Call;
exitReturn.Operand = commanderExit;
exitIl.InsertAfter(exitReturn, exitIl.Create(OpCodes.Ret));
var reconnect = core.GetType("ConnectionManager").Methods.Single(m => m.Name == "Reconnect" &&
    m.Parameters.Count == 2 && m.Parameters[0].ParameterType.FullName == "Core.Shared.Code.Connection.ConnectionType");
var commanderReconnect = bridge.GetType("ForgeBridge.CommanderMenu").Methods.Single(m => m.Name == "OwnsReconnect");
var reconnectIl = reconnect.Body.GetILProcessor();
var nativeReconnect = reconnect.Body.Instructions[0];
reconnectIl.InsertBefore(nativeReconnect, reconnectIl.Create(OpCodes.Ldarg_1));
reconnectIl.InsertBefore(nativeReconnect, reconnectIl.Create(OpCodes.Call, core.ImportReference(commanderReconnect)));
reconnectIl.InsertBefore(nativeReconnect, reconnectIl.Create(OpCodes.Brfalse, nativeReconnect));
reconnectIl.InsertBefore(nativeReconnect, reconnectIl.Create(OpCodes.Ret));
CommanderOverviewPatch.Apply(core, bridge);

//   2. WrapperDeckUtilities.TryImportDeck(importString, cardDatabase, ...): first
//      importString = ForgeBridge.DeckImport.Rewrite(importString, cardDatabase)   (loose name matching, skip unknown cards)
var rewrite = bridge.GetType("ForgeBridge.DeckImport").Methods.Single(m => m.Name == "Rewrite");
var tryImport = core.GetType("WrapperDeckUtilities").Methods.Single(m => m.Name == "TryImportDeck");
var ip = tryImport.Body.GetILProcessor();
var first = tryImport.Body.Instructions[0];
ip.InsertBefore(first, ip.Create(OpCodes.Ldarg_0));
ip.InsertBefore(first, ip.Create(OpCodes.Ldarg_1));
ip.InsertBefore(first, ip.Create(OpCodes.Call, core.ImportReference(rewrite)));
ip.InsertBefore(first, ip.Create(OpCodes.Starg, tryImport.Parameters[0]));
Console.WriteLine("patched WrapperDeckUtilities.TryImportDeck -> " + rewrite.FullName);

//   3. DeckFormatUtil.GetBestFormat(deck, formatManager, cardDb): every "return x" becomes
//      "return ForgeBridge.DeckFormats.Best(x, deck, formatManager, cardDb)". The ret itself turns into the first added
//      instruction, so branches that target it still run the call.
var best = bridge.GetType("ForgeBridge.DeckFormats").Methods.Single(m => m.Name == "Best");
var getBest = core.GetType("Wizards.MDN.DeckManager.DeckFormatUtil").Methods.Single(m => m.Name == "GetBestFormat");
var bp = getBest.Body.GetILProcessor();
foreach (var ret in getBest.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToList())
{
    ret.OpCode = OpCodes.Ldarg_0;
    ret.Operand = null;
    var tail = new[] { bp.Create(OpCodes.Ldarg_1), bp.Create(OpCodes.Ldarg_2), bp.Create(OpCodes.Call, core.ImportReference(best)), bp.Create(OpCodes.Ret) };
    var after = ret;
    foreach (var ins in tail) { bp.InsertAfter(after, ins); after = ins; }
}
Console.WriteLine("patched DeckFormatUtil.GetBestFormat -> " + best.FullName);

//   4. InitConfig.GetBootstrapConfig: no BI event tracker, Backtrace, Steam or Unity Services (file system utils and the
//      rider prompt replacer stay). Bootstrap.Awake builds the application from it before our hook runs.
var initConfig = core.GetType("Wotc.Mtga.Client.InitConfig");
var getBootstrapConfig = initConfig.Methods.Single(m => m.Name == "GetBootstrapConfig");
var initCtor = initConfig.Methods.Single(m => m.IsConstructor && !m.IsStatic && m.Parameters.Count == 6);
var gb = getBootstrapConfig.Body;
gb.Instructions.Clear();
gb.Variables.Clear();
gb.ExceptionHandlers.Clear();
var gp = gb.GetILProcessor();
foreach (var on in new[] { true, true, false, false, false, false }) gp.Append(gp.Create(on ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0));
gp.Append(gp.Create(OpCodes.Newobj, initCtor));
gp.Append(gp.Create(OpCodes.Ret));
Console.WriteLine("patched InitConfig.GetBootstrapConfig -> BI tracker, Backtrace, Steam, Unity Services off");

//   5. ManifestMetadataProvider(): drop the PointerFileMetadataCollector (GET of a manifest pointer from Wizards' CDN);
//      the conf-file and doorbell collectors (local manifests) stay.
var mmpCtor = core.GetType("Core.Code.AssetBundles.Manifest.ManifestMetadataProvider").Methods.Single(m => m.IsConstructor && !m.IsStatic);
var pointerNew = mmpCtor.Body.Instructions.Single(i =>
    i.OpCode == OpCodes.Newobj && i.Operand is MethodReference ctor && ctor.DeclaringType.Name == "PointerFileMetadataCollector");
var pointerLoad = pointerNew.Previous;   // ldfld _collectors (after ldarg.0)
var pointerAdd = pointerNew.Next;        // callvirt List.Add
if (pointerLoad.OpCode != OpCodes.Ldfld || pointerLoad.Previous.OpCode != OpCodes.Ldarg_0 || pointerAdd.OpCode != OpCodes.Callvirt)
    throw new InvalidOperationException("ManifestMetadataProvider ctor changed shape");
foreach (var ins in new[] { pointerLoad.Previous, pointerLoad, pointerNew, pointerAdd }) { ins.OpCode = OpCodes.Nop; ins.Operand = null; }
Console.WriteLine("patched ManifestMetadataProvider() -> no manifest pointer request");

//   6. AssetLoader: art paths of generated cards (art id 9,000,000+) come from ForgeBridge.CardArt, not bundles:
//      HaveAsset/AddReferenceCount -> true, ReleaseAsset -> nothing, AcquireAsset<T> -> CardArt.Acquire(path) as T.
var cardArt = bridge.GetType("ForgeBridge.CardArt");
var owns = core.ImportReference(cardArt.Methods.Single(m => m.Name == "Owns"));
var acquire = core.ImportReference(cardArt.Methods.Single(m => m.Name == "Acquire"));
var assetLoader = core.GetType("AssetLoader");
MethodDefinition Static(string name) => assetLoader.Methods.Single(m => m.Name == name && m.IsStatic && m.Parameters.Count == 1 && m.Parameters[0].ParameterType.FullName == "System.String");
foreach (var (name, result) in new[] { ("HaveAsset", (bool?)true), ("AddReferenceCount", true), ("ReleaseAsset", null) })
{
    var m = Static(name);
    var mp = m.Body.GetILProcessor();
    var orig = m.Body.Instructions[0];
    mp.InsertBefore(orig, mp.Create(OpCodes.Ldarg_0));
    mp.InsertBefore(orig, mp.Create(OpCodes.Call, owns));
    mp.InsertBefore(orig, mp.Create(OpCodes.Brfalse, orig));
    if (result.HasValue) mp.InsertBefore(orig, mp.Create(result.Value ? OpCodes.Ldc_I4_1 : OpCodes.Ldc_I4_0));
    mp.InsertBefore(orig, mp.Create(OpCodes.Ret));
    Console.WriteLine("patched AssetLoader." + name + " -> ForgeBridge.CardArt.Owns");
}
{
    var m = Static("AcquireAsset");
    var t = m.GenericParameters.Single();
    var mp = m.Body.GetILProcessor();
    var orig = m.Body.Instructions[0];
    var pop = mp.Create(OpCodes.Pop);
    mp.InsertBefore(orig, mp.Create(OpCodes.Ldarg_0));
    mp.InsertBefore(orig, mp.Create(OpCodes.Call, acquire));
    mp.InsertBefore(orig, mp.Create(OpCodes.Isinst, t));
    mp.InsertBefore(orig, mp.Create(OpCodes.Unbox_Any, t));
    mp.InsertBefore(orig, mp.Create(OpCodes.Dup));
    mp.InsertBefore(orig, mp.Create(OpCodes.Brfalse, pop));
    mp.InsertBefore(orig, mp.Create(OpCodes.Ret));
    mp.InsertBefore(orig, pop);
    Console.WriteLine("patched AssetLoader.AcquireAsset<T> -> ForgeBridge.CardArt.Acquire");
}

//   6b. ClientEventDefinitionList.GetBillboardImagePath/GetBladeImagePath/GetBackgroundImagePath(assetLookupSystem, EventContext):
//      events without art in the client (quick drafts) get "forge-event-art/<SET>.jpg" (CardArt.EventArtPath), served by the art server.
var eventArtPath = core.ImportReference(cardArt.Methods.Single(m => m.Name == "EventArtPath"));
var eventBackgroundPath = core.ImportReference(cardArt.Methods.Single(m => m.Name == "EventBackgroundPath"));
var eventDefs = core.GetType("ClientEventDefinitionList");
foreach (var name in new[] { "GetBillboardImagePath", "GetBladeImagePath", "GetBackgroundImagePath" })
{
    var m = eventDefs.Methods.Single(x => x.Name == name && x.IsStatic && x.Parameters.Count == 2 && x.Parameters[1].ParameterType.FullName == "Wizards.MDN.EventContext");
    var mp = m.Body.GetILProcessor();
    foreach (var ret in m.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToList())
    {
        // reuse the ret instruction itself so branches that target it run the hook too
        ret.OpCode = OpCodes.Ldarg_1;
        var call = mp.Create(OpCodes.Call, name == "GetBackgroundImagePath" ? eventBackgroundPath : eventArtPath);
        mp.InsertAfter(ret, call);
        mp.InsertAfter(call, mp.Create(OpCodes.Ret));
    }
    Console.WriteLine("patched ClientEventDefinitionList." + name + "(EventContext) -> ForgeBridge.CardArt.EventArtPath");
}

//   6c. SettingsMenu.Open: before every return, ForgeBridge.SettingsTweaks.Apply(this) (no log out, no privacy entries, trimmed Account)
var tweaks = core.ImportReference(bridge.GetType("ForgeBridge.SettingsTweaks").Methods.Single(m => m.Name == "Apply"));
var settingsOpen = core.GetType("SettingsMenu").Methods.Single(m => m.Name == "Open");
var sp = settingsOpen.Body.GetILProcessor();
foreach (var ret in settingsOpen.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToList())
{
    // reuse the ret instruction itself so branches that target it run the hook too
    ret.OpCode = OpCodes.Ldarg_0;
    var call = sp.Create(OpCodes.Call, tweaks);
    sp.InsertAfter(ret, call);
    sp.InsertAfter(call, sp.Create(OpCodes.Ret));
}
Console.WriteLine("patched SettingsMenu.Open -> " + tweaks.FullName);

//   6d. ProfileDetailsPanel.Display: before every return, ForgeBridge.ProfileTweaks.Apply(this) hides the set collection entry;
//      SetCollectionClicked becomes a no-op so the glitchy collection screen cannot be opened from the profile
var profileTweaks = core.ImportReference(bridge.GetType("ForgeBridge.ProfileTweaks").Methods.Single(m => m.Name == "Apply"));
var profilePanel = core.GetType("ProfileUI.ProfileDetailsPanel");
var pdDisplay = profilePanel.Methods.Single(m => m.Name == "Display");
var pdp = pdDisplay.Body.GetILProcessor();
foreach (var ret in pdDisplay.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToList())
{
    ret.OpCode = OpCodes.Ldarg_0;
    var call = pdp.Create(OpCodes.Call, profileTweaks);
    pdp.InsertAfter(ret, call);
    pdp.InsertAfter(call, pdp.Create(OpCodes.Ret));
}
var setCollectionClicked = profilePanel.Methods.Single(m => m.Name == "SetCollectionClicked");
setCollectionClicked.Body.Instructions.Clear();
setCollectionClicked.Body.Variables.Clear();
setCollectionClicked.Body.ExceptionHandlers.Clear();
setCollectionClicked.Body.GetILProcessor().Append(Instruction.Create(OpCodes.Ret));
// UpdateSetCollectionBadge feeds the hidden entry and throws when the newest set the client knows has no expansion symbol
// (seen on a newer MTGA build: GetSetIcon NRE inside Display, the profile page never finished opening): it becomes a no-op too
var updateBadge = profilePanel.Methods.Single(m => m.Name == "UpdateSetCollectionBadge");
updateBadge.Body.Instructions.Clear();
updateBadge.Body.Variables.Clear();
updateBadge.Body.ExceptionHandlers.Clear();
updateBadge.Body.GetILProcessor().Append(Instruction.Create(OpCodes.Ret));
Console.WriteLine("patched ProfileUI.ProfileDetailsPanel -> " + profileTweaks.FullName);

//   6e. NavBarController.UpdateButtons (async stub): before its return, ForgeBridge.NavTweaks.Apply(this) hides the Packs,
//      Store and Mastery tabs and the currency counters. The task stays on the stack across the call.
var navTweaks = core.ImportReference(bridge.GetType("ForgeBridge.NavTweaks").Methods.Single(m => m.Name == "Apply"));
var updateButtons = core.GetType("NavBarController").Methods.Single(m => m.Name == "UpdateButtons");
var nbp = updateButtons.Body.GetILProcessor();
foreach (var ret in updateButtons.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToList())
{
    ret.OpCode = OpCodes.Ldarg_0;
    var call = nbp.Create(OpCodes.Call, navTweaks);
    nbp.InsertAfter(ret, call);
    nbp.InsertAfter(call, nbp.Create(OpCodes.Ret));
}
Console.WriteLine("patched NavBarController.UpdateButtons -> " + navTweaks.FullName);

//   6e2. DeckManagerController.CreateDeckBuckets: before its return, ForgeBridge.DeckTweaks.Apply(this) adds the Deck Manager's
//      format buckets for Forge's formats (Pioneer, Modern, Legacy, Vintage, Pauper, Premodern, Commander), whose decks sat under "Other decks".
var deckTweaks = core.ImportReference(bridge.GetType("ForgeBridge.DeckTweaks").Methods.Single(m => m.Name == "Apply"));
var createBuckets = core.GetType("DeckManagerController").Methods.Single(m => m.Name == "CreateDeckBuckets");
var dbp = createBuckets.Body.GetILProcessor();
foreach (var ret in createBuckets.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToList())
{
    ret.OpCode = OpCodes.Ldarg_0;
    var call = dbp.Create(OpCodes.Call, deckTweaks);
    dbp.InsertAfter(ret, call);
    dbp.InsertAfter(call, dbp.Create(OpCodes.Ret));
}
Console.WriteLine("patched DeckManagerController.CreateDeckBuckets -> " + deckTweaks.FullName);

//   6e3. DeckViewUtilities.SortDeckViewInfo: every return goes through ForgeBridge.DeckOrder.Reorder(result, formatForSort), so decks
//      saved in the format being played come before decks of other formats that happen to be legal in it.
var deckOrder = core.ImportReference(bridge.GetType("ForgeBridge.DeckOrder").Methods.Single(m => m.Name == "Reorder"));
var sortDecks = core.GetType("Wizards.Mtga.Decks.DeckViewUtilities").Methods.Single(m => m.Name == "SortDeckViewInfo");
if (sortDecks.Parameters.Count != 3 || sortDecks.Parameters[1].Name != "formatForSort")
    throw new InvalidOperationException("DeckViewUtilities.SortDeckViewInfo changed: update DeckOrder");
var sdp = sortDecks.Body.GetILProcessor();
foreach (var ret in sortDecks.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToList())
{
    ret.OpCode = OpCodes.Ldarg_1;          // jumps to the ret now reach the hook too
    var call = sdp.Create(OpCodes.Call, deckOrder);
    sdp.InsertAfter(ret, call);
    sdp.InsertAfter(call, sdp.Create(OpCodes.Ret));
}
Console.WriteLine("patched DeckViewUtilities.SortDeckViewInfo -> " + deckOrder.FullName);

//   6e4. FindMatchBladeView.UpdateViewFromSelection: before its return, ForgeBridge.MomirDeck.Apply(this) selects the Momir deck
//      when the Momir Basic queue is selected (the blade enables Play only with a deck; Momir needs no choice).
var momirDeck = core.ImportReference(bridge.GetType("ForgeBridge.MomirDeck").Methods.Single(m => m.Name == "Apply"));
var fmView = core.GetType("Wizards.Mtga.PlayBlade.FindMatchBladeView");
if (!fmView.Fields.Any(f => f.Name == "_selectionInfo") || !fmView.Fields.Any(f => f.Name == "_data") || !fmView.Methods.Any(m => m.Name == "SendUpdatedSelection"))
    throw new InvalidOperationException("FindMatchBladeView changed: update MomirDeck");
var fmUpdate = fmView.Methods.Single(m => m.Name == "UpdateViewFromSelection");
var fmp = fmUpdate.Body.GetILProcessor();
foreach (var ret in fmUpdate.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToList())
{
    ret.OpCode = OpCodes.Ldarg_0;          // jumps to the ret now reach the hook too
    var call = fmp.Create(OpCodes.Call, momirDeck);
    fmp.InsertAfter(ret, call);
    fmp.InsertAfter(call, fmp.Create(OpCodes.Ret));
}
Console.WriteLine("patched FindMatchBladeView.UpdateViewFromSelection -> " + momirDeck.FullName);
var commanderMenu = bridge.GetType("ForgeBridge.CommanderMenu");
var commanderPlayButton = core.ImportReference(commanderMenu.Methods.Single(m => m.Name == "ConfigurePlayButton"));
foreach (var ret in fmUpdate.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToList())
{
    ret.OpCode = OpCodes.Ldarg_0;
    var call = fmp.Create(OpCodes.Call, commanderPlayButton);
    fmp.InsertAfter(ret, call);
    fmp.InsertAfter(call, fmp.Create(OpCodes.Ret));
}
var fmClick = fmView.Methods.Single(m => m.Name == "OnPlayButtonClicked");
var fmc = fmClick.Body.GetILProcessor();
var originalPlay = fmClick.Body.Instructions[0];
fmc.InsertBefore(originalPlay, fmc.Create(OpCodes.Ldarg_0));
fmc.InsertBefore(originalPlay, fmc.Create(OpCodes.Call, core.ImportReference(commanderMenu.Methods.Single(m => m.Name == "OpenFromPlay"))));
fmc.InsertBefore(originalPlay, fmc.Create(OpCodes.Brfalse, originalPlay));
fmc.InsertBefore(originalPlay, fmc.Create(OpCodes.Ret));

//   6f. ZoneTransferGroup.Update: at the start, ForgeBridge.DrawTweaks.Apply(this) shortens the stagger cap of big draw groups
//      (a mulligan's 7 new cards are dealt in 0.5 s instead of 1.5 s). Throws if the fields it sets moved.
var drawTweaks = core.ImportReference(bridge.GetType("ForgeBridge.DrawTweaks").Methods.Single(m => m.Name == "Apply"));
var ztGroup = core.GetType("Wotc.Mtga.DuelScene.UXEvents.ZoneTransferGroup");
if (!ztGroup.Fields.Any(f => f.Name == "MAX_STAGGER_TIME") || !ztGroup.Fields.Any(f => f.Name == "_zoneTransfers"))
    throw new InvalidOperationException("ZoneTransferGroup no longer has MAX_STAGGER_TIME / _zoneTransfers: update DrawTweaks");
var ztUpdate = ztGroup.Methods.Single(m => m.Name == "Update" && m.Parameters.Count == 1);
var ztp = ztUpdate.Body.GetILProcessor();
var ztFirst = ztUpdate.Body.Instructions[0];
ztp.InsertBefore(ztFirst, ztp.Create(OpCodes.Ldarg_0));
ztp.InsertBefore(ztFirst, ztp.Create(OpCodes.Call, drawTweaks));
Console.WriteLine("patched ZoneTransferGroup.Update -> " + drawTweaks.FullName);

//   6l. UXEventQueue.Update / SplineMovementSystem.UpdateMovement: ForgeBridge.QueueTweaks fast-forwards the animation queue while stack events pile up
//      (15 Vorinclex triggers): Tick scales Update's dt, Move sets the spline system's speed modifier. Throws if the methods moved.
var queueTick = core.ImportReference(bridge.GetType("ForgeBridge.QueueTweaks").Methods.Single(m => m.Name == "Tick"));
var queueMove = core.ImportReference(bridge.GetType("ForgeBridge.QueueTweaks").Methods.Single(m => m.Name == "Move"));
var uxQueue = core.GetType("Wotc.Mtga.DuelScene.UXEvents.UXEventQueue");
var uxUpdate = uxQueue.Methods.Single(m => m.Name == "Update" && m.Parameters.Count == 1);
var uxp = uxUpdate.Body.GetILProcessor();
var uxFirst = uxUpdate.Body.Instructions[0];
uxp.InsertBefore(uxFirst, uxp.Create(OpCodes.Ldarg_0));
uxp.InsertBefore(uxFirst, uxp.Create(OpCodes.Ldarg_1));
uxp.InsertBefore(uxFirst, uxp.Create(OpCodes.Call, queueTick));
uxp.InsertBefore(uxFirst, uxp.Create(OpCodes.Starg_S, uxUpdate.Parameters[0]));
var splineSys = core.GetType("MovementSystem.SplineMovementSystem");
var splineUpdate = splineSys.Methods.Single(m => m.Name == "UpdateMovement" && m.Parameters.Count == 0);
var spp = splineUpdate.Body.GetILProcessor();
var spFirst = splineUpdate.Body.Instructions[0];
spp.InsertBefore(spFirst, spp.Create(OpCodes.Ldarg_0));
spp.InsertBefore(spFirst, spp.Create(OpCodes.Call, queueMove));
Console.WriteLine("patched UXEventQueue.Update + SplineMovementSystem.UpdateMovement -> " + queueTick.FullName);

//   6i. DuelScene_AvatarView.Init(player, ...): at the start, ForgeBridge.AvatarTint.Apply(this, player): the opponent's portrait is tinted red /
//      bright yellow for Enraged Sparky / Sparky Unleashed (Archenemy: Sparky). Throws if Init or the _portrait field moved.
var avatarTint = core.ImportReference(bridge.GetType("ForgeBridge.AvatarTint").Methods.Single(m => m.Name == "Apply"));
var avatarView = core.GetType("DuelScene_AvatarView");
if (!avatarView.Fields.Any(f => f.Name == "_portrait")) throw new InvalidOperationException("DuelScene_AvatarView no longer has _portrait: update AvatarTint");
var avatarInit = avatarView.Methods.Single(m => m.Name == "Init" && m.Parameters.Count > 0 && m.Parameters[0].ParameterType.Name == "MtgPlayer");
var avp = avatarInit.Body.GetILProcessor();
var avFirst = avatarInit.Body.Instructions[0];
avp.InsertBefore(avFirst, avp.Create(OpCodes.Ldarg_0));
avp.InsertBefore(avFirst, avp.Create(OpCodes.Ldarg_1));
avp.InsertBefore(avFirst, avp.Create(OpCodes.Call, avatarTint));
Console.WriteLine("patched DuelScene_AvatarView.Init -> " + avatarTint.FullName);

//   6k. VSScreen.SetPlayerNames(): at the start, ForgeBridge.AvatarTint.ApplyVs(this): the versus screen's opponent avatar gets the Sparky stage tint too.
var vsTint = core.ImportReference(bridge.GetType("ForgeBridge.AvatarTint").Methods.Single(m => m.Name == "ApplyVs"));
var vsSetNames = core.GetType("VSScreen").Methods.Single(m => m.Name == "SetPlayerNames" && m.Parameters.Count == 0);
var vsp = vsSetNames.Body.GetILProcessor();
var vsFirst = vsSetNames.Body.Instructions[0];
vsp.InsertBefore(vsFirst, vsp.Create(OpCodes.Ldarg_0));
vsp.InsertBefore(vsFirst, vsp.Create(OpCodes.Call, vsTint));
Console.WriteLine("patched VSScreen.SetPlayerNames -> " + vsTint.FullName);

//   6g. TooltipSystem.Tooltip.SetAndSizeTextRect: at the start, ForgeBridge.TooltipTweaks.Apply(this) takes the all-caps style off the text
//      (the prompt tooltip of a greyed-out Submit button shouted its warning).
var tooltipTweaks = core.ImportReference(bridge.GetType("ForgeBridge.TooltipTweaks").Methods.Single(m => m.Name == "Apply"));
var ttSetText = core.GetType("TooltipSystem").NestedTypes.Single(t => t.Name == "Tooltip").Methods.Single(m => m.Name == "SetAndSizeTextRect");
var ttp = ttSetText.Body.GetILProcessor();
var ttFirst = ttSetText.Body.Instructions[0];
ttp.InsertBefore(ttFirst, ttp.Create(OpCodes.Ldarg_0));
ttp.InsertBefore(ttFirst, ttp.Create(OpCodes.Call, tooltipTweaks));
Console.WriteLine("patched TooltipSystem.Tooltip.SetAndSizeTextRect -> " + tooltipTweaks.FullName);

//   6h. PromptTextProvider.GetPromptText(Prompt): at the start, ForgeBridge.PromptText.Custom(prompt); a non-null result is returned
//      (prompts with Forge's own wording: "Choose a card from this <set> booster pack" under the card browser).
var promptCustom = core.ImportReference(bridge.GetType("ForgeBridge.PromptText").Methods.Single(m => m.Name == "Custom"));
var getPromptText = core.GetType("Wotc.Mtga.DuelScene.PromptTextProvider").Methods.Single(m => m.Name == "GetPromptText" && m.Parameters.Count == 1
    && m.Parameters[0].ParameterType.FullName == "Wotc.Mtgo.Gre.External.Messaging.Prompt");
var gpp = getPromptText.Body.GetILProcessor();
var gpFirst = getPromptText.Body.Instructions[0];
var gpPop = gpp.Create(OpCodes.Pop);
gpp.InsertBefore(gpFirst, gpp.Create(OpCodes.Ldarg_1));
gpp.InsertBefore(gpFirst, gpp.Create(OpCodes.Call, promptCustom));
gpp.InsertBefore(gpFirst, gpp.Create(OpCodes.Dup));
gpp.InsertBefore(gpFirst, gpp.Create(OpCodes.Brfalse, gpPop));
gpp.InsertBefore(gpFirst, gpp.Create(OpCodes.Ret));
gpp.InsertBefore(gpFirst, gpPop);
Console.WriteLine("patched PromptTextProvider.GetPromptText(Prompt) -> " + promptCustom.FullName);

//   6i. OptionalActionMessageWorkflow.SetButtons: before the OnUpdateButtons call, ForgeBridge.ButtonLabels.Relabel(this) renames the
//      Take Action / Decline buttons of "Tap or untap target ...?" to Tap / Untap.
var relabel = core.ImportReference(bridge.GetType("ForgeBridge.ButtonLabels").Methods.Single(m => m.Name == "Relabel"));
var oaSetButtons = core.GetType("Wotc.Mtga.DuelScene.Interactions.OptionalAction.OptionalActionMessageWorkflow").Methods.Single(m => m.Name == "SetButtons");
var oaUpdate = oaSetButtons.Body.Instructions.Single(i => i.OpCode == OpCodes.Call || i.OpCode == OpCodes.Callvirt
    ? ((MethodReference)i.Operand).Name == "OnUpdateButtons" : false);
var oap = oaSetButtons.Body.GetILProcessor();
// this.OnUpdateButtons(this.Buttons) = ldarg.0, ldarg.0, call get_Buttons, call OnUpdateButtons; a branch targets the first ldarg.0,
// so the hook goes right after it (the extra "this" is consumed by the hook, the stack is as before)
var oaStart = oaUpdate.Previous?.Previous?.Previous;
if (oaStart == null || oaStart.OpCode != OpCodes.Ldarg_0 || oaStart.Next.OpCode != OpCodes.Ldarg_0)
    throw new InvalidOperationException("OptionalActionMessageWorkflow.SetButtons changed: update ButtonLabels");
var oaCall = oap.Create(OpCodes.Call, relabel);
oap.InsertAfter(oaStart, oaCall);
oap.InsertAfter(oaStart, oap.Create(OpCodes.Ldarg_0));
Console.WriteLine("patched OptionalActionMessageWorkflow.SetButtons -> " + relabel.FullName);

//   6j. SqlArtCropProvider.GetCrop(artPath, format): at the start, ForgeBridge.CardArt.Crop(this, artPath, format); a non-null result is returned
//      (art we serve keeps its proportions in frames of another shape, e.g. a scheme emblem on hover).
var cropHook = core.ImportReference(bridge.GetType("ForgeBridge.CardArt").Methods.Single(m => m.Name == "Crop"));
var getCrop = core.GetType("Wotc.Mtga.Cards.ArtCrops.SqlArtCropProvider").Methods.Single(m => m.Name == "GetCrop" && m.Parameters.Count == 2);
var gcp = getCrop.Body.GetILProcessor();
var gcFirst = getCrop.Body.Instructions[0];
var gcPop = gcp.Create(OpCodes.Pop);
gcp.InsertBefore(gcFirst, gcp.Create(OpCodes.Ldarg_0));
gcp.InsertBefore(gcFirst, gcp.Create(OpCodes.Ldarg_1));
gcp.InsertBefore(gcFirst, gcp.Create(OpCodes.Ldarg_2));
gcp.InsertBefore(gcFirst, gcp.Create(OpCodes.Call, cropHook));
gcp.InsertBefore(gcFirst, gcp.Create(OpCodes.Dup));
gcp.InsertBefore(gcFirst, gcp.Create(OpCodes.Brfalse, gcPop));
gcp.InsertBefore(gcFirst, gcp.Create(OpCodes.Ret));
gcp.InsertBefore(gcFirst, gcPop);
Console.WriteLine("patched SqlArtCropProvider.GetCrop -> " + cropHook.FullName);

//   6m. UnifiedChallengeBladeWidget.SetChallengeOption_ChallengeType: Arena hard-codes the deck type spinner to position 0 for
//      DirectGameTournamentHistoric and 3 for DirectGameTournamentAlchemy. ChallengeSlots reuses those match types for Premodern and
//      Timeless, so picking either snapped the spinner back to Standard / Legacy. The two constant "_deckTypeSpinner.ValueIndex = n"
//      stores are turned into nops (the spinner keeps the position from ChallengeUtils.MatchTypeToInfo, set just before).
var chType = core.GetType("UnifiedChallengeBladeWidget").Methods.Single(m => m.Name == "SetChallengeOption_ChallengeType");
var forced = chType.Body.Instructions.Where(i => (i.OpCode == OpCodes.Callvirt || i.OpCode == OpCodes.Call)
        && ((MethodReference)i.Operand).Name == "set_ValueIndex"
        && i.Previous != null && (i.Previous.OpCode == OpCodes.Ldc_I4_0 || i.Previous.OpCode == OpCodes.Ldc_I4_3)
        && i.Previous.Previous != null && i.Previous.Previous.OpCode == OpCodes.Ldfld
        && ((FieldReference)i.Previous.Previous.Operand).Name == "_deckTypeSpinner"
        && i.Previous.Previous.Previous != null && i.Previous.Previous.Previous.OpCode == OpCodes.Ldarg_0).ToList();
if (forced.Count != 2) throw new InvalidOperationException("UnifiedChallengeBladeWidget.SetChallengeOption_ChallengeType changed (" + forced.Count + " forced deck types): update ChallengeSlots");
foreach (var setter in forced)
{
    var cur = setter.Previous.Previous.Previous;   // ldarg.0 (a branch target: keep the instruction object, change its opcode)
    for (int k = 0; k < 4; k++) { var next = cur.Next; cur.OpCode = OpCodes.Nop; cur.Operand = null; cur = next; }
}
Console.WriteLine("patched UnifiedChallengeBladeWidget.SetChallengeOption_ChallengeType -> no forced deck type");

core.Write(corePath);
Console.WriteLine("wrote " + corePath);

// Patches applied to AK.Wwise.Unity.API.dll:
//   7. AkUnitySoundEngine.InitCommunication: returns AK_Success without starting Wwise's profiler link (a UDP socket
//      on every interface, discovery port 24024, for the Wwise authoring tool). Its only caller ignores the result.
var akPath = Path.Combine(managed, "AK.Wwise.Unity.API.dll");
var akOrig = akPath + ".orig";
if (!File.Exists(akOrig)) File.Copy(akPath, akOrig);
var ak = ModuleDefinition.ReadModule(akOrig, new ReaderParameters { AssemblyResolver = resolver });
var initComm = ak.GetType("AkUnitySoundEngine").Methods.Single(m => m.Name == "InitCommunication" && m.Parameters.Count == 1);
var akSuccess = (int)ak.GetType("AKRESULT").Fields.Single(f => f.Name == "AK_Success").Constant;
initComm.Body.Instructions.Clear();
initComm.Body.Variables.Clear();
var ic = initComm.Body.GetILProcessor();
ic.Append(ic.Create(OpCodes.Ldc_I4, akSuccess));
ic.Append(ic.Create(OpCodes.Ret));
Console.WriteLine("patched AkUnitySoundEngine.InitCommunication -> no Wwise comms socket");
ak.Write(akPath);
Console.WriteLine("wrote " + akPath);
return 0;
