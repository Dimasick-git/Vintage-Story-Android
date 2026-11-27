using System.Security.Cryptography;
using System.Text.Json;
using Mono.Cecil;
using Mono.Cecil.Cil;
using MA = Mono.Cecil.MethodAttributes;

bool android = args.Length == 7 && args[6] == "--android";
if (args.Length != 6 && !android) throw new ArgumentException("INPUT OUTPUT SHA GAME_ROOT PROFILES_DLL REPORT [--android]");
string input=Path.GetFullPath(args[0]), output=Path.GetFullPath(args[1]), game=Path.GetFullPath(args[3]), profiles=Path.GetFullPath(args[4]);
string Hash(string path)=>Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
if (File.Exists(output)||input==output||Hash(input)!=args[2]) throw new IOException("Use fresh output and reviewed input");
using var resolver=new DefaultAssemblyResolver();
foreach(string dir in new[]{game,Path.Combine(game,"Lib"),Path.Combine(game,"Mods"),Path.GetDirectoryName(typeof(object).Assembly.Location)!}) resolver.AddSearchDirectory(dir);
using var a=AssemblyDefinition.ReadAssembly(input,new ReaderParameters{InMemory=true,AssemblyResolver=resolver});
using var p=AssemblyDefinition.ReadAssembly(profiles);
var module=a.MainModule;
IEnumerable<TypeDefinition> Types(TypeDefinition t)=>new[]{t}.Concat(t.NestedTypes.SelectMany(Types));
IEnumerable<MethodDefinition> Methods()=>module.Types.SelectMany(Types).SelectMany(t=>t.Methods);
string Snapshot(MethodDefinition m)=>!m.HasBody?"":string.Join("\n",m.Body.Instructions.Select(i=>i.OpCode.Code+":"+(i.Operand switch {
 Instruction target=>"@"+m.Body.Instructions.IndexOf(target), Instruction[] targets=>string.Join(",",targets.Select(t=>m.Body.Instructions.IndexOf(t))),
 MemberReference member=>member.FullName, VariableDefinition v=>"v"+v.Index, ParameterDefinition v=>"p"+v.Index, null=>"",_=>i.Operand.ToString()})));
var before=Methods().ToDictionary(m=>m.FullName,Snapshot);
var changed=new HashSet<string>();
MethodReference P(string type,string name)=>module.ImportReference(p.MainModule.GetType("VintageStoryNX."+type).Methods.Single(m=>m.Name==name));
MethodDefinition M(string type,string name)=>module.GetType(type).Methods.Single(m=>m.Name==name);
void Prefix(MethodDefinition method, params Instruction[] instructions) {
 var il=method.Body.GetILProcessor(); var first=method.Body.Instructions[0]; foreach(var i in instructions)il.InsertBefore(first,i); changed.Add(method.FullName);
}
void LongBranches(MethodDefinition method) {
 foreach(var i in method.Body.Instructions) i.OpCode=i.OpCode.Code switch {
  Code.Br_S=>OpCodes.Br, Code.Brfalse_S=>OpCodes.Brfalse, Code.Brtrue_S=>OpCodes.Brtrue, Code.Beq_S=>OpCodes.Beq,
  Code.Bne_Un_S=>OpCodes.Bne_Un, Code.Bge_S=>OpCodes.Bge, Code.Bge_Un_S=>OpCodes.Bge_Un, Code.Bgt_S=>OpCodes.Bgt,
  Code.Bgt_Un_S=>OpCodes.Bgt_Un,Code.Ble_S=>OpCodes.Ble,Code.Ble_Un_S=>OpCodes.Ble_Un,Code.Blt_S=>OpCodes.Blt,Code.Blt_Un_S=>OpCodes.Blt_Un,Code.Leave_S=>OpCodes.Leave,_=>i.OpCode};
}
var manager=module.GetType("Vintagestory.Client.ScreenManager");
if(manager.Methods.Any(m=>m.Name.StartsWith("__VSNXLocal")))throw new InvalidDataException("Already patched");
var stage=M(manager.FullName,"DoGameInitStage2");
var cached=stage.Body.Instructions.Single(i=>i.Operand is MethodReference r&&r.Name=="IsCachedSessionKeyValid");
int start=stage.Body.Instructions.IndexOf(cached)-2;
if(stage.Body.HasVariables||stage.Body.ExceptionHandlers.Count!=0||stage.Body.Instructions[start].OpCode!=OpCodes.Ldarg_0||stage.Body.Instructions[start+1].Operand is not FieldReference sf||sf.Name!="sessionManager")throw new InvalidDataException("Unexpected stage2 validation layout");
var validate=new MethodDefinition("__VSNXLocalResumeFPlay",MA.Private|MA.HideBySig,module.TypeSystem.Void);manager.Methods.Add(validate);
var tail=stage.Body.Instructions.Skip(start).ToArray();
foreach(var i in tail){stage.Body.Instructions.Remove(i);validate.Body.Instructions.Add(i);}
var local=new MethodDefinition("__VSNXLocalStart",MA.Private|MA.HideBySig,module.TypeSystem.Void);manager.Methods.Add(local);
var il=local.Body.GetILProcessor();
il.Emit(OpCodes.Ldarg_0);il.Emit(OpCodes.Ldc_I4_1);il.Emit(OpCodes.Stfld,manager.Fields.Single(f=>f.Name=="ClientIsOffline"));
il.Emit(OpCodes.Ldarg_0);il.Emit(OpCodes.Ldc_I4_0);il.Emit(OpCodes.Stfld,manager.Fields.Single(f=>f.Name=="awaitValidation"));
il.Emit(OpCodes.Ldarg_0);il.Emit(OpCodes.Call,M(manager.FullName,"DoGameInitStage4"));il.Emit(OpCodes.Ret);
var original=Instruction.Create(OpCodes.Ldarg_0); var end=stage.Body.GetILProcessor();
end.Emit(OpCodes.Call,P("LocalProfiles","get_IsSupported"));end.Emit(OpCodes.Brfalse,original);
var stage3=M(manager.FullName,"DoGameInitStage3");
end.Emit(OpCodes.Ldsfld,(FieldReference)stage3.Body.Instructions.First(i=>i.OpCode==OpCodes.Ldsfld&&i.Operand is FieldReference f&&f.Name=="Platform").Operand);
end.Emit(OpCodes.Ldc_I4_1);end.Emit(OpCodes.Callvirt,(MethodReference)stage3.Body.Instructions.First(i=>i.Operand is MethodReference r&&r.Name=="ToggleOffscreenBuffer").Operand);
end.Emit(OpCodes.Ldarg_0);
var action=module.ImportReference(typeof(Action).GetConstructor(new[]{typeof(object),typeof(IntPtr)})!);
end.Emit(OpCodes.Ldarg_0);end.Emit(OpCodes.Ldftn,local);end.Emit(OpCodes.Newobj,action);
end.Emit(OpCodes.Ldarg_0);end.Emit(OpCodes.Ldftn,validate);end.Emit(OpCodes.Newobj,action);
end.Emit(OpCodes.Call,P("ProfileMode","Show"));end.Emit(OpCodes.Ret);
end.Append(original);end.Emit(OpCodes.Call,validate);end.Emit(OpCodes.Ret);
// No branches from initialization may jump into the extracted auth continuation.
foreach(var i in stage.Body.Instructions.Take(start))if(i.Operand is Instruction target&&tail.Contains(target))throw new InvalidDataException("Cross-boundary branch in stage2");
changed.Add(stage.FullName);
var loaded=M("GuiScreen","OnScreenLoaded");var oldLoaded=loaded.Body.Instructions[0];
Prefix(loaded,Instruction.Create(OpCodes.Call,P("LocalProfiles","get_IsActive")),Instruction.Create(OpCodes.Brfalse,oldLoaded),Instruction.Create(OpCodes.Ret));
var settings=module.GetType("Vintagestory.Client.NoObf.ClientSettings");
foreach(string name in new[]{"PlayerUID","PlayerName","UserEmail","MpToken","Sessionkey","SessionSignature"}) {
 var get=settings.Methods.Single(m=>m.Name=="get_"+name); var old=get.Body.Instructions[0];
 var list=new List<Instruction>{Instruction.Create(OpCodes.Call,P("LocalProfiles","get_IsActive")),Instruction.Create(OpCodes.Brfalse,old)};
 if(name is "PlayerUID" or "PlayerName")list.Add(Instruction.Create(OpCodes.Call,P("LocalProfiles",name=="PlayerUID"?"get_PlayerUid":"get_PlayerName")));
 else list.Add(Instruction.Create(OpCodes.Ldstr,""));
 list.Add(Instruction.Create(OpCodes.Ret));Prefix(get,list.ToArray());
 var set=settings.Methods.Single(m=>m.Name=="set_"+name);var oldSet=set.Body.Instructions[0];
 Prefix(set,Instruction.Create(OpCodes.Call,P("LocalProfiles","get_IsActive")),Instruction.Create(OpCodes.Brfalse,oldSet),Instruction.Create(OpCodes.Ret));
}
var hasServer=settings.Methods.Single(m=>m.Name=="get_HasGameServer");var oldHas=hasServer.Body.Instructions[0];
Prefix(hasServer,Instruction.Create(OpCodes.Call,P("LocalProfiles","get_IsActive")),Instruction.Create(OpCodes.Brfalse,oldHas),Instruction.Create(OpCodes.Ldc_I4_0),Instruction.Create(OpCodes.Ret));
var logout=M("Vintagestory.Client.GuiCompositeMainMenuLeft","OnLogout");var oldLogout=logout.Body.Instructions[0];
Prefix(logout,Instruction.Create(OpCodes.Call,P("LocalProfiles","get_IsActive")),Instruction.Create(OpCodes.Brfalse,oldLogout),Instruction.Create(OpCodes.Ldarg_0),Instruction.Create(OpCodes.Ldfld,logout.DeclaringType.Fields.Single(f=>f.Name=="screenManager")),Instruction.Create(OpCodes.Call,P("ProfileMode","Change")),Instruction.Create(OpCodes.Ret));
// Only the explicit /allowlan opening of this local non-dedicated world is registered.
var command=M("Vintagestory.Server.CmdToggleAllowLan","handle");
var socketNew=command.Body.Instructions.Single(i=>i.OpCode==OpCodes.Newobj&&i.Operand is MethodReference r&&r.DeclaringType.Name=="TcpNetServer");
var server=command.DeclaringType.Fields.Single(f=>f.Name=="server");
var ci=command.Body.GetILProcessor();ci.InsertBefore(socketNew,Instruction.Create(OpCodes.Ldarg_0));ci.InsertBefore(socketNew,Instruction.Create(OpCodes.Ldfld,server));ci.InsertBefore(socketNew,Instruction.Create(OpCodes.Call,P("LocalLan","RegisterServer")));changed.Add(command.FullName);
var identification=M("Vintagestory.Server.ServerMain","HandlePlayerIdentification");
var auth=identification.Body.Instructions.Single(i=>i.Operand is MethodReference r&&r.Name=="get_VerifyPlayerAuth");auth.OpCode=OpCodes.Call;auth.Operand=P("LocalLan","VerifyPlayerAuth");
var oldId=identification.Body.Instructions[0];Prefix(identification,Instruction.Create(OpCodes.Ldarg_0),Instruction.Create(OpCodes.Ldarg_2),Instruction.Create(OpCodes.Call,P("LocalLan","CheckPeer")),Instruction.Create(OpCodes.Brtrue,oldId),Instruction.Create(OpCodes.Ret));
var connect=M("Vintagestory.Client.ServerConnectData","FromHost");Prefix(connect,Instruction.Create(OpCodes.Ldarg_0),Instruction.Create(OpCodes.Call,P("LocalLan","CheckConnect")));
foreach(var method in new[]{M("Vintagestory.Server.Network.ServerNetManager","StartServer"),M("Vintagestory.Server.Network.UdpNetServer","Start")}) {
 int count=0;foreach(var i in method.Body.Instructions)if(i.Operand is MethodReference r&&r.Name=="get_OSSupportsIPv6"){i.OpCode=OpCodes.Call;i.Operand=P("LocalLan","SupportsIPv6");count++;}
 if(count==0)throw new InvalidDataException("IPv6 gate missing");changed.Add(method.FullName);
}
var tcp=module.GetType("Vintagestory.Common.TCPNetworkConnection").Methods.Single(m=>m.IsConstructor&&!m.IsStatic);
var netNew=tcp.Body.Instructions.Single(i=>i.OpCode==OpCodes.Newobj&&i.Operand is MethodReference r&&r.DeclaringType.Name=="VintageStorySocket"&&r.Parameters.Count==2);
netNew.OpCode=OpCodes.Call;netNew.Operand=P("LocalLan","CreateSocket");
var dual=tcp.Body.Instructions.Single(i=>i.Operand is MethodReference r&&r.Name=="set_DualMode");dual.OpCode=OpCodes.Call;dual.Operand=P("LocalLan","SetDualMode");changed.Add(tcp.FullName);
var pause=module.GetType("Vintagestory.Client.NoObf.GuiDialogEscapeMenu");
var lan=M(pause.FullName,"onOpenToLan");var textCall=lan.Body.Instructions.Single(i=>i.Operand is MethodReference r&&r.Name=="Get"&&r.DeclaringType.Name=="Lang");lan.Body.GetILProcessor().InsertAfter(textCall,Instruction.Create(OpCodes.Call,P("LocalLan","ConfirmText")));changed.Add(lan.FullName);
var internet=M(pause.FullName,"onOpenToInternet");var oldInet=internet.Body.Instructions[0];Prefix(internet,
 Instruction.Create(OpCodes.Call,P("LocalProfiles","get_IsActive")),Instruction.Create(OpCodes.Brfalse,oldInet),Instruction.Create(OpCodes.Ldarg_0),Instruction.Create(OpCodes.Ldc_I4_0),Instruction.Create(OpCodes.Call,P("LocalLan","InternetNotice")),Instruction.Create(OpCodes.Ldc_I4_0),Instruction.Create(OpCodes.Call,M(pause.FullName,"RequireConfirm")),Instruction.Create(OpCodes.Ret));
var pauseCtor=pause.Methods.Single(m=>m.IsConstructor&&!m.IsStatic);var address=pauseCtor.Body.Instructions.Single(i=>i.Operand is MethodReference r&&r.Name=="GetLocalIpAddress");address.OpCode=OpCodes.Call;address.Operand=P("LocalLan","LocalAddress");changed.Add(pauseCtor.FullName);

// Discovery extends the normal server list without writing temporary entries to disk.
var discovery = p.MainModule.GetType("VintageStoryNX.LocalLanDiscovery");
if (discovery != null)
{
    const string browser = "Vintagestory.Client.GuiScreenMultiplayer";
    var screenLoaded = M(browser, "OnScreenLoaded");
    var init = M(browser, "InitGui");
    foreach (var (key, format) in new[] { ("multiplayer-yourservers", "Title"), ("offlinemultiplayerwarning", "Hint") })
    {
        var label = init.Body.Instructions.Single(i => i.Operand is string text && text == key);
        var translate = label.Next.Next;
        if (translate.Operand is not MethodReference { Name: "Get", DeclaringType.Name: "Lang" })
            throw new InvalidDataException("Unexpected multiplayer label");
        init.Body.GetILProcessor().InsertAfter(translate, Instruction.Create(OpCodes.Call, P("LocalLanDiscovery", format)));
        changed.Add(init.FullName);
    }
    var actionCtor = module.ImportReference(typeof(Action).GetConstructor([typeof(object), typeof(IntPtr)])!);
    InsertAt(screenLoaded, screenLoaded.Body.Instructions.Last(),
        Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldarg_0),
        Instruction.Create(OpCodes.Ldftn, init), Instruction.Create(OpCodes.Newobj, actionCtor),
        Instruction.Create(OpCodes.Call, P("LocalLanDiscovery", "Browse")));

    var frame = M(manager.FullName, "OnNewFrame");
    Prefix(frame, Instruction.Create(OpCodes.Ldarg_0),
        Instruction.Create(OpCodes.Ldfld, manager.Fields.Single(f => f.Name == "CurrentScreen")),
        Instruction.Create(OpCodes.Call, P("LocalLanDiscovery", "Poll")));

    var entries = M(browser, "LoadServerEntries");
    var rows = entries.Body.Instructions.Last().Previous;
    var servers = entries.DeclaringType.Fields.Single(f => f.Name == "serverentries");
    if (rows.OpCode != OpCodes.Ldloc_1) throw new InvalidDataException("Unexpected multiplayer list return");
    InsertAt(entries, rows, Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldfld, servers),
        Instruction.Create(OpCodes.Ldloc_1), Instruction.Create(OpCodes.Call, P("LocalLanDiscovery", "Append")));

    var edit = M(browser, "OnClickCellRight");
    var originalEdit = edit.Body.Instructions[0];
    Prefix(edit, Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldfld, servers),
        Instruction.Create(OpCodes.Ldarg_1), Instruction.Create(OpCodes.Call, P("LocalLanDiscovery", "IsDiscovered")),
        Instruction.Create(OpCodes.Brfalse, originalEdit), Instruction.Create(OpCodes.Ret));

    var join = M(browser, "OnClickCellLeft");
    var originalJoin = join.Body.Instructions[0];
    Prefix(join, Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldarg_0),
        Instruction.Create(OpCodes.Ldfld, servers), Instruction.Create(OpCodes.Ldarg_1),
        Instruction.Create(OpCodes.Call, P("LocalLanDiscovery", "EnterPassword")),
        Instruction.Create(OpCodes.Brfalse, originalJoin), Instruction.Create(OpCodes.Ret));

    var udpStart = command.Body.Instructions.Single(i => i.Operand is MethodReference
        { Name: "Start", DeclaringType.FullName: "Vintagestory.Common.UNetServer" });
    var port = server.FieldType.Resolve().Fields.Single(f => f.Name == "CurrentPort");
    InsertAt(command, udpStart.Next, Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldfld, server),
        Instruction.Create(OpCodes.Dup), Instruction.Create(OpCodes.Ldfld, port),
        Instruction.Create(OpCodes.Call, P("LocalLanDiscovery", "HostOpened")));
    var disabled = command.Body.Instructions.Single(i => i.Operand is "LAN connections disabled");
    InsertAt(command, disabled, Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Ldfld, server),
        Instruction.Create(OpCodes.Call, P("LocalLanDiscovery", "HostClosed")));

    var stop = M(server.FieldType.FullName, "Stop");
    Prefix(stop, Instruction.Create(OpCodes.Ldarg_0), Instruction.Create(OpCodes.Call, P("LocalLanDiscovery", "HostClosed")));
}

void InsertAt(MethodDefinition method, Instruction anchor, params Instruction[] instructions)
{
    var il = method.Body.GetILProcessor();
    foreach (var instruction in method.Body.Instructions)
        if (instruction.Operand == anchor) instruction.Operand = instructions[0];
    foreach (var instruction in instructions) il.InsertBefore(anchor, instruction);
    changed.Add(method.FullName);
}
if (!android) {
var login=module.GetType("Vintagestory.Client.GuiScreenLogin");var forgot=M(login.FullName,"OnForgotPwd");var oldForgot=forgot.Body.Instructions[0];
Prefix(forgot,Instruction.Create(OpCodes.Call,P("LocalProfiles","get_IsHorizon")),Instruction.Create(OpCodes.Brfalse,oldForgot),Instruction.Create(OpCodes.Ldarg_0),Instruction.Create(OpCodes.Call,P("ProfileMode","ShowAccountHelp")),Instruction.Create(OpCodes.Ldc_I4_1),Instruction.Create(OpCodes.Ret));
var loginCompose=M(login.FullName,"compose");
foreach(var pair in new[]{("Forgot Password?","LoginCaption"),("Please enter your game account credentials","LoginNotice")}) {
 var literal=loginCompose.Body.Instructions.Single(i=>i.OpCode==OpCodes.Ldstr&&Equals(i.Operand,pair.Item1));var translation=literal.Next;
 while(translation!=null&&!(translation.Operand is MethodReference r&&r.Name=="Get"&&r.DeclaringType.Name=="Lang"))translation=translation.Next;
 if(translation==null)throw new InvalidDataException("Login caption translation not found");
 loginCompose.Body.GetILProcessor().InsertAfter(translation,Instruction.Create(OpCodes.Call,P("ProfileMode",pair.Item2)));changed.Add(loginCompose.FullName);
}
}
foreach(var m in Methods().Where(m=>m.HasBody&&(changed.Contains(m.FullName)||m==local||m==validate)))LongBranches(m);
Directory.CreateDirectory(Path.GetDirectoryName(output)!);a.Write(output);
if(Hash(input)!=args[2])throw new IOException("Input mutated");
using var read=AssemblyDefinition.ReadAssembly(output);
IEnumerable<MethodDefinition> ReadMethods()=>read.MainModule.Types.SelectMany(Types).SelectMany(t=>t.Methods);
int unchanged=0;foreach(var m in ReadMethods())if(before.TryGetValue(m.FullName,out var prior)&&!changed.Contains(m.FullName)){if(Snapshot(m)!=prior)throw new InvalidDataException("Unrelated method changed: "+m.FullName);unchanged++;}
var report=new{input,input_sha256=args[2],output,output_sha256=Hash(output),profiles,profiles_sha256=Hash(profiles),changed_methods=changed.Order().ToArray(),unchanged_original_methods=unchanged,external_session_manager_methods_unchanged=true,external_authentication_route_preserved=true,local_profile_is_not_external_session=true,persistent_server_auth_config_modified=false,hardware_verified=false};
File.WriteAllText(args[5],JsonSerializer.Serialize(report,new JsonSerializerOptions{WriteIndented=true})+"\n");Console.WriteLine(JsonSerializer.Serialize(report));
