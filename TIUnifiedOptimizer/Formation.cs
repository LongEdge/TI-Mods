extern alias game;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using System.Threading;
using HarmonyLib;
using UnityEngine;
using UnityModManagerNet;
using Ship=game::PavonisInteractive.TerraInvicta.TISpaceShipState;
using Pattern=game::TIFormationTemplate;
using Layout=game::Formation;
using V=game::UnityEngine.Vector3d;
using GameEnumerable=game::EnumerableExtensions;

namespace TIFormationOptimizer {
public static class Main {
    const string Owner="local.ti.formation.optimizer.110";
    static UnityModManager.ModEntry entry;
    static Harmony harmony;
    static volatile bool enabled=true,ready,mathReady;
    static volatile bool shortenSearch=true,allocationFreeExtrema=true;
    static volatile int preset=2;
    static volatile int mainThread;
    static string cacheStatus="Starting",mathStatus="Starting",message="",last="No strategic formation loop yet.",lastSlow="";
    static MethodInfo positions,strategic;
    static readonly List<MethodBase> cacheHooks=new List<MethodBase>();
    static long scopes,slowScopes,requests,hits,originalCalls,outsideCalls,wrongList,nestedScopes,guardErrors,incompleteMaps,fixedSearches,avoidedAttempts,minMaxCalls;
    static long firstMisses,guardMisses,disabledMisses,wrongSize;
    static long totalTicks,originalTicks,maxScopeTicks;
    [ThreadStatic] static Session current;
    static readonly string[] labels={"Vanilla (timing only)","Guarded (full list checks)","Balanced (version checks)"};
    static readonly string[] tips={"No new cache or math optimization.","Reuse only within one strategic loop; verify entire ship order per hit.","Reuse only within one strategic loop; verify list identity and version."};

    sealed class Session {
        public int mode,loops,hits,requests,original,largest,gc;
        public int firstMisses,guardMisses,disabledMisses,wrongSize,wrongList,incompleteMaps;
        public long start,loopTicks,queryTicks;
        public List<Ship> active;
        public bool blocked,first;
        public Cache cache;
    }
    sealed class Cache {
        public List<Ship> list;
        public Ship[] order;
        public List<Ship>.Enumerator version;
        public Layout formation;
        public Pattern pattern;
        public int count;
        public bool invert;
        public Dictionary<Ship,V> map;
        public bool Valid(List<Ship> ships,Pattern p,Layout f,int n,bool z,bool full){
            if(!object.ReferenceEquals(list,ships)||!object.ReferenceEquals(pattern,p)||count!=n||invert!=z||
               ships.Count!=order.Length||map.Count!=order.Length||!formation.Equals(f))return false;
            // MoveNext on a COPY checks the List<T> version without advancing the saved enumerator.
            var test=version;
            try{if(!test.MoveNext())return false;}catch(InvalidOperationException){return false;}
            if(full)for(int i=0;i<order.Length;i++)if(!object.ReferenceEquals(order[i],ships[i]))return false;
            return true;
        }
    }
    static string Config {get{return Path.Combine(entry.Path,"preset.txt");}}
    static string Options {get{return Path.Combine(entry.Path,"options.txt");}}
    static string Ms(long ticks){return (ticks*1000.0/Stopwatch.Frequency).ToString("F2",CultureInfo.InvariantCulture);}
    static MethodInfo Check(int id,string name,string hash){
        MethodInfo m=(MethodInfo)typeof(Ship).Module.ResolveMethod(0x06000000+id);
        using(var sha=SHA256.Create()){
            if(m.Name!=name||BitConverter.ToString(sha.ComputeHash(m.GetMethodBody().GetILAsByteArray())).Replace("-","").ToLowerInvariant()!=hash)
                throw new InvalidOperationException("Version mismatch: "+name);
        }
        return m;
    }
    static HarmonyMethod Hook(string name){return new HarmonyMethod(typeof(Main).GetMethod(name,BindingFlags.Public|BindingFlags.Static));}
    static void LoadConfig(){
        try{
            int i;if(File.Exists(Config)&&int.TryParse(File.ReadAllText(Config),out i)&&i>=0&&i<4)preset=Math.Min(i,2);
            if(File.Exists(Options)){
                string[] p=File.ReadAllLines(Options);
                bool b;if(p.Length>0&&bool.TryParse(p[0],out b))shortenSearch=b;
                if(p.Length>1&&bool.TryParse(p[1],out b))allocationFreeExtrema=b;
            }
        }catch(Exception e){message=e.Message;}
    }
    static void SaveConfig(){
        try{File.WriteAllText(Config,preset.ToString(CultureInfo.InvariantCulture));File.WriteAllLines(Options,new[]{shortenSearch.ToString(),allocationFreeExtrema.ToString()});message="Options saved.";}catch(Exception e){message=e.Message;}
    }
    public static bool Load(UnityModManager.ModEntry mod){
        entry=mod; mainThread=Thread.CurrentThread.ManagedThreadId;
        mod.OnGUI=Draw;mod.OnToggle=Toggle;mod.OnUpdate=Update;LoadConfig();
        harmony=new Harmony(Owner);
        try{
            positions=Check(0xf8f,"RelativeShipPositions_Units","47e6945c30697d3c664fa4716d89b9457f407729639b92d9e7f360348a218277");
            MethodInfo offset=Check(0x461e,"GetShipFormationOffSet","660a27cef2a7fa17a9acb277a8684499841375d1e96b406e8161119c04367ade");
            MethodInfo assign=Check(0x446b,"AssignFormation","cbb9c8e2306abeca979c6743be7afffd91df70aaea5994c5865ca8aef829c71d");
            strategic=(MethodInfo)typeof(Ship).Module.ResolveMethod(0x06007e10);
            if(strategic.Name!="<AssignFormation>b__1"||strategic.GetParameters().Length!=1||strategic.GetParameters()[0].ParameterType!=typeof(Ship))
                throw new InvalidOperationException("Strategic delegate mismatch");
            cacheHooks.Add(offset);harmony.Patch(offset,transpiler:Hook("ReplaceQuery"));
            cacheHooks.Add(assign);harmony.Patch(assign,transpiler:Hook("ReplaceLoop"));
            ready=true;cacheStatus="READY - every strategic AssignFormation loop";
        }catch(Exception e){
            ready=false;cacheStatus="INACTIVE: "+e.Message;mod.Logger.Error(e.ToString());
            foreach(var m in cacheHooks)try{harmony.Unpatch(m,HarmonyPatchType.All,Owner);}catch(Exception x){mod.Logger.Error(x.Message);}
        }
        // Math optimizations are a separate patch: failure must not disable the scoped cache.
        if(positions!=null)try{
            ValidateLocals(positions);
            harmony.Patch(positions,transpiler:Hook("ReplaceMath"));
            mathReady=true;mathStatus="READY - constant candidate + allocation-free extrema";
        }catch(Exception e){
            mathReady=false;mathStatus="INACTIVE: "+e.Message;mod.Logger.Error(e.ToString());
            try{harmony.Unpatch(positions,HarmonyPatchType.All,Owner);}catch(Exception x){mod.Logger.Error(x.Message);}
        } else mathStatus="INACTIVE: no verified position method";
        return true;
    }
    internal static bool Toggle(UnityModManager.ModEntry m,bool on){enabled=on;return true;}
    internal static void Update(UnityModManager.ModEntry m,float dt){mainThread=Thread.CurrentThread.ManagedThreadId;}
    public static IEnumerable<CodeInstruction> ReplaceQuery(IEnumerable<CodeInstruction> input){
        var a=new List<CodeInstruction>(input);int found=0;
        foreach(var ins in a)if(ins.opcode==OpCodes.Callvirt&&positions.Equals(ins.operand)){
            ins.opcode=OpCodes.Call;ins.operand=typeof(Main).GetMethod("Query");found++;
        }
        if(found!=1)throw new InvalidOperationException("Unexpected strategic position call count "+found);
        return a;
    }
    public static IEnumerable<CodeInstruction> ReplaceLoop(IEnumerable<CodeInstruction> input){
        var a=new List<CodeInstruction>(input);
        MethodInfo each=typeof(List<Ship>).GetMethod("ForEach");
        int found=0;
        for(int i=2;i<a.Count;i++){
            // Match verified strategic closure, NOT combat closure; no reliance on list index.
            if(a[i].opcode==OpCodes.Callvirt&&each.Equals(a[i].operand)&&a[i-2].opcode==OpCodes.Ldftn&&strategic.Equals(a[i-2].operand)&&a[i-1].opcode==OpCodes.Newobj){
                a[i].opcode=OpCodes.Call;a[i].operand=typeof(Main).GetMethod("Loop");found++;
            }
        }
        if(found!=1)throw new InvalidOperationException("Unexpected strategic ForEach count "+found);
        return a;
    }
    static void ValidateLocals(MethodInfo m){
        var l=m.GetMethodBody().LocalVariables;
        if(!m.GetMethodBody().InitLocals||l.Count<14||l[10].LocalType!=typeof(int)||l[12].LocalType!=typeof(int)||l[13].LocalType!=typeof(V))
            throw new InvalidOperationException("Unexpected position-search locals");
    }
    static int LocalIndex(object operand){
        if(operand is LocalBuilder)return ((LocalBuilder)operand).LocalIndex;
        if(operand is LocalVariableInfo)return ((LocalVariableInfo)operand).LocalIndex;
        try{return Convert.ToInt32(operand,CultureInfo.InvariantCulture);}catch{return -1;}
    }
    static object FindLocal(List<CodeInstruction> codes,int index){
        foreach(var c in codes)if((c.opcode==OpCodes.Ldloc_S||c.opcode==OpCodes.Ldloc||c.opcode==OpCodes.Stloc_S||c.opcode==OpCodes.Stloc)&&c.operand!=null&&LocalIndex(c.operand)==index)return c.operand;
        throw new InvalidOperationException("Cannot resolve local "+index);
    }
    public static IEnumerable<CodeInstruction> ReplaceMath(IEnumerable<CodeInstruction> input){
        var a=new List<CodeInstruction>(input);
        object divisor=FindLocal(a,10),attempt=FindLocal(a,12),basis=FindLocal(a,13);
        int limitIndex=-1,limitCount=0,extrema=0;
        for(int i=0;i<a.Count;i++){
            if(a[i].opcode==OpCodes.Ldc_I4&&a[i].operand is int&&(int)a[i].operand==5000){limitIndex=i;limitCount++;}
            var m=a[i].operand as MethodInfo;
            if(a[i].opcode==OpCodes.Call&&m!=null&&m.IsGenericMethod&&m.DeclaringType==typeof(GameEnumerable)&&(m.Name=="MinBy"||m.Name=="MaxBy")){
                Type[] g=m.GetGenericArguments();
                if(g.Length==2&&g[0]==typeof(V)&&g[1]==typeof(double)){
                    a[i].operand=typeof(Main).GetMethod(m.Name=="MinBy"?"MinPosition":"MaxPosition");extrema++;
                }
            }
        }
        if(limitCount!=1||extrema!=18||limitIndex<1||limitIndex>=a.Count-1||
           !(a[limitIndex-1].opcode==OpCodes.Ldloc_S||a[limitIndex-1].opcode==OpCodes.Ldloc)||
           LocalIndex(a[limitIndex-1].operand)!=12||
           !(a[limitIndex+1].opcode==OpCodes.Blt||a[limitIndex+1].opcode==OpCodes.Blt_S))
            throw new InvalidOperationException("Unexpected position IL: limit="+limitCount+" extrema="+extrema);
        // Original stack has attempt. Replace constant 5000 with AttemptLimit(this, attempt, basis, divisor).
        // Reuse original instruction for all its labels and exception blocks.
        a[limitIndex].opcode=OpCodes.Ldarg_0;a[limitIndex].operand=null;
        a.InsertRange(limitIndex+1,new[]{
            new CodeInstruction(OpCodes.Ldloc_S,attempt),
            new CodeInstruction(OpCodes.Ldloc_S,basis),
            new CodeInstruction(OpCodes.Ldloc_S,divisor),
            new CodeInstruction(OpCodes.Call,typeof(Main).GetMethod("AttemptLimit"))
        });
        return a;
    }
    static bool MathOn(){return enabled&&mathReady&&preset>0;}
    static bool Finite(double x){return !Double.IsNaN(x)&&!Double.IsInfinity(x);}
    // Called only where the original upper bound was 5000. At attempt=1 the first rejected candidate is already in newPosition.
    // The candidate cannot change if every component is clamped or has an exactly-zero base coordinate.
    // In that case vanilla would repeat the rejected candidate another 4999 times and append the same vector anyway.
    public static int AttemptLimit(Pattern p,int attempt,V basis,int divisor){
        if(attempt!=1||!MathOn()||!shortenSearch||p==null||divisor<=0)return 5000;
        if(!Finite(basis.x)||!Finite(basis.y)||!Finite(basis.z)||!Finite(p.Zoffset))return 5000;
        if(!(p.clampXpos||basis.x==0.0)||!(p.clampYpos||basis.y==0.0)||!(p.useZoffset||basis.z==0.0))return 5000;
        Interlocked.Increment(ref fixedSearches);Interlocked.Add(ref avoidedAttempts,4999);
        return 1;
    }
    // Preserve customized extension semantics: first candidate wins ties, Double.CompareTo handles NaN, default on empty/null.
    static V Extremum(IEnumerable<V> source,Func<V,double> evaluate,bool maximum){
        if(source==null)return default(V);
        var list=source as List<V>;
        bool first=true;V best=default(V);double bestKey=0.0;
        if(list!=null){
            // Use the struct enumerator. No per-element Tuple, boxing or LINQ iterator.
            foreach(V v in list){
                double key=evaluate(v);
                int c=key.CompareTo(bestKey);
                if(first||(maximum?c>0:c<0)){first=false;best=v;bestKey=key;}
            }
        }else{
            foreach(V v in source){
                double key=evaluate(v);
                int c=key.CompareTo(bestKey);
                if(first||(maximum?c>0:c<0)){first=false;best=v;bestKey=key;}
            }
        }
        return best;
    }
    public static V MinPosition(IEnumerable<V> source,Func<V,double> evaluate){
        if(!MathOn()||!allocationFreeExtrema||source==null||source.GetType()!=typeof(List<V>))return GameEnumerable.MinBy<V,double>(source,evaluate);
        Interlocked.Increment(ref minMaxCalls);return Extremum(source,evaluate,false);
    }
    public static V MaxPosition(IEnumerable<V> source,Func<V,double> evaluate){
        if(!MathOn()||!allocationFreeExtrema||source==null||source.GetType()!=typeof(List<V>))return GameEnumerable.MaxBy<V,double>(source,evaluate);
        Interlocked.Increment(ref minMaxCalls);return Extremum(source,evaluate,true);
    }
    // Scope is a single synchronous strategic foreach, including all AI/player callers of AssignFormation.
    public static void Loop(List<Ship> ships,Action<Ship> action){
        if(!enabled||!ready||Thread.CurrentThread.ManagedThreadId!=mainThread||ships==null||action==null){ships.ForEach(action);return;}
        Session outer=current;
        if(outer!=null&&outer.active!=null){
            // A nested assignment/event may change the caller's fleet; invalidate outer cache and run nested loop vanilla.
            outer.blocked=true;outer.cache=null;Interlocked.Increment(ref nestedScopes);
            current=null;
            try{ships.ForEach(action);}finally{current=outer;}
            return;
        }
        Session s=new Session{mode=preset,active=ships,loops=1,largest=ships.Count,gc=GC.CollectionCount(0),start=Stopwatch.GetTimestamp(),first=true};
        current=s;
        bool failed=true;
        try{ships.ForEach(action);failed=false;}
        finally{
            current=outer;
            s.active=null;s.cache=null;
            s.loopTicks=Stopwatch.GetTimestamp()-s.start;
            try{Record(s,failed);}catch{Interlocked.Increment(ref guardErrors);}
        }
    }
    static Dictionary<Ship,V> Original(Session s,Pattern p,List<Ship> ships,Layout f,int n,bool z){
        long start=Stopwatch.GetTimestamp();s.original++;
        try{return p.RelativeShipPositions_Units(ships,f,n,z);}finally{s.queryTicks+=Stopwatch.GetTimestamp()-start;}
    }
    public static Dictionary<Ship,V> Query(Pattern p,List<Ship> ships,Layout f,int n,bool z){
        Session s=current;
        if(s==null||s.active==null){Interlocked.Increment(ref outsideCalls);return p.RelativeShipPositions_Units(ships,f,n,z);}
        s.requests++;
        if(!object.ReferenceEquals(s.active,ships)||ships==null){s.wrongList++;s.cache=null;return Original(s,p,ships,f,n,z);}
        bool use=enabled&&ready&&!s.blocked&&s.mode>0&&ships.Count>1&&n==ships.Count;
        if(!use){
            if(n!=ships.Count||ships.Count<=1)s.wrongSize++;else s.disabledMisses++;
            s.cache=null;return Original(s,p,ships,f,n,z);
        }
        if(s.cache!=null){
            try{
                if(s.cache.Valid(ships,p,f,n,z,s.mode==1)){s.hits++;return s.cache.map;}
                s.guardMisses++;
            }catch{Interlocked.Increment(ref guardErrors);s.blocked=true;use=false;s.guardMisses++;}
        }else s.firstMisses++;
        s.cache=null;
        var version=ships.GetEnumerator();
        var map=Original(s,p,ships,f,n,z);
        if(use&&map!=null&&map.Count==ships.Count&&ships.Count==n){
            try{
                // Refuse to cache if original computation or a callback mutated the list.
                var test=version;
                if(!test.MoveNext()){s.incompleteMaps++;return map;}
                var order=ships.ToArray();
                for(int i=0;i<order.Length;i++)if(!map.ContainsKey(order[i])){s.incompleteMaps++;return map;}
                s.cache=new Cache{list=ships,order=order,version=version,formation=f,pattern=p,count=n,invert=z,map=map};
            }catch{Interlocked.Increment(ref guardErrors);s.blocked=true;s.cache=null;}
        }else if(use)s.incompleteMaps++;
        return map;
    }
    static void Record(Session s,bool failed){
        Interlocked.Increment(ref scopes);Interlocked.Add(ref requests,s.requests);Interlocked.Add(ref hits,s.hits);Interlocked.Add(ref originalCalls,s.original);
        Interlocked.Add(ref firstMisses,s.firstMisses);Interlocked.Add(ref guardMisses,s.guardMisses);Interlocked.Add(ref disabledMisses,s.disabledMisses);
        Interlocked.Add(ref wrongSize,s.wrongSize);Interlocked.Add(ref wrongList,s.wrongList);Interlocked.Add(ref incompleteMaps,s.incompleteMaps);
        Interlocked.Add(ref totalTicks,s.loopTicks);Interlocked.Add(ref originalTicks,s.queryTicks);
        long old;do{old=Interlocked.Read(ref maxScopeTicks);if(s.loopTicks<=old)break;}while(Interlocked.CompareExchange(ref maxScopeTicks,s.loopTicks,old)!=old);
        last=labels[s.mode]+" | ships="+s.largest+" | loop_ms="+Ms(s.loopTicks)+" | original_ms="+Ms(s.queryTicks)+"\nrequests="+s.requests+" hits="+s.hits+" original_calls="+s.original+" first="+s.firstMisses+" guard="+s.guardMisses+" wrong_size="+s.wrongSize+" incomplete="+s.incompleteMaps+" | GC_delta="+(GC.CollectionCount(0)-s.gc)+" | exception="+failed;
        if(s.loopTicks>=Stopwatch.Frequency/2||failed){Interlocked.Increment(ref slowScopes);lastSlow=last;}
    }
    static string Totals(){
        long r=Interlocked.Read(ref requests),h=Interlocked.Read(ref hits);
        return "Strategic scopes="+Interlocked.Read(ref scopes)+" | >=500ms/exception="+Interlocked.Read(ref slowScopes)+" | max_ms="+Ms(Interlocked.Read(ref maxScopeTicks))+
               "\nrequests="+r+" | hits="+h+" ("+(r>0?(100.0*h/r).ToString("F1",CultureInfo.InvariantCulture):"0")+"%) | original_calls="+Interlocked.Read(ref originalCalls)+
               "\nfirst misses="+Interlocked.Read(ref firstMisses)+" | guard misses="+Interlocked.Read(ref guardMisses)+" | wrong size="+Interlocked.Read(ref wrongSize)+" | disabled/blocked="+Interlocked.Read(ref disabledMisses)+
               "\nwrong list="+Interlocked.Read(ref wrongList)+" | incomplete map="+Interlocked.Read(ref incompleteMaps)+" | outside scope="+Interlocked.Read(ref outsideCalls)+" | nested="+Interlocked.Read(ref nestedScopes)+" | errors="+Interlocked.Read(ref guardErrors)+
               "\nfixed searches="+Interlocked.Read(ref fixedSearches)+" | avoided attempts="+Interlocked.Read(ref avoidedAttempts)+" | allocation-free extrema="+Interlocked.Read(ref minMaxCalls)+
               "\nloop_ms="+Ms(Interlocked.Read(ref totalTicks))+" | original_ms="+Ms(Interlocked.Read(ref originalTicks));
    }
    static void Export(){
        try{
            string path=Path.Combine(entry.Path,"formation_performance.txt");
            File.AppendAllText(path,DateTime.Now.ToString("s")+" | TI Formation Optimizer 1.1.0\n"+cacheStatus+"\n"+mathStatus+"\n"+Totals()+"\nLatest: "+last+"\nLast slow: "+lastSlow+"\n");
            message="Saved performance.txt";
        }catch(Exception e){message=e.Message;}
    }
    static void Reset(){
        scopes=slowScopes=requests=hits=originalCalls=outsideCalls=wrongList=nestedScopes=guardErrors=incompleteMaps=fixedSearches=avoidedAttempts=minMaxCalls=firstMisses=guardMisses=disabledMisses=wrongSize=totalTicks=originalTicks=maxScopeTicks=0;
        last="No strategic formation loop yet.";lastSlow="";
    }
    internal static void Draw(UnityModManager.ModEntry m){
        GUILayout.Label("TI Formation Optimizer 1.1.0 | "+(enabled?"ON":"OFF"));
        GUILayout.Label("Cache: "+cacheStatus);GUILayout.Label("Algorithm: "+mathStatus);
        for(int i=0;i<labels.Length;i++)if(GUILayout.Button((preset==i?"[X] ":"[ ] ")+labels[i])){preset=i;SaveConfig();}
        GUILayout.Label(tips[preset]);
        bool q=GUILayout.Toggle(shortenSearch,"Skip provably constant rejected positions (same output)");
        bool x=GUILayout.Toggle(allocationFreeExtrema,"Allocation-free MinBy / MaxBy (same tie order)");
        if(q!=shortenSearch||x!=allocationFreeExtrema){shortenSearch=q;allocationFreeExtrema=x;SaveConfig();}
        GUILayout.Label(Totals());GUILayout.Label("Latest: "+last);
        if(lastSlow.Length>0)GUILayout.Label("Last slow: "+lastSlow);
        if(GUILayout.Button("Export statistics"))Export();
        if(GUILayout.Button("Reset statistics"))Reset();
        GUILayout.Label(message);
    }
}
}


