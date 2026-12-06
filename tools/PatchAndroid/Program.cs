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
    PatchMinimumTerrainCulling(module);
    PatchMeshPoolDrawGroups(module);
    PatchMeshPoolOffsets(module);
    PatchMeshPoolFragmentation(module);
    PatchMeshPoolRemoval(module);
    PatchMeshRecycler(module);
    PatchChunkMeshSnapshots(module);
    PatchSortableChunkQueue(module);
    PatchPrimitiveArraySerialization(module);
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
    PatchDynamicLightSelection(module);
    PatchAndroidViewDistance(module);
    PatchAndroidMemoryPressure(module);
    PatchChunkCompressionScan(module);
    PatchChunkLockBackoff(module);
    PatchChunkUploadBudget(module);
    PatchNearbyChunkPriority(module);
    UseCachedUploadPose(module);
    UseChunkMeshSnapshots(module);
    PatchChunkDecorScratch(module);
    ReuseChunkPoolLocationList(module);
    ReuseNearbyEntityList(module);

    PatchTouchUi(module);
    ReuseDialogFrameSnapshot(module);
    PatchWorldReturn(module);
    PatchBackgroundSave(module);
    DeferBlockEntityWriter(module);
    PatchAndroidBackgroundPause(module);
    PatchCreativeSearch(module);
    SkipDisabledServerProfiling(module);
    PatchTouchCamera(module);
    PatchTouchCrouch(module);
    PatchLiveLanguage(module);
    const string projectUrl = "https://github.com/Dimasick-git/Vintage-Story-Android";
    PatchMainMenuContacts(module, projectUrl);
    PatchLocalWelcomeMessage(module, projectUrl);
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

ReplaceShaderRange("assets/game/shaders/chunkliquid.vsh", "\tfloat x = mod(waterStillCounter", "\tfragWorldPos =", """
	waterStillCounterOff = 1.0;
	if ((waterFlagsIn & 2) != 0) {
		float x = mod(waterStillCounter + length(worldPos.xz + playerpos.xz) * 0.3333333, 2.0);
		waterStillCounterOff = smoothstep(0.0, 1.0, abs(x - 1.0));
	}

""" + "\n");

ReplaceShaderRange("assets/game/shaders/chunkliquid.fsh", "\t} else {\n\t\t// Needs to be rewritten", "\ttexColor = getColorMapped", """
	} else if ((waterFlags & 2) == 0) {
		texColor = texture(terrainTex, uv);
	} else {
		vec2 uvxOffset = clamp(blockTextureSize - uvSize, 1.0 / textureAtlasSize,
			blockTextureSize - 1.0 / textureAtlasSize);
		texColor = texture(terrainTex, uv) * waterStillCounterOff +
			(1.0 - waterStillCounterOff) * texture(terrainTex, uvBase + uvxOffset);
	}

""" + "\n");

ReplaceShaderRange("assets/game/shaders/chunkliquid.fsh", "\t\tfloat ownDepth = linearDepth(gl_FragCoord.z);", "\t\tif (isLava) {", """
		float diffTotal = 0.0;
		// The foam contribution is zero on faces that do not point upward.
		if (fragNormal.y > 0.0) {
			float ownDepth = linearDepth(gl_FragCoord.z);
			const int range = 2;
			for (int dx = -range; dx <= range; dx++) {
				for (int dy = -range; dy <= range; dy++) {
					float diff = ownDepth - linearDepth(texture(depthTex,
						vec2(x + float(dx) / frameSize.x, y + float(dy) / frameSize.y)).x);
					if (diff < 0.001) diffTotal += abs(diff);
				}
			}
			diffTotal = min(diffTotal / float(4 * range * range), -vn / 10.0 + 0.05);
		}

""" + "\n", readStaged: true);

ReplaceShaderRange("assets/game/shaders/transparentcompose.fsh", "    vec4 k = vec4(0.0);", "    outColor", """
    vec4 k = vec4(0.0);
    if (any(notEqual(reveal.xyz, vec3(0.0)))) {
        ivec2 pixel = ivec2(gl_FragCoord.xy);
        vec4 first = texelFetch(OITaccumulation, ivec3(pixel, 0), 0);
        vec4 second = texelFetch(OITaccumulation, ivec3(pixel, 1), 0);
        vec4 third = texelFetch(OITaccumulation, ivec3(pixel, 2), 0);
        vec3 alpha = reveal.xyz * vec3(1.0, 1.0 - reveal.x, (1.0 - reveal.x) * (1.0 - reveal.y));
        vec3 accumWeight = vec3(first.w, second.w, third.w);
        vec3 threshold = vec3(0.0001);
        vec3 scale = alpha * step(threshold, accumWeight) / max(threshold, accumWeight);
        k = vec4(first.xyz * scale.x + second.xyz * scale.y + third.xyz * scale.z,
            alpha.x + alpha.y + alpha.z);
    }

""" + "\n");

ReplaceShaderRange("assets/game/shaders/final.fsh", "\tvec3 hsl = rgb2hsl(color.rgb);", "\tcolor.rgb *= brightnessLevel;", """
	float low = min(min(color.r, color.g), color.b);
	float high = max(max(color.r, color.g), color.b);
	if (minlight == 0.0 && maxlight == 1.0 && minsat == 0.0 && maxsat == 1.0 &&
	    low >= 0.0 && high <= 1.0 && gammaLevel > 0.0) {
		// Lighting changes the width and center of the RGB range, preserving hue.
		float sum = high + low;
		float lightness = sum * 0.5;
		float corrected = pow(lightness, 1.0 / gammaLevel);
		float oldRange = max(min(sum, 2.0 - sum), 0.0000000001);
		float newRange = 2.0 * min(corrected, 1.0 - corrected);
		color.rgb = clamp(vec3(corrected) + (color.rgb - vec3(lightness)) * (newRange / oldRange), 0.0, 1.0);
	} else {
		vec3 hsl = rgb2hsl(color.rgb);
		float lightRange = maxlight - minlight;
		float satRange = maxsat - minsat;
		hsl.z = pow((clamp(hsl.z, minlight, maxlight) - minlight) / lightRange, 1.0 / gammaLevel);
		hsl.y = pow((clamp(hsl.y, minsat, maxsat) - minsat) / satRange, 1.0);
		color.rgb = hsl2rgb(hsl);
	}
	if (extraGamma != 1.0) color.rgb = pow(color.rgb, vec3(1.0 / extraGamma));
""" + "\n");

ReplaceShaderRange("assets/game/shaders/final.fsh", "\t// Sepia", "\tcolor.rgb = color.rgb * (contrastLevel+1)", """
	if (sepiaLevel != 0.0) {
		vec3 sepia = vec3(
			(color.r * 0.393) + (color.g * 0.769) + (color.b * 0.189),
			(color.r * 0.349) + (color.g * 0.686) + (color.b * 0.168),
			(color.r * 0.272) + (color.g * 0.534) + (color.b * 0.131)
		) * 0.85;
		color.rgb = mix(color.rgb, sepia, sepiaLevel);
	}

""" + "\n", readStaged: true);

Patch("Mods/VSEssentials.dll", PatchMinimapTouch);
Patch("Mods/VSSurvivalMod.dll", PatchHandbookWork);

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

static void PatchMinimumTerrainCulling(ModuleDefinition module)
{
    const string type = "Vintagestory.API.Client.FrustumCulling";
    var range = Find(module, type, "InFrustumAndRange");
    var frustum = range.DeclaringType;
    var limit = frustum.Fields.Single(f => f.Name == "ViewDistanceSq");
    var setLimit = Find(module, type, "UpdateViewDistance").Body.Instructions
        .Single(i => i.OpCode == OpCodes.Stfld && i.Operand == limit);
    if (setLimit.Previous.OpCode != OpCodes.Add || setLimit.Previous.Previous.Operand is not int padding)
        throw new InvalidDataException("Unexpected view distance padding");
    const int minimumDistance = 32;
    var player = frustum.Fields.Single(f => f.Name == "playerPos");
    var bounds = range.Parameters[0].ParameterType.Resolve();
    var point = player.FieldType.Resolve();
    var abs = module.ImportReference(typeof(Math).GetMethod(nameof(Math.Abs), [typeof(double)])!);
    var max = module.ImportReference(typeof(Math).GetMethod(nameof(Math.Max), [typeof(double), typeof(double)])!);
    var test = new MethodDefinition("IntersectsMinimumView", Mono.Cecil.MethodAttributes.Private, module.TypeSystem.Boolean);
    test.Parameters.Add(new ParameterDefinition("bounds", Mono.Cecil.ParameterAttributes.None, bounds));
    frustum.Methods.Add(test);
    var il = test.Body.GetILProcessor();

    // The radius stored on a terrain pool is sqrt(3)/2 times the box width.
    // At the short setting, keep a chunk intersecting the view circle even if
    // its center is beyond the circle. The server streaming radius is unchanged.
    foreach (var (center, extent, coordinate) in new[] { ("x", "radius", "X"), ("z", "radiusZ", "Z") })
    {
        il.Emit(OpCodes.Ldarga_S, test.Parameters[0]);
        il.Emit(OpCodes.Ldfld, bounds.Fields.Single(f => f.Name == center));
        il.Emit(OpCodes.Conv_R8);
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, player);
        il.Emit(OpCodes.Ldfld, point.Fields.Single(f => f.Name == coordinate));
        il.Emit(OpCodes.Conv_R8);
        il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Call, abs);
        il.Emit(OpCodes.Ldarga_S, test.Parameters[0]);
        il.Emit(OpCodes.Ldfld, bounds.Fields.Single(f => f.Name == extent));
        il.Emit(OpCodes.Conv_R8);
        il.Emit(OpCodes.Ldc_R8, 1 / Math.Sqrt(3));
        il.Emit(OpCodes.Mul);
        il.Emit(OpCodes.Sub);
        il.Emit(OpCodes.Ldc_R8, 0.0);
        il.Emit(OpCodes.Call, max);
        il.Emit(OpCodes.Dup);
        il.Emit(OpCodes.Mul);
    }
    il.Emit(OpCodes.Add);
    il.Emit(OpCodes.Ldc_R8, (double)(minimumDistance * minimumDistance));
    il.Emit(OpCodes.Cgt_Un);
    il.Emit(OpCodes.Ldc_I4_0);
    il.Emit(OpCodes.Ceq);
    il.Emit(OpCodes.Ret);

    var checks = range.Body.Instructions.Where(i => i.OpCode == OpCodes.Ldfld && i.Operand == limit).ToArray();
    if (checks.Length != 2 || checks.Any(i => i.Next.OpCode != OpCodes.Conv_R8 ||
        i.Next.Next.OpCode != OpCodes.Clt || i.Next.Next.Next.OpCode != OpCodes.Ret))
        throw new InvalidDataException("Unexpected view distance comparison");
    foreach (var field in checks)
    {
        var result = field.Next.Next.Next;
        InsertBefore(range, result, Instruction.Create(OpCodes.Dup), Instruction.Create(OpCodes.Brtrue, result),
            Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldfld, limit),
            Instruction.Create(OpCodes.Ldc_I4, minimumDistance * minimumDistance + padding),
            Instruction.Create(OpCodes.Bne_Un, result), Instruction.Create(OpCodes.Pop),
            Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldarg_1), Instruction.Create(OpCodes.Call, test));
    }

    var calculation = frustum.Methods.Single(m => m.Name == "CalcFrustumEquations" && m.Parameters.Count == 3);
    var create = calculation.Body.Instructions.Single(i => IsCall(i, "Vintagestory.API.MathTools.Mat4d", "Create"));
    var allocate = (MethodReference)create.Operand;
    var buffer = new FieldDefinition("viewProjectionScratch", Mono.Cecil.FieldAttributes.Private | Mono.Cecil.FieldAttributes.InitOnly,
        allocate.ReturnType);
    frustum.Fields.Add(buffer);
    var constructor = Find(module, type, ".ctor");
    InsertBefore(constructor, constructor.Body.Instructions.Last(),
        Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Call, allocate), Instruction.Create(OpCodes.Stfld, buffer));
    create.OpCode = OpCodes.Ldarg_0;
    create.Operand = null;
    calculation.Body.GetILProcessor().InsertAfter(create, Instruction.Create(OpCodes.Ldfld, buffer));
}

static void PatchMeshPoolDrawGroups(ModuleDefinition module)
{
    const string type = "Vintagestory.API.Client.MeshDataPool";
    var pool = module.GetType(type);
    var groupCount = pool.Fields.Single(f => f.Name == "indicesGroupsCount");
    var starts = pool.Fields.Single(f => f.Name == "indicesStartsByte");
    var sizes = pool.Fields.Single(f => f.Name == "indicesSizes");
    var append = new MethodDefinition("AppendTriangleGroup", Mono.Cecil.MethodAttributes.Private, module.TypeSystem.Void);
    append.Parameters.Add(new ParameterDefinition("startByte", Mono.Cecil.ParameterAttributes.None, module.TypeSystem.Int32));
    append.Parameters.Add(new ParameterDefinition("indexCount", Mono.Cecil.ParameterAttributes.None, module.TypeSystem.Int32));
    var group = new VariableDefinition(module.TypeSystem.Int32);
    var previousSize = new VariableDefinition(module.TypeSystem.Int32);
    append.Body.Variables.Add(group);
    append.Body.Variables.Add(previousSize);
    pool.Methods.Add(append);

    var il = append.Body.GetILProcessor();
    var newGroup = Instruction.Create(OpCodes.Ldarg_0);
    var done = Instruction.Create(OpCodes.Ret);
    il.Emit(OpCodes.Ldarg_2);
    il.Emit(OpCodes.Brfalse, done);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldfld, groupCount);
    il.Emit(OpCodes.Stloc, group);
    il.Emit(OpCodes.Ldloc, group);
    il.Emit(OpCodes.Brfalse, newGroup);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldfld, sizes);
    il.Emit(OpCodes.Ldloc, group);
    il.Emit(OpCodes.Ldc_I4_1);
    il.Emit(OpCodes.Sub);
    il.Emit(OpCodes.Ldelem_I4);
    il.Emit(OpCodes.Stloc, previousSize);
    il.Emit(OpCodes.Ldloc, previousSize);
    il.Emit(OpCodes.Ldc_I4_3);
    il.Emit(OpCodes.Rem);
    il.Emit(OpCodes.Brtrue, newGroup);
    il.Emit(OpCodes.Ldarg_2);
    il.Emit(OpCodes.Ldc_I4_3);
    il.Emit(OpCodes.Rem);
    il.Emit(OpCodes.Brtrue, newGroup);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldfld, starts);
    il.Emit(OpCodes.Ldloc, group);
    il.Emit(OpCodes.Ldc_I4_1);
    il.Emit(OpCodes.Sub);
    il.Emit(OpCodes.Ldc_I4_2);
    il.Emit(OpCodes.Mul);
    il.Emit(OpCodes.Ldelem_I4);
    il.Emit(OpCodes.Ldloc, previousSize);
    il.Emit(OpCodes.Ldc_I4_4);
    il.Emit(OpCodes.Mul);
    il.Emit(OpCodes.Add);
    il.Emit(OpCodes.Ldarg_1);
    il.Emit(OpCodes.Bne_Un, newGroup);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldfld, sizes);
    il.Emit(OpCodes.Ldloc, group);
    il.Emit(OpCodes.Ldc_I4_1);
    il.Emit(OpCodes.Sub);
    il.Emit(OpCodes.Ldloc, previousSize);
    il.Emit(OpCodes.Ldarg_2);
    il.Emit(OpCodes.Add);
    il.Emit(OpCodes.Stelem_I4);
    il.Emit(OpCodes.Ret);
    il.Append(newGroup);
    il.Emit(OpCodes.Ldfld, starts);
    il.Emit(OpCodes.Ldloc, group);
    il.Emit(OpCodes.Ldc_I4_2);
    il.Emit(OpCodes.Mul);
    il.Emit(OpCodes.Ldarg_1);
    il.Emit(OpCodes.Stelem_I4);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldfld, sizes);
    il.Emit(OpCodes.Ldloc, group);
    il.Emit(OpCodes.Ldarg_2);
    il.Emit(OpCodes.Stelem_I4);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldloc, group);
    il.Emit(OpCodes.Ldc_I4_1);
    il.Emit(OpCodes.Add);
    il.Emit(OpCodes.Stfld, groupCount);
    il.Append(done);

    // MeshDataPool allocates triangle lists and stores byte offsets in pairs
    // of Int32 for the 64-bit GL pointer array. Merge ranges only when touching.
    foreach (string name in new[] { "FrustumCull", "SetFullyVisible" })
    {
        var method = Find(module, type, name);
        var start = method.Body.Instructions.Single(i => i.OpCode == OpCodes.Ldfld && i.Operand == starts).Previous;
        var end = method.Body.Instructions.SkipWhile(i => i != start).Where(i => i.OpCode == OpCodes.Stelem_I4).Skip(1).First();
        var increment = method.Body.Instructions.Last(i => i.OpCode == OpCodes.Stfld && i.Operand == groupCount);
        var oldIncrement = increment.Previous.Previous.Previous.Previous.Previous;
        var open = method.Body.Instructions.SkipWhile(i => i != start).TakeWhile(i => i != end.Next).ToArray();
        var oldCount = method.Body.Instructions.SkipWhile(i => i != oldIncrement).TakeWhile(i => i != increment.Next).ToArray();
        var indicesStart = (FieldReference)open.Single(i => i.Operand is FieldReference { Name: "IndicesStart" }).Operand;
        if (start.OpCode != OpCodes.Ldarg_0 || end.Previous.OpCode != OpCodes.Ldloc_2 ||
            oldCount.Length != 6 || oldIncrement.OpCode != OpCodes.Ldarg_0)
            throw new InvalidDataException("Unexpected mesh draw group layout");
        var load = Instruction.Create(OpCodes.Ldarg_0);
        Retarget(method, start, load);
        InsertBefore(method, start, load, Instruction.Create(OpCodes.Ldloc_1), Instruction.Create(OpCodes.Ldfld, indicesStart),
            Instruction.Create(OpCodes.Ldc_I4_4), Instruction.Create(OpCodes.Mul),
            Instruction.Create(OpCodes.Ldloc_2), Instruction.Create(OpCodes.Call, append));
        var body = method.Body.GetILProcessor();
        foreach (var instruction in open.Concat(oldCount)) body.Remove(instruction);
    }
}

static void PatchMeshPoolOffsets(ModuleDefinition module)
{
    var pool = module.GetType("Vintagestory.API.Client.MeshDataPool");
    var insert = pool.Methods.Single(m => m.Name == "InsertAt");
    ExpandBranches(insert);
    var il = insert.Body.GetILProcessor();
    using var patcher = ModuleDefinition.ReadModule(typeof(MeshPoolOffsets).Assembly.Location);
    var implementation = patcher.GetType(nameof(MeshPoolOffsets));

    void ReplaceLoop(string countName, string arrayName, string operation, params Instruction[] offsets)
    {
        var count = insert.Body.Instructions.Single(i => i.OpCode == OpCodes.Ldfld &&
            i.Operand is FieldReference f && f.Name == countName && i.Next.OpCode == OpCodes.Blt);
        var end = count.Next;
        var entry = (Instruction)end.Operand;
        var start = entry.Previous.Previous.Previous;
        if (start.OpCode != OpCodes.Ldc_I4_0 || entry.Previous.OpCode != OpCodes.Br)
            throw new InvalidDataException("Unexpected mesh coordinate loop " + countName);
        var loop = insert.Body.Instructions.SkipWhile(i => i != start).TakeWhile(i => i != end.Next).ToArray();
        var array = loop.First(i => i.OpCode == OpCodes.Ldfld && i.Operand is FieldReference f && f.Name == arrayName);
        var helper = CopyMethod(implementation.Methods.Single(m => m.Name == operation), pool,
            operation, Mono.Cecil.MethodAttributes.Private);
        var load = Instruction.Create(OpCodes.Ldarg_2);
        Retarget(insert, start, load);
        var call = new[] { load, Instruction.Create(OpCodes.Ldfld, (FieldReference)array.Operand),
            Instruction.Create(OpCodes.Ldarg_2), Instruction.Create(OpCodes.Ldfld, (FieldReference)count.Operand) };
        InsertBefore(insert, start, call.Concat(offsets).Append(Instruction.Create(OpCodes.Call, helper)).ToArray());
        foreach (var instruction in loop) il.Remove(instruction);
    }

    ReplaceLoop("IndicesCount", "Indices", nameof(MeshPoolOffsets.RebaseIndices),
        Instruction.Create(OpCodes.Ldarg, insert.Parameters.Single(p => p.Name == "vertexPosition")));
    ReplaceLoop("VerticesCount", "xyz", nameof(MeshPoolOffsets.TranslateVertices),
        Instruction.Create(OpCodes.Ldloc_2), Instruction.Create(OpCodes.Ldloc_3),
        Instruction.Create(OpCodes.Ldloc, insert.Body.Variables[4]));
}

static MethodDefinition CopyMethod(MethodDefinition source, TypeDefinition owner, string name, Mono.Cecil.MethodAttributes access)
{
    if (source.Body.HasExceptionHandlers) throw new InvalidDataException("Cannot copy handler blocks in " + source.FullName);
    var module = owner.Module;
    var attributes = access | (source.IsStatic ? Mono.Cecil.MethodAttributes.Static : 0);
    var target = new MethodDefinition(name, attributes, module.ImportReference(source.ReturnType));
    owner.Methods.Add(target);
    foreach (var parameter in source.Parameters)
        target.Parameters.Add(new ParameterDefinition(parameter.Name, parameter.Attributes, module.ImportReference(parameter.ParameterType)));
    foreach (var local in source.Body.Variables)
        target.Body.Variables.Add(new VariableDefinition(module.ImportReference(local.VariableType)));
    target.Body.InitLocals = source.Body.InitLocals;
    var instructions = source.Body.Instructions.ToDictionary(i => i, _ => Instruction.Create(OpCodes.Nop));
    foreach (var input in source.Body.Instructions)
    {
        var output = instructions[input];
        output.OpCode = input.OpCode;
        output.Operand = input.Operand switch
        {
            Instruction branch => instructions[branch],
            MethodReference method => module.ImportReference(method),
            FieldReference field => module.ImportReference(field),
            TypeReference type => module.ImportReference(type),
            ParameterDefinition parameter => target.Parameters[parameter.Index],
            VariableDefinition local => target.Body.Variables[local.Index],
            null or sbyte or int or float or double => input.Operand,
            _ => throw new InvalidDataException("Unexpected instruction in " + source.FullName + ": " + input)
        };
        target.Body.Instructions.Add(output);
    }
    return target;
}

static void PatchMeshPoolFragmentation(ModuleDefinition module)
{
    var pool = module.GetType("Vintagestory.API.Client.MeshDataPool");
    var calculate = pool.Methods.Single(m => m.Name == "CalcFragmentation");
    var insert = pool.Methods.Single(m => m.Name == "InsertAt");
    var remove = pool.Methods.Single(m => m.Name == "RemoveLocation");
    var squeeze = pool.Methods.Single(m => m.Name == "TrySqueezeInbetween");
    var locations = pool.Fields.Single(f => f.Name == "poolLocations");
    var vertexLimit = pool.Fields.Single(f => f.Name == "verticesPosition");
    var used = pool.Fields.Single(f => f.Name == "UsedVertices");
    var fragmentation = pool.Fields.Single(f => f.Name == "CurrentFragmentation");
    var range = module.GetType("Vintagestory.API.Client.ModelDataPoolLocation");
    var rangeStart = range.Fields.Single(f => f.Name == "VerticesStart");
    var rangeEnd = range.Fields.Single(f => f.Name == "VerticesEnd");
    var meshSize = (FieldReference)squeeze.Body.Instructions.Single(i => i.Operand is FieldReference { Name: "VerticesCount" }).Operand;
    var listCalls = squeeze.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>().ToArray();
    var getCount = listCalls.Single(m => m.Name == "get_Count");
    var getItem = listCalls.Single(m => m.Name == "get_Item");
    var storedVertices = new FieldDefinition("verticesInLocations", Mono.Cecil.FieldAttributes.Private, module.TypeSystem.Int32);
    pool.Fields.Add(storedVertices);

    var appendStats = insert.Body.Instructions.Single(i => i.Operand is MethodReference { Name: "CalcFragmentation" });
    var removeStats = remove.Body.Instructions.Single(i => i.Operand is MethodReference { Name: "CalcFragmentation" });
    calculate.Parameters.Add(new ParameterDefinition("vertexDelta", Mono.Cecil.ParameterAttributes.None, module.TypeSystem.Int32));
    appendStats.Operand = calculate;
    removeStats.Operand = calculate;
    InsertBefore(insert, appendStats, Instruction.Create(OpCodes.Ldarg_2), Instruction.Create(OpCodes.Ldfld, meshSize));
    InsertBefore(remove, removeStats, Instruction.Create(OpCodes.Ldarg_1), Instruction.Create(OpCodes.Ldfld, rangeStart),
        Instruction.Create(OpCodes.Ldarg_1), Instruction.Create(OpCodes.Ldfld, rangeEnd), Instruction.Create(OpCodes.Sub));

    // The private list contains non-overlapping ranges in buffer order. Its
    // last end minus the occupied vertices is the exact sum of interior gaps.
    calculate.Body.ExceptionHandlers.Clear();
    calculate.Body.Variables.Clear();
    calculate.Body.Instructions.Clear();
    var il = calculate.Body.GetILProcessor();
    var nonempty = Instruction.Create(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Dup);
    il.Emit(OpCodes.Ldfld, storedVertices);
    il.Emit(OpCodes.Ldarg_1);
    il.Emit(OpCodes.Add);
    il.Emit(OpCodes.Stfld, storedVertices);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldfld, vertexLimit);
    il.Emit(OpCodes.Brtrue, nonempty);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldc_I4_0);
    il.Emit(OpCodes.Stfld, used);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldc_R4, 0f);
    il.Emit(OpCodes.Stfld, fragmentation);
    il.Emit(OpCodes.Ret);
    il.Append(nonempty);
    il.Emit(OpCodes.Dup);
    il.Emit(OpCodes.Ldfld, storedVertices);
    il.Emit(OpCodes.Stfld, used);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldfld, locations);
    il.Emit(OpCodes.Dup);
    il.Emit(OpCodes.Callvirt, getCount);
    il.Emit(OpCodes.Ldc_I4_1);
    il.Emit(OpCodes.Sub);
    il.Emit(OpCodes.Callvirt, getItem);
    il.Emit(OpCodes.Ldfld, rangeEnd);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldfld, storedVertices);
    il.Emit(OpCodes.Sub);
    il.Emit(OpCodes.Conv_R4);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldfld, vertexLimit);
    il.Emit(OpCodes.Conv_R4);
    il.Emit(OpCodes.Div);
    il.Emit(OpCodes.Stfld, fragmentation);
    il.Emit(OpCodes.Ret);

    // If even all free vertices together cannot fit this mesh, inspecting
    // individual holes cannot find a fit. Keep the allocator's strict limit.
    var search = squeeze.Body.Instructions[0];
    InsertBefore(squeeze, search, Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldfld, vertexLimit),
        Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldfld, storedVertices), Instruction.Create(OpCodes.Sub),
        Instruction.Create(OpCodes.Ldarg_2), Instruction.Create(OpCodes.Ldfld, meshSize), Instruction.Create(OpCodes.Bgt, search),
        Instruction.Create(OpCodes.Ldnull), Instruction.Create(OpCodes.Ret));
}

static void PatchMeshPoolRemoval(ModuleDefinition module)
{
    var pool = module.GetType("Vintagestory.API.Client.MeshDataPool");
    var remove = pool.Methods.Single(m => m.Name == "RemoveLocation");
    var listRemove = remove.Body.Instructions.Single(i => i.OpCode == OpCodes.Callvirt &&
        i.Operand is MethodReference { Name: "Remove" });
    var original = (MethodReference)listRemove.Operand;
    var getItem = remove.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>().First(m => m.Name == "get_Item");
    var getCount = remove.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>().First(m => m.Name == "get_Count");
    var range = remove.Parameters[0].ParameterType;
    var indexStart = range.Resolve().Fields.Single(f => f.Name == "IndicesStart");
    var removeAt = new MethodReference("RemoveAt", module.TypeSystem.Void, original.DeclaringType) { HasThis = true };
    removeAt.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
    var lookup = new MethodDefinition("RemoveOrderedLocation",
        Mono.Cecil.MethodAttributes.Private | Mono.Cecil.MethodAttributes.Static, module.TypeSystem.Boolean);
    lookup.Parameters.Add(new ParameterDefinition("locations", Mono.Cecil.ParameterAttributes.None, original.DeclaringType));
    lookup.Parameters.Add(new ParameterDefinition("location", Mono.Cecil.ParameterAttributes.None, range));
    pool.Methods.Add(lookup);

    var low = new VariableDefinition(module.TypeSystem.Int32);
    var high = new VariableDefinition(module.TypeSystem.Int32);
    var middle = new VariableDefinition(module.TypeSystem.Int32);
    var key = new VariableDefinition(module.TypeSystem.Int32);
    var candidate = new VariableDefinition(range);
    foreach (var local in new[] { low, high, middle, key, candidate }) lookup.Body.Variables.Add(local);
    var il = lookup.Body.GetILProcessor();
    var fallback = Instruction.Create(OpCodes.Ldarg_0);
    var next = Instruction.Create(OpCodes.Ldloc, low);
    var found = Instruction.Create(OpCodes.Ldarg_0);
    var goLeft = Instruction.Create(OpCodes.Ldloc, middle);
    il.Emit(OpCodes.Ldc_I4_0);
    il.Emit(OpCodes.Stloc, low);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Callvirt, getCount);
    il.Emit(OpCodes.Ldc_I4_1);
    il.Emit(OpCodes.Sub);
    il.Emit(OpCodes.Stloc, high);
    il.Emit(OpCodes.Ldarg_1);
    il.Emit(OpCodes.Ldfld, indexStart);
    il.Emit(OpCodes.Stloc, key);
    il.Append(next);
    il.Emit(OpCodes.Ldloc, high);
    il.Emit(OpCodes.Bgt, fallback);
    il.Emit(OpCodes.Ldloc, low);
    il.Emit(OpCodes.Ldloc, high);
    il.Emit(OpCodes.Add);
    il.Emit(OpCodes.Ldc_I4_1);
    il.Emit(OpCodes.Shr_Un);
    il.Emit(OpCodes.Stloc, middle);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldloc, middle);
    il.Emit(OpCodes.Callvirt, getItem);
    il.Emit(OpCodes.Stloc, candidate);
    il.Emit(OpCodes.Ldloc, candidate);
    il.Emit(OpCodes.Ldarg_1);
    il.Emit(OpCodes.Beq, found);
    il.Emit(OpCodes.Ldloc, candidate);
    il.Emit(OpCodes.Ldfld, indexStart);
    il.Emit(OpCodes.Ldloc, key);
    il.Emit(OpCodes.Beq, fallback);
    il.Emit(OpCodes.Ldloc, candidate);
    il.Emit(OpCodes.Ldfld, indexStart);
    il.Emit(OpCodes.Ldloc, key);
    il.Emit(OpCodes.Bgt, goLeft);
    il.Emit(OpCodes.Ldloc, middle);
    il.Emit(OpCodes.Ldc_I4_1);
    il.Emit(OpCodes.Add);
    il.Emit(OpCodes.Stloc, low);
    il.Emit(OpCodes.Br, next);
    il.Append(goLeft);
    il.Emit(OpCodes.Ldc_I4_1);
    il.Emit(OpCodes.Sub);
    il.Emit(OpCodes.Stloc, high);
    il.Emit(OpCodes.Br, next);
    il.Append(found);
    il.Emit(OpCodes.Ldloc, middle);
    il.Emit(OpCodes.Callvirt, removeAt);
    il.Emit(OpCodes.Ldc_I4_1);
    il.Emit(OpCodes.Ret);

    // Empty ranges can share an index offset. Keep the original reference
    // lookup when a key is ambiguous or was not found.
    il.Append(fallback);
    il.Emit(OpCodes.Ldarg_1);
    il.Emit(OpCodes.Callvirt, original);
    il.Emit(OpCodes.Ret);
    listRemove.OpCode = OpCodes.Call;
    listRemove.Operand = lookup;
}

static void PatchMeshRecycler(ModuleDefinition module)
{
    const string type = "Vintagestory.API.Client.MeshDataRecycler";
    var recycler = module.GetType(type);
    var constructor = Find(module, type, ".ctor");
    var take = Find(module, type, "TryGet");
    var add = Find(module, type, "TryAdd");
    var evict = Find(module, type, "RemoveOldest");
    var recycle = Find(module, type, "DoRecycling");
    var keys = recycler.Fields.Single(f => f.Name == "keysAccessor");
    var limit = new FieldDefinition("retainedQuadLimit", Mono.Cecil.FieldAttributes.Private |
        Mono.Cecil.FieldAttributes.InitOnly, module.TypeSystem.Int32);
    var retained = new FieldDefinition("retainedQuads", Mono.Cecil.FieldAttributes.Private, module.TypeSystem.Int32);
    recycler.Fields.Add(limit);
    recycler.Fields.Add(retained);

    var lookup = constructor.Body.Instructions.Single(i => i.OpCode == OpCodes.Stfld && i.Operand == keys);
    var gameAssigned = constructor.Body.Instructions.Single(i => i.OpCode == OpCodes.Stfld &&
        i.Operand is FieldReference { Name: "game" });
    if (lookup.Next.OpCode != OpCodes.Ret) throw new InvalidDataException("Unexpected recycler constructor");
    var done = lookup.Next;
    var ctorIl = constructor.Body.GetILProcessor();
    var oldLookup = constructor.Body.Instructions.SkipWhile(i => i != gameAssigned.Next).TakeWhile(i => i != done).ToArray();
    foreach (var i in oldLookup) ctorIl.Remove(i);
    var environment = module.ImportReference(typeof(Environment).GetMethod(nameof(Environment.GetEnvironmentVariable), [typeof(string)])!);
    var equal = module.ImportReference(typeof(string).GetMethod("op_Equality", [typeof(string), typeof(string)])!);
    InsertBefore(constructor, done, Instruction.Create(OpCodes.Ldstr, "VSMOBILE_LOW_RAM"),
        Instruction.Create(OpCodes.Call, environment), Instruction.Create(OpCodes.Ldstr, "1"),
        Instruction.Create(OpCodes.Call, equal), Instruction.Create(OpCodes.Brfalse, done),
        Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldc_I4, 360_000), Instruction.Create(OpCodes.Stfld, limit));

    // Keep the existing cache size selection, but use the public list API
    // to find the first adequate size without reflecting into .NET internals.
    var readKeys = take.Body.Instructions.Single(i => i.OpCode == OpCodes.Ldfld && i.Operand == keys).Previous;
    var binarySearch = take.Body.Instructions.Single(i => IsCall(i, "System.Array", "BinarySearch"));
    var complemented = binarySearch.Next.Next.Next.Next.Next.Next;
    if (complemented.OpCode != OpCodes.Not) throw new InvalidDataException("Unexpected recycler insertion index");
    var checkIndex = complemented.Next.Next;
    if (checkIndex.OpCode != OpCodes.Ldloc_0 || checkIndex.Next.OpCode != OpCodes.Ldarg_1)
        throw new InvalidDataException("Unexpected recycler binary search");
    var count = (MethodReference)take.Body.Instructions[1].Operand;
    var getKey = (MethodReference)take.Body.Instructions.Single(i => i.Operand is MethodReference { Name: "GetKeyAtIndex" }).Operand;
    var high = new VariableDefinition(module.TypeSystem.Int32);
    var middle = new VariableDefinition(module.TypeSystem.Int32);
    take.Body.Variables.Add(high);
    take.Body.Variables.Add(middle);
    var initialize = Instruction.Create(OpCodes.Ldc_I4_0);
    var loop = Instruction.Create(OpCodes.Ldloc_0);
    var shrink = Instruction.Create(OpCodes.Ldloc, middle);
    var oldSearch = take.Body.Instructions.SkipWhile(i => i != readKeys).TakeWhile(i => i != checkIndex).ToArray();
    Retarget(take, readKeys, initialize);
    InsertBefore(take, readKeys, initialize, Instruction.Create(OpCodes.Stloc_0), Instruction.Create(OpCodes.Ldarg_1),
        Instruction.Create(OpCodes.Callvirt, count), Instruction.Create(OpCodes.Stloc, high), loop,
        Instruction.Create(OpCodes.Ldloc, high), Instruction.Create(OpCodes.Bge, checkIndex),
        Instruction.Create(OpCodes.Ldloc_0), Instruction.Create(OpCodes.Ldloc, high), Instruction.Create(OpCodes.Add),
        Instruction.Create(OpCodes.Ldc_I4_1), Instruction.Create(OpCodes.Shr_Un), Instruction.Create(OpCodes.Stloc, middle),
        Instruction.Create(OpCodes.Ldarg_1), Instruction.Create(OpCodes.Ldloc, middle), Instruction.Create(OpCodes.Callvirt, getKey),
        Instruction.Create(OpCodes.Ldarg_2), Instruction.Create(OpCodes.Conv_R4), Instruction.Create(OpCodes.Bge, shrink),
        Instruction.Create(OpCodes.Ldloc, middle), Instruction.Create(OpCodes.Ldc_I4_1), Instruction.Create(OpCodes.Add),
        Instruction.Create(OpCodes.Stloc_0), Instruction.Create(OpCodes.Br, loop), shrink,
        Instruction.Create(OpCodes.Stloc, high), Instruction.Create(OpCodes.Br, loop));
    var takeIl = take.Body.GetILProcessor();
    foreach (var i in oldSearch) takeIl.Remove(i);
    recycler.Fields.Remove(keys);

    // Cached basic geometry is about 136 bytes per quad. Apply a hard cap
    // before parking each buffer on low-RAM devices, including recycle bursts.
    var discard = add.Body.Instructions.Single(i => i.Operand is MethodReference { Name: "DisposeBasicData" }).Previous;
    var originalAdd = add.Body.Instructions[0];
    InsertBefore(add, originalAdd, Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldfld, limit),
        Instruction.Create(OpCodes.Brfalse, originalAdd), Instruction.Create(OpCodes.Ldarg_2), Instruction.Create(OpCodes.Ldarg_0),
        Instruction.Create(OpCodes.Ldfld, limit), Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldfld, retained),
        Instruction.Create(OpCodes.Sub), Instruction.Create(OpCodes.Bgt, discard));
    var success = add.Body.Instructions.Single(i => i.Operand is MethodReference { Name: "TryAdd", DeclaringType.Name: "CollectionExtensions" }).Next.Next;
    if (success.OpCode != OpCodes.Ret) throw new InvalidDataException("Unexpected recycler insertion");
    InsertBefore(add, success, Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Dup),
        Instruction.Create(OpCodes.Ldfld, retained), Instruction.Create(OpCodes.Ldarg_2), Instruction.Create(OpCodes.Add),
        Instruction.Create(OpCodes.Stfld, retained));

    var vertexMax = module.GetType("Vintagestory.API.Client.MeshData").Fields.Single(f => f.Name == "VerticesMax");
    foreach (var method in new[] { take, evict })
    {
        var finish = method.Body.Instructions.Single(i => i.Operand is MethodReference { Name: "RemoveAt" });
        var value = finish.Previous.Previous.Previous;
        if (value.Operand is MethodReference { Name: "DisposeBasicData" }) value = value.Previous;
        if (value.Operand is not MethodReference { Name: "GetValueAtIndex" })
            throw new InvalidDataException("Unexpected recycler buffer removal");
        var mesh = new VariableDefinition(vertexMax.DeclaringType);
        method.Body.Variables.Add(mesh);
        InsertBefore(method, value.Next, Instruction.Create(OpCodes.Dup), Instruction.Create(OpCodes.Stloc, mesh),
            Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Dup), Instruction.Create(OpCodes.Ldfld, retained),
            Instruction.Create(OpCodes.Ldloc, mesh), Instruction.Create(OpCodes.Ldfld, vertexMax), Instruction.Create(OpCodes.Ldc_I4_4),
            Instruction.Create(OpCodes.Div), Instruction.Create(OpCodes.Sub), Instruction.Create(OpCodes.Stfld, retained));
    }
    var clear = recycle.Body.Instructions.Last(i => i.Operand is MethodReference { Name: "Clear" });
    InsertBefore(recycle, clear.Next, Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldc_I4_0),
        Instruction.Create(OpCodes.Stfld, retained));

    // The initial empty check avoids cache maintenance on an idle queue.
    // During a drain, TryDequeue already reports the end of the batch.
    var pending = recycle.Body.Instructions.Last(i => i.Operand is MethodReference { Name: "get_IsEmpty" });
    var redundant = pending.Previous.Previous;
    var dequeue = pending.Next.Next;
    if (dequeue.Next.Next.Next.Operand is not MethodReference { Name: "TryDequeue" })
        throw new InvalidDataException("Unexpected mesh recycler drain loop");
    var probe = recycle.Body.Instructions.SkipWhile(i => i != redundant).TakeWhile(i => i != dequeue).ToArray();
    Retarget(recycle, redundant, dequeue);
    var recycleIl = recycle.Body.GetILProcessor();
    foreach (var i in probe) recycleIl.Remove(i);
}

static void PatchChunkMeshSnapshots(ModuleDefinition module)
{
    const string meshType = "Vintagestory.API.Client.MeshData";
    var mesh = module.GetType(meshType);
    var recyclerClone = CopyMethod(Find(module, meshType, "CloneUsingRecycler"), mesh,
        "CloneForChunkUpload", Mono.Cecil.MethodAttributes.Public);
    var directClone = CopyMethod(Find(module, meshType, "Clone"), mesh,
        "CloneChunkWithoutRecycler", Mono.Cecil.MethodAttributes.Private);
    var extras = CopyMethod(Find(module, meshType, "CloneExtraData"), mesh,
        "CloneChunkExtras", Mono.Cecil.MethodAttributes.Private);
    foreach (var method in new[] { recyclerClone, directClone })
    {
        method.Body.Instructions.Single(i => IsCall(i, meshType, "CloneExtraData")).Operand = extras;
        foreach (var fallback in method.Body.Instructions.Where(i => IsCall(i, meshType, "Clone")))
            fallback.Operand = directClone;
    }

    var part = module.GetType("Vintagestory.API.Client.CustomMeshDataPart`1");
    var copy = CopyMethod(part.Methods.Single(m => m.Name == "SetFrom"), part,
        "CopyForChunkUpload", Mono.Cecil.MethodAttributes.Assembly);
    var fastCopy = new GenericInstanceMethod(Find(module, "Vintagestory.API.Util.ArrayUtil", "FastCopy"));
    fastCopy.GenericArguments.Add(part.GenericParameters[0]);
    var store = copy.Body.Instructions.Single(i => i.OpCode == OpCodes.Stfld && i.Operand is FieldReference { Name: "Values" });
    var cloneArray = store.Previous.Previous;
    var count = (FieldReference)copy.Body.Instructions.First(i => i.OpCode == OpCodes.Ldfld && i.Operand is FieldReference { Name: "Count" }).Operand;
    var compactCount = new VariableDefinition(module.TypeSystem.Int32);
    copy.Body.Variables.Add(compactCount);
    // The render upload reads Count values. Leave the source capacity and
    // the public Clone/SetFrom behavior intact for mods and other callers.
    InsertBefore(copy, cloneArray, Instruction.Create(OpCodes.Ldarg_1), Instruction.Create(OpCodes.Ldfld, count),
        Instruction.Create(OpCodes.Stloc, compactCount), Instruction.Create(OpCodes.Dup), Instruction.Create(OpCodes.Ldlen),
        Instruction.Create(OpCodes.Conv_I4), Instruction.Create(OpCodes.Ldloc, compactCount),
        Instruction.Create(OpCodes.Ble_Un, cloneArray), Instruction.Create(OpCodes.Ldloc, compactCount),
        Instruction.Create(OpCodes.Call, fastCopy), Instruction.Create(OpCodes.Br, store));

    foreach (var call in extras.Body.Instructions.Where(i => i.OpCode == OpCodes.Callvirt &&
        i.Operand is MethodReference { Name: "Clone" } m && m.DeclaringType.Name.StartsWith("CustomMeshDataPart", StringComparison.Ordinal)))
    {
        var original = ((MethodReference)call.Operand).Resolve();
        var compact = CopyMethod(original, original.DeclaringType, "CloneForChunkUpload", Mono.Cecil.MethodAttributes.Assembly);
        var setFrom = compact.Body.Instructions.Single(i => i.Operand is MethodReference { Name: "SetFrom" });
        var originalSetFrom = (MethodReference)setFrom.Operand;
        var compactSetFrom = new MethodReference(copy.Name, originalSetFrom.ReturnType, originalSetFrom.DeclaringType) { HasThis = true };
        compactSetFrom.Parameters.Add(new ParameterDefinition(originalSetFrom.Parameters[0].ParameterType));
        setFrom.Operand = compactSetFrom;
        call.Operand = compact;
    }
}

static void UseChunkMeshSnapshots(ModuleDefinition module)
{
    var populate = Find(module, "Vintagestory.Client.NoObf.ChunkTesselator", "populateTesselatedChunkPart");
    var cloneCalls = populate.Body.Instructions.Where(i => i.OpCode == OpCodes.Callvirt &&
        i.Operand is MethodReference { Name: "CloneUsingRecycler" }).ToArray();
    if (cloneCalls.Length != 4) throw new InvalidDataException("Unexpected chunk LOD snapshot calls");
    var clone = (MethodReference)cloneCalls[0].Operand;
    var upload = new MethodReference("CloneForChunkUpload", clone.ReturnType, clone.DeclaringType) { HasThis = true };
    foreach (var call in cloneCalls) call.Operand = upload;

    var copy = populate.Body.Instructions.Single(i => IsCall(i, "System.Array", "Copy"));
    var clearStart = copy.Next;
    var clearLoop = populate.Body.Instructions.SkipWhile(i => i != clearStart).First(i => i.OpCode.Code is Code.Blt or Code.Blt_S);
    var scratch = populate.DeclaringType.Fields.Single(f => f.Name == "ret");
    if (clearStart.OpCode != OpCodes.Ldc_I4_0 || clearLoop.Previous.OpCode != OpCodes.Ldloc_0)
        throw new InvalidDataException("Unexpected chunk snapshot scratch reset");
    var clear = module.ImportReference(typeof(Array).GetMethod(nameof(Array.Clear), [typeof(Array), typeof(int), typeof(int)])!);
    var oldClear = populate.Body.Instructions.SkipWhile(i => i != clearStart).TakeWhile(i => i != clearLoop.Next).ToArray();
    InsertBefore(populate, clearStart, Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldfld, scratch),
        Instruction.Create(OpCodes.Ldc_I4_0), Instruction.Create(OpCodes.Ldloc_0), Instruction.Create(OpCodes.Call, clear));
    var il = populate.Body.GetILProcessor();
    foreach (var instruction in oldClear) il.Remove(instruction);
}

static void PatchChunkDecorScratch(ModuleDefinition module)
{
    var process = Find(module, "Vintagestory.Client.NoObf.ChunkTesselator", "NowProcessChunk");
    var owner = process.DeclaringType;
    var allocate = process.Body.Instructions.Single(i => i.OpCode == OpCodes.Newobj &&
        i.Operand is MethodReference { DeclaringType.Name: "Dictionary`2" });
    var constructor = (MethodReference)allocate.Operand;
    var dictionary = constructor.DeclaringType;
    var releaseAfter = process.Body.Instructions.Single(i => i.Operand is MethodReference { Name: "BuildDecorPolygons" });
    if (allocate.Next.OpCode != OpCodes.Stloc_0)
        throw new InvalidDataException("Unexpected temporary decor dictionary");
    var scratch = new FieldDefinition("visibleDecorScratch", Mono.Cecil.FieldAttributes.Private, dictionary);
    owner.Fields.Add(scratch);
    var clear = new MethodReference("Clear", module.TypeSystem.Void, dictionary) { HasThis = true };
    var count = new MethodReference("get_Count", module.TypeSystem.Int32, dictionary) { HasThis = true };

    var acquire = new MethodDefinition("GetVisibleDecorScratch", Mono.Cecil.MethodAttributes.Private, dictionary);
    owner.Methods.Add(acquire);
    var il = acquire.Body.GetILProcessor();
    var existing = Instruction.Create(OpCodes.Dup);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldfld, scratch);
    il.Emit(OpCodes.Dup);
    il.Emit(OpCodes.Brtrue, existing);
    il.Emit(OpCodes.Pop);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Newobj, constructor);
    il.Emit(OpCodes.Stfld, scratch);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldfld, scratch);
    il.Emit(OpCodes.Ret);
    il.Append(existing);
    il.Emit(OpCodes.Callvirt, clear);
    il.Emit(OpCodes.Ret);

    // The geometry worker consumes this dictionary before passing the mesh
    // to the render thread. Keep ordinary capacity and release outliers.
    var release = new MethodDefinition("ReleaseVisibleDecorScratch", Mono.Cecil.MethodAttributes.Private, module.TypeSystem.Void);
    release.Parameters.Add(new ParameterDefinition("decors", Mono.Cecil.ParameterAttributes.None, dictionary));
    owner.Methods.Add(release);
    var finish = Instruction.Create(OpCodes.Ret);
    var clearScratch = Instruction.Create(OpCodes.Ldarg_1);
    il = release.Body.GetILProcessor();
    il.Emit(OpCodes.Ldarg_1);
    il.Emit(OpCodes.Callvirt, count);
    il.Emit(OpCodes.Ldc_I4, 512);
    il.Emit(OpCodes.Ble, clearScratch);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldnull);
    il.Emit(OpCodes.Stfld, scratch);
    il.Emit(OpCodes.Br, finish);
    il.Append(clearScratch);
    il.Emit(OpCodes.Callvirt, clear);
    il.Append(finish);

    allocate.OpCode = OpCodes.Ldarg_0;
    allocate.Operand = null;
    process.Body.GetILProcessor().InsertAfter(allocate, Instruction.Create(OpCodes.Call, acquire));
    InsertBefore(process, releaseAfter.Next, Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldloc_0),
        Instruction.Create(OpCodes.Call, release));
}

static void ReuseChunkPoolLocationList(ModuleDefinition module)
{
    var owner = module.GetType("Vintagestory.Client.NoObf.TesselatedChunk");
    var uploadMethods = owner.Methods.Where(m => m.Name is "AddCenterToPools" or "AddEdgeToPools").ToArray();
    if (uploadMethods.Length != 2) throw new InvalidDataException("Missing chunk upload methods");
    var allocations = uploadMethods.Select(m => m.Body.Instructions.Single(i => i.OpCode == OpCodes.Newobj &&
        i.Operand is MethodReference { DeclaringType.Name: "List`1" })).ToArray();
    var constructor = (MethodReference)allocations[0].Operand;
    var list = constructor.DeclaringType;
    var (acquire, release) = AddThreadLocalList(owner, constructor, "uploadPoolLocations",
        "AcquireUploadPoolLocations", "ReleaseUploadPoolLocations", 256);
    foreach (var (upload, allocate) in uploadMethods.Zip(allocations))
    {
        if (upload.Body.HasExceptionHandlers || allocate.Next.OpCode != OpCodes.Stloc_1 ||
            upload.Body.Variables[1].VariableType.FullName != list.FullName)
            throw new InvalidDataException("Unexpected upload scratch lifetime");
        var begin = allocate.Next.Next;
        var after = upload.Body.Instructions.Single(i => i.Operand is MethodReference { Name: "SetPoolLocations" }).Next;
        allocate.OpCode = OpCodes.Call;
        allocate.Operand = acquire;
        ReleaseScratchInFinally(upload, begin, after, upload.Body.Variables[1], release);
    }
}

static void ReuseNearbyEntityList(ModuleDefinition module)
{
    var query = Find(module, "Vintagestory.Common.GameMain", "GetEntitiesAround");
    var allocate = query.Body.Instructions.Single(i => i.OpCode == OpCodes.Newobj &&
        i.Operand is MethodReference { DeclaringType.Name: "List`1" });
    var list = ((MethodReference)allocate.Operand).DeclaringType;
    if (query.Body.HasExceptionHandlers || allocate.Next.Operand is not VariableDefinition scratch ||
        scratch.VariableType.FullName != list.FullName)
        throw new InvalidDataException("Unexpected nearby entity search");
    var constructor = new MethodReference(".ctor", module.TypeSystem.Void, list) { HasThis = true };
    constructor.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
    var (acquire, release) = AddThreadLocalList(query.DeclaringType, constructor, "nearbyEntities",
        "AcquireNearbyEntities", "ReleaseNearbyEntities", 512);
    // The original query kept the first X coordinate on the evaluation
    // stack during setup. A protected region must start with an empty stack.
    var minimumX = query.Body.Instructions.First(i => i.OpCode == OpCodes.Conv_I4);
    var defaultPredicate = query.Body.Instructions.Single(i => i.OpCode == OpCodes.Starg_S &&
        i.Operand is ParameterDefinition { Name: "matches" });
    var saveColumn = defaultPredicate.Next;
    if (minimumX.Previous.OpCode != OpCodes.Div || saveColumn.OpCode != OpCodes.Stloc_S ||
        saveColumn.Operand is not VariableDefinition column)
        throw new InvalidDataException("Unexpected initial search column");
    InsertBefore(query, minimumX.Next, Instruction.Create(OpCodes.Stloc, column));
    Retarget(query, saveColumn, saveColumn.Next);
    query.Body.GetILProcessor().Remove(saveColumn);

    var begin = allocate.Next.Next;
    InsertBefore(query, allocate, Instruction.Create(OpCodes.Ldc_I4_0));
    allocate.OpCode = OpCodes.Call;
    allocate.Operand = acquire;

    // ToArray returns an independent snapshot to callers. The search list is
    // returned even when a mod's predicate throws or calls the query again.
    var done = query.Body.Instructions.Single(i => i.OpCode == OpCodes.Ret);
    var result = new VariableDefinition(query.ReturnType);
    query.Body.Variables.Add(result);
    var loadResult = Instruction.Create(OpCodes.Ldloc, result);
    InsertBefore(query, done, Instruction.Create(OpCodes.Stloc, result), loadResult);
    ReleaseScratchInFinally(query, begin, loadResult, scratch, release);
}

static (MethodDefinition Acquire, MethodDefinition Release) AddThreadLocalList(
    TypeDefinition owner, MethodReference constructor, string fieldName, string acquireName, string releaseName, int maxCapacity)
{
    var module = owner.Module;
    var list = constructor.DeclaringType;
    var scratch = new FieldDefinition(fieldName, Mono.Cecil.FieldAttributes.Private |
        Mono.Cecil.FieldAttributes.Static, list);
    scratch.CustomAttributes.Add(new CustomAttribute(module.ImportReference(typeof(ThreadStaticAttribute).GetConstructor([])!)));
    owner.Fields.Add(scratch);

    var ensure = new MethodReference("EnsureCapacity", module.TypeSystem.Int32, list) { HasThis = true };
    ensure.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
    var capacity = new MethodReference("get_Capacity", module.TypeSystem.Int32, list) { HasThis = true };
    var clear = new MethodReference("Clear", module.TypeSystem.Void, list) { HasThis = true };
    const Mono.Cecil.MethodAttributes helper = Mono.Cecil.MethodAttributes.Private | Mono.Cecil.MethodAttributes.Static;
    var acquire = new MethodDefinition(acquireName, helper, list);
    acquire.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
    owner.Methods.Add(acquire);
    var il = acquire.Body.GetILProcessor();
    var reserve = Instruction.Create(OpCodes.Dup);
    il.Emit(OpCodes.Ldsfld, scratch);
    il.Emit(OpCodes.Ldnull);
    il.Emit(OpCodes.Stsfld, scratch);
    il.Emit(OpCodes.Dup);
    il.Emit(OpCodes.Brtrue, reserve);
    il.Emit(OpCodes.Pop);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Newobj, constructor);
    il.Emit(OpCodes.Ret);
    il.Append(reserve);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Callvirt, ensure);
    il.Emit(OpCodes.Pop);
    il.Emit(OpCodes.Ret);

    var release = new MethodDefinition(releaseName, helper, module.TypeSystem.Void);
    release.Parameters.Add(new ParameterDefinition(list));
    owner.Methods.Add(release);
    il = release.Body.GetILProcessor();
    var released = Instruction.Create(OpCodes.Ret);
    // Keep only bounded storage and release references to the previous items.
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Callvirt, capacity);
    il.Emit(OpCodes.Ldc_I4, maxCapacity);
    il.Emit(OpCodes.Bgt, released);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Callvirt, clear);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Stsfld, scratch);
    il.Append(released);
    return (acquire, release);
}

static void ReleaseScratchInFinally(MethodDefinition method, Instruction begin, Instruction after,
    VariableDefinition scratch, MethodDefinition release)
{
    var cleanup = Instruction.Create(OpCodes.Ldloc, scratch);
    InsertBefore(method, after, Instruction.Create(OpCodes.Leave, after),
        cleanup, Instruction.Create(OpCodes.Call, release), Instruction.Create(OpCodes.Endfinally));
    method.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally)
    {
        TryStart = begin,
        TryEnd = cleanup,
        HandlerStart = cleanup,
        HandlerEnd = after,
    });
}

static void PatchPrimitiveArraySerialization(ModuleDefinition module)
{
    var serializer = module.GetType("Vintagestory.API.Util.FastSerializer");
    var writes = serializer.Methods.Where(m => m.Name == "Write").ToArray();
    foreach (var (type, load) in new[] { (module.TypeSystem.UInt16, OpCodes.Ldelem_U2), (module.TypeSystem.Int32, OpCodes.Ldelem_I4) })
    {
        var write = writes.Single(m => m.Parameters.Count == 3 &&
            m.Parameters[2].ParameterType is GenericInstanceType sequence &&
            sequence.ElementType.Name == "IEnumerable`1" && sequence.GenericArguments[0].FullName == type.FullName);
        var scalar = writes.Single(m => m.Parameters.Count == 2 && m.Parameters[1].ParameterType.FullName == type.FullName);
        var writeByte = (MethodReference)write.Body.Instructions.Single(i => i.Operand is MethodReference { Name: "WriteByte" }).Operand;
        var writeWide = (MethodReference)write.Body.Instructions.Single(i => i.Operand is MethodReference { Name: "WriteTwoBytes" }).Operand;
        var original = write.Body.Instructions[0];
        var array = new VariableDefinition(new ArrayType(type));
        var tag = new VariableDefinition(module.TypeSystem.Int32);
        var index = new VariableDefinition(module.TypeSystem.Int32);
        write.Body.Variables.Add(array);
        write.Body.Variables.Add(tag);
        write.Body.Variables.Add(index);
        var element = Instruction.Create(OpCodes.Ldarg_0);
        var wide = Instruction.Create(OpCodes.Ldarg_0);
        var next = Instruction.Create(OpCodes.Ldloc, index);
        var test = Instruction.Create(OpCodes.Ldloc, index);
        var entry = Instruction.Create(OpCodes.Ldloc, tag);
        // Arrays use the original scalar encoder and tag rules. Leave other
        // enumerables on the original path so custom iterators keep their behavior.
        InsertBefore(write, original, Instruction.Create(OpCodes.Ldarg_2), Instruction.Create(OpCodes.Isinst, array.VariableType),
            Instruction.Create(OpCodes.Stloc, array), Instruction.Create(OpCodes.Ldloc, array), Instruction.Create(OpCodes.Brfalse, original),
            Instruction.Create(OpCodes.Ldarg_1), Instruction.Create(OpCodes.Ldc_I4_8), Instruction.Create(OpCodes.Mul), Instruction.Create(OpCodes.Stloc, tag),
            Instruction.Create(OpCodes.Ldc_I4_0), Instruction.Create(OpCodes.Stloc, index), Instruction.Create(OpCodes.Br, test),
            entry, Instruction.Create(OpCodes.Ldc_I4, 128), Instruction.Create(OpCodes.Bge, wide),
            Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldloc, tag), Instruction.Create(OpCodes.Conv_U1),
            Instruction.Create(OpCodes.Callvirt, writeByte), Instruction.Create(OpCodes.Br, element),
            wide, Instruction.Create(OpCodes.Ldloc, tag), Instruction.Create(OpCodes.Callvirt, writeWide),
            element, Instruction.Create(OpCodes.Ldloc, array), Instruction.Create(OpCodes.Ldloc, index),
            Instruction.Create(load), Instruction.Create(OpCodes.Call, scalar),
            next, Instruction.Create(OpCodes.Ldc_I4_1), Instruction.Create(OpCodes.Add), Instruction.Create(OpCodes.Stloc, index),
            test, Instruction.Create(OpCodes.Ldloc, array), Instruction.Create(OpCodes.Ldlen), Instruction.Create(OpCodes.Conv_I4),
            Instruction.Create(OpCodes.Blt, entry), Instruction.Create(OpCodes.Ret));
    }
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

static void PatchLocalWelcomeMessage(ModuleDefinition module, string projectUrl)
{
    var method = Find(module, "Vintagestory.Server.ServerMain", "HandleClientLoaded");
    var read = method.Body.Instructions.Single(i => i.OpCode == OpCodes.Callvirt &&
        i.Operand is MethodReference { Name: "get_WelcomeMessage" });
    var after = read.Next;
    var dedicated = method.DeclaringType.Methods.Single(m => m.Name == "get_IsDedicatedServer");
    var equals = module.ImportReference(typeof(string).GetMethod("op_Equality", [typeof(string), typeof(string)])!);
    InsertBefore(method, after, Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Call, dedicated),
        Instruction.Create(OpCodes.Brtrue, after), Instruction.Create(OpCodes.Dup),
        Instruction.Create(OpCodes.Ldstr, "Download from fplay.org/vs"), Instruction.Create(OpCodes.Call, equals),
        Instruction.Create(OpCodes.Brfalse, after), Instruction.Create(OpCodes.Pop),
        Instruction.Create(OpCodes.Ldstr, $"Download from <a href=\"{projectUrl}\">GitHub</a>."));
}

static void PatchMainMenuContacts(ModuleDefinition module, string projectUrl)
{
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
    update.Body.Instructions.Single(i => i.Operand is "https://fplay.org/vs").Operand = "vintagestory://updates";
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
    hook.Add(Instruction.Create(OpCodes.Pop));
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

static void PatchChunkCompressionScan(ModuleDefinition module)
{
    var scan = Find(module, "Vintagestory.Client.NoObf.SystemCompressChunks", "OnFinalizeFrame");
    var clock = scan.Body.Instructions.Single(i => IsCall(i, "System.Environment", "get_TickCount"));
    var enumerator = scan.Body.Instructions.Single(i => i.OpCode == OpCodes.Callvirt &&
        i.Operand is MethodReference { Name: "GetEnumerator" } m && m.DeclaringType.Name == "Dictionary`2");
    var startScan = enumerator.Next.Next;
    if (startScan.OpCode != OpCodes.Br && startScan.OpCode != OpCodes.Br_S)
        throw new InvalidDataException("Unexpected chunk compression scan");
    var scanTime = new VariableDefinition(module.TypeSystem.Int32);
    scan.Body.Variables.Add(scanTime);
    // Compare each chunk with the same age cutoff without reading the clock
    // thousands of times while holding the world map lock.
    InsertBefore(scan, startScan, Instruction.Create(OpCodes.Call, (MethodReference)clock.Operand),
        Instruction.Create(OpCodes.Stloc, scanTime));
    clock.OpCode = OpCodes.Ldloc;
    clock.Operand = scanTime;
}

static void PatchChunkLockBackoff(ModuleDefinition module)
{
    var spinType = module.ImportReference(typeof(SpinWait));
    var spinOnce = module.ImportReference(typeof(SpinWait).GetMethod(nameof(SpinWait.SpinOnce), [typeof(int)])!);
    foreach (string typeName in new[] { "FastRWLock", "FastRWLockWithPriority" })
    {
        var type = module.GetType("Vintagestory.Common." + typeName);
        foreach (var method in type.Methods.Where(m => m.Name is "AcquireReadLock" or "AcquireWriteLock" or "WaitUntilFree"))
        {
            ExpandBranches(method);
            var backEdge = method.Body.Instructions.Single(i =>
                (i.OpCode == OpCodes.Brfalse || i.OpCode == OpCodes.Brtrue) &&
                i.Operand is Instruction target && target.Offset < i.Offset &&
                (typeName != "FastRWLockWithPriority" || method.Name != "AcquireWriteLock" || target == method.Body.Instructions[0]));
            var spin = new VariableDefinition(spinType);
            method.Body.Variables.Add(spin);
            method.Body.InitLocals = true;

            // Only contended attempts reach the backoff. Let other runnable
            // threads progress without a fixed millisecond sleep in the lock.
            var il = method.Body.GetILProcessor();
            var loop = (Instruction)backEdge.Operand;
            var retry = Instruction.Create(OpCodes.Ldloca, spin);
            backEdge.Operand = retry;
            il.Append(retry);
            il.Emit(OpCodes.Ldc_I4_M1);
            il.Emit(OpCodes.Call, spinOnce);
            il.Emit(OpCodes.Br, loop);

            if (typeName == "FastRWLockWithPriority" && method.Name == "AcquireWriteLock")
            {
                var oldSpin = method.Body.Instructions.Single(i => IsCall(i, "System.Threading.Thread", "SpinWait"));
                var count = oldSpin.Previous;
                count.OpCode = OpCodes.Ldloca;
                count.Operand = spin;
                InsertBefore(method, oldSpin, Instruction.Create(OpCodes.Ldc_I4_M1));
                oldSpin.Operand = spinOnce;
            }
        }
    }
}

static void PatchSortableChunkQueue(ModuleDefinition module)
{
    var queue = module.GetType("Vintagestory.API.Datastructures.SortableQueue`1");
    var sort = queue.Methods.Single(m => m.Name == "Sort");
    var fieldRefs = sort.Body.Instructions.Select(i => i.Operand).OfType<FieldReference>().ToArray();
    var array = fieldRefs.First(f => f.Name == "array");
    var head = fieldRefs.First(f => f.Name == "head");
    var tail = fieldRefs.First(f => f.Name == "tail");
    var capacity = fieldRefs.First(f => f.Name == "maxSize");
    var count = queue.Methods.Single(m => m.Name == "Enqueue").Body.Instructions
        .Select(i => i.Operand).OfType<FieldReference>().First(f => f.Name == "Count");
    var calls = sort.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>().ToArray();
    var clear = calls.Single(m => m.Name == "Clear");
    var copy = module.ImportReference(typeof(Array).GetMethod(nameof(Array.Copy),
        [typeof(Array), typeof(int), typeof(Array), typeof(int), typeof(int)])!);
    var arraySort = calls.Single(m => m.Name == "Sort");

    var scratchField = new FieldDefinition("sortScratch", Mono.Cecil.FieldAttributes.Private, array.FieldType);
    queue.Fields.Add(scratchField);
    var scratch = new FieldReference(scratchField.Name, array.FieldType, array.DeclaringType);
    sort.Body.Instructions.Clear();
    sort.Body.Variables.Clear();
    var start = new VariableDefinition(module.TypeSystem.Int32);
    var firstSegment = new VariableDefinition(module.TypeSystem.Int32);
    var buffer = new VariableDefinition(array.FieldType);
    sort.Body.Variables.Add(start);
    sort.Body.Variables.Add(firstSegment);
    sort.Body.Variables.Add(buffer);
    var il = sort.Body.GetILProcessor();
    void Load(FieldReference field)
    {
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, field);
    }
    var done = Instruction.Create(OpCodes.Ret);
    var contiguous = Instruction.Create(OpCodes.Ldarg_0);
    Load(count);
    il.Emit(OpCodes.Ldc_I4_2);
    il.Emit(OpCodes.Blt, done);
    Load(head);
    Load(capacity);
    il.Emit(OpCodes.Rem);
    il.Emit(OpCodes.Stloc, start);
    Load(capacity);
    il.Emit(OpCodes.Ldloc, start);
    il.Emit(OpCodes.Sub);
    il.Emit(OpCodes.Stloc, firstSegment);
    Load(count);
    il.Emit(OpCodes.Ldloc, firstSegment);
    il.Emit(OpCodes.Ble, contiguous);

    // Unwrap by swapping two arrays only when the live entries cross the end.
    // Clear the old array before retaining it so it never holds disposed meshes.
    var allocate = Instruction.Create(OpCodes.Ldarg_0);
    var unwrap = Instruction.Create(OpCodes.Ldarg_0);
    Load(scratch);
    il.Emit(OpCodes.Stloc, buffer);
    il.Emit(OpCodes.Ldloc, buffer);
    il.Emit(OpCodes.Brfalse, allocate);
    il.Emit(OpCodes.Ldloc, buffer);
    il.Emit(OpCodes.Ldlen);
    il.Emit(OpCodes.Conv_I4);
    Load(capacity);
    il.Emit(OpCodes.Beq, unwrap);
    il.Append(allocate);
    il.Emit(OpCodes.Ldfld, capacity);
    il.Emit(OpCodes.Newarr, queue.GenericParameters[0]);
    il.Emit(OpCodes.Stloc, buffer);

    il.Append(unwrap);
    il.Emit(OpCodes.Ldfld, array);
    il.Emit(OpCodes.Ldloc, start);
    il.Emit(OpCodes.Ldloc, buffer);
    il.Emit(OpCodes.Ldc_I4_0);
    il.Emit(OpCodes.Ldloc, firstSegment);
    il.Emit(OpCodes.Call, copy);
    Load(array);
    il.Emit(OpCodes.Ldc_I4_0);
    il.Emit(OpCodes.Ldloc, buffer);
    il.Emit(OpCodes.Ldloc, firstSegment);
    Load(count);
    il.Emit(OpCodes.Ldloc, firstSegment);
    il.Emit(OpCodes.Sub);
    il.Emit(OpCodes.Call, copy);
    Load(array);
    il.Emit(OpCodes.Ldc_I4_0);
    Load(capacity);
    il.Emit(OpCodes.Call, clear);
    il.Emit(OpCodes.Ldarg_0);
    Load(array);
    il.Emit(OpCodes.Stfld, scratch);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldloc, buffer);
    il.Emit(OpCodes.Stfld, array);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldc_I4_0);
    il.Emit(OpCodes.Stfld, head);
    il.Emit(OpCodes.Ldarg_0);
    Load(count);
    il.Emit(OpCodes.Stfld, tail);
    il.Emit(OpCodes.Ldc_I4_0);
    il.Emit(OpCodes.Stloc, start);

    il.Append(contiguous);
    il.Emit(OpCodes.Ldfld, array);
    il.Emit(OpCodes.Ldloc, start);
    Load(count);
    il.Emit(OpCodes.Call, arraySort);
    il.Append(done);

    // In a full ring the head and tail have identical indices. Only the empty
    // ring should skip visiting entries or checking for a merge.
    foreach (var name in new[] { "RunForEach", "EnqueueOrMerge" })
    {
        var visit = queue.Methods.Single(m => m.Name == name);
        var compare = visit.Body.Instructions.First(i => i.OpCode == OpCodes.Ble_S || i.OpCode == OpCodes.Ble);
        compare.OpCode = OpCodes.Blt;
        var empty = name == "RunForEach" ? visit.Body.Instructions.Last() : visit.Body.Instructions
            .Single(i => i.Operand is MethodReference { Name: "Enqueue" }).Previous.Previous;
        InsertBefore(visit, visit.Body.Instructions[0], Instruction.Create(OpCodes.Ldarg_0),
            Instruction.Create(OpCodes.Ldfld, count), Instruction.Create(OpCodes.Brfalse, empty));
    }
}

static void PatchChunkUploadBudget(ModuleDefinition module)
{
    const string manager = "Vintagestory.Client.NoObf.ChunkTesselatorManager";
    var frame = Find(module, manager, "OnBeforeFrame");
    ExpandBranches(frame);
    var queue = frame.DeclaringType.Fields.Single(f => f.Name == "tessChunksQueue");
    var priorityQueue = frame.DeclaringType.Fields.Single(f => f.Name == "tessChunksQueuePriority");
    var processPriority = frame.DeclaringType.Fields.Single(f => f.Name == "processPrioQueue");
    var dequeue = frame.Body.Instructions.Single(i => i.OpCode == OpCodes.Callvirt &&
        i.Operand is MethodReference { Name: "Dequeue" } && i.Previous.Operand == queue);
    var nextChunk = dequeue.Previous.Previous;
    var backEdge = frame.Body.Instructions.Single(i => i.OpCode == OpCodes.Blt && i.Operand == nextChunk);
    var leave = backEdge.Next;
    var sort = frame.Body.Instructions.Single(i => i.OpCode == OpCodes.Callvirt &&
        i.Operand is MethodReference { Name: "Sort" } && i.Previous.Operand == queue);
    if (leave.OpCode != OpCodes.Leave || sort.Next.OpCode != OpCodes.Br)
        throw new InvalidDataException("Unexpected regular chunk upload loop");
    var beginUpload = sort.Next;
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

    void SetDeadline(Instruction before, long milliseconds)
    {
        var budgeted = Instruction.Create(OpCodes.Call, timestamp);
        var store = Instruction.Create(OpCodes.Stloc, deadline);
        InsertBefore(frame, before, Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldfld, game),
            Instruction.Create(OpCodes.Ldfld, inWorldWatch), Instruction.Create(OpCodes.Callvirt, isRunning),
            Instruction.Create(OpCodes.Brtrue, budgeted), Instruction.Create(OpCodes.Ldc_I8, 0L),
            Instruction.Create(OpCodes.Br, store), budgeted, Instruction.Create(OpCodes.Ldsfld, frequency),
            Instruction.Create(OpCodes.Ldc_I8, milliseconds), Instruction.Create(OpCodes.Mul),
            Instruction.Create(OpCodes.Ldc_I8, 1000L), Instruction.Create(OpCodes.Div),
            Instruction.Create(OpCodes.Add), store);
    }

    var priorityDequeue = frame.Body.Instructions.Single(i => i.OpCode == OpCodes.Callvirt &&
        i.Operand is MethodReference { Name: "Dequeue" } && i.Previous.Operand == priorityQueue);
    var priorityBackEdge = frame.Body.Instructions.Single(i => i.OpCode == OpCodes.Bgt &&
        i.Operand == priorityDequeue.Previous.Previous);
    var priorityCheck = priorityBackEdge.Previous.Previous.Previous.Previous;
    var enterPriority = frame.Body.Instructions.First(i => i.Operand == priorityCheck);
    var priorityLeave = priorityBackEdge.Next;
    var resetPriority = frame.Body.Instructions.Single(i => i.OpCode == OpCodes.Stfld && i.Operand == processPriority);
    if (enterPriority.OpCode != OpCodes.Br || priorityLeave.OpCode != OpCodes.Leave ||
        priorityLeave.Operand != resetPriority.Previous.Previous)
        throw new InvalidDataException("Unexpected priority chunk upload loop");

    // At least one urgent entry can advance per frame. Leave the flag set on
    // timeout and clear it on an empty queue while still holding the lock.
    var checkPriorityTime = Instruction.Create(OpCodes.Ldloc, deadline);
    Retarget(frame, priorityCheck, checkPriorityTime);
    enterPriority.Operand = priorityCheck;
    InsertBefore(frame, priorityCheck, checkPriorityTime, Instruction.Create(OpCodes.Brfalse, priorityCheck),
        Instruction.Create(OpCodes.Call, timestamp), Instruction.Create(OpCodes.Ldloc, deadline),
        Instruction.Create(OpCodes.Bge, priorityLeave));
    SetDeadline(enterPriority, 2);
    InsertBefore(frame, priorityLeave, Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldc_I4_0),
        Instruction.Create(OpCodes.Stfld, processPriority));
    foreach (var instruction in new[] { resetPriority.Previous.Previous, resetPriority.Previous, resetPriority })
    {
        instruction.OpCode = OpCodes.Nop;
        instruction.Operand = null;
    }

    var refresh = frame.Body.Instructions.Single(i => i.OpCode == OpCodes.Ldftn &&
        i.Operand is MethodReference m && m.Name.StartsWith("<OnBeforeFrame>"));
    var prepareQueue = refresh.Previous.Previous.Previous;
    var refreshChunk = (MethodReference)refresh.Operand;
    var delegateConstructor = (MethodReference)refresh.Next.Operand;
    var refreshAction = new FieldDefinition("refreshChunkPriority",
        Mono.Cecil.FieldAttributes.Private | Mono.Cecil.FieldAttributes.InitOnly, delegateConstructor.DeclaringType);
    frame.DeclaringType.Fields.Add(refreshAction);
    var constructor = Find(module, manager, ".ctor");
    InsertBefore(constructor, constructor.Body.Instructions.Last(),
        Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldarg_0),
        Instruction.Create(OpCodes.Ldftn, refreshChunk), Instruction.Create(OpCodes.Newobj, delegateConstructor),
        Instruction.Create(OpCodes.Stfld, refreshAction));
    refresh.OpCode = OpCodes.Ldfld;
    refresh.Operand = refreshAction;
    frame.Body.GetILProcessor().Remove(refresh.Next);

    var queueCount = frame.Body.Instructions.Select(i => i.Operand).OfType<FieldReference>()
        .First(f => f.Name == "Count" && f.DeclaringType.FullName == queue.FieldType.FullName);
    // Give regular uploads their own budget so urgent work cannot starve them.
    SetDeadline(prepareQueue, 3);
    InsertBefore(frame, prepareQueue,
        Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldfld, queue),
        Instruction.Create(OpCodes.Ldfld, queueCount), Instruction.Create(OpCodes.Ldc_I4_1),
        Instruction.Create(OpCodes.Ble, beginUpload));
    CacheChunkUploadOrder(frame, prepareQueue, sort);
    // A slow sort can consume the budget before the first upload. Still
    // advance one entry whenever there is work, then budget the rest.
    beginUpload.OpCode = OpCodes.Ldarg_0;
    beginUpload.Operand = null;
    InsertBefore(frame, nextChunk, Instruction.Create(OpCodes.Ldfld, queue), Instruction.Create(OpCodes.Ldfld, queueCount),
        Instruction.Create(OpCodes.Ldc_I4_0), Instruction.Create(OpCodes.Ble, leave));
    backEdge.OpCode = OpCodes.Bge;
    backEdge.Operand = leave;
    InsertBefore(frame, leave, Instruction.Create(OpCodes.Ldloc, deadline), Instruction.Create(OpCodes.Brfalse, nextChunk),
        Instruction.Create(OpCodes.Call, timestamp), Instruction.Create(OpCodes.Ldloc, deadline),
        Instruction.Create(OpCodes.Blt, nextChunk));
}

static void CacheChunkUploadOrder(MethodDefinition frame, Instruction prepareQueue, Instruction sort)
{
    var module = frame.Module;
    var owner = frame.DeclaringType;
    var game = (FieldReference)frame.Body.Instructions[1].Operand;
    var playerField = game.FieldType.Resolve().Fields.Single(f => f.Name == "player");
    var player = new VariableDefinition(playerField.FieldType);
    var recalc = Find(module, "Vintagestory.Client.NoObf.TesselatedChunk", "RecalcPriority");
    var priorityCalls = recalc.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>().ToArray();
    var getEntity = priorityCalls.First(m => m.Name == "get_Entity");
    var getPosition = priorityCalls.First(m => m.Name == "get_Pos");
    var position = new VariableDefinition(getPosition.ReturnType);
    frame.Body.Variables.Add(player);
    frame.Body.Variables.Add(position);
    FieldDefinition AddField(string name, TypeReference type)
    {
        var field = new FieldDefinition(name, Mono.Cecil.FieldAttributes.Private, type);
        owner.Fields.Add(field);
        return field;
    }
    var valid = AddField("chunkUploadOrderValid", module.TypeSystem.Boolean);
    var read = new List<Instruction> {
        Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldfld, game),
        Instruction.Create(OpCodes.Ldfld, playerField), Instruction.Create(OpCodes.Stloc, player),
        Instruction.Create(OpCodes.Ldloc, player), Instruction.Create(OpCodes.Callvirt, getEntity),
        Instruction.Create(OpCodes.Callvirt, getPosition), Instruction.Create(OpCodes.Stloc, position)
    };
    var save = Instruction.Create(OpCodes.Ldarg_0);
    var check = new List<Instruction> {
        Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldfld, valid), Instruction.Create(OpCodes.Brfalse, save)
    };
    var store = new List<Instruction> { save, Instruction.Create(OpCodes.Ldc_I4_0), Instruction.Create(OpCodes.Stfld, valid) };
    foreach (var (name, getter, source) in new[] {
        ("uploadOrderX", "get_XInt", position), ("uploadOrderYChunk", "get_InternalY", position),
        ("uploadOrderZ", "get_ZInt", position), ("uploadOrderYaw", "get_CameraYaw", player)
    })
    {
        var method = source.VariableType.Resolve().Methods.Single(m => m.Name == getter);
        var coordinate = new VariableDefinition(name == "uploadOrderYaw" ? module.TypeSystem.Single : module.TypeSystem.Int32);
        frame.Body.Variables.Add(coordinate);
        var previous = AddField(name, coordinate.VariableType);
        read.Add(Instruction.Create(OpCodes.Ldloc, source));
        read.Add(Instruction.Create(OpCodes.Callvirt, module.ImportReference(method)));
        if (name == "uploadOrderYChunk")
        {
            read.Add(Instruction.Create(OpCodes.Conv_I4));
            read.Add(Instruction.Create(OpCodes.Ldc_I4_5));
            read.Add(Instruction.Create(OpCodes.Shr));
        }
        read.Add(Instruction.Create(OpCodes.Stloc, coordinate));
        check.AddRange([Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldfld, previous),
            Instruction.Create(OpCodes.Ldloc, coordinate), Instruction.Create(OpCodes.Bne_Un, save)]);
        store.AddRange([Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldloc, coordinate),
            Instruction.Create(OpCodes.Stfld, previous)]);
    }

    // The render thread compares its latest pose under the queue lock. A
    // dequeue preserves ordering, while publishing new work invalidates it.
    var upload = sort.Next;
    check.Add(Instruction.Create(OpCodes.Br, upload));
    InsertBefore(frame, prepareQueue, read.Concat(check).Concat(store).ToArray());
    InsertBefore(frame, upload, Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldc_I4_1),
        Instruction.Create(OpCodes.Stfld, valid));

    var tessellate = owner.Methods.Single(m => m.Name == "TesselateChunk");
    var enqueue = tessellate.Body.Instructions.Single(i => i.Operand is MethodReference { Name: "EnqueueOrMerge" });
    InsertBefore(tessellate, enqueue.Next, Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldc_I4_0),
        Instruction.Create(OpCodes.Stfld, valid));
}

static void PatchNearbyChunkPriority(ModuleDefinition module)
{
    var recalc = Find(module, "Vintagestory.Client.NoObf.TesselatedChunk", "RecalcPriority");
    var original = recalc.Body.Instructions[0];
    var priority = recalc.DeclaringType.Fields.Single(f => f.Name == "priority");
    var entity = recalc.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>().First(m => m.Name == "get_Entity");
    var positionCalls = recalc.Body.Instructions.Where(i => i.Operand is MethodReference { Name: "get_Pos" }).ToArray();
    var position = (MethodReference)positionCalls[0].Operand;
    var positionType = position.ReturnType.Resolve();
    var abs = module.ImportReference(typeof(Math).GetMethod(nameof(Math.Abs), [typeof(int)])!);
    var distant = Instruction.Create(OpCodes.Pop);
    var player = new VariableDefinition(position.ReturnType);
    recalc.Body.Variables.Add(player);
    foreach (var getPosition in positionCalls)
    {
        var getEntity = getPosition.Previous;
        var getPlayer = getEntity.Previous;
        if (getPlayer.OpCode != OpCodes.Ldarg_1 || getEntity.Operand is not MethodReference { Name: "get_Entity" })
            throw new InvalidDataException("Unexpected chunk priority position access");
        getPlayer.OpCode = OpCodes.Ldloc;
        getPlayer.Operand = player;
        recalc.Body.GetILProcessor().Remove(getEntity);
        recalc.Body.GetILProcessor().Remove(getPosition);
    }
    var prepare = new List<Instruction> {
        Instruction.Create(OpCodes.Ldarg_1), Instruction.Create(OpCodes.Callvirt, entity),
        Instruction.Create(OpCodes.Callvirt, position), Instruction.Create(OpCodes.Stloc, player),
        Instruction.Create(OpCodes.Ldarg_0)
    };

    foreach (var (origin, coordinate) in new[] {
        ("positionX", "get_XInt"), ("positionYAndDimension", "get_InternalY"), ("positionZ", "get_ZInt")
    })
    {
        prepare.Add(Instruction.Create(OpCodes.Ldarg_0));
        prepare.Add(Instruction.Create(OpCodes.Ldfld, recalc.DeclaringType.Fields.Single(f => f.Name == origin)));
        prepare.Add(Instruction.Create(OpCodes.Ldc_I4_5));
        prepare.Add(Instruction.Create(OpCodes.Shr));
        prepare.Add(Instruction.Create(OpCodes.Ldloc, player));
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

static void UseCachedUploadPose(ModuleDefinition module)
{
    var recalc = Find(module, "Vintagestory.Client.NoObf.TesselatedChunk", "RecalcPriority");
    var update = CopyMethod(recalc, recalc.DeclaringType, "RecalcPriorityForUploadPose", Mono.Cecil.MethodAttributes.Assembly);
    var setup = update.Body.Instructions.Take(4).ToArray();
    if (setup[0].OpCode != OpCodes.Ldarg_1 || setup[1].Operand is not MethodReference { Name: "get_Entity" } ||
        setup[2].Operand is not MethodReference { Name: "get_Pos" } ||
        setup[3].Operand is not VariableDefinition position || setup[3].OpCode != OpCodes.Stloc)
        throw new InvalidDataException("Unexpected chunk priority setup");
    var il = update.Body.GetILProcessor();
    foreach (var instruction in setup) il.Remove(instruction);
    update.Parameters.Clear();
    var owner = module.GetType("Vintagestory.Client.NoObf.ChunkTesselatorManager");
    var pose = new[] {
        ("uploadOrderX", "get_XInt"), ("uploadOrderYChunk", "get_InternalY"),
        ("uploadOrderZ", "get_ZInt"), ("uploadOrderYaw", "get_CameraYaw")
    };
    foreach (var (name, getter) in pose)
    {
        var field = owner.Fields.Single(f => f.Name == name);
        var parameter = new ParameterDefinition(name, Mono.Cecil.ParameterAttributes.None, field.FieldType);
        update.Parameters.Add(parameter);
        var reads = update.Body.Instructions.Where(i => i.Operand is MethodReference m && m.Name == getter).ToArray();
        if (reads.Length == 0) throw new InvalidDataException("Missing chunk priority read: " + getter);
        foreach (var read in reads)
        {
            var load = read.Previous;
            if (load.Operand != position && (getter != "get_CameraYaw" || load.OpCode != OpCodes.Ldarg_1))
                throw new InvalidDataException("Unexpected chunk priority coordinate");
            load.OpCode = OpCodes.Ldarg;
            load.Operand = parameter;
            if (getter == "get_InternalY")
            {
                var convert = read.Next;
                var chunkBits = convert.Next;
                var shift = chunkBits.Next;
                if (convert.OpCode != OpCodes.Conv_I4 || chunkBits.OpCode != OpCodes.Ldc_I4_5 || shift.OpCode != OpCodes.Shr)
                    throw new InvalidDataException("Unexpected vertical chunk coordinate");
                il.Remove(convert);
                il.Remove(chunkBits);
                il.Remove(shift);
            }
            il.Remove(read);
        }
    }
    update.Body.Variables.Remove(position);

    // OnBeforeFrame already captured all four values under the queue lock.
    // Feed the same pose to every comparison without fetching the player again.
    var callback = owner.Methods.Single(m => m.Name.StartsWith("<OnBeforeFrame>") && m.HasBody &&
        m.Body.Instructions.Any(i => i.Operand is MethodReference reference && reference.FullName == recalc.FullName));
    callback.Body.Instructions.Clear();
    il = callback.Body.GetILProcessor();
    il.Emit(OpCodes.Ldarg_1);
    foreach (var (name, _) in pose)
    {
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Ldfld, owner.Fields.Single(f => f.Name == name));
    }
    il.Emit(OpCodes.Call, update);
    il.Emit(OpCodes.Ret);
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

    PatchInventoryDialogState(module);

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

static void DeferBlockEntityWriter(ModuleDefinition module)
{
    var write = Find(module, "Vintagestory.Server.ServerChunk", "FastSerializeBlockEntities");
    var allocate = write.Body.Instructions.Single(i => i.OpCode == OpCodes.Newobj &&
        i.Operand is MethodReference { DeclaringType.FullName: "System.IO.BinaryWriter" });
    var loadStream = allocate.Previous;
    var saveWriter = allocate.Next;
    var reset = write.Body.Instructions.Single(i => i.Operand is MethodReference { Name: "Reset" }).Previous;
    if (loadStream.OpCode != OpCodes.Ldloc_0 || saveWriter.OpCode != OpCodes.Stloc_1 ||
        !write.Body.InitLocals || reset.Previous.OpCode != OpCodes.Stloc_S)
        throw new InvalidDataException("Unexpected chunk block entity writer");

    // Most terrain chunks have no block entities. Create one writer on the
    // first item, outside the per-entity error handler, and reuse it for the rest.
    var ready = Instruction.Create(OpCodes.Nop);
    InsertBefore(write, reset, Instruction.Create(OpCodes.Ldloc_1), Instruction.Create(OpCodes.Brtrue, ready),
        Instruction.Create(OpCodes.Ldloc_0), Instruction.Create(OpCodes.Newobj, (MethodReference)allocate.Operand),
        Instruction.Create(OpCodes.Stloc_1), ready);
    var il = write.Body.GetILProcessor();
    il.Remove(loadStream);
    il.Remove(allocate);
    il.Remove(saveWriter);
}

static void ReuseDialogFrameSnapshot(ModuleDefinition module)
{
    var finalize = Find(module, "Vintagestory.Client.NoObf.GuiManager", "OnFinalizeFrame");
    var owner = finalize.DeclaringType;
    var copy = finalize.Body.Instructions.Single(i => IsCall(i, "System.Linq.Enumerable", "ToList"));
    var listType = (GenericInstanceType)((FieldReference)copy.Previous.Operand).FieldType;
    var snapshot = new VariableDefinition(listType);
    var scratch = new FieldDefinition("androidFinalizeDialogs", Mono.Cecil.FieldAttributes.Private, listType);
    owner.Fields.Add(scratch);

    var constructor = new MethodReference(".ctor", module.TypeSystem.Void, listType) { HasThis = true };
    var clear = new MethodReference("Clear", module.TypeSystem.Void, listType) { HasThis = true };
    var enumerable = new GenericInstanceType(module.ImportReference(typeof(IEnumerable<>)));
    enumerable.GenericArguments.Add(listType.ElementType.GenericParameters[0]);
    var addRange = new MethodReference("AddRange", module.TypeSystem.Void, listType) { HasThis = true };
    addRange.Parameters.Add(new ParameterDefinition(enumerable));

    // Check out the list while callbacks run. A nested frame gets a separate
    // snapshot, and a callback may change which dialogs the next frame visits.
    var acquire = new MethodDefinition("AcquireFinalizeDialogs", Mono.Cecil.MethodAttributes.Private, listType);
    acquire.Parameters.Add(new ParameterDefinition("dialogs", Mono.Cecil.ParameterAttributes.None, listType));
    owner.Methods.Add(acquire);
    var il = acquire.Body.GetILProcessor();
    var fill = Instruction.Create(OpCodes.Dup);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldfld, scratch);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldnull);
    il.Emit(OpCodes.Stfld, scratch);
    il.Emit(OpCodes.Dup);
    il.Emit(OpCodes.Brtrue, fill);
    il.Emit(OpCodes.Pop);
    il.Emit(OpCodes.Newobj, constructor);
    il.Append(fill);
    il.Emit(OpCodes.Ldarg_1);
    il.Emit(OpCodes.Callvirt, addRange);
    il.Emit(OpCodes.Ret);

    var disposeEnumerator = finalize.Body.ExceptionHandlers.Single(h => h.HandlerType == ExceptionHandlerType.Finally);
    var done = finalize.Body.Instructions.Single(i => i.OpCode == OpCodes.Ret);
    var getEnumerator = copy.Next;
    var beginDispatch = Instruction.Create(OpCodes.Ldloc, snapshot);
    var release = Instruction.Create(OpCodes.Ldloc, snapshot);
    finalize.Body.Variables.Add(snapshot);
    InsertBefore(finalize, finalize.Body.Instructions[0], Instruction.Create(OpCodes.Ldarg_0));
    copy.Operand = acquire;
    InsertBefore(finalize, getEnumerator, Instruction.Create(OpCodes.Stloc, snapshot), beginDispatch);
    InsertBefore(finalize, done, release, Instruction.Create(OpCodes.Callvirt, clear),
        Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldloc, snapshot),
        Instruction.Create(OpCodes.Stfld, scratch), Instruction.Create(OpCodes.Endfinally));
    disposeEnumerator.HandlerEnd = release;
    finalize.Body.ExceptionHandlers.Add(new ExceptionHandler(ExceptionHandlerType.Finally)
    {
        TryStart = beginDispatch,
        TryEnd = release,
        HandlerStart = release,
        HandlerEnd = done,
    });
}

static void PatchInventoryDialogState(ModuleDefinition module)
{
    var update = Find(module, "Vintagestory.Client.NoObf.ClientMain", "UpdateFreeMouse");
    var owner = update.DeclaringType;
    var list = owner.Fields.Single(f => f.Name == "OpenedGuis");
    var listType = (GenericInstanceType)list.FieldType;
    var dialog = listType.GenericArguments.Single().Resolve();
    var item = new MethodReference("get_Item", listType.ElementType.GenericParameters[0], listType) { HasThis = true };
    item.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
    var count = new MethodReference("get_Count", module.TypeSystem.Int32, listType) { HasThis = true };
    var personal = module.GetType("Vintagestory.Client.NoObf.GuiDialogInventory");
    var pause = module.GetType("Vintagestory.Client.NoObf.GuiDialogEscapeMenu");
    var container = module.ImportReference(dialog.Module.GetType("Vintagestory.API.Client.GuiDialogBlockEntity"));
    var inventory = module.ImportReference(container.Resolve().Methods.Single(m => m.Name == "get_Inventory"));
    var report = MobileNative(owner, "vsmobile_set_inventory", module.TypeSystem.Int32);
    var collect = new MethodDefinition("GetAndroidDialogMouseFlags",
        Mono.Cecil.MethodAttributes.Private, module.TypeSystem.Int32);
    owner.Methods.Add(collect);
    var index = new VariableDefinition(module.TypeSystem.Int32);
    var flags = new VariableDefinition(module.TypeSystem.Int32);
    var current = new VariableDefinition(module.ImportReference(dialog));
    var visible = new VariableDefinition(module.TypeSystem.Boolean);
    collect.Body.InitLocals = true;
    collect.Body.Variables.Add(index);
    collect.Body.Variables.Add(flags);
    collect.Body.Variables.Add(current);
    collect.Body.Variables.Add(visible);
    var lastVisibility = new FieldDefinition("androidInventoryVisible",
        Mono.Cecil.FieldAttributes.Private, module.TypeSystem.Boolean);
    owner.Fields.Add(lastVisibility);
    var il = collect.Body.GetILProcessor();
    var loop = Instruction.Create(OpCodes.Ldarg_0);
    var testIndex = Instruction.Create(OpCodes.Ldloc, index);
    var addInventory = Instruction.Create(OpCodes.Ldloc, flags);
    var noContainer = Instruction.Create(OpCodes.Pop);
    var advance = Instruction.Create(OpCodes.Ldloc, index);
    il.Emit(OpCodes.Br, testIndex);
    il.Append(loop);
    il.Emit(OpCodes.Ldfld, list);
    il.Emit(OpCodes.Ldloc, index);
    il.Emit(OpCodes.Callvirt, item);
    il.Emit(OpCodes.Stloc, current);
    var checkGrab = Instruction.Create(OpCodes.Ldloc, current);
    il.Emit(OpCodes.Ldloc, current);
    il.Emit(OpCodes.Callvirt, module.ImportReference(dialog.Methods.Single(m => m.Name == "get_DialogType")));
    il.Emit(OpCodes.Brtrue, checkGrab);
    il.Emit(OpCodes.Ldloc, current);
    il.Emit(OpCodes.Callvirt, module.ImportReference(dialog.Methods.Single(m => m.Name == "get_PrefersUngrabbedMouse")));
    il.Emit(OpCodes.Ldloc, flags);
    il.Emit(OpCodes.Or);
    il.Emit(OpCodes.Stloc, flags);
    il.Append(checkGrab);
    il.Emit(OpCodes.Callvirt, module.ImportReference(dialog.Methods.Single(m => m.Name == "get_DisableMouseGrab")));
    il.Emit(OpCodes.Ldc_I4_1);
    il.Emit(OpCodes.Shl);
    il.Emit(OpCodes.Ldloc, flags);
    il.Emit(OpCodes.Or);
    il.Emit(OpCodes.Stloc, flags);
    var checkInventory = Instruction.Create(OpCodes.Ldloc, current);
    il.Emit(OpCodes.Ldloc, current);
    il.Emit(OpCodes.Isinst, pause);
    il.Emit(OpCodes.Brfalse, checkInventory);
    il.Emit(OpCodes.Ldloc, flags);
    il.Emit(OpCodes.Ldc_I4_8);
    il.Emit(OpCodes.Or);
    il.Emit(OpCodes.Stloc, flags);
    il.Append(checkInventory);
    il.Emit(OpCodes.Isinst, personal);
    il.Emit(OpCodes.Brtrue, addInventory);
    il.Emit(OpCodes.Ldloc, current);
    il.Emit(OpCodes.Isinst, container);
    il.Emit(OpCodes.Dup);
    il.Emit(OpCodes.Brfalse, noContainer);
    il.Emit(OpCodes.Callvirt, inventory);
    il.Emit(OpCodes.Brtrue, addInventory);
    il.Emit(OpCodes.Br, advance);
    il.Append(noContainer);
    il.Emit(OpCodes.Br, advance);
    il.Append(addInventory);
    il.Emit(OpCodes.Ldc_I4_4);
    il.Emit(OpCodes.Or);
    il.Emit(OpCodes.Stloc, flags);
    il.Append(advance);
    il.Emit(OpCodes.Ldc_I4_1);
    il.Emit(OpCodes.Add);
    il.Emit(OpCodes.Stloc, index);
    il.Append(testIndex);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldfld, list);
    il.Emit(OpCodes.Callvirt, count);
    il.Emit(OpCodes.Blt, loop);

    var exit = Instruction.Create(OpCodes.Ldloc, flags);
    il.Emit(OpCodes.Ldloc, flags);
    il.Emit(OpCodes.Ldc_I4_S, (sbyte)12);
    il.Emit(OpCodes.And);
    il.Emit(OpCodes.Ldc_I4_4);
    il.Emit(OpCodes.Ceq);
    il.Emit(OpCodes.Stloc, visible);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldfld, lastVisibility);
    il.Emit(OpCodes.Ldloc, visible);
    il.Emit(OpCodes.Beq, exit);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldloc, visible);
    il.Emit(OpCodes.Stfld, lastVisibility);
    il.Emit(OpCodes.Ldloc, visible);
    il.Emit(OpCodes.Call, report);
    il.Append(exit);
    il.Emit(OpCodes.Ret);

    var where = update.Body.Instructions.Single(i => IsCall(i, "System.Linq.Enumerable", "Where"));
    var first = update.Body.Instructions.First(i => i.Operand == list).Previous;
    var any = update.Body.Instructions.Where(i => IsCall(i, "System.Linq.Enumerable", "Any")).ToArray();
    if (any.Length != 2 || any[0].Next.OpCode != OpCodes.Stloc_2 ||
        any[1].Next.OpCode != OpCodes.Stloc_3 || update.Body.Instructions.IndexOf(where) >
        update.Body.Instructions.IndexOf(any[0]))
        throw new InvalidDataException("Unexpected mouse-grab dialog filter");
    var stop = any[1].Next.Next;
    var old = update.Body.Instructions.SkipWhile(i => i != first).TakeWhile(i => i != stop).ToArray();
    InsertBefore(update, first, Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Call, collect),
        Instruction.Create(OpCodes.Dup), Instruction.Create(OpCodes.Ldc_I4_1), Instruction.Create(OpCodes.And),
        Instruction.Create(OpCodes.Stloc_2), Instruction.Create(OpCodes.Ldc_I4_2), Instruction.Create(OpCodes.And),
        Instruction.Create(OpCodes.Ldc_I4_0), Instruction.Create(OpCodes.Cgt_Un), Instruction.Create(OpCodes.Stloc_3));
    foreach (var instruction in old) update.Body.GetILProcessor().Remove(instruction);
}

static void PatchAndroidBackgroundPause(ModuleDefinition module)
{
    var render = Find(module, "Vintagestory.Client.NoObf.ClientPlatformWindows", "window_RenderFrame");
    var wait = MobileNative(render.DeclaringType, "vsmobile_wait_for_foreground");
    wait.ReturnType = module.TypeSystem.Int32;
    var stopwatch = render.DeclaringType.Fields.Single(f => f.Name == "frameStopWatch");
    var restart = render.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>()
        .Single(m => m.DeclaringType.FullName == "System.Diagnostics.Stopwatch" && m.Name == "Restart");
    var renderStart = render.Body.Instructions[0];
    InsertBefore(render, renderStart, Instruction.Create(OpCodes.Call, wait),
        Instruction.Create(OpCodes.Brfalse, renderStart), Instruction.Create(OpCodes.Ldarg_0),
        Instruction.Create(OpCodes.Ldfld, stopwatch), Instruction.Create(OpCodes.Callvirt, restart));

    var embedded = Find(module, "Vintagestory.Client.ClientProgram", "ServerThreadStart");
    var server = module.GetType("Vintagestory.Server.ServerMain");
    var pauseChecks = embedded.Body.Instructions.Where(i => i.OpCode == OpCodes.Callvirt &&
        i.Operand is MethodReference target && target.Name == "get_IsGamePaused" &&
        target.DeclaringType.FullName == "Vintagestory.Client.NoObf.ClientPlatformAbstract").ToArray();
    if (pauseChecks.Length != 2 || embedded.Body.Variables[0].VariableType.FullName != server.FullName)
        throw new InvalidDataException("Unexpected embedded server pause checks");
    var isPaused = (MethodReference)pauseChecks[0].Operand;
    var sockets = server.Methods.Single(m => m.Name == "get_MainSockets");
    var backgrounded = MobileNative(embedded.DeclaringType, "vsmobile_is_backgrounded");
    backgrounded.ReturnType = module.TypeSystem.Int32;
    var shouldPause = new MethodDefinition("ShouldPauseEmbeddedAndroidServer",
        Mono.Cecil.MethodAttributes.Private | Mono.Cecil.MethodAttributes.Static, module.TypeSystem.Boolean);
    shouldPause.Parameters.Add(new ParameterDefinition("platform", Mono.Cecil.ParameterAttributes.None,
        isPaused.DeclaringType));
    shouldPause.Parameters.Add(new ParameterDefinition("server", Mono.Cecil.ParameterAttributes.None, server));
    embedded.DeclaringType.Methods.Add(shouldPause);
    var il = shouldPause.Body.GetILProcessor();
    var yes = Instruction.Create(OpCodes.Ldc_I4_1);
    var no = Instruction.Create(OpCodes.Ldc_I4_0);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Callvirt, isPaused);
    il.Emit(OpCodes.Brtrue, yes);
    il.Emit(OpCodes.Call, backgrounded);
    il.Emit(OpCodes.Brfalse, no);
    // Slot zero is the embedded client. Slot one is the externally reachable TCP listener.
    il.Emit(OpCodes.Ldarg_1);
    il.Emit(OpCodes.Callvirt, sockets);
    il.Emit(OpCodes.Ldc_I4_1);
    il.Emit(OpCodes.Ldelem_Ref);
    il.Emit(OpCodes.Ldnull);
    il.Emit(OpCodes.Ceq);
    il.Emit(OpCodes.Ret);
    il.Append(yes);
    il.Emit(OpCodes.Ret);
    il.Append(no);
    il.Emit(OpCodes.Ret);
    foreach (var check in pauseChecks)
    {
        InsertBefore(embedded, check, Instruction.Create(OpCodes.Ldloc_0));
        check.OpCode = OpCodes.Call;
        check.Operand = shouldPause;
    }

    foreach (string type in new[] { server.FullName, "Vintagestory.Server.ServerThread",
        "Vintagestory.Client.NoObf.ClientThread" })
    {
        var process = Find(module, type, "Process");
        var sleep = process.Body.Instructions.First(i => IsCall(i, "System.Threading.Thread", "Sleep"));
        var idle = MobileNative(process.DeclaringType, "vsmobile_worker_idle_delay", module.TypeSystem.Int32);
        idle.ReturnType = module.TypeSystem.Int32;
        if (type == "Vintagestory.Server.ServerThread")
        {
            // Only defer idle wakes from the workers already suspended by the server.
            if (sleep.Previous.Operand is not FieldReference { Name: "SleepMs" })
                throw new InvalidDataException("Unexpected server worker delay");
            InsertBefore(process, sleep, Instruction.Create(OpCodes.Ldloc_0), Instruction.Create(OpCodes.Brfalse, sleep));
        }
        InsertBefore(process, sleep, Instruction.Create(OpCodes.Call, idle));
    }
}

static void PatchCreativeSearch(ModuleDefinition module)
{
    var build = Find(module, "Vintagestory.Common.CreativeTab", "CreateSearchCache");
    var count = (MethodReference)build.Body.Instructions.Single(i => i.OpCode == OpCodes.Callvirt &&
        i.Operand is MethodReference { Name: "get_Count" }).Operand;
    var inventory = build.DeclaringType.Methods.Single(m => m.Name == "get_Inventory");
    var dictionaries = build.Body.Instructions.Where(i => i.OpCode == OpCodes.Newobj &&
        i.Operand is MethodReference { DeclaringType.Name: "Dictionary`2", Parameters.Count: 0 }).ToArray();
    if (dictionaries.Length != 2) throw new InvalidDataException("Unexpected creative search caches");
    var capacity = new VariableDefinition(module.TypeSystem.Int32);
    build.Body.Variables.Add(capacity);
    InsertBefore(build, build.Body.Instructions[0], Instruction.Create(OpCodes.Ldarg_0),
        Instruction.Create(OpCodes.Call, inventory), Instruction.Create(OpCodes.Callvirt, count),
        Instruction.Create(OpCodes.Stloc, capacity));
    foreach (var create in dictionaries)
    {
        var original = (MethodReference)create.Operand;
        var constructor = new MethodReference(".ctor", module.TypeSystem.Void, original.DeclaringType) { HasThis = true };
        constructor.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
        InsertBefore(build, create, Instruction.Create(OpCodes.Ldloc, capacity));
        create.Operand = constructor;
    }

    var disposed = build.Body.Instructions.Single(i => i.Operand is FieldReference { Name: "disposed" });
    var loop = disposed.Previous.Previous.Previous;
    if (loop.OpCode != OpCodes.Ldarg_1) throw new InvalidDataException("Unexpected creative cache loop");
    var wait = Instruction.Create(OpCodes.Call, MobileNative(build.DeclaringType, "vsmobile_wait_for_client_work"));
    Retarget(build, loop, wait);
    InsertBefore(build, loop, wait);
}

static void PatchHandbookWork(ModuleDefinition module)
{
    foreach (string type in new[] {
        "Vintagestory.GameContent.ModSystemSurvivalHandbook", "Vintagestory.GameContent.ModSystemCommandHandbook"})
    {
        var create = Find(module, type, "onCreatePagesAsync");
        var wait = MobileNative(create.DeclaringType, "vsmobile_wait_for_client_work");
        var shutdownChecks = create.Body.Instructions.Where(i => i.OpCode == OpCodes.Callvirt &&
            i.Operand is MethodReference { Name: "get_IsShuttingDown" }).ToArray();
        if (shutdownChecks.Length < 2) throw new InvalidDataException("Unexpected handbook build loops");
        foreach (var check in shutdownChecks)
        {
            var boundary = check.Previous.Previous;
            if (boundary.OpCode != OpCodes.Ldarg_0) throw new InvalidDataException("Unexpected handbook shutdown check");
            var checkpoint = Instruction.Create(OpCodes.Call, wait);
            Retarget(create, boundary, checkpoint);
            InsertBefore(create, boundary, checkpoint);
        }
    }

    var pages = Find(module, "Vintagestory.GameContent.GuiDialogHandbook", "LoadPages_Async");
    var allPages = pages.DeclaringType.Fields.Single(f => f.Name == "allHandbookPages");
    var index = pages.DeclaringType.Fields.Single(f => f.Name == "pageNumberByPageCode");
    var getCount = (MethodReference)pages.Body.Instructions.Single(i => i.OpCode == OpCodes.Callvirt &&
        i.Operand is MethodReference { Name: "get_Count" }).Operand;
    var appended = pages.Body.Instructions.Single(i => i.OpCode == OpCodes.Callvirt &&
        i.Operand is MethodReference { Name: "AddRange" });
    var reserve = new MethodReference("EnsureCapacity", module.TypeSystem.Int32, index.FieldType) { HasThis = true };
    reserve.Parameters.Add(new ParameterDefinition(module.TypeSystem.Int32));
    InsertBefore(pages, appended.Next, Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldfld, index),
        Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldfld, allPages),
        Instruction.Create(OpCodes.Callvirt, getCount), Instruction.Create(OpCodes.Callvirt, reserve),
        Instruction.Create(OpCodes.Pop));
}

static void SkipDisabledServerProfiling(ModuleDefinition module)
{
    var process = Find(module, "Vintagestory.Server.ServerMain", "Process");
    var begin = process.Body.Instructions.Single(i => i.OpCode == OpCodes.Callvirt &&
        i.Operand is MethodReference target && target.Name == "Begin" &&
        target.DeclaringType.FullName == "Vintagestory.API.Common.FrameProfilerUtil");
    var profiler = process.Body.Instructions.Single(i => i.OpCode == OpCodes.Ldstr &&
        (string)i.Operand == "{0} players online - ").Previous;
    var enabled = process.Body.Instructions.Select(i => i.Operand).OfType<FieldReference>()
        .First(f => f.Name == "Enabled" && f.DeclaringType.Name == "FrameProfilerUtil");
    if (profiler.OpCode != OpCodes.Ldsfld)
        throw new InvalidDataException("Unexpected server profiling setup");
    var guard = Instruction.Create(OpCodes.Ldsfld, (FieldReference)profiler.Operand);
    ExpandBranches(process);
    Retarget(process, profiler, guard);
    InsertBefore(process, profiler, guard, Instruction.Create(OpCodes.Ldfld, enabled),
        Instruction.Create(OpCodes.Brfalse, begin.Next));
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
    var render = beforeOit.Methods.Single(m => m.Name == "OnRenderFrame");
    CacheRenderArrayLiterals(render, "transparencyAttachments", "accumulationClearColor", "revealClearColor");
    CacheRenderArrayLiterals(Find(module, "Vintagestory.Client.NoObf.ClientPlatformWindows", "RenderFinalComposition"),
        "finalColorAttachments", "ambientOcclusionAttachments", "sceneAttachments");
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

static void CacheRenderArrayLiterals(MethodDefinition render, params string[] fieldNames)
{
    var type = render.DeclaringType;
    var constructor = type.Methods.Single(m => m.IsConstructor && !m.IsStatic);
    var done = constructor.Body.Instructions.Single(i => i.OpCode == OpCodes.Ret);
    var arrays = render.Body.Instructions.Where(i => i.OpCode == OpCodes.Newarr).ToArray();
    if (arrays.Length != fieldNames.Length)
        throw new InvalidDataException("Unexpected frame arrays in " + render.FullName);
    var il = render.Body.GetILProcessor();
    for (int index = 0; index < arrays.Length; index++)
    {
        var array = arrays[index];
        var first = array.Previous;
        var initialize = render.Body.Instructions.SkipWhile(i => i != array.Next)
            .TakeWhile(i => !i.OpCode.Name.StartsWith("stloc", StringComparison.Ordinal)).ToArray();
        var typeRef = (TypeReference)array.Operand;
        if (!first.OpCode.Name.StartsWith("ldc.i4", StringComparison.Ordinal) ||
            typeRef.MetadataType != MetadataType.Single && typeRef.FullName != "OpenTK.Graphics.OpenGL.DrawBuffersEnum" ||
            initialize.Any(i => i.OpCode.Code is not (Code.Dup or Code.Ldtoken or Code.Call or Code.Stelem_I4)
                && !i.OpCode.Name.StartsWith("ldc.i4", StringComparison.Ordinal)))
            throw new InvalidDataException("Unexpected frame array initializer in " + render.FullName);
        var field = new FieldDefinition(fieldNames[index],
            Mono.Cecil.FieldAttributes.Private | Mono.Cecil.FieldAttributes.InitOnly, new ArrayType(typeRef));
        type.Fields.Add(field);
        var initialization = new[] { first, array }.Concat(initialize).Select(i => i.Operand switch
        {
            int value => Instruction.Create(i.OpCode, value),
            sbyte value => Instruction.Create(i.OpCode, value),
            MethodReference { Name: "InitializeArray" } value => Instruction.Create(i.OpCode, value),
            FieldReference value => Instruction.Create(i.OpCode, value),
            TypeReference value => Instruction.Create(i.OpCode, value),
            null => Instruction.Create(i.OpCode),
            _ => throw new InvalidDataException("Invalid frame array literal")
        });
        InsertBefore(constructor, done, new[] { Instruction.Create(OpCodes.Ldarg_0) }
            .Concat(initialization).Append(Instruction.Create(OpCodes.Stfld, field)).ToArray());
        first.OpCode = OpCodes.Ldarg_0;
        first.Operand = null;
        array.OpCode = OpCodes.Ldfld;
        array.Operand = field;
        foreach (var instruction in initialize) il.Remove(instruction);
    }
    ExpandBranches(render);
}

static void PatchDynamicLightSelection(ModuleDefinition module)
{
    var frame = Find(module, "Vintagestory.Client.NoObf.SystemRenderPlayerEffects", "onBeforeRender");
    var limit = frame.DeclaringType.Fields.Single(f => f.Name == "maxDynLights");
    var reset = frame.Body.Instructions.Single(i => i.OpCode == OpCodes.Stfld &&
        i.Operand is FieldReference { Name: "PointLightsCount" });
    var perception = frame.Body.Instructions.Single(i => i.OpCode == OpCodes.Ldfld &&
        i.Operand is FieldReference { Name: "api" }).Previous.Previous;
    var closure = frame.Body.Instructions[0];
    var storeClosure = closure.Next;
    if (closure.OpCode != OpCodes.Newobj || storeClosure.OpCode != OpCodes.Stloc_0 ||
        perception.OpCode != OpCodes.Ldarg_0)
        throw new InvalidDataException("Unexpected dynamic light update");

    // Reset the shader before skipping the light search. Perception effects
    // still run every frame, including when the user turns dynamic lights off.
    InsertBefore(frame, reset.Next, Instruction.Create(OpCodes.Ldarg_0),
        Instruction.Create(OpCodes.Ldfld, limit), Instruction.Create(OpCodes.Ldc_I4_0),
        Instruction.Create(OpCodes.Ble, perception),
        Instruction.Create(OpCodes.Newobj, (MethodReference)closure.Operand), Instruction.Create(OpCodes.Stloc_0));
    var il = frame.Body.GetILProcessor();
    il.Remove(closure);
    il.Remove(storeClosure);

    // LINQ keeps the same stable distance order and only materializes as
    // many nearby lights as the shader can accept.
    var materialize = frame.Body.Instructions.Single(i => IsCall(i, "System.Linq.Enumerable", "ToArray"));
    var source = (GenericInstanceMethod)materialize.Operand;
    var take = typeof(Enumerable).GetMethods().Single(m => m.Name == nameof(Enumerable.Take) &&
        m.GetParameters()[1].ParameterType == typeof(int));
    var bounded = new GenericInstanceMethod(module.ImportReference(take));
    bounded.GenericArguments.Add(source.GenericArguments.Single());
    InsertBefore(frame, materialize, Instruction.Create(OpCodes.Ldarg_0),
        Instruction.Create(OpCodes.Ldfld, limit), Instruction.Create(OpCodes.Call, bounded));

    var lightFilter = frame.DeclaringType.NestedTypes.SelectMany(t => t.Methods).Single(m =>
        m.HasBody && m.Name.Contains("<onBeforeRender>") && m.ReturnType.MetadataType == MetadataType.Boolean);
    var reads = lightFilter.Body.Instructions.Where(i =>
        i.Operand is MethodReference { Name: "get_LightHsv" }).ToArray();
    if (reads.Length != 2 || reads[0].Next.OpCode != OpCodes.Brfalse_S || reads[0].Next.Next != reads[1].Previous)
        throw new InvalidDataException("Unexpected entity light filter");
    var isNull = reads[0].Next;
    var noLight = (Instruction)isNull.Operand;
    InsertBefore(lightFilter, isNull, Instruction.Create(OpCodes.Dup));
    isNull.OpCode = OpCodes.Brtrue;
    isNull.Operand = reads[1].Next;
    InsertBefore(lightFilter, reads[1].Previous, Instruction.Create(OpCodes.Pop), Instruction.Create(OpCodes.Br, noLight));
    il = lightFilter.Body.GetILProcessor();
    il.Remove(reads[1].Previous);
    il.Remove(reads[1]);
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
    var settings = getLanguage.DeclaringType.Fields.Single(f => f.Name == "Inst");
    var save = change.Body.Instructions.Select(i => i.Operand).OfType<MethodReference>()
        .Single(m => m.DeclaringType.FullName == "Vintagestory.Common.SettingsBase" && m.Name == "Save");
    var equals = module.ImportReference(typeof(string).GetMethod("op_Equality", [typeof(string), typeof(string)])!);
    var enqueue = Find(module, screenType, "EnqueueMainThreadTask");
    var constructor = module.ImportReference(typeof(Action).GetConstructor([typeof(object), typeof(nint)])!);

    var showInterface = new MethodDefinition("ShowAndroidLanguageOptions",
        Mono.Cecil.MethodAttributes.Assembly, module.TypeSystem.Void);
    owner.Methods.Add(showInterface);
    var il = showInterface.Body.GetILProcessor();
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Call, getLocale);
    il.Emit(OpCodes.Stfld, lang);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Call, Find(module, settingsType, "updateButtonBounds"));
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldc_I4_1);
    il.Emit(OpCodes.Call, Find(module, settingsType, "OnInterfaceOptions"));
    il.Emit(OpCodes.Ret);

    var menuSettings = module.GetType("Vintagestory.Client.NoObf.GuiScreenSettings");
    var currentScreen = module.GetType(screenType).Fields.Single(f => f.Name == "CurrentScreen");
    var screenManager = menuSettings.BaseType.Resolve().Fields.Single(f => f.Name == "ScreenManager");
    var menu = menuSettings.Fields.Single(f => f.Name == "gameSettingsMenu");
    var reopen = new MethodDefinition("ReloadAndroidMenuLanguage", Mono.Cecil.MethodAttributes.Assembly, module.TypeSystem.Void);
    menuSettings.Methods.Add(reopen);
    il = reopen.Body.GetILProcessor();
    var done = Instruction.Create(OpCodes.Ret);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldfld, screenManager);
    il.Emit(OpCodes.Ldfld, currentScreen);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Bne_Un, done);
    // Reuse the game's normal menu reset so cached screens and sidebar labels
    // are disposed together. Reopen settings on the same page.
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldfld, screenManager);
    il.Emit(OpCodes.Dup);
    il.Emit(OpCodes.Callvirt, Find(module, screenType, "StartMainMenu"));
    il.Emit(OpCodes.Dup);
    il.Emit(OpCodes.Ldtoken, menuSettings);
    il.Emit(OpCodes.Call, module.ImportReference(typeof(Type).GetMethod(nameof(Type.GetTypeFromHandle))!));
    il.Emit(OpCodes.Callvirt, Find(module, screenType, "LoadAndCacheScreen"));
    il.Emit(OpCodes.Ldfld, currentScreen);
    il.Emit(OpCodes.Castclass, menuSettings);
    il.Emit(OpCodes.Ldfld, menu);
    il.Emit(OpCodes.Callvirt, showInterface);
    il.Append(done);

    var refresh = new MethodDefinition("RefreshAndroidLanguageOptions",
        Mono.Cecil.MethodAttributes.Private, module.TypeSystem.Void);
    owner.Methods.Add(refresh);
    il = refresh.Body.GetILProcessor();
    var refreshInWorld = Instruction.Create(OpCodes.Pop);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Ldfld, owner.Fields.Single(f => f.Name == "handler"));
    il.Emit(OpCodes.Isinst, menuSettings);
    il.Emit(OpCodes.Dup);
    il.Emit(OpCodes.Brfalse, refreshInWorld);
    il.Emit(OpCodes.Callvirt, reopen);
    il.Emit(OpCodes.Ret);
    il.Append(refreshInWorld);
    il.Emit(OpCodes.Ldarg_0);
    il.Emit(OpCodes.Call, showInterface);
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
        Instruction.Create(OpCodes.Ldsfld, settings), Instruction.Create(OpCodes.Ldc_I4_1),
        Instruction.Create(OpCodes.Callvirt, save), Instruction.Create(OpCodes.Pop),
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

void ReplaceShaderRange(string path, string from, string to, string replacement, bool readStaged = false)
{
    string destination = Path.Combine(stage, path);
    string shader = File.ReadAllText(readStaged ? destination : Path.Combine(game, path))
        .Replace("\r\n", "\n", StringComparison.Ordinal);
    int first = shader.IndexOf(from, StringComparison.Ordinal);
    int end = first < 0 ? -1 : shader.IndexOf(to, first + from.Length, StringComparison.Ordinal);
    if (end < 0 || shader.IndexOf(from, first + from.Length, StringComparison.Ordinal) >= 0)
        throw new InvalidDataException("Unexpected shader layout in " + path);
    Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
    File.WriteAllText(destination, shader[..first] + replacement + shader[end..]);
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
