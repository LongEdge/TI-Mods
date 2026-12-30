using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using HarmonyLib;
using UnityEngine;
using UnityModManagerNet;

namespace TISimCompanion {
public static class Main {
    const string Version = "0.2.0";
    const string Owner = "local.ti.simcompanion.diagnostics.020";
    const int MaxMethods = 480, MaxFrames = 80000, MaxCalls = 16384, MaxSamples = 5000, KeepWorst = 32, MaxDepth = 192;
    static readonly long Hz = Stopwatch.Frequency;
    static readonly BindingFlags Declared = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly;
    static UnityModManager.ModEntry entry;
    static Harmony harmony;
    static readonly List<MethodBase> installed = new List<MethodBase>();
    static volatile Session active;
    static Session pending;
    static bool enabled = true, modCallbacks = true, emergency = true, autoStop = true;
    static int mode = 1, lengthIndex = 1;
    static string status = "Idle. Load a campaign first.", lastReport = "";
    static readonly string[] ModeLabels = {"Baseline: no method hooks", "Standard: focused scopes", "Deep: wider discovery"};
    static readonly string[] DurationLabels = {"60 s", "180 s", "300 s", "600 s"};
    static readonly int[] Durations = {60,180,300,600};

    internal struct Metric {
        public long Inclusive, Self, Peak, Alloc, SelfAlloc, PeakAlloc;
        public int Count, AllocCount, Exceptions;
    }
    internal sealed class Target {
        public MethodInfo Method;
        public string Label, Category, Kind, Owners;
        public int MainSeen, WorkerSeen, Open;
    }
    internal struct Frame {
        public long End, Dt, Measured, Alloc, HeapUsed, HeapSize, PreviousUnityAlloc;
        public int UnityFrame, G0, G1, G2, Calls, Top;
        public string GameTime;
    }
    internal sealed class Worst {
        public Frame F;
        public int Index;
        public readonly Metric[] Stats = new Metric[MaxMethods];
    }
    internal struct Call {
        public int Id, Thread, G0, Failed;
        public long Start, End, Self, Alloc, SelfAlloc;
    }
    internal struct SystemSample {
        public long Time, HeartbeatAge, MainCpu, ProcessCpu, ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes, Working, Private, PageFaults;
        public int ActiveMethod, Depth, G0, G1, G2, Valid;
    }
    internal sealed class Session {
        public readonly int Mode, Duration, MainThread, MainOsThread;
        public readonly bool ModCallbacks, Emergency, AutoStop;
        public readonly string Dir;
        public readonly Dictionary<MethodBase,int> Ids = new Dictionary<MethodBase,int>();
        public readonly List<Target> Targets = new List<Target>();
        public readonly List<string> Notes = new List<string>();
        public readonly Metric[] MainTotal = new Metric[MaxMethods], WorkerTotal = new Metric[MaxMethods], Current = new Metric[MaxMethods];
        public readonly Frame[] Frames = new Frame[MaxFrames];
        public readonly Worst[] WorstFrames = new Worst[KeepWorst];
        public readonly Call[] MainCalls = new Call[MaxCalls], WorkerCalls = new Call[MaxCalls];
        public readonly SystemSample[] Samples = new SystemSample[MaxSamples];
        public readonly object WorkerGate = new object();
        public readonly ManualResetEvent StopSignal = new ManualResetEvent(false);
        public Thread Watch;
        public int FrameCount, MainCallCount, WorkerCallCount, MainDropped, WorkerDropped, SampleCount, SampleDropped, LastUnityFrame=-1;
        public int G0,G1,G2, Severe, Over33, Over100, Over500, Errors, StackErrors, WorkerThrottled, MainThrottled;
        public int MainActive, MainDepth, EmergencyWritten, WatchErrors, WatchDone;
        public long Start, CaptureStart, Last, Heartbeat, WarmUntil, StopAfter, MaxFrame, PrevAlloc, HeapUsed=-1, HeapSize=-1, NextHeap, NextClock;
        public long MainMeasured; public int MainWindowCalls;
        public long PatchMs;
        public string UtcAnchor="";
        public string GameTime="", WatchError="", FinishReason="";
        public Func<long> Allocation, MonoUsed, MonoHeap;
        public Func<string> Clock;
        public Recorder UnityAlloc, UnityMain, UnityRender, UnityGpu;
        public Session(int mode,int duration,bool callbacks,bool hang,bool stop,string dir) {
            Mode=mode; Duration=duration; ModCallbacks=callbacks; Emergency=hang; AutoStop=stop; Dir=dir;
            MainThread=Thread.CurrentThread.ManagedThreadId; MainOsThread=Native.CurrentThread();
            for(int i=0;i<KeepWorst;i++) WorstFrames[i]=new Worst();
        }
    }
    sealed class StackData {
        public Session S;
        public int Depth;
        public readonly int[] Ids = new int[MaxDepth];
        public readonly long[] ChildTime = new long[MaxDepth], ChildAlloc = new long[MaxDepth];
    }
    [ThreadStatic] static StackData tls;
    public struct HookState {
        internal Session S;
        internal int Id, Level, Thread, G0;
        internal long Start, Alloc;
    }
    static int GCCount(int gen) { try { return gen<=GC.MaxGeneration?GC.CollectionCount(gen):-1; } catch {return -1;} }
    static int GCDelta(int a,int b) {return a<0||b<0?-1:Math.Max(0,b-a);}
    static long Read(Func<long> f) {try {return f==null?-1:f();}catch{return -1;}}
    static string F(double n){return n.ToString("F3",CultureInfo.InvariantCulture);}
    static string MS(long t){return F(t*1000.0/Hz);}
    static string Q(string s){return "\""+(s??"").Replace("\"","\"\"").Replace("\r"," ").Replace("\n"," ")+"\"";}
    static string N(long v){return v.ToString(CultureInfo.InvariantCulture);}
    static bool Has(string text,string token){return text.IndexOf(token,StringComparison.OrdinalIgnoreCase)>=0;}
    static Assembly Find(string name){foreach(var a in AppDomain.CurrentDomain.GetAssemblies())if(a.GetName().Name==name)return a;return null;}
    static Type[] Types(Assembly a){try{return a.GetTypes();}catch(ReflectionTypeLoadException e){return e.Types;}catch{return new Type[0];}}
    static MethodInfo[] Methods(Type t){try{return t.GetMethods(Declared);}catch{return new MethodInfo[0];}}
    static string Label(MethodBase m){return m.DeclaringType.Assembly.GetName().Name+" | "+m.DeclaringType.FullName+"."+m;}
    static bool IsEligible(MethodInfo m){
        try{return m!=null&&m.DeclaringType!=null&&!m.IsAbstract&&!m.ContainsGenericParameters&&!m.DeclaringType.ContainsGenericParameters&&!m.IsSpecialName&&!m.ReturnType.IsByRef&&!m.ReturnType.IsPointer&&(!m.DeclaringType.IsValueType||m.Name=="MoveNext")&&(m.Attributes&MethodAttributes.PinvokeImpl)==0&&m.GetMethodBody()!=null;}catch{return false;}
    }
    static string Owners(MethodBase m){try {var p=Harmony.GetPatchInfo(m);return p==null?"":String.Join(";",new List<string>(p.Owners).ToArray());}catch{return "(unavailable)";}}
    static string Category(MethodBase m) {
        string s=m.DeclaringType.FullName+"."+m.Name;
        if(m.DeclaringType.Assembly.GetName().Name!="Assembly-CSharp") return "MOD";
        if(Has(s,"Save")||Has(s,"Serializ")||Has(s,"Compress")||Has(s,"FileIO"))return "SAVE_IO";
        if(Has(s,"Transfer")||Has(s,"Trajectory")||Has(s,"Orbit")||Has(s,"Pathfind"))return "TRANSFER";
        if(Has(s,"Formation")||Has(s,"Fleet")||Has(s,"Ship"))return "FLEET";
        if(Has(s,"Research")||Has(s,"Technology")||Has(s,"ProjectTrigger"))return "RESEARCH";
        if(Has(s,".AI")||Has(s,"Planner")||Has(s,"Goal")||Has(s,"MissionPhase"))return "AI";
        if(Has(s,"Nation")||Has(s,"PrioritySpending"))return "NATION";
        if(Has(s,"Faction")||Has(s,"Resource"))return "FACTION";
        if(Has(s,"Hab")||Has(s,"Mine"))return "HAB";
        if(Has(s,"UI")||Has(s,"Controller")||Has(s,"Panel")||Has(s,"Tooltip"))return "UI";
        if(Has(s,"Time")||Has(s,"Event")||Has(s,"Periodic"))return "TIME_EVENT";
        return "OTHER";
    }
    public static bool Load(UnityModManager.ModEntry m){
        entry=m; harmony=new Harmony(Owner);
        m.OnGUI=Draw; m.OnUpdate=Update; m.OnToggle=Toggle;
        try{Application.quitting+=delegate{Finish("Game quitting");};}catch{}
        return true;
    }
    internal static bool Toggle(UnityModManager.ModEntry m,bool value){enabled=value;if(!value)Finish("Disabled");return true;}
    internal static void Draw(UnityModManager.ModEntry m){
        GUILayout.Label("TI Sim Companion "+Version+" | MONITOR ONLY");
        GUILayout.Label(status);
        if(lastReport.Length>0)GUILayout.Label("Report: "+lastReport);
        Session s=active??pending;
        if(s!=null){
            GUILayout.Label("Targets: "+s.Targets.Count+" | frames: "+s.FrameCount+" | >=100ms: "+s.Over100+" | >=1s: "+s.Severe+" | worst: "+MS(s.MaxFrame)+"ms");
            GUILayout.Label("Watchdog: "+(s.WatchDone!=0?"stopped":s.Watch!=null?"running":"warming")+" | errors: "+s.Errors+" | hang snapshot: "+s.EmergencyWritten);
            if(GUILayout.Button("Stop and export"))Finish("Manual");
            return;
        }
        GUILayout.Label("Capture depth (start with Standard; Baseline for control)");
        mode=GUILayout.SelectionGrid(mode,ModeLabels,1);
        lengthIndex=GUILayout.SelectionGrid(lengthIndex,DurationLabels,4);
        modCallbacks=GUILayout.Toggle(modCallbacks,"Include relevant mod methods / Harmony callbacks");
        emergency=GUILayout.Toggle(emergency,"One emergency watchdog file if an update hangs for 8s");
        autoStop=GUILayout.Toggle(autoStop,"Auto export 5s after two >=1s stalls");
        if(GUILayout.Button("Start diagnostic capture"))Begin();
        GUILayout.Label("Close this window during capture. Do not run other diagnostic probes simultaneously.");
    }
    static void Add(Session s, MethodInfo m,string kind){
        if(!IsEligible(m)||s.Ids.ContainsKey(m)||s.Targets.Count>=MaxMethods)return;
        string label=Label(m); string owners=Owners(m);
        try{
            var pre=new HarmonyMethod(typeof(Main).GetMethod("Prefix"));pre.priority=Priority.First;
            var fin=new HarmonyMethod(typeof(Main).GetMethod("Finalizer"));fin.priority=Priority.Last;
            harmony.Patch(m,prefix:pre,finalizer:fin);
            installed.Add(m);
            s.Ids.Add(m,s.Targets.Count);
            s.Targets.Add(new Target{Method=m,Label=label,Category=Category(m),Kind=kind,Owners=owners});
        }catch(Exception e){
            s.Notes.Add("PATCH_FAILED | "+label+" | "+e.GetType().Name+": "+e.Message);
            try{harmony.Unpatch(m,HarmonyPatchType.All,Owner);}catch(Exception ex){installed.Add(m);s.Notes.Add("CLEANUP_FAILED | "+label+" | "+ex.Message);}
        }
    }
    static void AddGenerated(Session s,MethodInfo m,ref int budget){
        if(budget<=0||m.DeclaringType==null)return;
        try {
            foreach(Type t in m.DeclaringType.GetNestedTypes(BindingFlags.Public|BindingFlags.NonPublic)){
                if(budget<=0)break;
                if(!t.Name.StartsWith("<"+m.Name+">",StringComparison.Ordinal))continue;
                foreach(MethodInfo n in Methods(t))if(n.Name=="MoveNext"&&budget>0){int before=s.Targets.Count;Add(s,n,"STATE_MACHINE:"+m.Name);budget-=s.Targets.Count-before;}
            }
            foreach(MethodInfo n in Methods(m.DeclaringType)){
                if(budget<=0)break;
                if(n.Name.StartsWith("<"+m.Name+">b__",StringComparison.Ordinal)){int before=s.Targets.Count;Add(s,n,"CLOSURE:"+m.Name);budget-=s.Targets.Count-before;}
            }
        }catch(Exception e){s.Notes.Add("GENERATED_DISCOVERY_FAILED | "+m.Name+" | "+e.Message);}
    }
    static bool ModAllowed(MethodInfo m){
        if(!IsEligible(m))return false;
        string a=m.DeclaringType.Assembly.GetName().Name;
        return a!="Assembly-CSharp"&&a!="TIUnifiedOptimizer"&&a!="TISimCompanion"&&a!="TIAllocationProbe"&&a!="TIPerfProbe"&&a!="0Harmony"&&a!="UnityModManager"&&a!="mscorlib"&&a!="netstandard"&&!a.StartsWith("System",StringComparison.Ordinal)&&!a.StartsWith("Unity",StringComparison.Ordinal)&&!a.StartsWith("Mono",StringComparison.Ordinal);
    }
    static bool Relevant(string s){
        return Has(s,"Save")||Has(s,"Research")||Has(s,"Tech")||Has(s,"Faction")||Has(s,"Nation")||Has(s,"Fleet")||Has(s,"Ship")||Has(s,"Mission")||Has(s,"Hab")||Has(s,"Transfer")||Has(s,"Trajectory")||Has(s,"Formation")||Has(s,"Periodic")||Has(s,"Simulation")||Has(s,"GameTime")||Has(s,"Event")||Has(s,"Visibility")||Has(s,"Detection")||Has(s,"Councilor")||Has(s,"Orbit");
    }
    static int DiscoverScore(MethodInfo m){
        if(!IsEligible(m))return 0;
        string t=m.DeclaringType.FullName,n=m.Name,full=t+"."+n;
        if(Has(n,"Save")||Has(n,"AutoSave")||Has(n,"Serializ")||Has(n,"Compress"))return 100;
        if(Has(t,"Save")||Has(t,"Serializ")){if(Has(n,"Write")||Has(n,"Serialize")||Has(n,"Run")||Has(n,"MoveNext"))return 99;}
        if(Has(t,"Research")&&(Has(n,"Update")||Has(n,"Complete")||Has(n,"Finish")||Has(n,"Unlock")||Has(n,"Refresh")||Has(n,"Select")))return 95;
        if((Has(t,"Transfer")||Has(t,"Trajectory")||Has(t,"Formation")||Has(t,"Orbit"))&&(Has(n,"Plan")||Has(n,"Calculate")||Has(n,"Compute")||Has(n,"Search")||Has(n,"Solve")||Has(n,"Update")||Has(n,"Request")||Has(n,"Assign")))return 90;
        if((Has(t,"Fleet")||Has(t,"Ship"))&&(Has(n,"Update")||Has(n,"Merge")||Has(n,"Split")||Has(n,"Visibility")||Has(n,"Detect")||Has(n,"Assign")||Has(n,"Recalculate")))return 86;
        if((Has(t,"UI")||Has(t,"Controller")||Has(t,"Panel"))&&(n=="Refresh"||Has(n,"Rebuild")||Has(n,"Populate")||Has(n,"RefreshAll")||Has(n,"UpdateList")||Has(n,"CreateNotification")))return 80;
        if(Has(t,".Tasks.")&&(Has(n,"Plan")||Has(n,"Manage")||Has(n,"Goal")||Has(n,"Process")||Has(n,"Execute")||Has(n,"Evaluate")||Has(n,"Task")||Has(n,"Operation")))return 78;
        if((Has(t,"PeriodicUpdate")||Has(t,"GameTime")||Has(t,"SimulationTime")||Has(t,"EventManager"))&&(Has(n,"Update")||Has(n,"Tick")||Has(n,"Trigger")||Has(n,"Execute")))return 76;
        if(Relevant(t)&&(Has(n,"Daily")||Has(n,"Monthly")||Has(n,"Quarterly")||Has(n,"Process")||Has(n,"Rebuild")||Has(n,"Refresh")))return 68;
        if(n=="MoveNext"&&Relevant(full))return 65;
        return 0;
    }
    sealed class Candidate{public MethodInfo M;public int Score;}
    static void Targets(Session s){
        Assembly[] assemblies=AppDomain.CurrentDomain.GetAssemblies();
        Assembly game=Find("Assembly-CSharp");
        foreach(Assembly a in assemblies)try{s.Notes.Add("ASSEMBLY | "+a.GetName().Name+" | "+a.GetName().Version);}catch{}
        if(game!=null)try{s.Notes.Add("GAME_MVID | "+game.ManifestModule.ModuleVersionId);}catch{}
        if(s.Mode==0)return;
        var existing=new List<MethodBase>();
        try{existing.AddRange(Harmony.GetAllPatchedMethods());}catch(Exception e){s.Notes.Add("HARMONY_INVENTORY_FAILED | "+e.Message);}
        foreach(MethodBase m in existing)try{
            if(m.DeclaringType!=null&&m.DeclaringType.Assembly.GetName().Name=="Assembly-CSharp")
                s.Notes.Add("EXISTING_PATCH | "+Label(m)+" | "+Owners(m));
        }catch{}
        int generated=s.Mode==2?100:50;
        string targetPath=Path.Combine(entry.Path,"targets.txt");
        if(File.Exists(targetPath))foreach(string raw in File.ReadAllLines(targetPath)){
            string line=raw.Trim();if(line.Length==0||line.StartsWith("#"))continue;
            string[] p=line.Split('|');if(p.Length!=3){s.Notes.Add("BAD_TARGET | "+line);continue;}
            if(p[0]!="Assembly-CSharp"&&!s.ModCallbacks)continue;
            Assembly a=Find(p[0]);Type t=a==null?null:a.GetType(p[1],false);bool found=false;
            if(t!=null)foreach(MethodInfo m in Methods(t))if(m.Name==p[2]&&IsEligible(m)){
                found=true;Add(s,m,"EXACT");AddGenerated(s,m,ref generated);
            }
            if(!found)s.Notes.Add("MISSING_OR_UNSUPPORTED | "+line);
        }else s.Notes.Add("TARGET_FILE_MISSING | "+targetPath);
        if(game!=null){
            var discover=new List<Candidate>();
            foreach(Type t in Types(game)){
                if(t==null)continue;
                foreach(MethodInfo m in Methods(t)){
                    if(s.Ids.ContainsKey(m))continue;
                    int score=DiscoverScore(m);
                    if(score>=(s.Mode==2?65:78))discover.Add(new Candidate{M=m,Score=score});
                }
            }
            discover.Sort(delegate(Candidate a,Candidate b){int c=b.Score.CompareTo(a.Score);return c!=0?c:String.CompareOrdinal(Label(a.M),Label(b.M));});
            int budget=s.Mode==2?210:80;
            foreach(var c in discover){if(budget<=0||s.Targets.Count>=MaxMethods-50)break;int before=s.Targets.Count;Add(s,c.M,"DISCOVERED:"+c.Score);budget-=s.Targets.Count-before;AddGenerated(s,c.M,ref generated);}
            s.Notes.Add("DISCOVERY | candidates="+discover.Count+" remaining_budget="+budget+" generated_remaining="+generated);
        }
        if(s.ModCallbacks){
            int budget=s.Mode==2?80:40;
            var inspect=new List<MethodBase>(existing);
            foreach(var t in s.Targets)if(!inspect.Contains(t.Method))inspect.Add(t.Method);
            // Existing mods are timed only through installed managed callbacks or specific declared targets.
            foreach(var m in inspect){
                if(budget<=0||s.Targets.Count>=MaxMethods)break;
                try{
                    if(m.DeclaringType==null||m.DeclaringType.Assembly.GetName().Name!="Assembly-CSharp")continue;
                    if(!s.Ids.ContainsKey(m)&&!Relevant(m.DeclaringType.FullName+"."+m.Name))continue;
                    var info=Harmony.GetPatchInfo(m);if(info==null)continue;
                    foreach(var p in info.Prefixes){if(budget<=0)break;if(p.owner==Owner||!ModAllowed(p.PatchMethod))continue;int count=s.Targets.Count;Add(s,p.PatchMethod,"MOD_PREFIX:"+p.owner);budget-=s.Targets.Count-count;}
                    foreach(var p in info.Postfixes){if(budget<=0)break;if(p.owner==Owner||!ModAllowed(p.PatchMethod))continue;int count=s.Targets.Count;Add(s,p.PatchMethod,"MOD_POSTFIX:"+p.owner);budget-=s.Targets.Count-count;}
                    foreach(var p in info.Finalizers){if(budget<=0)break;if(p.owner==Owner||!ModAllowed(p.PatchMethod))continue;int count=s.Targets.Count;Add(s,p.PatchMethod,"MOD_FINALIZER:"+p.owner);budget-=s.Targets.Count-count;}
                }catch(Exception e){s.Notes.Add("MOD_INSPECT_FAILED | "+e.Message);}
            }
            // Detect direct mod update/save/research callbacks not attached as Harmony patches.
            foreach(var a in assemblies){
                if(budget<=0)break;
                string name=a.GetName().Name;
                if(!(name.StartsWith("TI",StringComparison.OrdinalIgnoreCase)||Has(name,"AutomaticResearch")||Has(name,"AutoResearch")||Has(name,"Vinculum")||Has(name,"Fractional")))continue;
                if(name=="TIUnifiedOptimizer"||name=="TISimCompanion"||name=="TIAllocationProbe"||name=="TIPerfProbe")continue;
                foreach(Type t in Types(a)){
                    if(t==null||budget<=0)continue;
                    foreach(MethodInfo m in Methods(t)){
                        if(budget<=0)break;
                        if(!ModAllowed(m)||!m.IsStatic)continue;
                        string n=m.Name;
                        if(n!="Update"&&n!="OnUpdate"&&n!="Tick"&&!Has(n,"Autosave")&&!Has(n,"Save")&&!Has(n,"Research")&&!Has(n,"Refresh")&&!Has(n,"Rebuild")&&!Has(n,"Scan"))continue;
                        int count=s.Targets.Count;Add(s,m,"MOD_DIRECT");budget-=s.Targets.Count-count;
                    }
                }
            }
            s.Notes.Add("MOD_DISCOVERY | remaining_budget="+budget);
        }
        s.Notes.Add("TARGET_COUNT | "+s.Targets.Count+" / "+MaxMethods);
    }

    static void InitCounters(Session s){
        try{
            MethodInfo mi=typeof(GC).GetMethod("GetAllocatedBytesForCurrentThread",BindingFlags.Static|BindingFlags.Public,null,Type.EmptyTypes,null);
            if(mi==null||mi.ReturnType!=typeof(long))throw new Exception("API absent");
            var f=(Func<long>)Delegate.CreateDelegate(typeof(Func<long>),mi);
            long a=f();var x=new byte[65536];x[0]=1;long b=f();var y=new byte[65536];y[0]=2;long c=f();GC.KeepAlive(x);GC.KeepAlive(y);
            if(b-a<65536||c-b<65536)throw new Exception("calibration failed "+(b-a)+"/"+(c-b));
            s.Allocation=f;s.Notes.Add("THREAD_ALLOC | calibrated 2 x 64KiB");
        }catch(Exception e){s.Notes.Add("THREAD_ALLOC unavailable | "+e.Message);}
        try{
            Type p=null;foreach(var a in AppDomain.CurrentDomain.GetAssemblies()){p=a.GetType("UnityEngine.Profiling.Profiler",false);if(p!=null)break;}
            if(p!=null){
                MethodInfo u=p.GetMethod("GetMonoUsedSizeLong",BindingFlags.Static|BindingFlags.Public),h=p.GetMethod("GetMonoHeapSizeLong",BindingFlags.Static|BindingFlags.Public);
                if(u!=null)s.MonoUsed=(Func<long>)Delegate.CreateDelegate(typeof(Func<long>),u);
                if(h!=null)s.MonoHeap=(Func<long>)Delegate.CreateDelegate(typeof(Func<long>),h);
            }
        }catch(Exception e){s.Notes.Add("MONO_PROFILER unavailable | "+e.Message);}
        s.UnityAlloc=Recorder.Open("Memory","GC Allocated In Frame",s.Notes);
        s.UnityMain=Recorder.Open("Internal","Main Thread",s.Notes);
        s.UnityRender=Recorder.Open("Internal","Render Thread",s.Notes);
        s.UnityGpu=Recorder.Open("Render","GPU Frame Time",s.Notes);
        try{
            var a=Find("Assembly-CSharp");
            var t=a==null?null:a.GetType("PavonisInteractive.TerraInvicta.Systems.GameTime.GameTimeManager",false);
            if(t!=null){
                var p=t.GetProperty("Now",Declared)??t.GetProperty("currentTime",Declared);
                var g=p==null?null:p.GetGetMethod(true);
                if(g!=null){
                    var single=t.GetProperty("Singleton",Declared);
                    var sg=single==null?null:single.GetGetMethod(true);
                    if(g.IsStatic||(sg!=null&&sg.IsStatic)){
                        s.Clock=delegate{object value=g.Invoke(g.IsStatic?null:sg.Invoke(null,null),null);return value==null?"":value.ToString();};
                        s.GameTime=s.Clock();s.Notes.Add("GAME_CLOCK | "+p.Name);
                    }
                }
            }
        }catch(Exception e){s.Clock=null;s.Notes.Add("GAME_CLOCK unavailable | "+e.Message);}
    }
    // Optional counters via reflection: missing Unity ProfilerRecorder support cannot prevent capture.
    internal sealed class Recorder {
        object Box;
        MethodInfo GetCount,GetValue,DisposeMethod;
        public string Name;
        public static Recorder Open(string category,string name,List<string> notes){
            try{
                Type t=null,c=null;
                foreach(var a in AppDomain.CurrentDomain.GetAssemblies()){
                    if(t==null)t=a.GetType("Unity.Profiling.ProfilerRecorder",false);
                    if(c==null)c=a.GetType("Unity.Profiling.ProfilerCategory",false);
                }
                if(t==null||c==null)throw new Exception("API unavailable");
                var cp=c.GetProperty(category,BindingFlags.Static|BindingFlags.Public);
                if(cp==null)throw new Exception("category unavailable");
                object cat=cp.GetValue(null,null),obj=null;
                foreach(var m in t.GetMethods(BindingFlags.Public|BindingFlags.Static)){
                    if(m.Name!="StartNew")continue;
                    var p=m.GetParameters();
                    if(p.Length<2||p[0].ParameterType!=c||p[1].ParameterType!=typeof(string))continue;
                    var args=new object[p.Length];args[0]=cat;args[1]=name;
                    bool ok=true;for(int i=2;i<p.Length;i++){
                        if(p[i].ParameterType==typeof(int))args[i]=1;
                        else if(p[i].IsOptional)args[i]=p[i].DefaultValue;
                        else {ok=false;break;}
                    }
                    if(ok){obj=m.Invoke(null,args);break;}
                }
                if(obj==null)throw new Exception("StartNew unavailable");
                var valid=t.GetProperty("Valid");var dispose=t.GetMethod("Dispose",Type.EmptyTypes);
                if(valid==null||!(bool)valid.GetValue(obj,null)){if(dispose!=null)dispose.Invoke(obj,null);throw new Exception("marker invalid");}
                var getCount=t.GetProperty("Count"); var getValue=t.GetProperty("LastValue");
                if(getCount==null||getValue==null){if(dispose!=null)dispose.Invoke(obj,null);throw new Exception("counter API unavailable");}
                notes.Add("UNITY_COUNTER | "+category+" | "+name+" | available; samples may still be zero");
                return new Recorder{Box=obj,GetCount=getCount.GetGetMethod(),GetValue=getValue.GetGetMethod(),DisposeMethod=dispose,Name=name};
            }catch(Exception e){notes.Add("UNITY_COUNTER unavailable | "+category+" | "+name+" | "+e.Message);return null;}
        }
        public long Read(){try{return Convert.ToInt32(GetCount.Invoke(Box,null))>0?Convert.ToInt64(GetValue.Invoke(Box,null)):-1;}catch{return -1;}}
        public void Close(){try{if(DisposeMethod!=null)DisposeMethod.Invoke(Box,null);}catch{}}
    }
    static void Cleanup(Session s){
        for(int i=installed.Count-1;i>=0;i--)try{harmony.Unpatch(installed[i],HarmonyPatchType.All,Owner);installed.RemoveAt(i);}catch(Exception e){if(s!=null)s.Notes.Add("UNPATCH_FAILED | "+e.Message);}
    }
    static void Begin(){
        if(active!=null||pending!=null)return;
        Cleanup(null);
        if(installed.Count!=0){status="Old hooks remain. Restart game.";return;}
        Session s=null;
        try{
            string dir=Path.Combine(Path.Combine(entry.Path,"reports"),DateTime.Now.ToString("yyyyMMdd_HHmmss_fff",CultureInfo.InvariantCulture));
            Directory.CreateDirectory(dir);
            TIUnifiedOptimizer.Diplomacy.Snapshot(dir,"diplomacy_start.txt");
            s=new Session(mode,Durations[lengthIndex],modCallbacks,emergency,autoStop,dir);
            status="Installing diagnostic scopes...";
            long t=Stopwatch.GetTimestamp();
            InitCounters(s);Targets(s);
            s.PatchMs=(Stopwatch.GetTimestamp()-t)*1000/Hz;
            if(mode!=0&&s.Targets.Count==0)s.Notes.Add("NO_HOOKS | falling back to baseline");
            s.Start=Stopwatch.GetTimestamp();s.UtcAnchor=DateTime.UtcNow.ToString("o",CultureInfo.InvariantCulture);s.Last=s.Start;s.Heartbeat=s.Start;
            s.WarmUntil=s.Start+3*Hz; pending=s;markerCount=0;
            // Arm the independent watcher before the warm-up, so freezes before the first capture frame are covered.
            try{s.Watch=new Thread(delegate(){Watchdog(s);});s.Watch.IsBackground=true;s.Watch.Name="TI diagnostic watchdog";s.Watch.Start();}catch(Exception e){s.Notes.Add("WATCH_START_FAILED | "+e.Message);}
            status="Armed. Close UMM; capture begins after 3s.";
        }catch(Exception e){
            if(s!=null){s.Notes.Add("PREPARATION_FAILED | "+e);pending=s;Finish("Preparation failed");}
            else {status="Preparation failed: "+e.Message;Cleanup(null);}
        }
    }
    public static void Prefix(MethodBase __originalMethod,out HookState __state){
        __state=default(HookState);
        Session s=active;if(s==null)return;
        try{
            int id;if(!s.Ids.TryGetValue(__originalMethod,out id))return;
            Target target=s.Targets[id];
            int thread=Thread.CurrentThread.ManagedThreadId;
            bool main=thread==s.MainThread;
            int seen=main?++target.MainSeen:Interlocked.Increment(ref target.WorkerSeen);
            // Hot methods are throttled only after 4096 calls. Totals remain measured lower bounds.
            if(seen>4096&&(seen&15)!=0){if(main)s.MainThrottled++;else Interlocked.Increment(ref s.WorkerThrottled);return;}
            StackData st=tls;
            if(st==null||st.S!=s){st=new StackData();st.S=s;tls=st;}
            if(st.Depth>=MaxDepth){Interlocked.Increment(ref s.StackErrors);return;}
            int level=st.Depth;
            st.Ids[level]=id;st.ChildTime[level]=0;st.ChildAlloc[level]=0;st.Depth=level+1;
            if(main){Thread.VolatileWrite(ref s.MainActive,id+1);Thread.VolatileWrite(ref s.MainDepth,st.Depth);}
            Interlocked.Increment(ref target.Open);
            __state.S=s;__state.Id=id;__state.Level=level;__state.Thread=thread;
            __state.G0=GCCount(0);__state.Alloc=Read(s.Allocation);__state.Start=Stopwatch.GetTimestamp();
        }catch{Interlocked.Increment(ref s.Errors);__state=default(HookState);}
    }
    static void AddMetric(ref Metric m,long elapsed,long own,long alloc,long ownAlloc,bool except){
        m.Count++;m.Inclusive+=elapsed;m.Self+=own;if(elapsed>m.Peak)m.Peak=elapsed;
        if(alloc>=0){m.AllocCount++;m.Alloc+=alloc;m.SelfAlloc+=ownAlloc;if(alloc>m.PeakAlloc)m.PeakAlloc=alloc;}
        if(except)m.Exceptions++;
    }
    public static Exception Finalizer(Exception __exception,HookState __state){
        Session s=__state.S;if(s==null)return __exception;
        Target t=s.Targets[__state.Id];
        try{
            long end=Stopwatch.GetTimestamp(),elapsed=Math.Max(0,end-__state.Start);
            long allocEnd=Read(s.Allocation),alloc=__state.Alloc>=0&&allocEnd>=__state.Alloc?allocEnd-__state.Alloc:-1;
            StackData st=tls;bool main=__state.Thread==s.MainThread;
            if(st==null||st.S!=s||st.Depth!=__state.Level+1){Interlocked.Increment(ref s.StackErrors);if(st!=null&&st.S==s)st.Depth=0;if(main){Thread.VolatileWrite(ref s.MainActive,0);Thread.VolatileWrite(ref s.MainDepth,0);}return __exception;}
            long own=Math.Max(0,elapsed-st.ChildTime[__state.Level]),ownAlloc=alloc<0?-1:Math.Max(0,alloc-st.ChildAlloc[__state.Level]);
            st.Depth=__state.Level;
            if(st.Depth>0){st.ChildTime[st.Depth-1]+=elapsed;if(alloc>=0)st.ChildAlloc[st.Depth-1]+=alloc;}
            if(main){Thread.VolatileWrite(ref s.MainActive,st.Depth>0?st.Ids[st.Depth-1]+1:0);Thread.VolatileWrite(ref s.MainDepth,st.Depth);}
            if(active!=s)return __exception;
            bool failed=__exception!=null;
            bool trace=elapsed>=Hz/50||alloc>=1024*1024||failed;
            Call call=default(Call);
            if(trace)call=new Call{Id=__state.Id,Thread=__state.Thread,Start=__state.Start-s.Start,End=end-s.Start,Self=own,Alloc=alloc,SelfAlloc=ownAlloc,G0=GCDelta(__state.G0,GCCount(0)),Failed=failed?1:0};
            if(main){
                AddMetric(ref s.Current[__state.Id],elapsed,own,alloc,ownAlloc,failed);
                AddMetric(ref s.MainTotal[__state.Id],elapsed,own,alloc,ownAlloc,failed);
                s.MainMeasured+=own;s.MainWindowCalls++;
                if(trace){if(s.MainCallCount<MaxCalls)s.MainCalls[s.MainCallCount++]=call;else s.MainDropped++;}
            }else lock(s.WorkerGate){
                if(active!=s)return __exception;
                AddMetric(ref s.WorkerTotal[__state.Id],elapsed,own,alloc,ownAlloc,failed);
                if(trace){if(s.WorkerCallCount<MaxCalls)s.WorkerCalls[s.WorkerCallCount++]=call;else s.WorkerDropped++;}
            }
        }catch{Interlocked.Increment(ref s.Errors);}
        finally{Interlocked.Decrement(ref t.Open);}
        return __exception;
    }

    static long Previous(Recorder r){return r==null?-1:r.Read();}
    internal static void Update(UnityModManager.ModEntry m,float dt){
        if(!enabled)return;
        Session s=active??pending;if(s==null)return;
        try{
            int unity=Time.frameCount;if(unity==s.LastUnityFrame)return;s.LastUnityFrame=unity;
            long now=Stopwatch.GetTimestamp();
            if(pending!=null){
                Interlocked.Exchange(ref s.Heartbeat,now);
                if(now<s.WarmUntil)return;
                s.CaptureStart=s.Last=now;
                s.G0=GCCount(0);s.G1=GCCount(1);s.G2=GCCount(2);s.PrevAlloc=Read(s.Allocation);
                s.NextHeap=s.NextClock=now;
                active=s;pending=null;
                status="Recording. Resume normal play.";return;
            }
            long interval=now-s.Last;
            int g0=GCCount(0),g1=GCCount(1),g2=GCCount(2);
            long allocation=Read(s.Allocation);
            if(now>=s.NextHeap||interval>=Hz/10){
                s.HeapUsed=Read(s.MonoUsed);if(s.HeapUsed<0)try{s.HeapUsed=GC.GetTotalMemory(false);}catch{}
                s.HeapSize=Read(s.MonoHeap);s.NextHeap=now+Hz/2;
            }
            if(s.Clock!=null&&(now>=s.NextClock||interval>=Hz/10)){try{s.GameTime=s.Clock();}catch{s.Clock=null;}s.NextClock=now+Hz/2;}
            int top=-1;long max=0;
            for(int i=0;i<s.Targets.Count;i++)if(s.Current[i].Self>max){max=s.Current[i].Self;top=i;}
            Frame f=new Frame{End=now-s.Start,Dt=interval,Measured=s.MainMeasured,Calls=s.MainWindowCalls,UnityFrame=unity,G0=GCDelta(s.G0,g0),G1=GCDelta(s.G1,g1),G2=GCDelta(s.G2,g2),Alloc=allocation>=0&&s.PrevAlloc>=0&&allocation>=s.PrevAlloc?allocation-s.PrevAlloc:-1,HeapUsed=s.HeapUsed,HeapSize=s.HeapSize,PreviousUnityAlloc=Previous(s.UnityAlloc),GameTime=s.GameTime,Top=top};
            if(s.FrameCount<MaxFrames){
                s.Frames[s.FrameCount]=f;
                int min=0;for(int j=1;j<KeepWorst;j++)if(s.WorstFrames[j].F.Dt<s.WorstFrames[min].F.Dt)min=j;
                if(f.Dt>s.WorstFrames[min].F.Dt){Worst w=s.WorstFrames[min];w.F=f;w.Index=s.FrameCount+1;Array.Copy(s.Current,w.Stats,s.Targets.Count);}
                s.FrameCount++;
            }
            // Separate Unity markers, sampled only for slow frames and never treated as exact interval timings.
            if(interval>=Hz/10&&s.FrameCount>0&&s.FrameCount<=MaxFrames)
                RecordMarkerSample(s,s.FrameCount,Previous(s.UnityMain),Previous(s.UnityRender),Previous(s.UnityGpu));
            if(interval>=Hz*33/1000)s.Over33++;if(interval>=Hz/10)s.Over100++;if(interval>=Hz/2)s.Over500++;
            if(interval>=Hz){s.Severe++;if(s.AutoStop&&s.Severe>=2&&s.StopAfter==0)s.StopAfter=now+5*Hz;}
            if(interval>s.MaxFrame)s.MaxFrame=interval;
            Array.Clear(s.Current,0,s.Targets.Count);s.MainMeasured=0;s.MainWindowCalls=0;
            s.G0=g0;s.G1=g1;s.G2=g2;s.PrevAlloc=allocation;s.Last=now;
            Interlocked.Exchange(ref s.Heartbeat,now);
            if(s.FrameCount>=MaxFrames||now-s.CaptureStart>=s.Duration*Hz||(s.StopAfter!=0&&now>=s.StopAfter))Finish("Capture complete");
        }catch(Exception ex){s.Notes.Add("UPDATE_FAILED | "+ex);Finish("Update failed; partial report");}
    }
    // Optional raw Unity marker values, bounded and written only after capture ends.
    struct Marker {public int Frame;public long Main,Render,Gpu;}
    static readonly Marker[] markerBuffer=new Marker[4096];
    static int markerCount;
    static void RecordMarkerSample(Session s,int frame,long main,long render,long gpu){
        if(markerCount>=markerBuffer.Length)return;
        markerBuffer[markerCount++]=new Marker{Frame=frame,Main=main,Render=render,Gpu=gpu};
    }

    static void Watchdog(Session s){
        IntPtr thread=IntPtr.Zero;
        try{
            thread=Native.OpenMain(s.MainOsThread);
            while(!s.StopSignal.WaitOne(0,false)){
                long now=Stopwatch.GetTimestamp(),beat=Interlocked.Read(ref s.Heartbeat),age=Math.Max(0,now-beat);
                var z=Native.Sample(thread);z.Time=now-s.Start;z.HeartbeatAge=age;z.ActiveMethod=Thread.VolatileRead(ref s.MainActive)-1;z.Depth=Thread.VolatileRead(ref s.MainDepth);
                // Last main-update GC counters (not a fresh GC API call that could itself block during a hang).
                z.G0=Thread.VolatileRead(ref s.G0);z.G1=Thread.VolatileRead(ref s.G1);z.G2=Thread.VolatileRead(ref s.G2);
                int count=s.SampleCount;
                if(count<MaxSamples){s.Samples[count]=z;Thread.VolatileWrite(ref s.SampleCount,count+1);}else s.SampleDropped++;
                if(age>=8*Hz&&s.Emergency&&Interlocked.CompareExchange(ref s.EmergencyWritten,1,0)==0){
                    // Once only, during a severe hang. No Unity calls, no Harmony operations or game object access.
                    try{WriteEmergency(s,z);Interlocked.Exchange(ref s.EmergencyWritten,2);}catch(Exception e){s.WatchError="Emergency snapshot failed: "+e.Message;Interlocked.Exchange(ref s.EmergencyWritten,-1);}
                }
                if(s.StopSignal.WaitOne(250,false))break;
            }
        }catch(Exception e){s.WatchError=e.ToString();Interlocked.Increment(ref s.WatchErrors);}
        finally{Native.Close(thread);Thread.VolatileWrite(ref s.WatchDone,1);}
    }
    static void WriteEmergency(Session s,SystemSample now){
        string tmp=Path.Combine(s.Dir,"HANG_watchdog.tmp"),dest=Path.Combine(s.Dir,"HANG_watchdog.txt");
        using(var w=new StreamWriter(tmp,false)){
            w.WriteLine("TI Sim Companion "+Version+" emergency watchdog snapshot (main update not progressing)");
            w.WriteLine("UTC anchor: "+s.UtcAnchor+" (elapsed_ms is relative to this time)");
            w.WriteLine("Last heartbeat age ms="+MS(now.HeartbeatAge)+" | elapsed ms="+MS(now.Time)+" | depth="+now.Depth);
            w.WriteLine("Last observed instrumented main scope: "+Describe(s,now.ActiveMethod));
            w.WriteLine("The last active scope is a clue, not proof. A missing scope can mean native work, blocked wait, GC or an uninstrumented method.");
            w.WriteLine("System counters are cumulative, process I/O is not disk-only; main/total CPU are 100ns units.");
            WriteSystemHeader(w);
            int n=Thread.VolatileRead(ref s.SampleCount);
            for(int i=Math.Max(0,n-80);i<n;i++)WriteSystem(w,s.Samples[i]);
            w.WriteLine("No game state or original methods were changed. If the game recovers, export the full report.");
        }
        File.Move(tmp,dest);
    }
    static string Describe(Session s,int id){return id<0||id>=s.Targets.Count?"(none)":s.Targets[id].Label;}
    static void Finish(string reason){
        Session s=active??pending;if(s==null)return;
        active=null;pending=null;
        s.FinishReason=reason;
        // Seal worker writes before export; in-flight calls not ending before stop are counted as open.
        bool sealedWorker=false;
        try{sealedWorker=Monitor.TryEnter(s.WorkerGate,200);if(!sealedWorker)s.Notes.Add("WORKER_SEAL_TIMEOUT | possible incomplete final worker counters");}
        finally{if(sealedWorker)Monitor.Exit(s.WorkerGate);}
        try{s.StopSignal.Set();}catch{}
        bool joined=true;try{if(s.Watch!=null)joined=s.Watch.Join(750);}catch{joined=false;}
        s.Notes.Add("WATCHDOG_JOINED | "+joined);
        if(s.UnityAlloc!=null)s.UnityAlloc.Close();if(s.UnityMain!=null)s.UnityMain.Close();if(s.UnityRender!=null)s.UnityRender.Close();if(s.UnityGpu!=null)s.UnityGpu.Close();
        try{
            // Preserve the diagnostic in case Harmony removal itself stalls or throws.
            Export(s);
            TIUnifiedOptimizer.Diplomacy.Snapshot(s.Dir,"diplomacy_end.txt");
            lastReport=s.Dir;status="Exported: "+reason;
            entry.Logger.Log("Diagnostic report: "+s.Dir);
        }catch(Exception ex){
            status="Export partially failed: "+ex.Message;
            try{File.AppendAllText(Path.Combine(s.Dir,"EXPORT_ERROR.txt"),ex.ToString());}catch{}
            entry.Logger.Error(status);
        }finally{
            Cleanup(s);s.Notes.Add("REMAINING_HOOKS_AFTER_CLEANUP | "+installed.Count);
            try{File.WriteAllLines(Path.Combine(s.Dir,"coverage.txt"),s.Notes.ToArray());}catch{}
            if(installed.Count>0)status+=" | restart recommended (hooks remain)";
            markerCount=0;
            if(joined)s.StopSignal.Close();
        }
    }
    static void WriteSystemHeader(TextWriter w){w.WriteLine("elapsed_ms,heartbeat_age_ms,active_method_id,active_depth,valid_mask,main_cpu_100ns,process_cpu_100ns,read_ops,write_ops,other_ops,read_bytes,write_bytes,other_bytes,working_set_bytes,private_bytes,page_faults_total,gc0_last_main_total,gc1_last_main_total,gc2_last_main_total");}
    static void WriteSystem(TextWriter w,SystemSample z){
        w.WriteLine(MS(z.Time)+","+MS(z.HeartbeatAge)+","+z.ActiveMethod+","+z.Depth+","+z.Valid+","+N(z.MainCpu)+","+N(z.ProcessCpu)+","+N(z.ReadOps)+","+N(z.WriteOps)+","+N(z.OtherOps)+","+N(z.ReadBytes)+","+N(z.WriteBytes)+","+N(z.OtherBytes)+","+N(z.Working)+","+N(z.Private)+","+N(z.PageFaults)+","+z.G0+","+z.G1+","+z.G2);
    }
    static void WriteCall(TextWriter w,Session s,Call c){w.WriteLine(c.Id+","+c.Thread+","+(c.Thread==s.MainThread?1:0)+","+MS(c.Start)+","+MS(c.End)+","+MS(c.End-c.Start)+","+MS(c.Self)+","+N(c.Alloc)+","+N(c.SelfAlloc)+","+c.G0+","+c.Failed);}
    static string MetricRow(Metric m){return m.Count+","+MS(m.Inclusive)+","+MS(m.Self)+","+MS(m.Peak)+","+m.AllocCount+","+N(m.AllocCount>0?m.Alloc:-1)+","+N(m.AllocCount>0?m.SelfAlloc:-1)+","+N(m.AllocCount>0?m.PeakAlloc:-1)+","+m.Exceptions;}
    static void Export(Session s){
        using(var w=new StreamWriter(Path.Combine(s.Dir,"frames.csv"))){
            w.WriteLine("index,unity_frame,elapsed_ms,interval_ms,main_measured_self_ms,unattributed_ms,main_calls,top_method_id,gc0_delta,gc1_delta,gc2_delta,main_thread_alloc_bytes,managed_used_bytes_sample,mono_heap_bytes_sample,unity_previous_frame_alloc_bytes,game_time_approx");
            for(int i=0;i<s.FrameCount;i++){
                Frame f=s.Frames[i];
                w.WriteLine((i+1)+","+f.UnityFrame+","+MS(f.End)+","+MS(f.Dt)+","+MS(f.Measured)+","+MS(f.Dt-f.Measured)+","+f.Calls+","+f.Top+","+f.G0+","+f.G1+","+f.G2+","+N(f.Alloc)+","+N(f.HeapUsed)+","+N(f.HeapSize)+","+N(f.PreviousUnityAlloc)+","+Q(f.GameTime));
            }
        }
        using(var w=new StreamWriter(Path.Combine(s.Dir,"methods.csv"))){
            string[] fields={"calls","inclusive_ms","self_ms","max_ms","alloc_samples","inclusive_alloc_bytes","self_alloc_bytes","max_alloc_bytes","exceptions"};
            var header=new List<string>();header.AddRange(new[]{"id","category","kind","method","existing_harmony_owners","main_seen","worker_seen","open_at_export"});
            foreach(string scope in new[]{"main_","worker_"})foreach(string field in fields)header.Add(scope+field);
            w.WriteLine(String.Join(",",header.ToArray()));
            for(int i=0;i<s.Targets.Count;i++){
                Target t=s.Targets[i];
                w.WriteLine(i+","+Q(t.Category)+","+Q(t.Kind)+","+Q(t.Label)+","+Q(t.Owners)+","+t.MainSeen+","+t.WorkerSeen+","+t.Open+","+MetricRow(s.MainTotal[i])+","+MetricRow(s.WorkerTotal[i]));
            }
        }
        using(var w=new StreamWriter(Path.Combine(s.Dir,"calls.csv"))){
            w.WriteLine("method_id,thread_id,is_main,start_ms,end_ms,inclusive_ms,self_ms,inclusive_alloc_bytes,self_alloc_bytes,gc0_delta,exception");
            for(int i=0;i<s.MainCallCount;i++)WriteCall(w,s,s.MainCalls[i]);for(int i=0;i<s.WorkerCallCount;i++)WriteCall(w,s,s.WorkerCalls[i]);
        }
        using(var w=new StreamWriter(Path.Combine(s.Dir,"system.csv"))){
            WriteSystemHeader(w);int n=Thread.VolatileRead(ref s.SampleCount);for(int i=0;i<n;i++)WriteSystem(w,s.Samples[i]);
        }
        using(var w=new StreamWriter(Path.Combine(s.Dir,"unity_markers_slow_frames.csv"))){
            w.WriteLine("frame_index,main_thread_raw,render_thread_raw,gpu_frame_time_raw");
            for(int i=0;i<markerCount;i++){var m=markerBuffer[i];w.WriteLine(m.Frame+","+m.Main+","+m.Render+","+m.Gpu);}
        }
        Array.Sort(s.WorstFrames,delegate(Worst a,Worst b){return b.F.Dt.CompareTo(a.F.Dt);});
        using(var w=new StreamWriter(Path.Combine(s.Dir,"worst_frames.csv"))){
            w.WriteLine("frame_index,interval_ms,elapsed_ms,method_id,category,main_calls,inclusive_ms,self_ms,max_ms,alloc_samples,inclusive_alloc_bytes,self_alloc_bytes,max_alloc_bytes,exceptions");
            foreach(var x in s.WorstFrames)if(x.Index>0)
                for(int i=0;i<s.Targets.Count;i++)if(x.Stats[i].Count>0)
                    w.WriteLine(x.Index+","+MS(x.F.Dt)+","+MS(x.F.End)+","+i+","+Q(s.Targets[i].Category)+","+MetricRow(x.Stats[i]));
        }
        long[] times=new long[s.FrameCount];long sum=0,measured=0;
        for(int i=0;i<times.Length;i++){times[i]=s.Frames[i].Dt;sum+=times[i];measured+=s.Frames[i].Measured;}
        Array.Sort(times);
        using(var w=new StreamWriter(Path.Combine(s.Dir,"SUMMARY.txt"))){
            w.WriteLine("TI Sim Companion "+Version+" | "+s.FinishReason);
            w.WriteLine("utc_anchor="+s.UtcAnchor+" (elapsed_ms starts at arm, before warmup; correlate external report by UTC)");
            w.WriteLine("mode="+ModeLabels[s.Mode]+" targets="+s.Targets.Count+" patch_setup_ms="+s.PatchMs+" duration_ms="+MS(sum)+" frames="+s.FrameCount);
            w.WriteLine("mean_fps="+(sum>0?F(times.Length*1.0*Hz/sum):"n/a")+" p50_ms="+Percentile(times,.5)+" p95_ms="+Percentile(times,.95)+" p99_ms="+Percentile(times,.99)+" p999_ms="+Percentile(times,.999)+" max_ms="+MS(s.MaxFrame));
            w.WriteLine(">=33ms="+s.Over33+" >=100ms="+s.Over100+" >=500ms="+s.Over500+" >=1s="+s.Severe);
            w.WriteLine("main_measured_self_ms="+MS(measured)+" unattributed_ms="+MS(sum-measured)+" (UMM update-to-update windows; negative small values may be boundary/measurement effects)");
            w.WriteLine("thread_alloc_api="+(s.Allocation!=null)+" errors="+s.Errors+" stack_errors="+s.StackErrors+" main_throttled="+s.MainThrottled+" worker_throttled="+s.WorkerThrottled);
            w.WriteLine("main_call_events="+s.MainCallCount+" dropped="+s.MainDropped+" worker_call_events="+s.WorkerCallCount+" dropped="+s.WorkerDropped+" system_samples="+s.SampleCount+" dropped="+s.SampleDropped);
            w.WriteLine("watchdog_status="+s.EmergencyWritten+" errors="+s.WatchErrors+" "+s.WatchError);
            w.WriteLine("Timeline starts at watchdog arm; capture starts at "+(s.CaptureStart>0?MS(s.CaptureStart-s.Start):"n/a")+"ms. Whole-runtime suspension, OS/process freeze, or termination can prevent a managed watchdog from running. GC counts in system.csv are last-main-update values.");
            w.WriteLine("main_thread_managed_id="+s.MainThread+" native_id="+s.MainOsThread+" hooks_before_cleanup="+installed.Count+"; see coverage.txt for post-cleanup state");
            w.WriteLine("TOP MAIN SELF (measured scopes; uninstrumented descendants, waits, GC and hook cost can be included)");
            WriteTop(w,s,s.MainTotal);
            w.WriteLine("TOP WORKER SELF (parallel times can exceed wall clock)");
            WriteTop(w,s,s.WorkerTotal);
            w.WriteLine("WORST UPDATE WINDOWS");
            foreach(var x in s.WorstFrames)if(x.Index>0){
                Frame f=x.F;w.WriteLine("#"+x.Index+" dt="+MS(f.Dt)+"ms at="+MS(f.End)+"ms observed_self="+MS(f.Measured)+"ms unattributed="+MS(f.Dt-f.Measured)+"ms gc0="+f.G0+" calendar="+f.GameTime+" main_top="+Describe(s,f.Top));
            }
            w.WriteLine("Read system.csv with differences between adjacent readings; process CPU and main CPU are 100ns, I/O includes buffered/file/device requests, not physical disk throughput. Valid mask: 1 process CPU, 2 main CPU, 4 I/O, 8 memory.");
            w.WriteLine("GC delta counts collections, not pause duration. A 250ms system sample can miss shorter stalls. Unity marker values are raw previous/completed marker values, -1 unavailable, 0 can be unsupported or idle; not proof of GPU bottleneck.");
            w.WriteLine("Exclusive/self subtracts only measured nested calls on the same thread; sampled hot calls and unhooked methods remain included in parent. Inclusive overlaps. Async/task factory time excludes later work unless its body is hooked. No extrapolation.");
            w.WriteLine("Game clock is approximate. Open calls at capture stop excluded; in-progress hangs are described in the watchdog snapshot. No forced GC, AI changes, save throttling or formation extension.");
        }
        File.WriteAllLines(Path.Combine(s.Dir,"coverage.txt"),s.Notes.ToArray());
    }
    static string Percentile(long[] a,double p){return a.Length==0?"n/a":MS(a[Math.Min(a.Length-1,Math.Max(0,(int)Math.Ceiling(a.Length*p)-1))]);}
    static void WriteTop(TextWriter w,Session s,Metric[] stats){
        var ids=new List<int>();for(int i=0;i<s.Targets.Count;i++)if(stats[i].Count>0)ids.Add(i);
        ids.Sort(delegate(int a,int b){return stats[b].Self.CompareTo(stats[a].Self);});
        for(int j=0;j<Math.Min(ids.Count,20);j++){int i=ids[j];Metric m=stats[i];w.WriteLine(MS(m.Self)+"ms self | "+MS(m.Inclusive)+"ms incl | max="+MS(m.Peak)+"ms | calls="+m.Count+" | "+s.Targets[i].Label);}
    }
    // Windows process-level counters; no Unity or game objects are touched on the watchdog thread.
    static class Native {
        [StructLayout(LayoutKind.Sequential)] struct FileTime{public uint Low,High;public long Value(){return ((long)High<<32)|Low;}}
        [StructLayout(LayoutKind.Sequential)] struct Io{public ulong ROp,WOp,OOp,RBytes,WBytes,OBytes;}
        [StructLayout(LayoutKind.Sequential)] struct Memory{public uint Size,PageFaults;public UIntPtr PeakWorking,Working,QuotaPeakPaged,QuotaPaged,QuotaPeakNonPaged,QuotaNonPaged,Pagefile,PeakPagefile,PrivateUsage;}
        [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("kernel32.dll",SetLastError=true)] static extern IntPtr OpenThread(uint access,bool inherit,uint id);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetProcessTimes(IntPtr h,out FileTime c,out FileTime e,out FileTime k,out FileTime u);
        [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetThreadTimes(IntPtr h,out FileTime c,out FileTime e,out FileTime k,out FileTime u);
        [DllImport("kernel32.dll",SetLastError=true)] static extern bool GetProcessIoCounters(IntPtr h,out Io data);
        [DllImport("psapi.dll",SetLastError=true)] static extern bool GetProcessMemoryInfo(IntPtr h,out Memory data,uint cb);
        public static int CurrentThread(){try{return (int)GetCurrentThreadId();}catch{return 0;}}
        public static IntPtr OpenMain(int id){try{return id==0?IntPtr.Zero:OpenThread(0x0800,false,(uint)id);}catch{return IntPtr.Zero;}}
        public static void Close(IntPtr p){try{if(p!=IntPtr.Zero)CloseHandle(p);}catch{}}
        public static SystemSample Sample(IntPtr main){
            SystemSample s=new SystemSample{MainCpu=-1,ProcessCpu=-1,ReadOps=-1,WriteOps=-1,OtherOps=-1,ReadBytes=-1,WriteBytes=-1,OtherBytes=-1,Working=-1,Private=-1,PageFaults=-1};
            try{IntPtr p=GetCurrentProcess();FileTime c,e,k,u;
                if(GetProcessTimes(p,out c,out e,out k,out u)){s.ProcessCpu=k.Value()+u.Value();s.Valid|=1;}
                if(main!=IntPtr.Zero&&GetThreadTimes(main,out c,out e,out k,out u)){s.MainCpu=k.Value()+u.Value();s.Valid|=2;}
                Io io;if(GetProcessIoCounters(p,out io)){s.ReadOps=(long)io.ROp;s.WriteOps=(long)io.WOp;s.OtherOps=(long)io.OOp;s.ReadBytes=(long)io.RBytes;s.WriteBytes=(long)io.WBytes;s.OtherBytes=(long)io.OBytes;s.Valid|=4;}
                Memory mem;if(GetProcessMemoryInfo(p,out mem,(uint)Marshal.SizeOf(typeof(Memory)))){s.Working=(long)mem.Working.ToUInt64();s.Private=(long)mem.PrivateUsage.ToUInt64();s.PageFaults=mem.PageFaults;s.Valid|=8;}
            }catch{}
            return s;
        }
    }
}
}

