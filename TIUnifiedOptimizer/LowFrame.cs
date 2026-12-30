extern alias game;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using System.Threading;
using HarmonyLib;
using UnityEngine;
using UnityModManagerNet;
using Faction=game::PavonisInteractive.TerraInvicta.TIFactionState;
using Fleet=game::PavonisInteractive.TerraInvicta.TISpaceFleetState;
using Asset=game::PavonisInteractive.TerraInvicta.TISpaceAssetState;
using GS=game::PavonisInteractive.TerraInvicta.TIGameState;
using Body=game::PavonisInteractive.TerraInvicta.TISpaceBodyState;
using Nation=game::PavonisInteractive.TerraInvicta.TINationState;
using Goal=game::PavonisInteractive.TerraInvicta.TIFactionGoalState;
using Yard=game::PavonisInteractive.TerraInvicta.TIHabModuleState;
using Eval=game::PavonisInteractive.TerraInvicta.AIEvaluators;
using Daily=game::PavonisInteractive.TerraInvicta.Tasks.AIDailyFactionPlanner;
using Council=game::PavonisInteractive.TerraInvicta.Tasks.AICouncilorMissionPlanner;
using Attack=game::PavonisInteractive.TerraInvicta.FactionGoal_AttackWithFleet;
using Found=game::PavonisInteractive.TerraInvicta.FactionGoal_FoundHab;
using Prospect=game::PavonisInteractive.TerraInvicta.FactionGoal_ProspectSites;
using HabType=game::HabType;
using Relation=game::RelationChange;
namespace TIUnifiedOptimizer {
public static class LowFrame {
 public static bool Enabled=true;
 static int mainThread;
 static UnityModManager.ModEntry entry;
 static readonly string[] Names={"Shipyard weight reuse","Goal fleet value reuse","Colonization safety reuse","Survey fleet index","Nation common calculations","Diplomatic score reuse"};
 static readonly bool[] On={true,true,true,true,true,true};
 static readonly bool[] Ready=new bool[6];
 static readonly string[] Status={"not installed","not installed","not installed","not installed","not installed","not installed"};
 static readonly long[] Hits=new long[6], Misses=new long[6], Errors=new long[6];
 static readonly BindingFlags BF=BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Static|BindingFlags.Instance|BindingFlags.DeclaredOnly;
 static readonly Dictionary<MethodBase,Dictionary<MethodInfo,MethodInfo>> Replacements=new Dictionary<MethodBase,Dictionary<MethodInfo,MethodInfo>>();
 static readonly Dictionary<MethodBase,int> ScopeKinds=new Dictionary<MethodBase,int>();
 [ThreadStatic] static Scope current;
 sealed class Scope {
  public int Kind;
  public bool ReadOnly=true;
  public readonly Dictionary<Yard,float> Weights=new Dictionary<Yard,float>();
  public Func<Yard,float> Selector;
  public bool HasAlienSum,HasHumanSum; public float AlienTotal,HumanTotal;
  public readonly Dictionary<Asset,float> Values=new Dictionary<Asset,float>(),ColonyValues=new Dictionary<Asset,float>();
  public readonly Dictionary<Tuple<GS,Faction,HabType>,bool> Colonies=new Dictionary<Tuple<GS,Faction,HabType>,bool>();
  public readonly Dictionary<Faction,HashSet<GS>> Surveys=new Dictionary<Faction,HashSet<GS>>();
  public readonly Dictionary<Tuple<Nation,Faction>,float> Research=new Dictionary<Tuple<Nation,Faction>,float>();
  public readonly Dictionary<Nation,float> Defense=new Dictionary<Nation,float>();
  public readonly Dictionary<Tuple<Nation,Nation,Relation,bool>,float> Relations=new Dictionary<Tuple<Nation,Nation,Relation,bool>,float>();
 }
 public struct State {internal object Previous;internal bool Entered;}
 static bool Use(int i,int kind){return Enabled&&On[i]&&Ready[i]&&current!=null&&current.ReadOnly&&current.Kind==kind&&Thread.CurrentThread.ManagedThreadId==mainThread;}
 public static void Update(){mainThread=Thread.CurrentThread.ManagedThreadId;}
 static MethodInfo M(Type t,string name,params Type[] args){
  var m=t.GetMethod(name,BindingFlags.Static|BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic,null,args,null);
  if(m==null)throw new InvalidOperationException(t.Name+"."+name+" missing");return m;
 }
 static MethodInfo Wrapper(string n){return typeof(LowFrame).GetMethod(n,BindingFlags.Public|BindingFlags.Static);}
 static HarmonyMethod H(string n,int priority){var m=new HarmonyMethod(Wrapper(n));m.priority=priority;return m;}
 static void Config(bool save){
  try{string path=Path.Combine(entry.Path,"lowframe_config.txt");if(save)File.WriteAllLines(path,On.Select(x=>x?"1":"0").ToArray());
   else if(File.Exists(path)){var a=File.ReadAllLines(path);for(int i=0;i<a.Length&&i<On.Length;i++)On[i]=a[i]=="1";}}
  catch(Exception e){entry.Logger.Error(e.Message);}
 }
 static MethodInfo Check(int id,string name,string hash){
  var m=typeof(Faction).Module.ResolveMethod(0x06000000+id) as MethodInfo;
  if(m==null||m.Name!=name||m.GetMethodBody()==null)throw new InvalidOperationException("Method identity mismatch: 0x"+id.ToString("X")+" "+name);
  string actual;
  using(var sha=SHA256.Create())actual=BitConverter.ToString(sha.ComputeHash(m.GetMethodBody().GetILAsByteArray())).Replace("-","").ToLowerInvariant();
  if(actual!=hash)throw new InvalidOperationException("IL mismatch: "+m.DeclaringType.FullName+"."+name+" expected="+hash+" actual="+actual);
  return m;
 }
 static readonly Dictionary<MethodBase,Dictionary<MethodInfo,int>> Expected=new Dictionary<MethodBase,Dictionary<MethodInfo,int>>();
 static void PatchCalls(Harmony h,List<MethodBase> touched,MethodInfo method,MethodInfo old,MethodInfo next,int count=1){
  Dictionary<MethodInfo,MethodInfo> map;
  if(!Replacements.TryGetValue(method,out map)){map=new Dictionary<MethodInfo,MethodInfo>();Replacements.Add(method,map);Expected.Add(method,new Dictionary<MethodInfo,int>());}
  map.Add(old,next);Expected[method].Add(old,count);
  if(!touched.Contains(method))touched.Add(method);
 }
 public static IEnumerable<CodeInstruction> Replace(IEnumerable<CodeInstruction> input,MethodBase __originalMethod){
  var list=new List<CodeInstruction>(input);var map=Replacements[__originalMethod];var expected=Expected[__originalMethod];var seen=new Dictionary<MethodInfo,int>();
  foreach(var x in list){MethodInfo key=x.operand as MethodInfo;MethodInfo dst;if((x.opcode==OpCodes.Call||x.opcode==OpCodes.Callvirt)&&key!=null&&map.TryGetValue(key,out dst)){int n;seen.TryGetValue(key,out n);seen[key]=n+1;x.opcode=OpCodes.Call;x.operand=dst;}}
  foreach(var kv in expected){int n;seen.TryGetValue(kv.Key,out n);if(n!=kv.Value)throw new InvalidOperationException("AI callsite mismatch: "+__originalMethod.Name+" -> "+kv.Key.Name+" expected="+kv.Value+" seen="+n);}
  return list;
 }
 static void ScopePatch(Harmony h,List<MethodBase> touched,MethodInfo m,int kind){
  ScopeKinds.Add(m,kind);if(!touched.Contains(m))touched.Add(m);
 }
 static bool Install(string id,Action<Harmony,List<MethodBase>> action,out string status){
  var h=new Harmony("local.ti.unified.ai."+id);var touched=new List<MethodBase>();
  try{
   action(h,touched);
   foreach(var method in touched){
    bool scope=ScopeKinds.ContainsKey(method);
    h.Patch(method,prefix:scope?H("Begin",Priority.First):null,transpiler:Replacements.ContainsKey(method)?H("Replace",Priority.Normal):null,finalizer:scope?H("End",Priority.Last):null);
   }
   status="READY";return true;
  }
  catch(Exception e){foreach(var m in touched){try{h.Unpatch(m,HarmonyPatchType.All,h.Id);}catch{}Replacements.Remove(m);Expected.Remove(m);ScopeKinds.Remove(m);}status="INACTIVE: "+e.GetBaseException().Message;entry.Logger.Error(id+": "+e);return false;}
 }
 public static bool Load(UnityModManager.ModEntry m){
  entry=m;Update();Config(false);
  string scopeStatus;
  bool goals=Install("goal_scope",(h,t)=>{
   var resolve=Check(0x5A79,"ResolveGoals","96e3f9ba30c62c9a680ac4fdc3176799b3657ee46990d5498c011b3451e8558a");
   PatchCalls(h,t,resolve,M(typeof(Goal),"OnGoalDiscarded"),Wrapper("Discard"));
   PatchCalls(h,t,resolve,M(typeof(Goal),"OnGoalComplete"),Wrapper("Complete"));
   ScopePatch(h,t,resolve,1);
  },out scopeStatus);
  Ready[0]=Install("yards",(h,t)=>{
   var method=Check(0x49A6,"GetOrderedShipyards","efe691798f63d80be0660d5900a7bb5f2d7730c69f748f6e9f294ead4892184c");
   Check(0x81D7,"<GetOrderedShipyards>b__3","d166ff8dfb37e320b189059884d9f148d9fb7123ee12460b9d88789232c38bc7");
   var select=Check(0x1529,"SelectRandomWeightedItem","8d3fb5ffddfb1b94794814ae7f6189f2f935981a95fd30e24d19105b223268ec").MakeGenericMethod(typeof(Yard));
   PatchCalls(h,t,method,select,Wrapper("Weighted"));
   ScopePatch(h,t,method,0);
  },out Status[0]);
  if(goals){
   Ready[1]=Install("goal_values",(h,t)=>{
    var value=M(typeof(Asset),"SpaceCombatValue");
    Check(0x43DF,"SpaceCombatValue","eabf289fe19ada5dd1d48d4a1a7068667026248df2367045c336e05c519a56e1");
    Check(0x3048,"ShouldDiscardGoal","7d646b5725e7065a9da2be0d5a36737218e73a3a3d6f56a282576da49bd2305d");
    Check(0x3051,"ComputeDesiredFleetCombatValueForAttack","edc7dfd13831a911c3c5c9428efcc8e9820828704f3e5db2d401273423e9f25f");
    PatchCalls(h,t,Check(0x3060,"<ShouldDiscardGoal>b__33_5","5ae4b51f8615ec338bf6ecb223d4cdbf24389c3e3bb6ba82f7f2dfbec964e3dd"),value,Wrapper("GoalValue"));
    PatchCalls(h,t,Check(0x71E5,"<ComputeDesiredFleetCombatValueForAttack>b__44_3","e401d386178cb5d8a563ee2fd33add4ef2546650333ddc9491ae827aa28fb078"),value,Wrapper("GoalValue"));
   },out Status[1]);
   Ready[2]=Install("colonies",(h,t)=>{
    var value=M(typeof(Asset),"SpaceCombatValue");
    Check(0x43DF,"SpaceCombatValue","eabf289fe19ada5dd1d48d4a1a7068667026248df2367045c336e05c519a56e1");
    PatchCalls(h,t,Check(0x8090,"<IsSafeForColonization>b__184_8","e401d386178cb5d8a563ee2fd33add4ef2546650333ddc9491ae827aa28fb078"),value,Wrapper("ColonyValue"));
    PatchCalls(h,t,Check(0x8092,"<IsSafeForColonization>b__184_16","e401d386178cb5d8a563ee2fd33add4ef2546650333ddc9491ae827aa28fb078"),value,Wrapper("ColonyValue"));
    var colony=Check(0x49C1,"IsSafeForColonization","20c70095d9252e733a0137d1842bf49799a879540aa0bdc2ead62b4372e4fa27");
    var sum=typeof(Enumerable).GetMethods().Single(x=>x.Name=="Sum"&&x.IsGenericMethodDefinition&&x.ReturnType==typeof(float)&&x.GetParameters().Length==2);
    PatchCalls(h,t,colony,sum.MakeGenericMethod(typeof(Fleet)),Wrapper("AlienSum"));
    PatchCalls(h,t,colony,sum.MakeGenericMethod(typeof(Faction)),Wrapper("HumanSum"));
    PatchCalls(h,t,Check(0x2F4D,"ShouldDiscardGoal","84a5b9f84437ded7497313f0fdb1a2a79cb30a634985115c9d3328863260efe8"),colony,Wrapper("Colony"));
   },out Status[2]);
   Ready[3]=Install("surveys",(h,t)=>{
    Check(0x74E1,"<FleetSurveyingPlanet>b__0","f5a9b5a58c9867b8f438e96621c818777bff5314ac08dd6dcb8bf8b7d66dc925");
    Check(0x74E2,"<FleetSurveyingPlanet>b__1","028ecd4bd8b827d29bde4440f1b611a35c111e02da641425e0c3962aac765b8d");
    Check(0x442C,"CurrentOperations","bf39467343dbf8736097e81e02f4c872a9b5e45f015bc7ddaa249e9b0b0499fc");
    PatchCalls(h,t,Check(0x33C3,"ProspectingSpaceBody","11c15cffa534b38acf3014fcd4d8b4cf4ca6df345e5cc56b8c6431a45d873908"),Check(0x33C5,"FleetSurveyingPlanet","a003bc1ddd61b75a29ada2f564a1e534b685bb970f00fc5ddb96d33ad5ccadbc"),Wrapper("Survey"));
   },out Status[3]);
  }else for(int i=1;i<=3;i++)Status[i]=scopeStatus;
  Ready[4]=Install("nation",(h,t)=>{
   var cp=Check(0x4943,"EvaluateControlPoint","8438eb6a0e975d0c8da65b184da89dade42b33c691f97776cdd6f41679840306");
   var nat=Check(0x4944,"EvaluateNation","db4ac0ffbdc7b2a4e0eee5e071b6052ec7d5ef8665b1ce8086e43fdbe79a87aa");
   var research=Check(0x3868,"GetMonthlyResearchFromControlPoint","da9ffee123f95bfa54e4d0d258f861a1565f82c12da5d0f4cd5a456d71308b29");
   var defense=Check(0x3824,"get_spaceDefenseCoverage","10be2e0cb07e4b6c7f013180d8717c451278090dfc8f08f6dab9c4f6501dfaa4");
   PatchCalls(h,t,cp,research,Wrapper("Research"));
   PatchCalls(h,t,cp,defense,Wrapper("Defense"));
   PatchCalls(h,t,nat,defense,Wrapper("Defense"));
   ScopePatch(h,t,Check(0x5A3F,"SetRawNationPayoffsByFaction","765b3b2f3e295de245ff1fdd349f56a2e6602cf9235f679b669e3b5e73d72029"),2);
  },out Status[4]);
  Ready[5]=Install("diplomacy",(h,t)=>{
   var method=Check(0x5A92,"ManageAlliancesAndRivalries","e43f2a39c2c88e971f58d8b0969f0015a57ce5a5222bac7b90800c2ffb1e7f43");
   PatchCalls(h,t,method,Check(0x49D6,"ScoreRelationsChange","8f951bf2f6abdc5df7203a3e610d5519ea3a6444d384093119a1485b3dc69a61"),Wrapper("RelationScore"),4);
   PatchCalls(h,t,method,Check(0x3954,"HandleFactionLevelRelationshipChanges","cb5049f521e8a3218726e5659f5f25fdb71d5db7058c568860195a6b0376d305"),Wrapper("CommitRelation"));
   ScopePatch(h,t,method,3);
  },out Status[5]);
  try{File.WriteAllText(Path.Combine(entry.Path,"lowframe_patch_status.txt"),Stats());}catch(Exception e){entry.Logger.Error("Low-frame status export: "+e.Message);}
  return true;
 }
 public static void Begin(MethodBase __originalMethod,Faction __0,out State __state){
  __state=default(State);
  if(!Enabled||Thread.CurrentThread.ManagedThreadId!=mainThread)return;
  int kind;if(!ScopeKinds.TryGetValue(__originalMethod,out kind))return;
  __state.Previous=current;__state.Entered=true;current=null;
  if(__0==null||__0.isActivePlayer||game::PavonisInteractive.TerraInvicta.TIGlobalValuesState.isSpaceCombatEnabled)return;
  if(kind==0&&!On[0]||kind==1&&!On[1]&&!On[2]&&!On[3]||kind==2&&!On[4]||kind==3&&!On[5])return;
  current=new Scope{Kind=kind};
 }
 public static Exception End(Exception __exception,State __state){if(__state.Entered)current=__state.Previous as Scope;return __exception;}
 internal static void StopDiplomacy(){Stop(3);}
 static void Stop(int k){if(current!=null&&current.Kind==k)current.ReadOnly=false;}
 public static void Discard(Goal g){Stop(1);g.OnGoalDiscarded();}
 public static void Complete(Goal g){Stop(1);g.OnGoalComplete();}
 public static void CommitRelation(Nation n,Nation target,Relation change){Stop(3);n.HandleFactionLevelRelationshipChanges(target,change);}
 public static Yard Weighted(IEnumerable<Yard> list,Func<Yard,float> selector,float total,float min){
  if(!Use(0,0))return game::EnumerableExtensions.SelectRandomWeightedItem(list,selector,total,min);
  var s=current;if(!object.Equals(s.Selector,selector)){s.Selector=selector;s.Weights.Clear();}
  return game::EnumerableExtensions.SelectRandomWeightedItem(list,delegate(Yard y){
   float v;if(y!=null&&s.Weights.TryGetValue(y,out v)){Hits[0]++;return v;}
   v=selector(y);Misses[0]++;if(y!=null&&!float.IsNaN(v)&&!float.IsInfinity(v))s.Weights[y]=v;return v;
  },total,min);
 }
 static float Value(Asset a,int i){
  var f=a as Fleet;
  if(!Use(i,1)||f==null||f.inCombat)return a.SpaceCombatValue();
  var cache=i==1?current.Values:current.ColonyValues; float v;if(cache.TryGetValue(a,out v)){Hits[i]++;return v;}
  v=a.SpaceCombatValue();Misses[i]++;if(!float.IsNaN(v)&&!float.IsInfinity(v))cache[a]=v;return v;
 }
 public static float GoalValue(Asset a){return Value(a,1);}
 public static float ColonyValue(Asset a){return Value(a,2);}
 public static float AlienSum(IEnumerable<Fleet> list,Func<Fleet,float> selector){
  if(!Use(2,1))return list.Sum(selector);
  if(current.HasAlienSum){Hits[2]++;return current.AlienTotal;}
  float v=list.Sum(selector);Misses[2]++;if(!float.IsNaN(v)&&!float.IsInfinity(v)){current.AlienTotal=v;current.HasAlienSum=true;}return v;
 }
 public static float HumanSum(IEnumerable<Faction> list,Func<Faction,float> selector){
  if(!Use(2,1))return list.Sum(selector);
  if(current.HasHumanSum){Hits[2]++;return current.HumanTotal;}
  float v=list.Sum(selector);Misses[2]++;if(!float.IsNaN(v)&&!float.IsInfinity(v)){current.HumanTotal=v;current.HasHumanSum=true;}return v;
 }
 public static bool Colony(GS x,Faction f,HabType type){
  if(!Use(2,1)||x==null||f==null)return Eval.IsSafeForColonization(x,f,type);
  var k=Tuple.Create(x,f,type);bool v;if(current.Colonies.TryGetValue(k,out v)){Hits[2]++;return v;}
  v=Eval.IsSafeForColonization(x,f,type);Misses[2]++;current.Colonies[k]=v;return v;
 }
 public static bool Survey(Faction f,Body b){
  if(!Use(3,1)||f==null||b==null)return f.FleetSurveyingPlanet(b);
  HashSet<GS> index;if(!current.Surveys.TryGetValue(f,out index)){
   try{
    index=new HashSet<GS>();string name=typeof(game::SurveyPlanetFromFleetOperation).ToString();
    foreach(var fleet in f.fleets)foreach(var op in fleet.CurrentOperations())if(op.operationDataName==name&&op.target!=null)index.Add(op.target);
    current.Surveys[f]=index;Misses[3]++;
   }catch{Errors[3]++;return f.FleetSurveyingPlanet(b);}
  }else Hits[3]++;
  return index.Contains(b);
 }
 public static float Research(Nation n,Faction f){
  if(!Use(4,2)||n==null||f==null)return n.GetMonthlyResearchFromControlPoint(f);
  var k=Tuple.Create(n,f);float v;if(current.Research.TryGetValue(k,out v)){Hits[4]++;return v;}
  v=n.GetMonthlyResearchFromControlPoint(f);Misses[4]++;current.Research[k]=v;return v;
 }
 public static float Defense(Nation n){
  if(!Use(4,2)||n==null)return n.spaceDefenseCoverage;
  float v;if(current.Defense.TryGetValue(n,out v)){Hits[4]++;return v;}
  v=n.spaceDefenseCoverage;Misses[4]++;current.Defense[n]=v;return v;
 }
 public static float RelationScore(Nation n,Nation target,Relation change,bool same){
  if(!Use(5,3)||n==null||target==null)return Eval.ScoreRelationsChange(n,target,change,same);
  var k=Tuple.Create(n,target,change,same);float v;if(current.Relations.TryGetValue(k,out v)){Hits[5]++;return v;}
  v=Eval.ScoreRelationsChange(n,target,change,same);Misses[5]++;current.Relations[k]=v;return v;
 }
 static string Stats(){string s="AI Low-frame optimization 2.1.0 | per-method IL guard\n";for(int i=0;i<Names.Length;i++)s+=Names[i]+" "+Status[i]+" | hits="+Hits[i]+" misses="+Misses[i]+" errors="+Errors[i]+"\n";return s;}
 public static void Draw(){
  GUILayout.Label("AI Low-frame | scoped read-only caches; no delayed simulation");
  for(int i=0;i<On.Length;i++){bool b=GUILayout.Toggle(On[i],Names[i]+" ["+Status[i]+"]");if(b!=On[i]){On[i]=b;Config(true);}GUILayout.Label("Hits="+Hits[i]+" Misses="+Misses[i]+" Fallback errors="+Errors[i]);}
  if(GUILayout.Button("Export AI statistics"))try{File.AppendAllText(Path.Combine(entry.Path,"lowframe_performance.txt"),DateTime.Now.ToString("s")+"\n"+Stats());}catch(Exception e){entry.Logger.Error(e.Message);}
  if(GUILayout.Button("Reset AI counters"))for(int i=0;i<On.Length;i++)Hits[i]=Misses[i]=Errors[i]=0;
 }
}
}


