using System.Reflection;
using System.Runtime.InteropServices;
using Mono.Cecil;
using Mono.Cecil.Cil;

if (args.Length != 2) throw new ArgumentException("Path to original game and staged game required");
string game = Path.GetFullPath(args[0]);
string stage = Path.GetFullPath(args[1]);
if (game.Equals(stage, StringComparison.OrdinalIgnoreCase))
    throw new ArgumentException("Use a separate Android stage");

Patch("VintagestoryAPI.dll", module =>
{
    var method = Find(module, "Vintagestory.API.Config.RuntimeEnv", ".cctor");
    var linux = method.Body.Instructions.Single(i => IsCall(i, "System.Runtime.InteropServices.OSPlatform", "get_Linux"));
    var condition = linux.Next;
    if (!IsCall(condition, "System.Runtime.InteropServices.RuntimeInformation", "IsOSPlatform"))
        throw new InvalidDataException("RuntimeEnv Linux check changed");
    InsertBefore(method, condition.Next,
        Instruction.Create(OpCodes.Call, IsAndroid(module)),
        Instruction.Create(OpCodes.Or));

    var logger = module.GetType("Vintagestory.API.Common.LoggerBase");
    var initialize = logger.Methods.Single(m => m.Name == ".cctor");
    var getName = initialize.Body.Instructions.Single(i =>
        i.OpCode == OpCodes.Callvirt && i.Operand is MethodReference r
            && r.Name == "GetFileName" && r.DeclaringType.FullName == "System.Diagnostics.StackFrame");
    var originalGetName = (MethodReference)getName.Operand;
    var safeGetName = new MethodDefinition("GetSourceFileOrEmpty",
        Mono.Cecil.MethodAttributes.Private | Mono.Cecil.MethodAttributes.Static, module.TypeSystem.String);
    safeGetName.Parameters.Add(new ParameterDefinition("frame", Mono.Cecil.ParameterAttributes.None, originalGetName.DeclaringType));
    var read = safeGetName.Body.GetILProcessor();
    var empty = Instruction.Create(OpCodes.Ldstr, "");
    var done = Instruction.Create(OpCodes.Ret);
    read.Emit(OpCodes.Ldarg_0);
    read.Emit(OpCodes.Brfalse, empty);
    read.Emit(OpCodes.Ldarg_0);
    read.Emit(OpCodes.Callvirt, originalGetName);
    read.Emit(OpCodes.Dup);
    read.Emit(OpCodes.Brtrue, done);
    read.Emit(OpCodes.Pop);
    read.Append(empty);
    read.Append(done);
    logger.Methods.Add(safeGetName);
    getName.OpCode = OpCodes.Call;
    getName.Operand = safeGetName;

    var clean = logger.Methods.Single(m => m.Name == "CleanStackTrace" && m.Parameters.Count == 1);
    var source = logger.Fields.Single(f => f.Name == "SourcePath");
    var isEmpty = new MethodReference("IsNullOrEmpty", module.TypeSystem.Boolean, module.TypeSystem.String) { HasThis = false };
    isEmpty.Parameters.Add(new ParameterDefinition(module.TypeSystem.String));
    var originalClean = clean.Body.Instructions[0];
    InsertBefore(clean, originalClean, Instruction.Create(OpCodes.Ldsfld, source),
        Instruction.Create(OpCodes.Call, isEmpty), Instruction.Create(OpCodes.Brfalse, originalClean),
        Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ret));

    var editText = Find(module, "Vintagestory.API.Client.GuiElementEditableTextBase", "OnMouseDownOnElement");
    var leftClick = (Instruction)editText.Body.Instructions.Single(i =>
        i.Previous?.Operand is MethodReference { Name: "get_Button" } &&
        (i.OpCode == OpCodes.Brfalse || i.OpCode == OpCodes.Brfalse_S)).Operand;
    var keyboard = Instruction.Create(OpCodes.Call, MobileNative(editText.DeclaringType, "vsmobile_request_keyboard"));
    Retarget(editText, leftClick, keyboard);
    InsertBefore(editText, leftClick, keyboard);

    var open = Find(module, "Vintagestory.API.Util.NetUtil", "OpenUrlInBrowser");
    var first = open.Body.Instructions[0];
    var openHandler = open.Body.ExceptionHandlers.Single(h => h.TryStart == first);
    var androidOpen = MobileNative(open.DeclaringType, "vsmobile_open_target", module.TypeSystem.String);
    androidOpen.Parameters[0].MarshalInfo = new MarshalInfo(NativeType.LPStr);
    var readEnv = module.ImportReference(typeof(Environment).GetMethod(nameof(Environment.GetEnvironmentVariable), [typeof(string)])!);
    var isEmptyString = module.ImportReference(typeof(string).GetMethod(nameof(string.IsNullOrEmpty), [typeof(string)])!);
    var hostMarker = Instruction.Create(OpCodes.Ldstr, "VSMOBILE_LIB_DIR");
    var openDone = open.Body.Instructions.Last();
    if (openDone.OpCode != OpCodes.Ret) throw new InvalidDataException("Unexpected browser opener exit");
    openHandler.TryStart = hostMarker;
    InsertBefore(open, first,
        hostMarker,
        Instruction.Create(OpCodes.Call, readEnv),
        Instruction.Create(OpCodes.Call, isEmptyString),
        Instruction.Create(OpCodes.Brtrue, first),
        Instruction.Create(OpCodes.Ldarg_0),
        Instruction.Create(OpCodes.Call, androidOpen),
        Instruction.Create(OpCodes.Leave, openDone));
    PatchEntityGrowth(module);
});

Patch("VintagestoryLib.dll", module =>
{
    var start = Find(module, "Vintagestory.Client.ClientProgram", "Start");
    var defaultGuiScale = start.Body.Instructions.Single(i =>
        IsCall(i, "Vintagestory.Client.NoObf.ClientSettings", "set_GUIScale"));
    InsertBefore(start, defaultGuiScale, Instruction.Create(OpCodes.Ldc_R4, 1.2f), Instruction.Create(OpCodes.Mul));
    var registrations = start.Body.Instructions.Where(i =>
        IsCall(i, "System.Runtime.InteropServices.PosixSignalRegistration", "Create")).ToArray();
    if (registrations.Length != 2 || registrations.Any(i => i.Next.OpCode != OpCodes.Stelem_Ref))
        throw new InvalidDataException("Signal registrations changed");
    var head = registrations[0];
    while (head.Previous != null && head.Operand is not FieldReference { Name: "Signals" })
        head = head.Previous;
    var after = registrations[1].Next.Next;
    if (head.Operand is not FieldReference { Name: "Signals" } || after == null)
        throw new InvalidDataException("Signal registration boundaries changed");
    ExpandBranches(start);
    var guard = Instruction.Create(OpCodes.Call, IsAndroid(module));
    Retarget(start, head, guard);
    var edit = start.Body.GetILProcessor();
    edit.InsertBefore(head, guard);
    edit.InsertBefore(head, Instruction.Create(OpCodes.Brtrue, after));

    var log = Find(module, "Vintagestory.Client.NoObf.ClientPlatformWindows", "LogAndTestHardwareInfosStage1");
    var processPath = log.Body.Instructions.Single(i => IsCall(i, "System.Environment", "get_ProcessPath"));
    InsertBefore(log, processPath.Next,
        Instruction.Create(OpCodes.Dup),
        Instruction.Create(OpCodes.Brtrue, processPath.Next),
        Instruction.Create(OpCodes.Pop),
        Instruction.Create(OpCodes.Ldstr, "Vintage Story"));

    // LTW does not expose vertex storage blocks. Shader compilation and mesh
    // allocation use separate flags, so disable storage buffers on both paths.
    var shaderStorage = Find(module, "Vintagestory.Client.NoObf.ClientPlatformAbstract", "get_UseSSBOs");
    if (shaderStorage.ReturnType.FullName != "System.Boolean")
        throw new InvalidDataException("Unexpected shader storage capability");
    ReturnZero(shaderStorage);
    ReturnZero(Find(module, "Vintagestory.Client.NoObf.ClientSettings", "get_AllowSSBOs"));
    var renderApi = Find(module, "Vintagestory.Client.RenderAPIBase", ".ctor");
    var enableStorage = renderApi.Body.Instructions.Single(i => i.OpCode == OpCodes.Stfld &&
        i.Operand is FieldReference { Name: "useSSBOs" }).Previous;
    if (enableStorage.OpCode != OpCodes.Ldc_I4_1)
        throw new InvalidDataException("Unexpected default mesh storage flag");
    enableStorage.OpCode = OpCodes.Ldc_I4_0;

    PatchTransparencyStorage(module);
    PatchLiveGraphics(module);
    PatchMinimumGraphics(module, start, defaultGuiScale);
    PatchAndroidViewDistance(module);
    PatchAndroidMemoryPressure(module);
    PatchChunkUploadBudget(module);
    PatchNearbyChunkPriority(module);

    PatchTouchUi(module);
    PatchWorldReturn(module);
    PatchBackgroundSave(module);
    PatchTouchCamera(module);
    PatchTouchCrouch(module);
    PatchLiveLanguage(module);
    PatchMainMenuContacts(module);
    PatchMusicQueue(module);

    var crashWrapper = Find(module, "Vintagestory.ClientNative.CrashReporter", "Start");
    var catchBlock = crashWrapper.Body.ExceptionHandlers.Single(h => h.HandlerType == ExceptionHandlerType.Catch);
    var store = catchBlock.HandlerStart;
    if (store.OpCode != OpCodes.Stloc_0)
        throw new InvalidDataException("Unexpected desktop crash wrapper");
    var next = store.Next;
    InsertBefore(crashWrapper, next, Instruction.Create(OpCodes.Rethrow));
});

PatchShader("assets/game/shaders/celestialobject.vsh", "vec4 cameraPos = viewMatrix * worldPos;",
    "\n#if SSAOLEVEL > 0\n\tfragPosition = cameraPos;\n\tgnormal = vec4(0.0);\n#endif");
PatchShader("assets/survival/shaders/rift.vsh", "out float fogAmount;",
    "\n#if SHADOWQUALITY > 0\nout vec4 shadowCoordsFar;\n#endif\n#if SHADOWQUALITY > 1\nout vec4 shadowCoordsNear;\n#endif");
PatchShader("assets/survival/shaders/rift.vsh", "dist = length(worldPos);",
    "\n#if SHADOWQUALITY > 0\n\tshadowCoordsFar = vec4(0.0);\n#endif\n#if SHADOWQUALITY > 1\n\tshadowCoordsNear = vec4(0.0);\n#endif",
    readStaged: true);

Patch("Mods/VSEssentials.dll", PatchMinimapTouch);

Patch("Lib/OpenTK.Windowing.GraphicsLibraryFramework.dll", module =>
{
    var load = Find(module, "OpenTK.Windowing.GraphicsLibraryFramework.GLFWNative", "LoadLibrary");
    if (load.Parameters.Count != 4 || load.ReturnType.FullName != "System.IntPtr")
        throw new InvalidDataException("Unexpected GLFW loader");
    LoadAndroidNative(module, load, "libglfw.so");
});

Patch("Lib/cairo-sharp.dll", module =>
{
    var load = Find(module, "Cairo.CairoAPI", "DllImportResolver");
    if (load.Parameters.Count != 3 || load.ReturnType.FullName != "System.IntPtr")
        throw new InvalidDataException("Unexpected Cairo loader");
    LoadAndroidNative(module, load, "libcairo.so", "nanosvg", "libnanosvg.so");
});

static void ReturnZero(MethodDefinition method)
{
    method.Body = new Mono.Cecil.Cil.MethodBody(method);
    var body = method.Body.GetILProcessor();
    body.Emit(OpCodes.Ldc_I4_0);
    body.Emit(OpCodes.Ret);
}

static void PatchEntityGrowth(ModuleDefinition module)
{
    const string type = "Vintagestory.API.Common.Entities.Entity";
    var growth = Find(module, type, "<Initialize>b__145_0");
    var exit = growth.Body.Instructions.Last();
    if (exit.OpCode != OpCodes.Ret) throw new InvalidDataException("Unexpected growth callback");
    var factor = growth.Body.Instructions.Single(i => i.Operand is FieldReference { Name: "SizeGrowthFactor" });
    var lookup = growth.Body.Instructions.Single(i => i.Operand is MethodReference { Name: "GetEntityType" });
    var saveTemplate = lookup.Next.Next;
    if (lookup.Next.Operand is not FieldReference { Name: "Client" } || saveTemplate.OpCode != OpCodes.Stloc_1)
        throw new InvalidDataException("Unexpected entity template lookup");
    var tree = growth.Body.Instructions.Single(i => i.Operand is MethodReference { Name: "GetTreeAttribute" });
    var age = growth.Body.Instructions.Single(i => i.Operand is MethodReference { Name: "GetFloat" });

    void SkipWhenMissing(Instruction read, bool hasWorldReceiver = false)
    {
        var guard = new List<Instruction> {
            Instruction.Create(OpCodes.Dup), Instruction.Create(OpCodes.Brtrue, read),
            Instruction.Create(OpCodes.Pop)
        };
        if (hasWorldReceiver) guard.Add(Instruction.Create(OpCodes.Pop));
        guard.Add(Instruction.Create(OpCodes.Br, exit));
        InsertBefore(growth, read, guard.ToArray());
    }

    // Chunk sync can replace watched attributes with an older snapshot that lacks grow.
    // Keep the registered base size and treat a missing growth age as zero.
    SkipWhenMissing(factor);
    SkipWhenMissing(lookup, hasWorldReceiver: true);
    SkipWhenMissing(lookup.Next);
    SkipWhenMissing(saveTemplate);
    var getAge = tree.Next;
    InsertBefore(growth, getAge, Instruction.Create(OpCodes.Dup), Instruction.Create(OpCodes.Brtrue, getAge),
        Instruction.Create(OpCodes.Pop), Instruction.Create(OpCodes.Ldc_R4, 0f),
        Instruction.Create(OpCodes.Br, age.Next));
}

static void PatchMainMenuContacts(ModuleDefinition module)
{
    const string projectUrl = "https://github.com/Dimasick-git/Vintage-Story-Android";
    const string versionLabel = "1.22.7 (Stable) by Dimasick-git";
    var compose = Find(module, "Vintagestory.Client.GuiCompositeMainMenuLeft", "Compose");
    var label = compose.Body.Instructions.Single(i => i.Operand is "mainmenu-loggedin");
    var translate = compose.Body.Instructions.SkipWhile(i => i != label).First(i =>
        IsCall(i, "Vintagestory.API.Config.Lang", "Get"));
    const string footer = "<br>Telegram: <a href=\"https://t.me/Ryazhenkacfw\">@Ryazhenkacfw</a>"
        + "</font>";
    var addContacts = new MethodDefinition("AddAndroidContacts",
        Mono.Cecil.MethodAttributes.Private | Mono.Cecil.MethodAttributes.Static, module.TypeSystem.String);
    addContacts.Parameters.Add(new ParameterDefinition("accountText", Mono.Cecil.ParameterAttributes.None, module.TypeSystem.String));
    var lines = new VariableDefinition(new ArrayType(module.TypeSystem.String));
    addContacts.Body.Variables.Add(lines);
    addContacts.Body.InitLocals = true;
    compose.DeclaringType.Methods.Add(addContacts);

    var split = module.ImportReference(typeof(string).GetMethod(nameof(string.Split),
        [typeof(string), typeof(int), typeof(StringSplitOptions)])!);
    var concat = module.ImportReference(typeof(string).GetMethod(nameof(string.Concat),
        [typeof(string), typeof(string), typeof(string), typeof(string)])!);
    var replace = module.ImportReference(typeof(string).GetMethod(nameof(string.Replace),
        [typeof(string), typeof(string)])!);
    var il = addContacts.Body.GetILProcessor();
    var fallback = Instruction.Create(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldstr, "<br>");
    il.Emit(OpCodes.Ldc_I4_3);
    il.Emit(OpCodes.Ldc_I4_0);
    il.Emit(OpCodes.Callvirt, split);
    il.Emit(OpCodes.Stloc, lines);
    il.Emit(OpCodes.Ldloc, lines);
    il.Emit(OpCodes.Ldlen);
    il.Emit(OpCodes.Conv_I4);
    il.Emit(OpCodes.Ldc_I4_3);
    il.Emit(OpCodes.Blt, fallback);
    // The first two rows hold the localized account greeting and settings links.
    il.Emit(OpCodes.Ldloc, lines);
    il.Emit(OpCodes.Ldc_I4_0);
    il.Emit(OpCodes.Ldelem_Ref);
    il.Emit(OpCodes.Ldstr, "<br>");
    il.Emit(OpCodes.Ldloc, lines);
    il.Emit(OpCodes.Ldc_I4_1);
    il.Emit(OpCodes.Ldelem_Ref);
    il.Emit(OpCodes.Ldstr, footer);
    il.Emit(OpCodes.Call, concat);
    il.Emit(OpCodes.Ret);
    il.Append(fallback);
    il.Emit(OpCodes.Ldstr, "</font>");
    il.Emit(OpCodes.Ldstr, footer);
    il.Emit(OpCodes.Callvirt, replace);
    il.Emit(OpCodes.Ret);

    InsertBefore(compose, translate.Next, Instruction.Create(OpCodes.Call, addContacts));

    var greeting = Find(module, "GuiScreenMainRight", "Compose");
    var greetingLabel = greeting.Body.Instructions.Single(i => i.Operand is "mainmenu-greeting");
    var translateGreeting = greeting.Body.Instructions.SkipWhile(i => i != greetingLabel)
        .First(i => IsCall(i, "Vintagestory.API.Config.Lang", "Get"));
    const string telegram = "<a href=\"https://t.me/Ryazhenkacfw\">Telegram @Ryazhenkacfw</a>";
    var afterGreeting = translateGreeting.Next;
    InsertBefore(greeting, afterGreeting,
        Instruction.Create(OpCodes.Ldstr, "https://fplay.org/vs/"),
        Instruction.Create(OpCodes.Ldstr, projectUrl),
        Instruction.Create(OpCodes.Callvirt, replace));
    foreach (string discordLabel in new[] { "our DISCORD", "в ДИСКОРДЕ", "у нас в ДИСКОРДІ" })
    {
        InsertBefore(greeting, afterGreeting,
            Instruction.Create(OpCodes.Ldstr, $"<a href=\"https://discord.gg/davrjJ3QEe\">{discordLabel}</a>"),
            Instruction.Create(OpCodes.Ldstr, telegram),
            Instruction.Create(OpCodes.Callvirt, replace));
    }

    var update = Find(module, compose.DeclaringType.FullName, "onUpdateGame");
    update.Body.Instructions.Single(i => i.Operand is "https://fplay.org/vs").Operand = projectUrl;
    var font = (MethodReference)compose.Body.Instructions.First(i =>
        i.Operand is MethodReference { Name: "WithFontSize", DeclaringType.Name: "CairoFont" }).Operand;
    foreach (var method in new[] {
        Find(module, compose.DeclaringType.FullName, "OnGuiScaleChanged"),
        Find(module, "Vintagestory.Client.ScreenManager", "Start")
    })
    {
        var labelRead = method.Body.Instructions.Single(i =>
            i.Operand is FieldReference { Name: "LongGameVersion" });
        labelRead.OpCode = OpCodes.Ldstr;
        labelRead.Operand = versionLabel;
        var detailFont = labelRead.Next;
        if (!IsCall(detailFont, "Vintagestory.API.Client.CairoFont", "WhiteDetailText"))
            throw new InvalidDataException("Unexpected version label font");
        InsertBefore(method, detailFont.Next, Instruction.Create(OpCodes.Ldc_R4, 12f),
            Instruction.Create(OpCodes.Callvirt, font));
    }
}

static void PatchAndroidViewDistance(ModuleDefinition module)
{
    const string settings = "Vintagestory.Client.NoObf.ClientSettings";
    const int maxViewDistance = 96;
    var min = module.ImportReference(typeof(Math).GetMethod(nameof(Math.Min), [typeof(int), typeof(int)])!);
    var getDistance = Find(module, settings, "get_ViewDistance");
    var result = getDistance.Body.Instructions.Single(i => i.OpCode == OpCodes.Ret);
    InsertBefore(getDistance, result, Instruction.Create(OpCodes.Ldc_I4, maxViewDistance),
        Instruction.Create(OpCodes.Call, min));
    var setDistance = Find(module, settings, "set_ViewDistance");
    var parameter = setDistance.Parameters.Single();
    InsertBefore(setDistance, setDistance.Body.Instructions[0],
        Instruction.Create(OpCodes.Ldarg, parameter), Instruction.Create(OpCodes.Ldc_I4, maxViewDistance),
        Instruction.Create(OpCodes.Call, min), Instruction.Create(OpCodes.Starg, parameter));
    var controls = Find(module, "Vintagestory.Client.NoObf.GuiCompositeSettings", "SetGfxValues");
    var displayed = controls.Body.Instructions.Single(i => IsCall(i, settings, "get_ViewDistance"));
    var maximum = displayed.Next.Next;
    if (maximum.Operand is not 1536) throw new InvalidDataException("Unexpected view distance slider maximum");
    maximum.Operand = maxViewDistance;
}

static void PatchWorldReturn(ModuleDefinition module)
{
    const string manager = "Vintagestory.Client.ScreenManager";
    var startMenu = Find(module, manager, "StartMainMenu");
    var current = startMenu.DeclaringType.Fields.Single(f => f.Name == "CurrentScreen");
    var platform = startMenu.DeclaringType.Fields.Single(f => f.Name == "Platform");
    var isRunning = platform.FieldType.Resolve().Methods.Single(m => m.Name == "get_IsServerRunning");
    var done = startMenu.Body.Instructions.Single(i => i.OpCode == OpCodes.Ret);
    var snapshot = new VariableDefinition(current.FieldType);
    startMenu.Body.Variables.Add(snapshot);
    startMenu.Body.InitLocals = true;
    InsertBefore(startMenu, startMenu.Body.Instructions[0], Instruction.Create(OpCodes.Ldarg_0),
        Instruction.Create(OpCodes.Ldfld, current), Instruction.Create(OpCodes.Stloc, snapshot));

    var notify = MobileNative(startMenu.DeclaringType, "vsmobile_notify_world_closed");
    var checkServer = Instruction.Create(OpCodes.Ldsfld, platform);
    var hook = new List<Instruction>();
    foreach (string type in new[] { "GuiScreenExitingServer", "GuiScreenRunningGame", "GuiScreenConnectingToServer", "GuiScreenLoadingGame", "GuiScreenDisconnected" })
    {
        hook.Add(Instruction.Create(OpCodes.Ldloc, snapshot));
        hook.Add(Instruction.Create(OpCodes.Isinst, module.GetTypes().Single(t => t.Name == type)));
        hook.Add(Instruction.Create(OpCodes.Brtrue, checkServer));
    }
    hook.Add(Instruction.Create(OpCodes.Br, done));
    hook.Add(checkServer);
    hook.Add(Instruction.Create(OpCodes.Callvirt, isRunning));
    hook.Add(Instruction.Create(OpCodes.Brtrue, done));
    var settings = module.GetType("Vintagestory.Client.NoObf.ClientSettings");
    var instance = settings.Fields.Single(f => f.Name == "Inst");
    var save = Find(module, manager, "OnNewFrame").Body.Instructions
        .Select(i => i.Operand).OfType<MethodReference>()
        .Single(m => m.DeclaringType.FullName == "Vintagestory.Common.SettingsBase" && m.Name == "Save");
    hook.Add(Instruction.Create(OpCodes.Ldsfld, instance));
    hook.Add(Instruction.Create(OpCodes.Ldc_I4_0));
    hook.Add(Instruction.Create(OpCodes.Callvirt, save));
    hook.Add(Instruction.Create(OpCodes.Brfalse, done));
    hook.Add(Instruction.Create(OpCodes.Call, notify));
    InsertBefore(startMenu, done, hook.ToArray());
}

static void PatchAndroidMemoryPressure(ModuleDefinition module)
{
    const string settings = "Vintagestory.Client.NoObf.ClientSettings";
    var update = Find(module, "Vintagestory.Client.NoObf.SystemCompressChunks", "OnFinalizeFrame");
    var tick = update.Body.Instructions.Single(i => i.OpCode == OpCodes.Stfld &&
        i.Operand is FieldReference { Name: "chunkCompressScanTimer" });
    var take = MobileNative(update.DeclaringType, "vsmobile_take_view_reduction");
    take.ReturnType = module.TypeSystem.Int32;
    var next = tick.Next;
    var drop = Instruction.Create(OpCodes.Pop);
    var reduce = new VariableDefinition(module.TypeSystem.Int32);
    var floor = new VariableDefinition(module.TypeSystem.Int32);
    update.Body.Variables.Add(reduce);
    update.Body.Variables.Add(floor);
    var log = module.ImportReference(typeof(Console).GetMethod(nameof(Console.WriteLine), [typeof(string)])!);
    var max = module.ImportReference(typeof(Math).GetMethod(nameof(Math.Max), [typeof(int), typeof(int)])!);
    var readEnv = module.ImportReference(typeof(Environment).GetMethod(nameof(Environment.GetEnvironmentVariable), [typeof(string)])!);
    var equal = module.ImportReference(typeof(string).GetMethod("op_Equality", [typeof(string), typeof(string)])!);
    var minimum = Instruction.Create(OpCodes.Ldc_I4, 32);
    var setFloor = Instruction.Create(OpCodes.Stloc, floor);
    // Apply the normal setting and its watchers on the client thread, on the
    // chunk maintenance tick. Only critical pressure can go below 64 on phones
    // that have more than 4 GiB of RAM.
    InsertBefore(update, next, Instruction.Create(OpCodes.Call, take), Instruction.Create(OpCodes.Stloc, reduce),
        Instruction.Create(OpCodes.Ldloc, reduce), Instruction.Create(OpCodes.Brfalse, next),
        Instruction.Create(OpCodes.Ldloc, reduce), Instruction.Create(OpCodes.Ldc_I4_2), Instruction.Create(OpCodes.Bge, minimum),
        Instruction.Create(OpCodes.Ldstr, "VSMOBILE_LOW_RAM"), Instruction.Create(OpCodes.Call, readEnv),
        Instruction.Create(OpCodes.Ldstr, "1"), Instruction.Create(OpCodes.Call, equal), Instruction.Create(OpCodes.Brtrue, minimum),
        Instruction.Create(OpCodes.Ldc_I4, 64), Instruction.Create(OpCodes.Br, setFloor), minimum, setFloor,
        Instruction.Create(OpCodes.Call, Find(module, settings, "get_ViewDistance")),
        Instruction.Create(OpCodes.Dup), Instruction.Create(OpCodes.Ldloc, floor), Instruction.Create(OpCodes.Ble, drop),
        Instruction.Create(OpCodes.Ldc_I4, 32), Instruction.Create(OpCodes.Sub), Instruction.Create(OpCodes.Ldloc, floor),
        Instruction.Create(OpCodes.Call, max), Instruction.Create(OpCodes.Call, Find(module, settings, "set_ViewDistance")),
        Instruction.Create(OpCodes.Ldstr, "Android reduced view distance under memory pressure."),
        Instruction.Create(OpCodes.Call, log), Instruction.Create(OpCodes.Br, next), drop);
}

static void PatchChunkUploadBudget(ModuleDefinition module)
{
    const string manager = "Vintagestory.Client.NoObf.ChunkTesselatorManager";
    var frame = Find(module, manager, "OnBeforeFrame");
    ExpandBranches(frame);
    var queue = frame.DeclaringType.Fields.Single(f => f.Name == "tessChunksQueue");
    var dequeue = frame.Body.Instructions.Single(i => i.OpCode == OpCodes.Callvirt &&
        i.Operand is MethodReference { Name: "Dequeue" } && i.Previous.Operand == queue);
    var nextChunk = dequeue.Previous.Previous;
    var backEdge = frame.Body.Instructions.Single(i => i.OpCode == OpCodes.Blt && i.Operand == nextChunk);
    var leave = backEdge.Next;
    var sort = frame.Body.Instructions.Single(i => i.OpCode == OpCodes.Callvirt &&
        i.Operand is MethodReference { Name: "Sort" } && i.Previous.Operand == queue);
    if (leave.OpCode != OpCodes.Leave || sort.Next.OpCode != OpCodes.Br)
        throw new InvalidDataException("Unexpected regular chunk upload loop");
    var singleChunkDelay = frame.Body.Instructions.Single(i => i.OpCode == OpCodes.Ldc_I4_S &&
        i.Operand is (sbyte)10 && i.Next.OpCode == OpCodes.Bge);
    singleChunkDelay.Operand = (sbyte)2;

    var game = (FieldReference)frame.Body.Instructions[1].Operand;
    var inWorldWatch = game.FieldType.Resolve().Fields.Single(f => f.Name == "InWorldStopwatch");
    var isRunning = module.ImportReference(typeof(System.Diagnostics.Stopwatch)
        .GetProperty(nameof(System.Diagnostics.Stopwatch.IsRunning))!.GetMethod!);
    var timestamp = module.ImportReference(typeof(System.Diagnostics.Stopwatch)
        .GetMethod(nameof(System.Diagnostics.Stopwatch.GetTimestamp), Type.EmptyTypes)!);
    var frequency = module.ImportReference(typeof(System.Diagnostics.Stopwatch)
        .GetField(nameof(System.Diagnostics.Stopwatch.Frequency))!);
    var deadline = new VariableDefinition(module.TypeSystem.Int64);
    frame.Body.Variables.Add(deadline);

    var prepareQueue = frame.Body.Instructions.Single(i => i.OpCode == OpCodes.Ldftn &&
        i.Operand is MethodReference m && m.Name.StartsWith("<OnBeforeFrame>")).Previous.Previous.Previous;
    var budgeted = Instruction.Create(OpCodes.Call, timestamp);
    var store = Instruction.Create(OpCodes.Stloc, deadline);
    // Keep startup and the priority queue at their original rates. The regular
    // queue always processes its first available entry, even after a slow sort.
    InsertBefore(frame, prepareQueue,
        Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldfld, game),
        Instruction.Create(OpCodes.Ldfld, inWorldWatch), Instruction.Create(OpCodes.Callvirt, isRunning),
        Instruction.Create(OpCodes.Brtrue, budgeted), Instruction.Create(OpCodes.Ldc_I8, 0L),
        Instruction.Create(OpCodes.Br, store), budgeted, Instruction.Create(OpCodes.Ldsfld, frequency),
        Instruction.Create(OpCodes.Ldc_I8, 3L), Instruction.Create(OpCodes.Mul),
        Instruction.Create(OpCodes.Ldc_I8, 1000L), Instruction.Create(OpCodes.Div),
        Instruction.Create(OpCodes.Add), store);
    backEdge.OpCode = OpCodes.Bge;
    backEdge.Operand = leave;
    InsertBefore(frame, leave, Instruction.Create(OpCodes.Ldloc, deadline), Instruction.Create(OpCodes.Brfalse, nextChunk),
        Instruction.Create(OpCodes.Call, timestamp), Instruction.Create(OpCodes.Ldloc, deadline),
        Instruction.Create(OpCodes.Blt, nextChunk));
}

static void PatchNearbyChunkPriority(ModuleDefinition module)
{
    var recalc = Find(module, "Vintagestory.Client.NoObf.TesselatedChunk", "RecalcPriority");
    var original = recalc.Body.Instructions[0];
    var priority = recalc.DeclaringType.Fields.Single(f => f.Name == "priority");
    var entity = recalc.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>().First(m => m.Name == "get_Entity");
    var position = recalc.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>().First(m => m.Name == "get_Pos");
    var positionType = position.ReturnType.Resolve();
    var abs = module.ImportReference(typeof(Math).GetMethod(nameof(Math.Abs), [typeof(int)])!);
    var distant = Instruction.Create(OpCodes.Pop);
    var prepare = new List<Instruction> { Instruction.Create(OpCodes.Ldarg_0) };

    foreach (var (origin, coordinate) in new[] {
        ("positionX", "get_XInt"), ("positionYAndDimension", "get_InternalY"), ("positionZ", "get_ZInt")
    })
    {
        prepare.Add(Instruction.Create(OpCodes.Ldarg_0));
        prepare.Add(Instruction.Create(OpCodes.Ldfld, recalc.DeclaringType.Fields.Single(f => f.Name == origin)));
        prepare.Add(Instruction.Create(OpCodes.Ldc_I4_5));
        prepare.Add(Instruction.Create(OpCodes.Shr));
        prepare.Add(Instruction.Create(OpCodes.Ldarg_1));
        prepare.Add(Instruction.Create(OpCodes.Callvirt, entity));
        prepare.Add(Instruction.Create(OpCodes.Callvirt, position));
        prepare.Add(Instruction.Create(OpCodes.Callvirt, module.ImportReference(positionType.Methods.Single(m => m.Name == coordinate))));
        if (coordinate == "get_InternalY") prepare.Add(Instruction.Create(OpCodes.Conv_I4));
        prepare.Add(Instruction.Create(OpCodes.Ldc_I4_5));
        prepare.Add(Instruction.Create(OpCodes.Shr));
        prepare.Add(Instruction.Create(OpCodes.Sub));
        prepare.Add(Instruction.Create(OpCodes.Call, abs));
    }
    // The queue sorts lowest first. Nearby chunks use distance in chunk units
    // regardless of the direction the camera was facing when they arrived.
    prepare.AddRange([
        Instruction.Create(OpCodes.Add), Instruction.Create(OpCodes.Add), Instruction.Create(OpCodes.Dup),
        Instruction.Create(OpCodes.Ldc_I4_3), Instruction.Create(OpCodes.Bgt, distant),
        Instruction.Create(OpCodes.Ldc_I4, -100_000_000), Instruction.Create(OpCodes.Add),
        Instruction.Create(OpCodes.Stfld, priority), Instruction.Create(OpCodes.Ret),
        distant, Instruction.Create(OpCodes.Pop)
    ]);
    InsertBefore(recalc, original, prepare.ToArray());
}

static void PatchMusicQueue(ModuleDefinition module)
{
    var queue = Find(module, "Vintagestory.Client.NoObf.SystemMusicEngine", "ProcessTrackQueue");
    var load = queue.Body.Instructions.Single(i => IsCall(i, "Vintagestory.Client.ScreenManager", "LoadMusicTrack"));
    var decoder = (MethodReference)load.Operand;
    var cast = load.Next;
    var callback = queue.Body.Instructions.Single(i =>
        i.OpCode == OpCodes.Ldftn && i.Operand is MethodReference { Name: "<ProcessTrackQueue>b__0" });
    var failed = callback.Previous.Previous.Previous;
    if (cast.OpCode != OpCodes.Isinst || failed.OpCode != OpCodes.Ldarg_0)
        throw new InvalidDataException("Unexpected music load callback");

    var guarded = new MethodDefinition("TryLoadMusicTrack",
        Mono.Cecil.MethodAttributes.Private | Mono.Cecil.MethodAttributes.Static, (TypeReference)cast.Operand);
    var asset = decoder.Parameters[0].ParameterType;
    guarded.Parameters.Add(new ParameterDefinition("asset", Mono.Cecil.ParameterAttributes.None, asset));
    var result = new VariableDefinition(guarded.ReturnType);
    guarded.Body.Variables.Add(result);
    guarded.Body.InitLocals = true;
    queue.DeclaringType.Methods.Add(guarded);

    var entry = Instruction.Create(OpCodes.Ldarg_0);
    var onOom = Instruction.Create(OpCodes.Pop);
    var finish = Instruction.Create(OpCodes.Ldloc, result);
    var il = guarded.Body.GetILProcessor();
    il.Append(entry);
    il.Emit(OpCodes.Call, decoder);
    il.Emit(OpCodes.Isinst, guarded.ReturnType);
    il.Emit(OpCodes.Stloc, result);
    il.Emit(OpCodes.Leave, finish);
    il.Append(onOom);
    var clear = new MethodReference("set_Data", module.TypeSystem.Void, asset) { HasThis = true };
    clear.Parameters.Add(new ParameterDefinition(new ArrayType(module.TypeSystem.Byte)));
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldnull);
    il.Emit(OpCodes.Callvirt, clear);
    il.Emit(OpCodes.Leave, finish);
    il.Append(finish);
    il.Emit(OpCodes.Ret);
    guarded.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Catch)
    {
        CatchType = module.ImportReference(typeof(OutOfMemoryException)),
        TryStart = entry, TryEnd = onOom, HandlerStart = onOom, HandlerEnd = finish
    });

    load.Operand = guarded;
    cast.OpCode = OpCodes.Nop;
    cast.Operand = null;
    InsertBefore(queue, cast, Instruction.Create(OpCodes.Dup), Instruction.Create(OpCodes.Brtrue, cast),
        Instruction.Create(OpCodes.Pop), Instruction.Create(OpCodes.Br, failed));
}

static void PatchTouchUi(ModuleDefinition module)
{
    var screenType = module.GetType("Vintagestory.Client.ScreenManager");
    var currentScreen = screenType.Fields.Single(f => f.Name == "CurrentScreen");
    var setScreen = MobileNative(screenType, "vsmobile_set_screen", module.TypeSystem.Int32);
    var reportScreen = new MethodDefinition("ReportAndroidScreen",
        Mono.Cecil.MethodAttributes.Private | Mono.Cecil.MethodAttributes.Static, module.TypeSystem.Void);
    reportScreen.Parameters.Add(new ParameterDefinition("screen", Mono.Cecil.ParameterAttributes.None,
        currentScreen.FieldType));
    screenType.Methods.Add(reportScreen);
    var runningScreen = module.GetTypes().Single(t => t.Name == "GuiScreenRunningGame");
    var menus = Instruction.Create(OpCodes.Ldarg_0);
    var report = Instruction.Create(OpCodes.Call, setScreen);
    var hook = new List<Instruction> {
        Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Isinst, runningScreen),
        Instruction.Create(OpCodes.Brfalse, menus), Instruction.Create(OpCodes.Ldc_I4_1),
        Instruction.Create(OpCodes.Br, report), menus
    };
    // Block overlays while scenes change but continue routing taps to Cancel.
    var loading = Instruction.Create(OpCodes.Ldc_I4_M1);
    hook.Add(Instruction.Create(OpCodes.Brfalse, loading));
    foreach (string name in new[] { "GuiScreenLoadingGame", "GuiScreenConnectingToServer", "GuiScreenExitingServer" })
    {
        hook.Add(Instruction.Create(OpCodes.Ldarg_0));
        hook.Add(Instruction.Create(OpCodes.Isinst, module.GetTypes().Single(t => t.Name == name)));
        hook.Add(Instruction.Create(OpCodes.Brtrue, loading));
    }
    hook.Add(Instruction.Create(OpCodes.Ldc_I4_0));
    hook.Add(Instruction.Create(OpCodes.Br, report));
    hook.Add(loading);
    hook.Add(report);
    hook.Add(Instruction.Create(OpCodes.Ret));
    var screenIl = reportScreen.Body.GetILProcessor();
    foreach (var instruction in hook) screenIl.Append(instruction);

    // The title screen uses the cached path, which assigns CurrentScreen directly.
    foreach (var method in screenType.Methods.Where(m => m.HasBody))
    foreach (var store in method.Body.Instructions.Where(i => i.OpCode == OpCodes.Stfld
        && i.Operand == currentScreen).ToArray())
    {
        InsertBefore(method, store.Next, Instruction.Create(OpCodes.Ldarg_0),
            Instruction.Create(OpCodes.Ldfld, currentScreen), Instruction.Create(OpCodes.Call, reportScreen));
    }

    var inventory = module.GetType("Vintagestory.Client.NoObf.GuiDialogInventory");
    var setInventory = MobileNative(inventory, "vsmobile_set_inventory", module.TypeSystem.Int32);
    foreach (var entry in new[] { ("OnGuiOpened", OpCodes.Ldc_I4_1), ("OnGuiClosed", OpCodes.Ldc_I4_0) })
    {
        var dialog = inventory.Methods.Single(m => m.Name == entry.Item1);
        InsertBefore(dialog, dialog.Body.Instructions[0], Instruction.Create(entry.Item2),
            Instruction.Create(OpCodes.Call, setInventory));
    }

    var selection = Find(module, "Vintagestory.Client.NoObf.SystemMouseInWorldInteractions", "UpdateCurrentSelection");
    // UpdatePicking handles new placements and attacks. HandleHandInteraction
    // is only called while an item or block interaction is already in progress.
    var interactions = selection.DeclaringType.Methods.Single(m => m.Name == "UpdatePicking");
    var inputProcessed = MobileNative(selection.DeclaringType, "vsmobile_world_input_processed");
    foreach (var exit in interactions.Body.Instructions.Where(i => i.OpCode == OpCodes.Ret).ToArray())
    {
        var notify = Instruction.Create(OpCodes.Call, inputProcessed);
        Retarget(interactions, exit, notify);
        InsertBefore(interactions, exit, notify);
    }
    var client = module.GetType("Vintagestory.Client.NoObf.ClientMain");
    var gameField = module.GetType("Vintagestory.Client.NoObf.ClientSystem").Fields.Single(f => f.Name == "game");
    var setAimTarget = MobileNative(selection.DeclaringType, "vsmobile_set_aim_target", module.TypeSystem.Int32);
    var entity = Instruction.Create(OpCodes.Ldc_I4_2);
    var block = Instruction.Create(OpCodes.Callvirt, client.Methods.Single(m => m.Name == "get_BlockSelection"));
    var reportTarget = Instruction.Create(OpCodes.Call, setAimTarget);
    var finish = selection.Body.Instructions.Last();
    if (finish.OpCode != OpCodes.Ret) throw new InvalidDataException("Unexpected selection update ending");
    var targetStart = Instruction.Create(OpCodes.Ldarg_0);
    Retarget(selection, finish, targetStart);
    InsertBefore(selection, finish, targetStart, Instruction.Create(OpCodes.Ldfld, gameField),
        Instruction.Create(OpCodes.Callvirt, client.Methods.Single(m => m.Name == "get_EntitySelection")),
        Instruction.Create(OpCodes.Brtrue, entity), Instruction.Create(OpCodes.Ldarg_0),
        Instruction.Create(OpCodes.Ldfld, gameField), block, Instruction.Create(OpCodes.Ldnull),
        Instruction.Create(OpCodes.Cgt_Un), Instruction.Create(OpCodes.Br, reportTarget), entity, reportTarget);

    var hotbar = module.GetType("Vintagestory.Client.NoObf.HudHotbar");
    var render = hotbar.Methods.Single(m => m.Name == "OnRenderGUI");
    var grid = hotbar.Fields.Single(f => f.Name == "hotbarSlotGrid");
    var api = grid.FieldType.Resolve().Module;
    var bounds = module.ImportReference(api.GetType("Vintagestory.API.Client.GuiElement")
        .Fields.Single(f => f.Name == "Bounds"));
    var update = MobileNative(hotbar, "vsmobile_set_hotbar", module.TypeSystem.Double,
        module.TypeSystem.Double, module.TypeSystem.Double, module.TypeSystem.Double);
    var start = render.Body.Instructions[0];
    hook = [Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldfld, grid),
        Instruction.Create(OpCodes.Brfalse, start)];
    foreach (string name in new[] { "get_absX", "get_absY", "get_OuterWidth", "get_OuterHeight" })
    {
        hook.Add(Instruction.Create(OpCodes.Ldarg_0));
        hook.Add(Instruction.Create(OpCodes.Ldfld, grid));
        hook.Add(Instruction.Create(OpCodes.Ldfld, bounds));
        hook.Add(Instruction.Create(OpCodes.Callvirt, module.ImportReference(
            Find(api, "Vintagestory.API.Client.ElementBounds", name))));
    }
    hook.Add(Instruction.Create(OpCodes.Call, update));
    InsertBefore(render, start, hook.ToArray());
}

static void PatchBackgroundSave(ModuleDefinition module)
{
    var server = module.GetType("Vintagestory.Server.ServerMain");
    var autosave = module.GetType("Vintagestory.Server.ServerSystemAutoSaveGame");
    var save = autosave.Methods.Single(m => m.Name == "doAutoSave");
    save.IsAssembly = true;
    var saveSystem = new FieldDefinition("androidSaveSystem", Mono.Cecil.FieldAttributes.Assembly, autosave);
    var synchronousSave = new FieldDefinition("androidBackgroundSave", Mono.Cecil.FieldAttributes.Assembly,
        module.TypeSystem.Boolean);
    server.Fields.Add(saveSystem);
    server.Fields.Add(synchronousSave);

    var ctor = autosave.Methods.Single(m => m.IsConstructor);
    InsertBefore(ctor, ctor.Body.Instructions.Last(),
        Instruction.Create(OpCodes.Ldarg_1), Instruction.Create(OpCodes.Ldarg_0),
        Instruction.Create(OpCodes.Stfld, saveSystem));

    var serverField = autosave.BaseType.Resolve().Fields.Single(f => f.Name == "server");
    var suspended = server.Methods.Single(m => m.Name == "get_Suspended");
    var wasSuspended = new VariableDefinition(module.TypeSystem.Boolean);
    save.Body.Variables.Add(wasSuspended);
    var pendingChunkSave = save.Body.Instructions.Single(i => i.Operand is FieldReference
        { Name: "runOffThreadSaveNow" });
    // The synchronous path takes the normal save lock and can supersede a queued chunk save.
    InsertBefore(save, pendingChunkSave.Next,
        Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldfld, serverField),
        Instruction.Create(OpCodes.Ldfld, synchronousSave), Instruction.Create(OpCodes.Ldc_I4_0),
        Instruction.Create(OpCodes.Ceq), Instruction.Create(OpCodes.And));
    var suspendCalls = save.Body.Instructions.Where(i => i.OpCode == OpCodes.Callvirt &&
        i.Operand is MethodReference target && target.DeclaringType.FullName == server.FullName &&
        target.Name == "Suspend").ToArray();
    if (suspendCalls.Length != 3 ||
        suspendCalls[0].Previous.Previous.OpCode != OpCodes.Ldc_I4_1 ||
        suspendCalls.Skip(1).Any(i => i.Previous.Previous.OpCode != OpCodes.Ldc_I4_0))
        throw new InvalidDataException("Unexpected autosave pause and resume calls");
    // The game's autosave owns the pause lock. Restore the state it had on entry.
    InsertBefore(save, suspendCalls[0].Previous.Previous.Previous.Previous,
        Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldfld, serverField),
        Instruction.Create(OpCodes.Callvirt, suspended), Instruction.Create(OpCodes.Stloc, wasSuspended));
    foreach (var resume in suspendCalls.Skip(1))
    {
        resume.Previous.Previous.OpCode = OpCodes.Ldloc;
        resume.Previous.Previous.Operand = wasSuspended;
    }

    var worldSave = Find(module, "Vintagestory.Server.ServerSystemLoadAndSaveGame", "OnWorldBeingSaved");
    var offThread = worldSave.Body.Instructions.First(i => i.OpCode == OpCodes.Stloc_0);
    // A paused world has no running chunk worker. Finish this save on the server thread.
    InsertBefore(worldSave, offThread,
        Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldfld, serverField),
        Instruction.Create(OpCodes.Ldfld, synchronousSave), Instruction.Create(OpCodes.Ldc_I4_0),
        Instruction.Create(OpCodes.Ceq), Instruction.Create(OpCodes.And));

    var takeRequest = MobileNative(server, "vsmobile_take_background_save");
    takeRequest.ReturnType = module.TypeSystem.Int32;
    var handle = new MethodDefinition("SaveAndroidBackgroundWorld",
        Mono.Cecil.MethodAttributes.Assembly, module.TypeSystem.Void);
    server.Methods.Add(handle);
    var il = handle.Body.GetILProcessor();
    var exit = Instruction.Create(OpCodes.Ret);
    var phase = server.Fields.Single(f => f.Name == "RunPhase");
    var running = phase.FieldType.Resolve().Fields.Single(f => f.Name == "RunGame");
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldfld, phase);
    il.Emit(OpCodes.Ldc_I4, Convert.ToInt32(running.Constant));
    il.Emit(OpCodes.Bne_Un, exit);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldfld, server.Fields.Single(f => f.Name == "readyToAutoSave"));
    il.Emit(OpCodes.Brfalse, exit);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldfld, saveSystem);
    il.Emit(OpCodes.Brfalse, exit);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldfld, server.Fields.Single(f => f.Name == "Saving"));
    il.Emit(OpCodes.Brtrue, exit);
    var chunkThread = server.Fields.Single(f => f.Name == "chunkThread");
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldfld, chunkThread);
    il.Emit(OpCodes.Ldfld, chunkThread.FieldType.Resolve().Fields.Single(f => f.Name == "BackupInProgress"));
    il.Emit(OpCodes.Brtrue, exit);
    il.Emit(OpCodes.Call, takeRequest);
    il.Emit(OpCodes.Brfalse, exit);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldc_I4_1);
    il.Emit(OpCodes.Stfld, synchronousSave);
    var tryStart = Instruction.Create(OpCodes.Ldarg_0);
    il.Append(tryStart);
    il.Emit(OpCodes.Ldfld, saveSystem);
    il.Emit(OpCodes.Call, save);
    il.Emit(OpCodes.Leave, exit);
    var finallyStart = Instruction.Create(OpCodes.Ldarg_0);
    il.Append(finallyStart);
    il.Emit(OpCodes.Ldc_I4_0);
    il.Emit(OpCodes.Stfld, synchronousSave);
    il.Emit(OpCodes.Endfinally);
    il.Append(exit);
    handle.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally)
    {
        TryStart = tryStart, TryEnd = finallyStart, HandlerStart = finallyStart, HandlerEnd = exit
    });

    var embedded = Find(module, "Vintagestory.Client.ClientProgram", "ServerThreadStart");
    var process = embedded.Body.Instructions.Single(i => i.OpCode == OpCodes.Callvirt &&
        i.Operand is MethodReference target && target.DeclaringType.FullName == server.FullName &&
        target.Name == "Process");
    // This loop runs even while the Android surface and the local world are paused.
    InsertBefore(embedded, process, Instruction.Create(OpCodes.Dup), Instruction.Create(OpCodes.Call, handle));
}

static void PatchMinimapTouch(ModuleDefinition module)
{
    const int hud = 1;
    var dialog = module.GetType("Vintagestory.GameContent.GuiDialogWorldMap");
    var mode = dialog.Methods.Single(m => m.Name == "get_DialogType");
    var clear = MobileNative(dialog, "vsmobile_clear_minimap");
    foreach (string name in new[] { "Open", "OnGuiClosed", "Dispose" })
    {
        var method = dialog.Methods.Single(m => m.Name == name);
        InsertBefore(method, method.Body.Instructions[0], Instruction.Create(OpCodes.Call, clear));
    }

    var render = dialog.Methods.Single(m => m.Name == "OnRenderGUI");
    var exit = render.Body.Instructions.Single(i => i.OpCode == OpCodes.Ret);
    var finalize = dialog.Methods.Single(m => m.Name == "OnFinalizeFrame");
    var getters = finalize.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>();
    var getComposer = getters.First(m => m.Name == "get_SingleComposer");
    var composer = new VariableDefinition(module.ImportReference(getComposer.ReturnType));
    render.Body.Variables.Add(composer);
    var getBounds = getters.Single(m => m.Name == "get_Bounds");
    var boundsType = getBounds.ReturnType.Resolve();
    var setBounds = MobileNative(dialog, "vsmobile_set_minimap", module.TypeSystem.Double,
        module.TypeSystem.Double, module.TypeSystem.Double, module.TypeSystem.Double);
    var report = new List<Instruction> {
        Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Call, mode),
        Instruction.Create(OpCodes.Ldc_I4, hud), Instruction.Create(OpCodes.Bne_Un, exit),
        Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Call, module.ImportReference(getComposer)),
        Instruction.Create(OpCodes.Stloc, composer), Instruction.Create(OpCodes.Ldloc, composer),
        Instruction.Create(OpCodes.Brfalse, exit)
    };
    foreach (string name in new[] { "get_absX", "get_absY", "get_OuterWidth", "get_OuterHeight" })
    {
        report.Add(Instruction.Create(OpCodes.Ldloc, composer));
        report.Add(Instruction.Create(OpCodes.Callvirt, module.ImportReference(getBounds)));
        report.Add(Instruction.Create(OpCodes.Callvirt, module.ImportReference(
            boundsType.Methods.Single(m => m.Name == name))));
    }
    report.Add(Instruction.Create(OpCodes.Call, setBounds));
    InsertBefore(render, exit, report.ToArray());

    var manager = module.GetType("Vintagestory.GameContent.WorldMapManager");
    var takeRequest = MobileNative(manager, "vsmobile_take_map_request");
    takeRequest.ReturnType = module.TypeSystem.Int32;
    var tick = manager.Methods.Single(m => m.Name == "OnClientTick");
    var start = tick.Body.Instructions[0];
    var map = manager.Fields.Single(f => f.Name == "worldMapDlg");
    var isOpen = manager.Methods.Single(m => m.Name == "get_IsOpened");
    var openFullMap = manager.Methods.Single(m => m.Name == "OnHotKeyWorldMapDlg");
    // Run the normal map command on the client tick, outside dialog rendering.
    InsertBefore(tick, start,
        Instruction.Create(OpCodes.Call, takeRequest), Instruction.Create(OpCodes.Brfalse, start),
        Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Call, isOpen),
        Instruction.Create(OpCodes.Brfalse, start), Instruction.Create(OpCodes.Ldarg_0),
        Instruction.Create(OpCodes.Ldfld, map), Instruction.Create(OpCodes.Callvirt, mode),
        Instruction.Create(OpCodes.Ldc_I4, hud), Instruction.Create(OpCodes.Bne_Un, start),
        Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldnull),
        Instruction.Create(OpCodes.Call, openFullMap), Instruction.Create(OpCodes.Pop));
}

static void PatchTransparencyStorage(ModuleDefinition module)
{
    var beforeOit = module.GetType("Vintagestory.Client.NoObf.SystemRenderOITLayers")
        .NestedTypes.Single(t => t.Name == "BeforeOIT");
    var rebuild = beforeOit.Methods.Single(m => m.Name == "rebuild");
    foreach (var dimension in new[] { 2, 3 })
    {
        var allocate = rebuild.Body.Instructions.Single(i =>
            IsCall(i, "OpenTK.Graphics.OpenGL.GL", $"TexImage{dimension}D"));
        var oldCall = (MethodReference)allocate.Operand;
        var store = oldCall.DeclaringType.Resolve().Methods.Single(m => m.Name == $"TexStorage{dimension}D" &&
            m.Parameters.Count == dimension + 3 && m.Parameters[2].ParameterType.Name == "SizedInternalFormat");
        var shim = new MethodDefinition($"AllocateTransparency{dimension}D",
            Mono.Cecil.MethodAttributes.Private | Mono.Cecil.MethodAttributes.Static, module.TypeSystem.Void);
        foreach (var parameter in oldCall.Parameters)
            shim.Parameters.Add(new ParameterDefinition(parameter.Name, Mono.Cecil.ParameterAttributes.None, parameter.ParameterType));
        var il = shim.Body.GetILProcessor();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldc_I4_1);
        for (int n = 2; n < store.Parameters.Count; n++) il.Emit(OpCodes.Ldarg, shim.Parameters[n]);
        il.Emit(OpCodes.Call, module.ImportReference(store));
        il.Emit(OpCodes.Ret);
        beforeOit.Methods.Add(shim);
        allocate.Operand = shim;
    }
}

static void PatchLiveGraphics(ModuleDefinition module)
{
    var ssao = Find(module, "Vintagestory.Client.NoObf.GuiCompositeSettings", "onSsaoChanged");
    var defer = ssao.Body.Instructions.Single(i => i.Previous?.Operand is MethodReference
        { Name: "get_IsIngame" } && (i.OpCode == OpCodes.Brtrue || i.OpCode == OpCodes.Brtrue_S));
    defer.OpCode = OpCodes.Pop;
    defer.Operand = null;

    const string platform = "Vintagestory.Client.NoObf.ClientPlatformWindows";
    var frame = Find(module, platform, "window_RenderFrame");
    var start = frame.Body.Instructions.Single(i =>
        IsCall(i, "Vintagestory.Client.NoObf.ClientSettings", "get_Bloom")).Previous;
    var end = frame.Body.Instructions.Single(i => i.OpCode == OpCodes.Stsfld &&
        i.Operand is FieldReference { Name: "shadowmapQuality" });
    var options = frame.Body.Instructions.SkipWhile(i => i != start).TakeWhile(i => i != end.Next).ToArray();
    if (options.Length == 0 || options[^1] != end || options.Any(i =>
        i.Operand is Instruction target && !options.Contains(target)))
        throw new InvalidDataException("Unexpected render options block");

    // Settings can rebuild targets after the frame has read its effect flags.
    // Refresh the same flags before rebuilding so optional passes stay in sync.
    var refresh = new MethodDefinition("RefreshRenderOptions", Mono.Cecil.MethodAttributes.Private,
        module.TypeSystem.Void);
    frame.DeclaringType.Methods.Add(refresh);
    var load = Instruction.Create(OpCodes.Ldarg_0);
    Retarget(frame, start, load);
    InsertBefore(frame, start, load, Instruction.Create(OpCodes.Call, refresh));
    var oldBody = frame.Body.GetILProcessor();
    var newBody = refresh.Body.GetILProcessor();
    foreach (var instruction in options)
    {
        oldBody.Remove(instruction);
        newBody.Append(instruction);
    }
    newBody.Emit(OpCodes.Ret);

    var rebuild = Find(module, platform, "RebuildFrameBuffers");
    var setup = rebuild.Body.Instructions.Single(i => IsCall(i, platform, "SetupDefaultFrameBuffers")).Previous;
    InsertBefore(rebuild, setup, Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Call, refresh));
}

static void PatchMinimumGraphics(ModuleDefinition module, MethodDefinition startup, Instruction guiScale)
{
    const string settings = "Vintagestory.Client.NoObf.ClientSettings";
    var preset = module.GetType("Vintagestory.Client.GraphicsPreset");
    var minimum = preset.Fields.Single(f => f.Name == "Minimum");
    var select = Find(module, "Vintagestory.Client.NoObf.GuiCompositeSettings", "onPresetChanged");
    var first = select.Body.Instructions.Single(i => IsCall(i, settings, "set_GraphicsPresetId")).Previous.Previous;
    var last = select.Body.Instructions.Single(i => IsCall(i, settings, "set_LodBiasFar"));
    var setters = select.Body.Instructions.SkipWhile(i => i != first).TakeWhile(i => i != last.Next).ToArray();
    if (first.OpCode != OpCodes.Ldloc_0 || setters.Length == 0 || setters[^1] != last)
        throw new InvalidDataException("Unexpected graphics preset setters");
    if (first.Next.Operand is not FieldReference { Name: "PresetId" } presetId)
        throw new InvalidDataException("Unexpected graphics preset ID");
    PatchLowMemoryCaches(module, minimum, presetId);

    var apply = new MethodDefinition("ApplySettings", Mono.Cecil.MethodAttributes.Assembly
        | Mono.Cecil.MethodAttributes.Static, module.TypeSystem.Void);
    apply.Parameters.Add(new ParameterDefinition(preset));
    preset.Methods.Add(apply);
    InsertBefore(select, first, Instruction.Create(OpCodes.Ldloc_0), Instruction.Create(OpCodes.Call, apply));
    var oldBody = select.Body.GetILProcessor();
    var newBody = apply.Body.GetILProcessor();
    foreach (var instruction in setters)
    {
        oldBody.Remove(instruction);
        if (instruction.OpCode == OpCodes.Ldloc_0) instruction.OpCode = OpCodes.Ldarg_0;
        newBody.Append(instruction);
    }
    newBody.Emit(OpCodes.Ret);

    // Startup is already inside the game's new-settings branch at this point.
    InsertBefore(startup, guiScale.Next, Instruction.Create(OpCodes.Ldsfld, minimum),
        Instruction.Create(OpCodes.Call, apply), Instruction.Create(OpCodes.Ldsfld, minimum),
        Instruction.Create(OpCodes.Ldfld, preset.Fields.Single(f => f.Name == "CloudRenderMode")),
        Instruction.Create(OpCodes.Call, Find(module, settings, "set_CloudRenderMode")));

    // Keep the preset scale when the desktop code detects a wide first window.
    var setup = Find(module, "Vintagestory.Client.NoObf.ClientPlatformWindows", "SetupDefaultFrameBuffers");
    var initialResize = setup.Body.Instructions.Single(i => IsCall(i, settings, "get_IsNewSettingsFile"));
    initialResize.OpCode = OpCodes.Ldc_I4_0;
    initialResize.Operand = null;
}

static void PatchLowMemoryCaches(ModuleDefinition module, FieldReference minimum, FieldReference presetId)
{
    const string settings = "Vintagestory.Client.NoObf.ClientSettings";
    var readMode = Find(module, settings, "get_OptimizeRamMode");
    var readPreset = Find(module, settings, "get_GraphicsPresetId");
    var readEnv = module.ImportReference(typeof(Environment).GetMethod(nameof(Environment.GetEnvironmentVariable), [typeof(string)])!);
    var equal = module.ImportReference(typeof(string).GetMethod("op_Equality", [typeof(string), typeof(string)])!);
    var cacheMode = new MethodDefinition("GetResourceCacheRamMode",
        Mono.Cecil.MethodAttributes.Assembly | Mono.Cecil.MethodAttributes.Static, module.TypeSystem.Int32);
    readMode.DeclaringType.Methods.Add(cacheMode);
    var il = cacheMode.Body.GetILProcessor();
    var finish = Instruction.Create(OpCodes.Ret);
    il.Emit(OpCodes.Call, readMode);
    il.Emit(OpCodes.Dup);
    il.Emit(OpCodes.Ldc_I4_2);
    il.Emit(OpCodes.Bge, finish);
    il.Emit(OpCodes.Ldstr, "VSMOBILE_LOW_RAM");
    il.Emit(OpCodes.Call, readEnv);
    il.Emit(OpCodes.Ldstr, "1");
    il.Emit(OpCodes.Call, equal);
    il.Emit(OpCodes.Brfalse, finish);
    il.Emit(OpCodes.Call, readPreset);
    il.Emit(OpCodes.Ldsfld, minimum);
    il.Emit(OpCodes.Ldfld, presetId);
    il.Emit(OpCodes.Bne_Un, finish);
    il.Emit(OpCodes.Pop);
    il.Emit(OpCodes.Ldc_I4_2);
    il.Append(finish);

    // Use the game's lazy loading and smaller caches without changing saved
    // graphics settings or enabling its periodic forced GC on the render thread.
    foreach (var method in new[] {
        Find(module, "Vintagestory.Client.LoadedSoundNative", "Dispose"),
        Find(module, "Vintagestory.Client.NoObf.ShapeTesselatorManager", "LoadDone"),
        Find(module, "Vintagestory.Client.NoObf.SystemRenderParticles", ".ctor")
    })
    {
        var call = method.Body.Instructions.Single(i => IsCall(i, settings, "get_OptimizeRamMode"));
        call.Operand = cacheMode;
    }

    // Load ambience and weather during startup as usual. Decode the remaining
    // effects on first use, retaining the normal reuse policy on larger phones.
    var sounds = Find(module, "Vintagestory.Client.ScreenManager", "LoadSoundsSlow");
    var soundMode = sounds.Body.Instructions.Single(i => IsCall(i, settings, "get_OptimizeRamMode"));
    soundMode.OpCode = OpCodes.Ldc_I4_2;
    soundMode.Operand = null;
}

static void PatchTouchCamera(ModuleDefinition module)
{
    const string platform = "Vintagestory.Client.NoObf.ClientPlatformWindows";
    var motion = Find(module, platform, "UpdateMousePosition");
    var ignore = motion.Body.Instructions.Single(i => i.OpCode == OpCodes.Stfld &&
        i.Previous?.OpCode == OpCodes.Ldc_I4_2 &&
        i.Operand is FieldReference { Name: "ignoreGrabbedMouseMoveEvents" });
    ignore.Previous.OpCode = OpCodes.Ldc_I4_0;

    // A captured touch only supplies deltas. Moving the OS cursor as we select
    // the input mode adds a synthetic jump to the first real gesture.
    var grab = Find(module, platform, "set_MouseGrabbed");
    var recenter = grab.Body.Instructions.Single(i => i.OpCode == OpCodes.Callvirt &&
        i.Operand is MethodReference { Name: "set_MousePosition",
            DeclaringType.FullName: "OpenTK.Windowing.Desktop.NativeWindow" });
    recenter.OpCode = OpCodes.Pop;
    recenter.Operand = null;
    grab.Body.GetILProcessor().InsertAfter(recenter, Instruction.Create(OpCodes.Pop));
}

static void PatchTouchCrouch(ModuleDefinition module)
{
    var tick = Find(module, "Vintagestory.Client.NoObf.SystemPlayerControl", "OnGameTick");
    var apply = tick.Body.Instructions.Single(i => i.OpCode == OpCodes.Callvirt &&
        i.Operand is MethodReference { Name: "set_Sneak", DeclaringType.FullName: "Vintagestory.API.Common.EntityControls" });
    var allowed = apply.Previous;
    var hotkey = allowed.Previous?.Previous;
    if (allowed.OpCode != OpCodes.And || hotkey?.OpCode != OpCodes.Ldelem_U1)
        throw new InvalidDataException("Unexpected sneak input");

    // Combine the touch latch with the game's configured hotkey before its movement guard.
    var touch = MobileNative(tick.DeclaringType, "vsmobile_get_touch_crouch");
    touch.ReturnType = module.TypeSystem.Int32;
    InsertBefore(tick, hotkey.Next, Instruction.Create(OpCodes.Call, touch), Instruction.Create(OpCodes.Or));
}

static void PatchLiveLanguage(ModuleDefinition module)
{
    const string settingsType = "Vintagestory.Client.NoObf.GuiCompositeSettings";
    const string screenType = "Vintagestory.Client.ScreenManager";
    var change = Find(module, settingsType, "onLanguageChanged");
    var owner = change.DeclaringType;
    var lang = owner.Fields.Single(f => f.Name == "startupLanguage");
    var langApi = module.AssemblyResolver.Resolve(module.AssemblyReferences.Single(a => a.Name == "VintagestoryAPI"))
        .MainModule.GetType("Vintagestory.API.Config.Lang");
    MethodReference Lang(string name) => module.ImportReference(langApi.Methods.Single(m => m.Name == name));
    var getLocale = Lang("get_CurrentLocale");
    var changeLocale = Lang("ChangeLanguage");
    var setUiLanguage = MobileNative(owner, "vsmobile_set_language", module.TypeSystem.String);
    setUiLanguage.Attributes = (setUiLanguage.Attributes & ~Mono.Cecil.MethodAttributes.MemberAccessMask)
        | Mono.Cecil.MethodAttributes.Assembly;
    var getLanguage = Find(module, "Vintagestory.Client.NoObf.ClientSettings", "get_Language");
    var equals = module.ImportReference(typeof(string).GetMethod("op_Equality", [typeof(string), typeof(string)])!);
    var enqueue = Find(module, screenType, "EnqueueMainThreadTask");
    var constructor = module.ImportReference(typeof(Action).GetConstructor([typeof(object), typeof(nint)])!);

    var refresh = new MethodDefinition("RefreshAndroidLanguageOptions",
        Mono.Cecil.MethodAttributes.Private, module.TypeSystem.Void);
    owner.Methods.Add(refresh);
    var il = refresh.Body.GetILProcessor();
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Call, getLocale);
    il.Emit(OpCodes.Stfld, lang);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldc_I4_1);
    il.Emit(OpCodes.Call, Find(module, settingsType, "OnInterfaceOptions"));
    il.Emit(OpCodes.Ret);

    // Recompose after the native dropdown finishes dispatching its selection.
    var exit = change.Body.Instructions.Last();
    if (exit.OpCode != OpCodes.Ret) throw new InvalidDataException("Unexpected language callback");
    var start = Instruction.Create(OpCodes.Call, getLocale);
    Retarget(change, exit, start);
    InsertBefore(change, exit, start, Instruction.Create(OpCodes.Call, getLanguage),
        Instruction.Create(OpCodes.Call, equals), Instruction.Create(OpCodes.Brtrue, exit),
        Instruction.Create(OpCodes.Call, getLanguage), Instruction.Create(OpCodes.Call, changeLocale),
        Instruction.Create(OpCodes.Call, getLocale), Instruction.Create(OpCodes.Call, setUiLanguage),
        Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldftn, refresh),
        Instruction.Create(OpCodes.Newobj, constructor), Instruction.Create(OpCodes.Call, enqueue));

    var load = module.GetType(screenType).Methods.Single(m => m.Name == "LoadScreen" && m.Parameters.Count == 1);
    InsertBefore(load, load.Body.Instructions[0], Instruction.Create(OpCodes.Call, getLocale),
        Instruction.Create(OpCodes.Call, setUiLanguage));
}

static MethodDefinition MobileNative(TypeDefinition owner, string name, params TypeReference[] arguments)
{
    var module = owner.Module;
    var library = module.ModuleReferences.FirstOrDefault(r => r.Name == "libdnbootstrap.so");
    if (library is null)
    {
        library = new ModuleReference("libdnbootstrap.so");
        module.ModuleReferences.Add(library);
    }
    var native = new MethodDefinition(name, Mono.Cecil.MethodAttributes.Private | Mono.Cecil.MethodAttributes.Static |
        Mono.Cecil.MethodAttributes.PInvokeImpl, module.TypeSystem.Void)
    {
        PInvokeInfo = new PInvokeInfo(PInvokeAttributes.CallConvCdecl, name, library),
        ImplAttributes = Mono.Cecil.MethodImplAttributes.PreserveSig
    };
    foreach (var argument in arguments) native.Parameters.Add(new ParameterDefinition(argument));
    owner.Methods.Add(native);
    return native;
}

static void LoadAndroidNative(ModuleDefinition module, MethodDefinition load, string filename,
    string? alternateImport = null, string? alternateFilename = null)
{
    var env = module.ImportReference(typeof(Environment).GetMethod(nameof(Environment.GetEnvironmentVariable), [typeof(string)])!);
    var combine = module.ImportReference(typeof(Path).GetMethod(nameof(Path.Combine), [typeof(string), typeof(string)])!);
    var native = module.ImportReference(typeof(NativeLibrary).GetMethod(nameof(NativeLibrary.Load), [typeof(string)])!);
    load.Body = new Mono.Cecil.Cil.MethodBody(load);
    var il = load.Body.GetILProcessor();
    il.Emit(OpCodes.Ldstr, "VSMOBILE_LIB_DIR");
    il.Emit(OpCodes.Call, env);
    if (alternateImport != null && alternateFilename != null)
    {
        var equals = module.ImportReference(typeof(string).GetMethod("op_Equality", [typeof(string), typeof(string)])!);
        var defaultFile = Instruction.Create(OpCodes.Ldstr, filename);
        var combineCall = Instruction.Create(OpCodes.Call, combine);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldstr, alternateImport);
        il.Emit(OpCodes.Call, equals);
        il.Emit(OpCodes.Brfalse, defaultFile);
        il.Emit(OpCodes.Ldstr, alternateFilename);
        il.Emit(OpCodes.Br, combineCall);
        il.Append(defaultFile);
        il.Append(combineCall);
    }
    else
    {
        il.Emit(OpCodes.Ldstr, filename);
        il.Emit(OpCodes.Call, combine);
    }
    il.Emit(OpCodes.Call, native);
    il.Emit(OpCodes.Ret);
}

void Patch(string name, Action<ModuleDefinition> edit)
{
    using var resolver = new DefaultAssemblyResolver();
    foreach (string dir in new[] { game, Path.Combine(game, "Lib"), Path.Combine(game, "Mods"),
                               Path.GetDirectoryName(typeof(object).Assembly.Location)! })
        resolver.AddSearchDirectory(dir);
    using var input = AssemblyDefinition.ReadAssembly(Path.Combine(game, name),
        new ReaderParameters { InMemory = true, AssemblyResolver = resolver });
    edit(input.MainModule);
    string output = Path.Combine(stage, name);
    string temporary = output + ".pending";
    input.Write(temporary);
    using (var result = AssemblyDefinition.ReadAssembly(temporary))
        if (result.Name.FullName != input.Name.FullName) throw new InvalidDataException("Assembly identity changed");
    File.Move(temporary, output, overwrite: true);
    Console.WriteLine("Patched Android compatibility in " + name);
}

void PatchShader(string path, string anchor, string addition, bool readStaged = false)
{
    string destination = Path.Combine(stage, path);
    var shader = File.ReadAllText(readStaged ? destination : Path.Combine(game, path));
    if (shader.Split(anchor, StringSplitOptions.None).Length != 2)
        throw new InvalidDataException("Unexpected shader layout in " + path);
    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
    File.WriteAllText(destination, shader.Replace(anchor, anchor + addition, StringComparison.Ordinal));
}

static MethodDefinition Find(ModuleDefinition m, string type, string method) =>
    m.GetType(type).Methods.Single(x => x.Name == method);

static MethodReference IsAndroid(ModuleDefinition m) =>
    m.ImportReference(typeof(OperatingSystem).GetMethod(nameof(OperatingSystem.IsAndroid), Type.EmptyTypes)!);

static bool IsCall(Instruction i, string type, string name) =>
    i.OpCode == OpCodes.Call && i.Operand is MethodReference m && m.DeclaringType.FullName == type && m.Name == name;

static void InsertBefore(MethodDefinition m, Instruction before, params Instruction[] code)
{
    ExpandBranches(m);
    var il = m.Body.GetILProcessor();
    foreach (var item in code) il.InsertBefore(before, item);
}

static void Retarget(MethodDefinition method, Instruction old, Instruction replacement)
{
    foreach (var i in method.Body.Instructions)
    {
        if (i.Operand == old) i.Operand = replacement;
        if (i.Operand is Instruction[] targets)
            for (int n = 0; n < targets.Length; n++)
                if (targets[n] == old) targets[n] = replacement;
    }
}

static void ExpandBranches(MethodDefinition method)
{
    foreach (var i in method.Body.Instructions)
        i.OpCode = i.OpCode.Code switch
        {
            Code.Br_S => OpCodes.Br, Code.Brfalse_S => OpCodes.Brfalse, Code.Brtrue_S => OpCodes.Brtrue,
            Code.Beq_S => OpCodes.Beq, Code.Bge_S => OpCodes.Bge, Code.Bge_Un_S => OpCodes.Bge_Un,
            Code.Bgt_S => OpCodes.Bgt, Code.Bgt_Un_S => OpCodes.Bgt_Un, Code.Ble_S => OpCodes.Ble,
            Code.Ble_Un_S => OpCodes.Ble_Un, Code.Blt_S => OpCodes.Blt, Code.Blt_Un_S => OpCodes.Blt_Un,
            Code.Bne_Un_S => OpCodes.Bne_Un, Code.Leave_S => OpCodes.Leave, _ => i.OpCode,
        };
}
