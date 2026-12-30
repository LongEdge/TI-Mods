extern alias game;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using System.Threading;
using HarmonyLib;
using UnityEngine;
using UnityModManagerNet;
using Fleet=game::PavonisInteractive.TerraInvicta.TISpaceFleetState;
using Asset=game::PavonisInteractive.TerraInvicta.TISpaceAssetState;
using AddedEvent=game::PavonisInteractive.TerraInvicta.ShipsAddedToFleet;
using Ship=game::PavonisInteractive.TerraInvicta.TISpaceShipState;

namespace TIFleetValueApprox {
public static class Main {
    const string Owner="local.ti.fleet.value.approx.120";
    static UnityModManager.ModEntry entry;
    static Harmony harmony;
    static MethodInfo batch,inner,baseValue;
    static volatile bool enabled=true,ready,circuitOpen;
    static volatile int mainThread;
    static int rebaseEvery=16,minFleet=32;
    static int rebaseIndex=1,minIndex=1;
    static readonly int[] Rebase={4,16,32,64},Threshold={16,32,64,128};
    static readonly string[] RebaseLabels={"4","16","32","64"},ThresholdLabels={"16","32","64","128"};
    static string status="Starting",last="No eligible batch",message="";
    static long batches,eligible,playerBypass,scopeBypass,driftStops,exact,hit,incr,rebases,invalid,errors,avoidedScans,correctionSamples;
    static double maxCorrection,maxPercent;
    public static bool SkipEmptyOn=true,FastMembershipOn=true,AddCacheOn=true;
    static Func<List<Ship>,int> listVersion;
    static long emptyPre,emptyPost,emptySaved,lateMemory,versionChecks,scanChecks;
    internal static bool NonCombatAI(Fleet f){return Active&&f!=null&&f.faction!=null&&!f.faction.isActivePlayer&&!f.inCombat&&!game::PavonisInteractive.TerraInvicta.TIGlobalValuesState.isSpaceCombatEnabled;}
    static void InitVersion(){
        try{
            var fld=typeof(List<Ship>).GetField("_version",BindingFlags.Instance|BindingFlags.NonPublic);
            if(fld==null||fld.FieldType!=typeof(int))return;
            var dm=new DynamicMethod("FleetListVersion",typeof(int),new[]{typeof(List<Ship>)},typeof(Main),true);
            var il=dm.GetILGenerator();il.Emit(OpCodes.Ldarg_0);il.Emit(OpCodes.Ldfld,fld);il.Emit(OpCodes.Ret);
            var getter=(Func<List<Ship>,int>)dm.CreateDelegate(typeof(Func<List<Ship>,int>));
            var test=new List<Ship>();int v=getter(test);test.Add(null);
            if(getter(test)!=unchecked(v+1))return;
            test[0]=null;if(getter(test)!=unchecked(v+2))return;
            listVersion=getter;
        }catch{listVersion=null;}
    }
    static void CaptureVersion(Scope s,List<Ship> ships){
        s.VersionValid=false;
        if(!FastMembershipOn||listVersion==null)return;
        try{s.ListVersion=listVersion(ships);s.VersionValid=true;}catch{listVersion=null;}
    }
    [ThreadStatic] static Scope current;
    sealed class Scope {
        public Fleet Fleet;
        public bool Blocked,Valid,EmptyBefore,VersionValid;
        public int ListVersion;
        public List<Ship> List;
        public readonly List<Ship> Order=new List<Ship>();
        public double Sum;
        public int SinceRebase,Exact,Hit,Added,Rebases,Invalid;
        public long Start;
    }
    public struct State {internal object Previous;internal object Created;}
    static string Ms(long t){return (1000.0*t/Stopwatch.Frequency).ToString("F2",CultureInfo.InvariantCulture);}
    static bool Finite(double x){return !Double.IsNaN(x)&&!Double.IsInfinity(x);}
    static MethodInfo Check(int id,string name,string hash){
        var m=(MethodInfo)typeof(Fleet).Module.ResolveMethod(0x06000000+id);
        using(var sha=SHA256.Create()){
            string v=BitConverter.ToString(sha.ComputeHash(m.GetMethodBody().GetILAsByteArray())).Replace("-","").ToLowerInvariant();
            if(m.Name!=name||v!=hash)throw new InvalidOperationException("Game version mismatch: "+name);
        }
        return m;
    }
    static HarmonyMethod H(string name,int priority){
        var p=new HarmonyMethod(typeof(Main).GetMethod(name,BindingFlags.Static|BindingFlags.Public));p.priority=priority;return p;
    }
    static void Config(bool save){
        try{
            string path=Path.Combine(entry.Path,"fleet_config.txt");
            if(save)File.WriteAllLines(path,new[]{rebaseIndex.ToString(),minIndex.ToString(),Enhancements.SplitOn?"1":"0",Enhancements.TargetOn?"1":"0",Enhancements.FormationOn?"1":"0",SkipEmptyOn?"1":"0",FastMembershipOn?"1":"0",BatchVisual.Enabled?"1":"0",AddCacheOn?"1":"0"});
            else if(File.Exists(path)){
                var a=File.ReadAllLines(path);int n;
                if(a.Length>0&&int.TryParse(a[0],out n)&&n>=0&&n<Rebase.Length)rebaseIndex=n;
                if(a.Length>1&&int.TryParse(a[1],out n)&&n>=0&&n<Threshold.Length)minIndex=n;
                if(a.Length>2)Enhancements.SplitOn=a[2]=="1";if(a.Length>3)Enhancements.TargetOn=a[3]=="1";if(a.Length>4)Enhancements.FormationOn=a[4]=="1";
                if(a.Length>5)SkipEmptyOn=a[5]=="1";if(a.Length>6)FastMembershipOn=a[6]=="1";if(a.Length>7)BatchVisual.Enabled=a[7]=="1";if(a.Length>8)AddCacheOn=a[8]=="1";
            }
            rebaseEvery=Rebase[rebaseIndex];minFleet=Threshold[minIndex];
        }catch(Exception e){message=e.Message;}
    }
    public static bool Load(UnityModManager.ModEntry m){
        entry=m;mainThread=Thread.CurrentThread.ManagedThreadId;
        m.OnGUI=Draw;m.OnToggle=Toggle;m.OnUpdate=Update;Config(false);InitVersion();
        try{
            harmony=new Harmony(Owner);
            batch=Check(0x4470,"AddShipsToFleet","769905ebecc073c1505461fd737a0b567bfaf527eb22dcb4c3121589d3e2dd06");
            inner=Check(0x4472,"AddShipToFleet","c3254582154f65abe154e306db505614a7eac4c270cf0bbf65f5e5368161e931");
            baseValue=(MethodInfo)typeof(Fleet).Module.ResolveMethod(0x06004237);
            if(baseValue.DeclaringType!=typeof(Asset)||baseValue.Name!="SpaceCombatValue"||baseValue.ReturnType!=typeof(float))
                throw new InvalidOperationException("Unexpected fleet combat value method");
            harmony.Patch(inner,transpiler:H("ReplaceCalls",Priority.Normal));
            harmony.Patch(batch,prefix:H("Begin",Priority.First),finalizer:H("End",Priority.Last));
            ready=true;status="READY - approximate only AI ship-add batches";
        }catch(Exception e){
            ready=false;status="INACTIVE: "+e.Message;
            m.Logger.Error(e.ToString());
            if(harmony!=null)foreach(var method in new[]{inner,batch})if(method!=null)
                try{harmony.Unpatch(method,HarmonyPatchType.All,Owner);}catch(Exception x){m.Logger.Error(x.Message);}
        }
        Enhancements.Install(m);BatchVisual.Install(m);
        try{File.WriteAllText(Path.Combine(m.Path,"fleet_patch_status.txt"),DateTime.Now.ToString("s")+" TI Fleet Value Approx 1.2.0\n"+status+"\n"+Enhancements.Stats()+"\n"+BatchVisual.Stats()+"\n");}catch(Exception e){m.Logger.Error("Status export: "+e.Message);}
        return true;
    }
    internal static bool Active {get{return enabled && Thread.CurrentThread.ManagedThreadId==mainThread;}}
    internal static bool Toggle(UnityModManager.ModEntry m,bool on){enabled=on;return true;}
    internal static void Update(UnityModManager.ModEntry m,float dt){mainThread=Thread.CurrentThread.ManagedThreadId;}
    public static IEnumerable<CodeInstruction> ReplaceCalls(IEnumerable<CodeInstruction> instructions){
        var a=new List<CodeInstruction>(instructions);int count=0;
        foreach(var ins in a)if(ins.opcode==OpCodes.Callvirt&&baseValue.Equals(ins.operand)){
            ins.opcode=OpCodes.Call;ins.operand=typeof(Main).GetMethod(count==0?"BeforeValue":count==2?"AfterValue":"Value");count++;
        }
        if(count!=3)throw new InvalidOperationException("Expected 3 internal fleet combat value calls, found "+count);
        return a;
    }
    public static void Begin(Fleet __instance,out State __state){
        __state=default(State);
        if(!enabled||!ready||circuitOpen||Thread.CurrentThread.ManagedThreadId!=mainThread)return;
        Scope prior=current;
        __state.Previous=prior;
        if(prior!=null){prior.Blocked=true;current=null;scopeBypass++;return;}
        try{
            batches++;
            if(__instance==null||__instance.faction==null||__instance.faction.isActivePlayer){playerBypass++;return;}
            var s=new Scope{Fleet=__instance,Start=Stopwatch.GetTimestamp()};
            current=s;__state.Created=s;eligible++;
        }catch{errors++;current=null;}
    }
    public static Exception End(Exception __exception,State __state){
        Scope s=__state.Created as Scope;
        if(s!=null){
            try{last="Batch ms="+Ms(Stopwatch.GetTimestamp()-s.Start)+" | exact="+s.Exact+" hit="+s.Hit+" added="+s.Added+" rebases="+s.Rebases+" invalid="+s.Invalid+" exception="+(__exception!=null);}
            catch{errors++;}
        }
        // A nested disabled call has a zero state; do not touch unrelated scope.
        if(s!=null||__state.Previous!=null)current=__state.Previous as Scope;
        return __exception;
    }
    static float Exact(Asset a,Scope s){
        if(s!=null){s.Exact++;exact++;}
        return a.SpaceCombatValue();
    }
    static void Snapshot(Scope s,List<Ship> ships,float value){
        s.List=ships;s.Order.Clear();s.Order.AddRange(ships);s.Sum=value;s.Valid=Finite(value);s.SinceRebase=0;CaptureVersion(s,ships);
    }
    static bool PrefixSame(Scope s,List<Ship> ships){
        if(!object.ReferenceEquals(s.List,ships)||ships.Count<s.Order.Count)return false;
        if(FastMembershipOn&&s.VersionValid&&listVersion!=null){
            try{versionChecks++;int extra=ships.Count-s.Order.Count;return extra<=1&&listVersion(ships)==unchecked(s.ListVersion+extra);}
            catch{listVersion=null;s.VersionValid=false;}
        }
        scanChecks++;
        for(int i=0;i<s.Order.Count;i++)if(!object.ReferenceEquals(s.Order[i],ships[i]))return false;
        return true;
    }
    static Scope EmptyScope(Asset a){
        Scope s=current;Fleet f=a as Fleet;
        return s!=null&&!s.Blocked&&ready&&!circuitOpen&&object.ReferenceEquals(s.Fleet,f)&&NonCombatAI(f)?s:null;
    }
    public static float BeforeValue(Asset a){
        Scope s=EmptyScope(a);
        if(s!=null){
            s.EmptyBefore=false;
            var f=s.Fleet;
            if(SkipEmptyOn&&f.ships!=null&&(f.AI_FailedAttackEnemyStrength==null||f.AI_FailedAttackEnemyStrength.Count==0)){
                s.EmptyBefore=true;s.Valid=false;emptyPre++;emptySaved+=f.ships.Count;return float.NaN;
            }
        }
        return Value(a);
    }
    public static float AfterValue(Asset a){
        Scope s=current;Fleet f=a as Fleet;
        if(s!=null&&object.ReferenceEquals(s.Fleet,f)&&s.EmptyBefore){
            s.EmptyBefore=false;s.Valid=false;emptyPost++;
            if(f.ships!=null)emptySaved+=f.ships.Count;
            if(f.AI_FailedAttackEnemyStrength!=null&&f.AI_FailedAttackEnemyStrength.Count!=0)lateMemory++;
            // If an event created fresh history during the join, preserve it, rather than clear it on an unknown pre-value.
            return float.NaN;
        }
        return Value(a);
    }
    // Only these three call sites in private AddShipToFleet use this method.
    // All public SpaceCombatValue calls, combat, player batches and outside-scope calls remain exact.
    public static float Value(Asset asset){
        Scope s=current;
        Fleet f=asset as Fleet;
        if(!AddCacheOn||!enabled||!ready||circuitOpen||s==null||s.Blocked||!object.ReferenceEquals(s.Fleet,f))return Exact(asset,null);
        if(f.faction==null||f.faction.isActivePlayer){s.Blocked=true;return Exact(asset,s);}
        List<Ship> ships=f.ships;
        if(ships==null||ships.Count<minFleet){s.Valid=false;return Exact(asset,s);}
        // Never hide a game exception from the actual aggregate or ship method.
        if(!s.Valid||!PrefixSame(s,ships)){
            if(s.Valid){invalid++;s.Invalid++;}
            float actual=Exact(asset,s);
            try{Snapshot(s,ships,actual);}catch{s.Valid=false;s.Blocked=true;errors++;}
            return actual;
        }
        int previous=s.Order.Count,extra=ships.Count-previous;
        if(extra==0){hit++;s.Hit++;avoidedScans+=ships.Count;return (float)s.Sum;}
        // New ships are evaluated with all their original game and mod postfixes, after joining.
        // Existing ships' values remain approximate until the next short rebase.
        if(extra!=1){
            invalid++;s.Invalid++;float actual=Exact(asset,s);
            try{Snapshot(s,ships,actual);}catch{s.Blocked=true;s.Valid=false;errors++;}
            return actual;
        }
        Ship ship=ships[previous];
        if(ship==null){s.Valid=false;return Exact(asset,s);}
        // At the rebase boundary the estimate is not returned. Use exact aggregate again.
        float added=ship.SpaceCombatValue(false,0f);
        double estimate=s.Sum+added;
        if(!object.ReferenceEquals(f.ships,ships)||ships.Count!=previous+1||!PrefixSame(s,ships)||!object.ReferenceEquals(ships[previous],ship)){
            s.Valid=false;invalid++;s.Invalid++;return Exact(asset,s);
        }
        if(!Finite(added)||!Finite(estimate)||!Finite((float)estimate)){
            s.Valid=false;return Exact(asset,s);
        }
        if(s.SinceRebase+1>=rebaseEvery){
            float actual=Exact(asset,s);
            rebases++;s.Rebases++;
            if(Finite(actual)){
                double d=Math.Abs((double)actual-estimate),pct=100.0*d/Math.Max(1.0,Math.Abs(actual));
                maxCorrection=Math.Max(maxCorrection,d);maxPercent=Math.Max(maxPercent,pct);correctionSamples++;
                if(d>1.0 && pct>5.0){circuitOpen=true;s.Blocked=true;driftStops++;status="AUTO BYPASS - calibration drift > 5%";}
            }
            try{Snapshot(s,ships,actual);}catch{s.Blocked=true;s.Valid=false;errors++;}
            return actual;
        }
        try{s.Order.Add(ship);s.Sum=estimate;s.SinceRebase++;CaptureVersion(s,ships);}catch{s.Valid=false;s.Blocked=true;errors++;return Exact(asset,s);}
        incr++;s.Added++;avoidedScans+=previous;
        return (float)estimate;
    }
    static string Stats(){
        return "Batches="+batches+" eligible="+eligible+" player/nonfaction bypass="+playerBypass+" calibration stops="+driftStops+" nested="+scopeBypass+
            "\nExact fleet sums="+exact+" same-list hits="+hit+" appended increments="+incr+" periodic rebases="+rebases+" invalidations="+invalid+" errors="+errors+
            "\nEstimated ship value queries avoided="+avoidedScans+" | rebase comparisons="+correctionSamples+
            "\nMax rebased delta="+maxCorrection.ToString("F3",CultureInfo.InvariantCulture)+" | max relative delta="+maxPercent.ToString("F3",CultureInfo.InvariantCulture)+"%"+
            "\nEmpty-history skips pre="+emptyPre+" post="+emptyPost+" estimated saved="+emptySaved+" new history preserved="+lateMemory+
            "\nMembership version="+(listVersion!=null?"READY":"FALLBACK")+" fast checks="+versionChecks+" full scans="+scanChecks+
            "\nLatest: "+last+"\n"+Enhancements.Stats()+"\n"+BatchVisual.Stats();
    }
    internal static void Draw(UnityModManager.ModEntry m){
        GUILayout.Label("TI Fleet Value Approx 1.2.0 | "+(enabled?status:"OFF"));
        GUILayout.Label("EXPERIMENTAL: AI-only, private AddShipToFleet calculations.");
        GUILayout.Label("Recompute exact value every N additions (smaller = safer):");
        int r=GUILayout.SelectionGrid(rebaseIndex,RebaseLabels,4);
        GUILayout.Label("Minimum fleet size before approximation:");
        int t=GUILayout.SelectionGrid(minIndex,ThresholdLabels,4);
        if(r!=rebaseIndex||t!=minIndex){rebaseIndex=r;minIndex=t;Config(true);}
        bool addToggle=GUILayout.Toggle(AddCacheOn,"AI add: incremental combat value cache");
        if(addToggle!=AddCacheOn){AddCacheOn=addToggle;Config(true);}
        bool emptyToggle=GUILayout.Toggle(SkipEmptyOn,"AI add: skip combat sums when failed-attack history empty");
        bool v=GUILayout.Toggle(FastMembershipOn,"AI add: constant-time membership check (safe fallback)");
        bool bv=GUILayout.Toggle(BatchVisual.Enabled,"AI bulk add: combine visual refreshes (experimental)");
        if(emptyToggle!=SkipEmptyOn||v!=FastMembershipOn||bv!=BatchVisual.Enabled){SkipEmptyOn=emptyToggle;FastMembershipOn=v;BatchVisual.Enabled=bv;Config(true);}
        if(Enhancements.Draw())Config(true);
        GUILayout.Label(Stats());
        if(GUILayout.Button("Export statistics")){
            try{File.AppendAllText(Path.Combine(entry.Path,"fleet_performance.txt"),DateTime.Now.ToString("s")+" "+status+"\n"+Stats()+"\n");message="Saved performance.txt";}catch(Exception e){message=e.Message;}
        }
        if(GUILayout.Button("Reset statistics")){batches=eligible=playerBypass=scopeBypass=driftStops=exact=hit=incr=rebases=invalid=errors=avoidedScans=correctionSamples=0;maxCorrection=maxPercent=0;last="No eligible batch";Enhancements.ResetStats();emptyPre=emptyPost=emptySaved=lateMemory=versionChecks=scanChecks=0;BatchVisual.ResetStats();}
        if(circuitOpen && GUILayout.Button("Retry approximate cache")){circuitOpen=false;status="READY - approximate only AI ship-add batches";}
        GUILayout.Label(message);
    }
}
}






namespace TIFleetValueApprox {
public static class Enhancements {
    public static bool SplitOn=true,TargetOn=true,FormationOn=true;
    static bool splitReady,targetReady,formationReady,splitDrift,targetDrift;
    static string splitStatus="not installed",targetStatus="not installed",formationStatus="not installed";
    static long splitCalls,splitHit,splitSaved,splitRebase,targetExact,targetHit,targetSaved,targetRebase,skipped,splitStops,targetStops;
    static double splitMax,targetMax;
    const int RebaseEvery=16;
    [ThreadStatic] static SumScope sumScope;
    [ThreadStatic] static GoalScope goalScope;
    public sealed class SumScope {
        public List<Ship> List;public Func<Ship,float> Selector;public int Count,Since;public Ship Last;public double Total;public bool Valid;
    }
    public sealed class GoalScope {
        public Fleet Fleet;public List<Ship> Ships;public readonly List<Ship> Order=new List<Ship>();public int Count,Since;public float Value;public bool Valid;
    }
    static bool AI(Fleet f){return Main.Active&&f!=null&&f.faction!=null&&!f.faction.isActivePlayer;}
    static bool Finite(double x){return !Double.IsNaN(x)&&!Double.IsInfinity(x);}
    static double Delta(double a,double b){return 100*Math.Abs(a-b)/Math.Max(1,Math.Abs(a));}
    static bool Drift(double a,double b){return Math.Abs(a-b)>1 && Delta(a,b)>5;}
    static MethodInfo Method(int id,string name,string expected=null){
        var m=(MethodInfo)typeof(Fleet).Module.ResolveMethod(0x06000000+id);
        if(m.Name!=name)throw new InvalidOperationException("Unexpected token for "+name);
        if(expected!=null){
            var body=m.GetMethodBody();
            if(body==null)throw new InvalidOperationException("Missing IL: "+name);
            using(var sha=SHA256.Create()){
                string actual=BitConverter.ToString(sha.ComputeHash(body.GetILAsByteArray())).Replace("-","").ToLowerInvariant();
                if(actual!=expected)throw new InvalidOperationException("IL mismatch: "+name+" actual "+actual.Substring(0,12)+" expected "+expected.Substring(0,12));
            }
        }
        return m;
    }
    static HarmonyMethod H(string name,int priority=Priority.Normal){
        var h=new HarmonyMethod(typeof(Enhancements).GetMethod(name));h.priority=priority;return h;
    }
    static MethodInfo baseValue,reset,teleport;
    static void InstallOne(UnityModManager.ModEntry entry,string name,Action<Harmony,List<MethodInfo>> action,ref bool flag,ref string status){
        var harmony=new Harmony("local.ti.fleet.value.approx.120."+name);
        var methods=new List<MethodInfo>();
        try{action(harmony,methods);flag=true;status="READY";}
        catch(Exception e){
            flag=false;status="INACTIVE: "+e.Message;
            foreach(var x in methods)try{harmony.Unpatch(x,HarmonyPatchType.All,harmony.Id);}catch{}
            entry.Logger.Error(name+": "+e);
        }
    }
    public static void Install(UnityModManager.ModEntry entry){
        InstallOne(entry,"split",delegate(Harmony h,List<MethodInfo> methods){
            MethodInfo m=Method(0x5A97,"SingleFleetOperation","048e9965b1c2552abea330715e65d2664e55be24ff1f9624007bc835584e1891");methods.Add(m);
            h.Patch(m,prefix:H("SplitBegin",Priority.First),transpiler:H("SplitIL"),finalizer:H("SplitEnd",Priority.Last));
        },ref splitReady,ref splitStatus);
        InstallOne(entry,"target",delegate(Harmony h,List<MethodInfo> methods){
            baseValue=Method(0x4237,"SpaceCombatValue");
            if(baseValue.DeclaringType!=typeof(Asset)||baseValue.ReturnType!=typeof(float)||baseValue.GetParameters().Length!=0)throw new InvalidOperationException("Unexpected aggregate signature");
            MethodInfo best=Method(0x2F14,"GetBestOperation","93fa410e8cc57b1d00e5458bb1d9844a3787c7dd363c8e3dd397196a7f0ad7a8"), a=Method(0x715A,"<GetBestOperation>b__20","dbd8907c46cc29ae2a7e36d1352af447673be3b9d4a6d3208758323641e8d39b"), b=Method(0x715B,"<GetBestOperation>b__21","fe843dc0cc10ea822638d64a0d49319ecc18b5126dcd0fd8e069f7b343a4a588");
            methods.Add(best);methods.Add(a);methods.Add(b);
            h.Patch(a,transpiler:H("TargetLambdaOne"));
            h.Patch(b,transpiler:H("TargetLambdaTwo"));
            h.Patch(best,prefix:H("GoalBegin",Priority.First),transpiler:H("TargetBest"),finalizer:H("GoalEnd",Priority.Last));
        },ref targetReady,ref targetStatus);
        InstallOne(entry,"formation",delegate(Harmony h,List<MethodInfo> methods){
            reset=Method(0x446C,"ResetFormation","e3255db8fb7b1234df500521488bfe5be3344720a3c67d0a24ed0888c0799bbb");
            teleport=Method(0x446D,"TeleportAllToFormation","0b5947f2a29ddf49ce193aabd2355476ba87161417f53fbd34c8adaf31e1074f");
            MethodInfo a=Method(0x4470,"AddShipsToFleet","769905ebecc073c1505461fd737a0b567bfaf527eb22dcb4c3121589d3e2dd06"),b=Method(0x4473,"RemoveShipsFromFleet","a99774fd3eee726a3b7531dbc26764e9433f9d43213874ea55c6522fe8fb6987");methods.Add(a);methods.Add(b);
            h.Patch(a,transpiler:H("FormationIL"));h.Patch(b,transpiler:H("FormationIL"));
        },ref formationReady,ref formationStatus);
    }
    static bool IsCall(CodeInstruction i,MethodInfo m){return (i.opcode==OpCodes.Call||i.opcode==OpCodes.Callvirt)&&m.Equals(i.operand);}
    static void Substitute(CodeInstruction i,string method){i.opcode=OpCodes.Call;i.operand=typeof(Enhancements).GetMethod(method);}
    public static IEnumerable<CodeInstruction> SplitIL(IEnumerable<CodeInstruction> code){
        var a=new List<CodeInstruction>(code);var hits=new List<CodeInstruction>();
        foreach(var i in a){
            var m=i.operand as MethodInfo;
            if(i.opcode!=OpCodes.Call||m==null||m.DeclaringType!=typeof(Enumerable)||m.Name!="Sum"||!m.IsGenericMethod||m.ReturnType!=typeof(float)||m.GetParameters().Length!=2)continue;
            if(m.GetGenericArguments()[0]==typeof(Ship))hits.Add(i);
        }
        if(hits.Count!=1)throw new InvalidOperationException("Expected one selected-ship Sum, found "+hits.Count);
        Substitute(hits[0],"SelectedSum");return a;
    }
    public static void SplitBegin(Fleet __0,out SumScope __state){
        __state=sumScope;sumScope=splitReady&&SplitOn&&!splitDrift&&AI(__0)?new SumScope():null;
    }
    public static Exception SplitEnd(Exception __exception,SumScope __state){sumScope=__state;return __exception;}
    public static float SelectedSum(IEnumerable<Ship> source,Func<Ship,float> selector){
        SumScope s=sumScope;var list=source as List<Ship>;
        if(!Main.Active||!SplitOn||splitDrift||s==null||list==null||selector==null)return Enumerable.Sum(source,selector);
        splitCalls++;
        bool same=object.ReferenceEquals(s.List,list)&&object.ReferenceEquals(s.Selector,selector)&&s.Valid&&list.Count>=s.Count&&list.Count<=s.Count+1&&(s.Count==0||object.ReferenceEquals(list[s.Count-1],s.Last));
        if(same&&list.Count==s.Count){splitHit++;splitSaved+=list.Count;return (float)s.Total;}
        double predicted=0;
        if(same){
            float v=selector(list[list.Count-1]);predicted=s.Total+v;
            if(Finite(predicted)&&Finite((float)predicted)&&s.Since+1<RebaseEvery){
                s.Total=predicted;s.Count=list.Count;s.Last=list[list.Count-1];s.Since++;splitHit++;splitSaved+=list.Count-1;
                return (float)predicted;
            }
        }
        // The source here is the private append-only list5 of SingleFleetOperation.
        // Use the same double accumulator as Enumerable.Sum(IEnumerable<T>, Func<T,float>).
        double total=0;foreach(Ship item in list)total+=selector(item);
        if(same){
            splitRebase++;
            if(Finite(total)&&Finite(predicted)){
                splitMax=Math.Max(splitMax,Delta(total,predicted));
                if(Drift(total,predicted)){splitStops++;splitDrift=true;}
            }
        }
        s.List=list;s.Selector=selector;s.Count=list.Count;s.Last=list.Count>0?list[list.Count-1]:null;
        s.Total=total;s.Valid=Finite(total)&&Finite((float)total);s.Since=0;return (float)total;
    }
    static IEnumerable<CodeInstruction> TargetIL(IEnumerable<CodeInstruction> code,int expected){
        var a=new List<CodeInstruction>(code);var hits=a.Where(i=>IsCall(i,baseValue)).ToList();
        if(hits.Count!=expected)throw new InvalidOperationException("Unexpected goal-value call count "+hits.Count);
        foreach(var i in hits)Substitute(i,"TargetValue");return a;
    }
    public static IEnumerable<CodeInstruction> TargetLambdaOne(IEnumerable<CodeInstruction> code){return TargetIL(code,1);}
    public static IEnumerable<CodeInstruction> TargetLambdaTwo(IEnumerable<CodeInstruction> code){return TargetIL(code,2);}
    public static IEnumerable<CodeInstruction> TargetBest(IEnumerable<CodeInstruction> code){return TargetIL(code,4);}
    public static void GoalBegin(Fleet __0,out GoalScope __state){
        __state=goalScope;goalScope=targetReady&&TargetOn&&!targetDrift&&AI(__0)?new GoalScope{Fleet=__0}:null;
    }
    public static Exception GoalEnd(Exception __exception,GoalScope __state){goalScope=__state;return __exception;}
    public static float TargetValue(Asset asset){
        var s=goalScope;var f=asset as Fleet;
        if(!Main.Active||!TargetOn||targetDrift||s==null||!object.ReferenceEquals(s.Fleet,f)||!AI(f))return asset.SpaceCombatValue();
        var list=f.ships;
        if(list==null)return asset.SpaceCombatValue();
        bool same=s.Valid&&object.ReferenceEquals(s.Ships,list)&&s.Count==list.Count&&s.Order.Count==list.Count;
        if(same)for(int i=0;i<list.Count;i++)if(!object.ReferenceEquals(s.Order[i],list[i])){same=false;break;}
        if(same&&s.Since<RebaseEvery-1){s.Since++;targetHit++;targetSaved+=list.Count;return s.Value;}
        float actual=asset.SpaceCombatValue();targetExact++;
        if(same){targetRebase++;if(Finite(actual)){
            targetMax=Math.Max(targetMax,Delta(actual,s.Value));
            if(Drift(actual,s.Value)){targetStops++;targetDrift=true;}
        }}
        s.Ships=list;s.Count=list.Count;s.Order.Clear();s.Order.AddRange(list);s.Value=actual;s.Valid=Finite(actual);s.Since=0;return actual;
    }
    public static IEnumerable<CodeInstruction> FormationIL(IEnumerable<CodeInstruction> code){
        var a=new List<CodeInstruction>(code);var hits=new List<CodeInstruction>();
        for(int i=0;i+4<a.Count;i++){
            if(IsCall(a[i],reset)&&a[i+1].opcode==OpCodes.Ldarg_0&&a[i+2].opcode==OpCodes.Ldc_I4_0&&a[i+3].opcode==OpCodes.Ldc_I4_0&&IsCall(a[i+4],teleport))hits.Add(a[i]);
        }
        if(hits.Count!=1)throw new InvalidOperationException("Expected adjacent ResetFormation/TeleportAllToFormation");
        Substitute(hits[0],"SkipFirstReset");return a;
    }
    public static void SkipFirstReset(Fleet f,bool invertZ,bool forStratLayer){
        if(formationReady&&FormationOn&&AI(f)&&!invertZ&&!forStratLayer&&!f.inCombat&&!game::PavonisInteractive.TerraInvicta.TIGlobalValuesState.isSpaceCombatEnabled&&f.ships!=null&&f.ships.Count>0){
            skipped++;return;
        }
        f.ResetFormation(invertZ,forStratLayer);
    }
    public static bool Draw(){
        bool a=GUILayout.Toggle(SplitOn,"AI split: incremental selected-ship sum ["+splitStatus+(splitDrift?"; AUTO BYPASS":"")+"]");
        bool b=GUILayout.Toggle(TargetOn,"AI target evaluation: short-lived own fleet cache ["+targetStatus+(targetDrift?"; AUTO BYPASS":"")+"]");
        bool c=GUILayout.Toggle(FormationOn,"AI merge/removal: skip first redundant formation reset ["+formationStatus+"]");
        bool changed=a!=SplitOn||b!=TargetOn||c!=FormationOn;SplitOn=a;TargetOn=b;FormationOn=c;
        if((splitDrift||targetDrift)&&GUILayout.Button("Retry AI decision caches")){splitDrift=targetDrift=false;}
        return changed;
    }
    public static string Stats(){
        return "AI split calls="+splitCalls+" cache hits="+splitHit+" ship queries avoided="+splitSaved+" rebases="+splitRebase+" max delta %="+splitMax.ToString("F3",CultureInfo.InvariantCulture)+" stops="+splitStops+
            "\nAI target exact="+targetExact+" hits="+targetHit+" ship queries avoided="+targetSaved+" rebases="+targetRebase+" max delta %="+targetMax.ToString("F3",CultureInfo.InvariantCulture)+" stops="+targetStops+
            "\nRedundant AI formation resets skipped="+skipped+" | split="+splitStatus+" target="+targetStatus+" formation="+formationStatus;
    }
    public static void ResetStats(){splitCalls=splitHit=splitSaved=splitRebase=targetExact=targetHit=targetSaved=targetRebase=skipped=splitStops=targetStops=0;splitMax=targetMax=0;}
}
}




namespace TIFleetValueApprox {
public static class BatchVisual {
    const string Owner="local.ti.fleet.visual.batch.120";
    public static bool Enabled=true;
    static bool ready;
    static MethodInfo callback;
    static string status="not installed";
    static long batches,deferred,flushed,avoided,errors;
    [ThreadStatic] static Scope current;
    sealed class Scope {
        public Fleet Fleet;
        public bool Blocked,Flushing;
        public readonly List<object> Controllers=new List<object>();
        public readonly List<AddedEvent> Events=new List<AddedEvent>();
    }
    public struct State {internal object Prior,Created;}
    static MethodInfo Verify(int token,string name,string hash){
        var m=(MethodInfo)typeof(Fleet).Module.ResolveMethod(0x06000000+token);
        using(var sha=SHA256.Create()){
            string h=BitConverter.ToString(sha.ComputeHash(m.GetMethodBody().GetILAsByteArray())).Replace("-","").ToLowerInvariant();
            if(m.Name!=name||h!=hash)throw new InvalidOperationException("Game method mismatch: "+name);
        }
        return m;
    }
    static HarmonyMethod H(string name,int priority){
        var h=new HarmonyMethod(typeof(BatchVisual).GetMethod(name));h.priority=priority;return h;
    }
    public static void Install(UnityModManager.ModEntry entry){
        Harmony h=null;MethodInfo batch=null,teleport=null;
        try{
            callback=Verify(0x2725,"UpdateFleetComposition","991cd2b40cc161ea5ffba88658d4104f33d6faee458e8757a46d7c25e5db39e3");
            Verify(0x2726,"UpdateFleetComposition","b654582f9139bb96b88eb0040414ee71fc689d4a6a943f8f28697bdf43f559e7");
            batch=Verify(0x4470,"AddShipsToFleet","769905ebecc073c1505461fd737a0b567bfaf527eb22dcb4c3121589d3e2dd06");
            teleport=Verify(0x446d,"TeleportAllToFormation","0b5947f2a29ddf49ce193aabd2355476ba87161417f53fbd34c8adaf31e1074f");
            if(callback.GetParameters().Length!=1||callback.GetParameters()[0].ParameterType!=typeof(AddedEvent))throw new InvalidOperationException("Event signature mismatch");
            h=new Harmony(Owner);
            h.Patch(callback,prefix:H("VisualPrefix",Priority.First));
            h.Patch(teleport,prefix:H("TeleportPrefix",Priority.First));
            h.Patch(batch,prefix:H("Begin",Priority.First),finalizer:H("End",Priority.Last));
            ready=true;status="READY";
        }catch(Exception e){
            ready=false;status="INACTIVE: "+e.Message;entry.Logger.Error(e.ToString());
            if(h!=null)foreach(var m in new[]{callback,teleport,batch})if(m!=null)try{h.Unpatch(m,HarmonyPatchType.All,Owner);}catch{}
        }
    }
    public static void Begin(Fleet __instance,List<Ship> __0,out State __state){
        __state=default(State);
        if(current!=null){
            Scope prior=current;__state.Prior=prior;prior.Blocked=true;
            // Before nested work resumes the original callbacks, restore any pending visuals.
            Flush(prior);current=null;return;
        }
        if(!ready||!Enabled||!Main.NonCombatAI(__instance)||__0==null||__0.Count<8)return;
        var scope=new Scope{Fleet=__instance};current=scope;__state.Created=scope;batches++;
    }
    public static bool VisualPrefix(object __instance,AddedEvent __0){
        Scope s=current;
        if(!ready||!Enabled||s==null||s.Blocked||s.Flushing||__0==null||__instance==null||!object.ReferenceEquals(__0.fleet,s.Fleet)||!Main.NonCombatAI(s.Fleet))return true;
        for(int i=0;i<s.Controllers.Count;i++)if(object.ReferenceEquals(s.Controllers[i],__instance)){
            s.Events[i]=__0;deferred++;avoided++;return false;
        }
        s.Controllers.Add(__instance);s.Events.Add(__0);deferred++;return false;
    }
    static void Flush(Scope s){
        if(s==null||s.Flushing||s.Controllers.Count==0)return;
        s.Flushing=true;
        Exception first=null;
        try{
            for(int i=0;i<s.Controllers.Count;i++){
                try{callback.Invoke(s.Controllers[i],new object[]{s.Events[i]});flushed++;}
                catch(Exception e){errors++;if(first==null)first=e is TargetInvocationException&&e.InnerException!=null?e.InnerException:e;}
            }
        }finally{s.Controllers.Clear();s.Events.Clear();s.Flushing=false;}
        if(first!=null){ready=false;status="AUTO BYPASS - visual refresh exception: "+first.Message;throw first;}
    }
    public static void TeleportPrefix(Fleet __instance){
        Scope s=current;
        if(s!=null&&object.ReferenceEquals(s.Fleet,__instance)){s.Blocked=true;Flush(s);}
    }
    public static Exception End(Exception __exception,State __state){
        var s=__state.Created as Scope;
        if(s==null&&__state.Prior==null)return __exception;
        try{if(s!=null)Flush(s);}
        catch(Exception e){if(__exception==null)__exception=e;}
        finally{current=__state.Prior as Scope;}
        return __exception;
    }
    public static string Stats(){
        return "Bulk visual refresh="+status+" batches="+batches+" deferred="+deferred+" flushed="+flushed+" coalesced="+avoided+" errors="+errors;
    }
    public static void ResetStats(){batches=deferred=flushed=avoided=errors=0;}
}
}


