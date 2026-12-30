extern alias game;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Security.Cryptography;
using System.Threading;
using HarmonyLib;
using UnityEngine;
using UnityModManagerNet;
using Nation=game::PavonisInteractive.TerraInvicta.TINationState;
using Faction=game::PavonisInteractive.TerraInvicta.TIFactionState;
using Goal=game::PavonisInteractive.TerraInvicta.TIFactionGoalState;
using GS=game::PavonisInteractive.TerraInvicta.TIGameState;
using Region=game::PavonisInteractive.TerraInvicta.TIRegionState;
using Army=game::PavonisInteractive.TerraInvicta.TIArmyState;
using GoalType=game::PavonisInteractive.TerraInvicta.GoalType;
using Policy=game::PolicyType;
using Relation=game::RelationChange;
namespace TIUnifiedOptimizer {
public static class Diplomacy {
 public static bool Enabled=true;
 static UnityModManager.ModEntry entry;
 static int mainThread;
 static bool scopeReady;
 static readonly string[] Names={"Candidate policy index + legality reuse","Discard unused alliance search","Goal actor/target index","Alliance strength reuse","Direct adjacency check","Claim existence short-circuit","Path permission memoization","Path container reuse","Detailed diplomacy timing","Share army enterable regions","Candidate country-pair index"};
 static readonly bool[] On={true,true,true,true,true,true,true,true,true,true,true};
 static readonly bool[] Ready=new bool[11];
 static readonly string[] Status=new string[11];
 static readonly long[] Hits=new long[11], Misses=new long[11], Errors=new long[11];
 static readonly string[] Timings={"Planner","ScoreRelationsChange","ScoreFormAlliance","FindGoals","AccessibleWarEnemy","CanGetTo"};
 static readonly long[] Calls=new long[6],Ticks=new long[6],Max=new long[6],Slow=new long[6];
 static long scopes,commits,paths,recursivePaths;
 static FieldInfo pairNation,pairOuter,pairDictionary,pairKeyNation,pairKeyTarget;
 static int pairAlliesToken;

 static readonly Dictionary<MethodBase,int> Timed=new Dictionary<MethodBase,int>();
 [ThreadStatic] static Scope current;
 [ThreadStatic] static PathLease lease;
 sealed class Scope {
  public bool ReadOnly=true; public int AccessDepth;public int PermissionEpoch;
  public Dictionary<Tuple<List<Goal>,Policy>,List<Goal>> PolicyTargets=new Dictionary<Tuple<List<Goal>,Policy>,List<Goal>>();
  public Dictionary<Nation,IEnumerable<Region>> Enterable=new Dictionary<Nation,IEnumerable<Region>>();
  public IDictionary PairSource;public int PairCount=-1;public HashSet<Tuple<Nation,Nation>> PairIndex;

  public Dictionary<List<Policy>,HashSet<Policy>> Policies=new Dictionary<List<Policy>,HashSet<Policy>>();
  public Dictionary<Tuple<Nation,Nation,Relation>,bool> Legal=new Dictionary<Tuple<Nation,Nation,Relation>,bool>();
  public Dictionary<Tuple<Faction,GoalType>,GoalIndex> Goals=new Dictionary<Tuple<Faction,GoalType>,GoalIndex>();
  public Dictionary<Tuple<MethodBase,Nation>,int> Ints=new Dictionary<Tuple<MethodBase,Nation>,int>();
  public Dictionary<Nation,float> Strength=new Dictionary<Nation,float>();
  public Dictionary<Nation,HashSet<Region>> Claims=new Dictionary<Nation,HashSet<Region>>();
  public Dictionary<Tuple<Army,Nation,bool>,Dictionary<Region,bool>> Permissions=new Dictionary<Tuple<Army,Nation,bool>,Dictionary<Region,bool>>();
  public Nation Enemy; public bool SkipEnemies;
  public Stack<Queue<Region>> Queues=new Stack<Queue<Region>>();
  public Stack<HashSet<Region>> Sets=new Stack<HashSet<Region>>();
 }
 sealed class GoalIndex {
  public List<Goal> Source; public int Count;
  public Dictionary<Tuple<GS,GS>,List<Goal>> Map=new Dictionary<Tuple<GS,GS>,List<Goal>>();
 }
 public sealed class ScopeState {internal object Previous; internal bool Entered;internal long Start;}
 public sealed class AccessState {internal object Owner;internal Nation OldEnemy;internal bool OldSkip;internal long Start;}
 public sealed class PathLease {internal object Owner;internal PathLease Previous;internal long Start;internal bool Pool;
  internal List<Queue<Region>> Queues;internal List<HashSet<Region>> Sets;}
 public sealed class CacheState {internal object Owner;internal bool Store;internal Nation Nation;}
 static bool Active {get{return Enabled&&scopeReady&&current!=null&&current.ReadOnly&&Thread.CurrentThread.ManagedThreadId==mainThread;}}
 static bool Use(int i){return Active&&On[i]&&Ready[i];}
 static void Fault(int i,Exception e){Errors[i]++;On[i]=false;if(Errors[i]==1)try{entry.Logger.Error("Diplomacy "+Names[i]+" disabled: "+e.Message);}catch{}}
 static long Start(){return On[8]&&Ready[8]?Stopwatch.GetTimestamp():0;}
 static void Record(int i,long start){if(start==0)return;long dt=Stopwatch.GetTimestamp()-start;Calls[i]++;Ticks[i]+=dt;if(dt>Max[i])Max[i]=dt;if(dt>Stopwatch.Frequency/10)Slow[i]++;}
 static MethodInfo Check(int id,string name,string hash){
  var m=typeof(Faction).Module.ResolveMethod(0x06000000+id) as MethodInfo;
  if(m==null||m.Name!=name||m.GetMethodBody()==null)throw new InvalidOperationException("Method identity mismatch: "+name);
  string actual;using(var sha=SHA256.Create())actual=BitConverter.ToString(sha.ComputeHash(m.GetMethodBody().GetILAsByteArray())).Replace("-","").ToLowerInvariant();
  if(actual!=hash)throw new InvalidOperationException("IL mismatch: "+m.DeclaringType.FullName+"."+name);
  return m;
 }
 static MethodInfo W(string name){return typeof(Diplomacy).GetMethod(name,BindingFlags.Public|BindingFlags.Static);}
 static HarmonyMethod H(string name,int priority){if(name==null)return null;var m=new HarmonyMethod(W(name));m.priority=priority;return m;}
 static void Patch(Harmony h,List<MethodBase> touched,MethodInfo m,string pre=null,string post=null,string trans=null,string fin=null){
  if(!touched.Contains(m))touched.Add(m);
  h.Patch(m,prefix:H(pre,pre=="TimeBegin"?Priority.First+100:Priority.First),postfix:H(post,Priority.Last),transpiler:H(trans,Priority.Last),finalizer:H(fin,Priority.Last));
 }
 static bool Install(string name,Action<Harmony,List<MethodBase>> apply,out string status){
  var h=new Harmony("local.ti.unified.diplomacy."+name);var touched=new List<MethodBase>();
  try{apply(h,touched);status="READY";return true;}
  catch(Exception e){foreach(var m in touched)try{h.Unpatch(m,HarmonyPatchType.All,h.Id);}catch{}status="INACTIVE: "+e.GetBaseException().Message;entry.Logger.Error(name+": "+e);return false;}
 }
 static MethodInfo Planner(){return Check(0x5A92,"ManageAlliancesAndRivalries","e43f2a39c2c88e971f58d8b0969f0015a57ce5a5222bac7b90800c2ffb1e7f43");}
 static MethodInfo Form(){return Check(0x49DA,"ScoreFormAlliance","b89cc35ef00d2b20929e10c172a1839abad25e105306559317f1616a58bf9d58");}
 static MethodInfo GoalMethod(){return Check(0x3499,"FindGoals","bd8458af53851808388d5ec7230a165cfa208ca7bbb4d8fde4312ad1762556b9");}
 static MethodInfo Access(){return Check(0x3994,"AccessibleWarEnemy","f1ee43d8eeba413010754c91090900b5e7dd07e2cd8d7b311546a93b1c639b94");}
 static MethodInfo PathMethod(){return Check(0x3631,"CanGetTo","6b38826603799369b349bd8dfc0cdc5e2640c6110d3efbf0cee6c5c8198b1f90");}
 public static void Update(){mainThread=Thread.CurrentThread.ManagedThreadId;}
 public static bool Load(UnityModManager.ModEntry m){
  entry=m;mainThread=Thread.CurrentThread.ManagedThreadId;Config(false);
  for(int i=0;i<Status.Length;i++)Status[i]="not installed";
  string ss;
  scopeReady=Install("scope",(h,t)=>{
   Patch(h,t,Planner(),"Begin",fin:"End");
   Patch(h,t,Check(0x3954,"HandleFactionLevelRelationshipChanges","cb5049f521e8a3218726e5659f5f25fdb71d5db7058c568860195a6b0376d305"),"Stop");
  },out ss);
  if(!scopeReady){for(int i=0;i<Status.Length;i++)Status[i]=ss;return true;}
  Ready[0]=Install("candidates",(h,t)=>{
   Check(0x3953,"CanDoFactionLevelRelationshipChange","4d4f56e1c7d4b6e67fd68f93067bf3720af9332ee50bf6000cdfa8de7fd44747");
   Patch(h,t,Planner(),trans:"CandidateIL");
  },out Status[0]);
  Ready[1]=Install("unused_search",(h,t)=>{Patch(h,t,Form(),trans:"UnusedIL");},out Status[1]);
  Ready[2]=Install("goals",(h,t)=>{Patch(h,t,GoalMethod(),"GoalsPrefix");
   Patch(h,t,Check(0x3497,"AddGoal","7e9b483226bfdcbc4a52b263ca969e275ed41f0cdfb9379548a74f5b77739156"),"Stop");
   Patch(h,t,Check(0x3498,"RemoveGoal","9f403333be81c17b2d1345083bb18052a804dafc6f4ceff448e3f5df514ff7d8"),"Stop");},out Status[2]);
  Ready[3]=Install("alliance",(h,t)=>{
   Patch(h,t,Check(0x399B,"NumArmiesDefendingMe","c39121c82224459bb381382338d2008181e3202d9b2a24906b027e8ad175b9eb"),"IntPrefix","IntPostfix");
   Patch(h,t,Check(0x399D,"NumNuclearWeaponsDefendingMe","0e3207965ea011927ec1a65b7dbe575d3a4ec5f667ec10f583087d96d684431b"),"IntPrefix","IntPostfix");
   Patch(h,t,Check(0x39A1,"DefensiveAllianceMilitaryStrength","9a39a9f5fc2d8f7a6786a640b6edf71a05b8749c36e516c1b4b792130b0df41e"),"StrengthPrefix","StrengthPostfix");
  },out Status[3]);
  Ready[4]=Install("adjacency",(h,t)=>{
   Check(0x38ED,"IsAdjacentToNation","0fccc69c1cae673bf582036860625011c6825fc2701009a4b22e79af45630280");
   Check(0x38EF,"AdjacentNations","4af8eeb8177934cf357420f8aabf001425175db86a1cecaefcb5f0d1f29c5382");
   Patch(h,t,Check(0x39E3,"<NumArmiesDefendingMe>b__1122_0","a4f3760853d722d2caf84433f155996f081722a3ee2d0572b82449cc28053a8b"),trans:"AdjacencyIL");
   Patch(h,t,Check(0x7833,"<NumArmiesDefendingMe>b__1","ae2fe3534f875a839062e7ccbfa223b53b4996bb12045ef6dd7d92837453097f"),trans:"AdjacencyIL");
  },out Status[4]);
  Ready[5]=Install("claims",(h,t)=>{
   Check(0x3903,"MyClaimsOnOtherNation","c206a3fa88b72d8fbe5b570e17f61084a0342f66870c6f91dac2ef5221b41234");
   Patch(h,t,Check(0x3904,"HasClaimOnOtherNation","0861a4a3e996d400bea9dceb4d6b87617b45880c631cb5e96f844f02a014d80c"),"ClaimPrefix");
  },out Status[5]);
  bool accessReady=Install("path_scope",(h,t)=>{
   Patch(h,t,Access(),"AccessBegin",fin:"AccessEnd");
   Patch(h,t,PathMethod(),"PathBegin",fin:"PathEnd");
   Patch(h,t,Check(0x3995,"SetArmyAccessibilityDirty","562d7288b94aadc9c35c0317c2c9d4d6e1afc0561b5a03f8dc2d3d3d81af9c3c"),"Dirty");
  },out ss);
  Ready[6]=accessReady;Status[6]=ss;
  Ready[7]=accessReady&&Install("path_pool",(h,t)=>{Patch(h,t,PathMethod(),trans:"PoolIL");},out ss);Status[7]=ss;
  Ready[8]=Install("timing",(h,t)=>{
   var a=Check(0x49D6,"ScoreRelationsChange","8f951bf2f6abdc5df7203a3e610d5519ea3a6444d384093119a1485b3dc69a61");Timed[a]=1;Patch(h,t,a,"TimeBegin",fin:"TimeEnd");
   a=Form();Timed[a]=2;Patch(h,t,a,"TimeBegin",fin:"TimeEnd");
   a=GoalMethod();Timed[a]=3;Patch(h,t,a,"TimeBegin",fin:"TimeEnd");
  },out Status[8]);
  Ready[9]=accessReady&&Install("enterable",(h,t)=>{
   Patch(h,t,Check(0x3622,"get_EnterableRegions","88c604372f15e1f1dcbdc387f46f1b9fa9e6408fc5c29089c7f921131f8004d5"),"EnterablePrefix","EnterablePostfix");
  },out ss);Status[9]=ss;
  Ready[10]=Install("pairs",(h,t)=>{
   var a=Check(0x8DAF,"<ManageAlliancesAndRivalries>b__6","575d7f7f33c149a40641108cd2970b600280e62bafdd39da32350c111de8e7bd");
   var b=Check(0x8DB0,"<ManageAlliancesAndRivalries>b__7","33c4cd7cf94cb02af4067a937fa7edf20ec961931c710ee3bc38bcee8b00d7d6");
   Check(0x8DB2,"<ManageAlliancesAndRivalries>b__9","970a13f0dfeac37f7e8fcec7a6cfe9b7ec0794e271c0b53d158a324ba7eef084");
   Check(0x8DB4,"<ManageAlliancesAndRivalries>b__10","b217d0ff4dcbaad0cb7ed2ab72b2428711c5a736f87b7b2c2ad2cc25b20285ce");
   Check(0x8DAD,"<ManageAlliancesAndRivalries>g__TryAddRelationshipChange|0","c6f8816e4cf5fd3d76a347d9e41153d25096325e74200d881d6b35a9458f32d5");
   pairAlliesToken=a.MetadataToken;
   var flags=BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic;
   pairNation=a.DeclaringType.GetField("nation",flags);pairOuter=a.DeclaringType.GetField("CS$<>8__locals1",flags);
   pairDictionary=pairOuter.FieldType.GetField("relationChanges",flags);
   var key=pairDictionary.FieldType.GetGenericArguments()[0];pairKeyNation=key.GetField("nation",flags);pairKeyTarget=key.GetField("targetNation",flags);
   if(pairNation==null||pairKeyNation==null||pairKeyTarget==null||pairDictionary==null||a.DeclaringType!=b.DeclaringType||!typeof(IDictionary).IsAssignableFrom(pairDictionary.FieldType))throw new InvalidOperationException("Pair closure identity mismatch");
   Patch(h,t,a,"PairPrefix");Patch(h,t,b,"PairPrefix");
  },out Status[10]);
  Export("diplomacy_patch_status.txt",false);
  return true;
 }
 public static void Begin(Faction __0,out ScopeState __state){
  __state=new ScopeState();
  if(Thread.CurrentThread.ManagedThreadId!=mainThread)return;
  __state.Entered=true;__state.Previous=current;current=null;
  if(!Enabled||!scopeReady||__0==null||__0.isActivePlayer||game::PavonisInteractive.TerraInvicta.TIGlobalValuesState.isSpaceCombatEnabled)return;
  current=new Scope();scopes++;__state.Start=Start();
 }
 public static Exception End(Exception __exception,ScopeState __state){
  if(__state!=null&&__state.Entered){Record(0,__state.Start);current=__state.Previous as Scope;}
  return __exception;
 }
 public static void Stop(){if(current!=null&&current.ReadOnly){current.ReadOnly=false;commits++;LowFrame.StopDiplomacy();}}
 public static void Dirty(){if(current!=null){current.Permissions.Clear();current.Enterable.Clear();current.PermissionEpoch++;}}
 public static void TimeBegin(out long __state){__state=Active?Start():0;}
 public static Exception TimeEnd(MethodBase __originalMethod,long __state,Exception __exception){int i;if(Timed.TryGetValue(__originalMethod,out i))Record(i,__state);return __exception;}
 static bool Call(CodeInstruction x,MethodInfo target){return (x.opcode==OpCodes.Call||x.opcode==OpCodes.Callvirt)&&object.Equals(x.operand,target);}
 static void Replace(CodeInstruction x,MethodInfo next){x.opcode=OpCodes.Call;x.operand=next;}
 static int LocalIndex(CodeInstruction x){
  if(x.opcode==OpCodes.Ldloc_0||x.opcode==OpCodes.Stloc_0)return 0;if(x.opcode==OpCodes.Ldloc_1||x.opcode==OpCodes.Stloc_1)return 1;if(x.opcode==OpCodes.Ldloc_2||x.opcode==OpCodes.Stloc_2)return 2;if(x.opcode==OpCodes.Ldloc_3||x.opcode==OpCodes.Stloc_3)return 3;
  if(x.opcode!=OpCodes.Ldloc_S&&x.opcode!=OpCodes.Ldloc&&x.opcode!=OpCodes.Stloc_S&&x.opcode!=OpCodes.Stloc)return -1;
  var local=x.operand as LocalBuilder;if(local!=null)return local.LocalIndex;
  var info=x.operand as LocalVariableInfo;if(info!=null)return info.LocalIndex;
  try{return Convert.ToInt32(x.operand);}catch{return -1;}
 }
 public static IEnumerable<CodeInstruction> CandidateIL(IEnumerable<CodeInstruction> input,ILGenerator generator){
  var a=input.ToList();var contains=typeof(List<Policy>).GetMethod("Contains");var legal=typeof(Nation).GetMethod("CanDoFactionLevelRelationshipChange");
  var goalItem=typeof(List<Goal>).GetMethod("get_Item");var goalCount=typeof(List<Goal>).GetMethod("get_Count");
  int c=0,l=0,store=-1,item=-1,count=-1;
  for(int i=0;i<a.Count;i++){var x=a[i];
   if(Call(x,contains)){Replace(x,W("PolicyContains"));c++;}
   else if(Call(x,legal)){Replace(x,W(l++==0?"Legal":"FinalLegal"));}
   if((x.opcode==OpCodes.Stloc||x.opcode==OpCodes.Stloc_S)&&LocalIndex(x)==16){if(store>=0)throw new InvalidOperationException("multiple policy stores");store=i;}
   if(i>=2&&Call(x,goalItem)&&LocalIndex(a[i-2])==4&&LocalIndex(a[i-1])==17)item=i-2;
   if(i>=1&&Call(x,goalCount)&&LocalIndex(a[i-1])==4)count=i-1;
  }
  if(c!=1||l!=2||store<0||item<0||count<0||store>=item||item>=count)throw new InvalidOperationException("Candidate callsite shape "+c+"/"+l+"/"+store+"/"+item+"/"+count);
  var local=generator.DeclareLocal(typeof(List<Goal>));
  var listOperand=a[item].operand;var listLoad=a[item].opcode;
  var policyOperand=a[store].operand;
  a[item].opcode=OpCodes.Ldloc;a[item].operand=local;a[count].opcode=OpCodes.Ldloc;a[count].operand=local;
  a.InsertRange(store+1,new[]{new CodeInstruction(listLoad,listOperand),new CodeInstruction(OpCodes.Ldloc_S,policyOperand),new CodeInstruction(OpCodes.Call,W("PolicyTargets")),new CodeInstruction(OpCodes.Stloc,local)});
  return a;
 }
 public static List<Goal> PolicyTargets(List<Goal> source,Policy policy){
  if(!Use(0)||source==null)return source;
  try{var key=Tuple.Create(source,policy);List<Goal> result;if(current.PolicyTargets.TryGetValue(key,out result)){Hits[0]++;return result;}
   result=new List<Goal>();foreach(var goal in source){if(goal==null||goal.factionLevelPoliciesAtTarget==null)return source;if(goal.factionLevelPoliciesAtTarget.Contains(policy))result.Add(goal);}
   current.PolicyTargets.Add(key,result);Misses[0]++;return result;
  }catch(Exception e){Fault(0,e);return source;}
 }
 public static bool PolicyContains(List<Policy> list,Policy value){
  if(!Use(0)||list==null||list.Count<8)return list.Contains(value);
  try{HashSet<Policy> set;if(!current.Policies.TryGetValue(list,out set)){set=new HashSet<Policy>(list);current.Policies.Add(list,set);Misses[0]++;}else Hits[0]++;
   return set.Contains(value);
  }catch(Exception e){Fault(0,e);return list.Contains(value);}
 }
 public static bool Legal(Nation n,Nation target,Relation change){
  if(!Use(0)||n==null||target==null)return n.CanDoFactionLevelRelationshipChange(target,change);
  var key=Tuple.Create(n,target,change);bool v;
  if(current.Legal.TryGetValue(key,out v)){Hits[0]++;return v;}
  v=n.CanDoFactionLevelRelationshipChange(target,change);Misses[0]++;current.Legal[key]=v;return v;
 }
 public static bool FinalLegal(Nation n,Nation target,Relation change){Stop();return n.CanDoFactionLevelRelationshipChange(target,change);}
 public static IEnumerable<CodeInstruction> UnusedIL(IEnumerable<CodeInstruction> input){
  var a=input.ToList();int count=0;
  for(int i=0;i+1<a.Count;i++){var m=a[i].operand as MethodInfo;if(m!=null&&(a[i].opcode==OpCodes.Call||a[i].opcode==OpCodes.Callvirt)&&m.DeclaringType==typeof(Enumerable)&&m.Name=="Sum"&&m.IsGenericMethod&&m.GetGenericArguments()[0]==typeof(Nation)&&m.ReturnType==typeof(int)&&m.GetParameters().Length==2&&a[i+1].opcode==OpCodes.Pop){Replace(a[i],W("UnusedSum"));count++;}}
  if(count!=1)throw new InvalidOperationException("Expected exactly one unused alliance Sum; observed "+count);
  return a;
 }
 public static int UnusedSum(IEnumerable<Nation> source,Func<Nation,int> selector){if(Use(1)){Hits[1]++;return 0;}return source.Sum(selector);}
 public static bool GoalsPrefix(Faction __instance,GoalType __0,GS __1,GS __2,Faction.GoalFilter __3,bool __4,ref List<Goal> __result){
  if(!Use(2)||__instance==null||__instance.isActivePlayer)return true;
  if(__3!=Faction.GoalFilter.none&&__3!=Faction.GoalFilter.InProgressOnly&&__3!=Faction.GoalFilter.NotInProgressOnly)return true;
  try{
   List<Goal> source;if(!__instance.factionGoals.TryGetValue(__0,out source)||source==null)return true;
   var key=Tuple.Create(__instance,__0);GoalIndex idx;
   if(!current.Goals.TryGetValue(key,out idx)||!object.ReferenceEquals(idx.Source,source)||idx.Count!=source.Count){
    idx=new GoalIndex{Source=source,Count=source.Count};
    foreach(var g in source){if(g==null)return true;var k=Tuple.Create(g.actor(),g.target());List<Goal> bucket;if(!idx.Map.TryGetValue(k,out bucket)){bucket=new List<Goal>();idx.Map.Add(k,bucket);}bucket.Add(g);}
    current.Goals[key]=idx;Misses[2]++;
   }else Hits[2]++;
   List<Goal> match;var result=new List<Goal>();
   if(idx.Map.TryGetValue(Tuple.Create(__1,__2),out match))foreach(var g in match){
    if((__4&&g.skipGoal)||g.actor()!=__1||g.target()!=__2)continue;
    if(__3==Faction.GoalFilter.InProgressOnly&&!g.InProgress())continue;
    if(__3==Faction.GoalFilter.NotInProgressOnly&&g.InProgress())continue;
    result.Add(g);
   }
   __result=result;return false;
  }catch(Exception e){Fault(2,e);return true;}
 }
 public static bool IntPrefix(Nation __instance,MethodBase __originalMethod,ref int __result,out CacheState __state){
  __state=null;if(!Use(3)||__instance==null)return true;
  int v;if(current.Ints.TryGetValue(Tuple.Create(__originalMethod,__instance),out v)){Hits[3]++;__result=v;return false;}
  Misses[3]++;__state=new CacheState{Owner=current,Store=true};return true;
 }
 public static void IntPostfix(Nation __instance,MethodBase __originalMethod,int __result,CacheState __state){if(__state!=null&&__state.Store&&Active&&object.ReferenceEquals(current,__state.Owner))current.Ints[Tuple.Create(__originalMethod,__instance)]=__result;}
 public static bool StrengthPrefix(Nation __instance,ref float __result,out CacheState __state){
  __state=null;if(!Use(3)||__instance==null)return true;
  float v;if(current.Strength.TryGetValue(__instance,out v)){Hits[3]++;__result=v;return false;}
  Misses[3]++;__state=new CacheState{Owner=current,Store=true};return true;
 }
 public static void StrengthPostfix(Nation __instance,float __result,CacheState __state){if(__state!=null&&__state.Store&&Active&&object.ReferenceEquals(current,__state.Owner)&&!float.IsNaN(__result)&&!float.IsInfinity(__result))current.Strength[__instance]=__result;}
 public static IEnumerable<CodeInstruction> AdjacencyIL(IEnumerable<CodeInstruction> input){
  var a=input.ToList();var adj=typeof(Nation).GetMethod("AdjacentNations",new[]{typeof(bool)});var contains=typeof(List<Nation>).GetMethod("Contains");
  int first=-1,last=-1;
  for(int i=0;i<a.Count;i++){if(Call(a[i],adj)){if(first>=0)throw new InvalidOperationException("multiple adjacency calls");first=i;}if(Call(a[i],contains)&&first>=0){if(last>=0)throw new InvalidOperationException("multiple membership calls");last=i;}}
  if(first<0||last!=first+2||a[last-1].opcode!=OpCodes.Ldarg_1)throw new InvalidOperationException("adjacency IL shape");
  a[first].opcode=OpCodes.Nop;a[first].operand=null;Replace(a[last],W("Adjacent"));
  return a;
 }
 public static bool Adjacent(Nation n,bool invading,Nation target){if(Use(4)&&n!=null&&target!=null){Hits[4]++;return n.IsAdjacentToNation(target,invading);}return n.AdjacentNations(invading).Contains(target);}
 public static bool ClaimPrefix(Nation __instance,Nation __0,bool __1,ref bool __result){
  if(!Use(5)||__instance==null||__0==null)return true;
  try{HashSet<Region> set;if(!current.Claims.TryGetValue(__instance,out set)){set=new HashSet<Region>(__instance.claims);current.Claims.Add(__instance,set);Misses[5]++;}else Hits[5]++;
   foreach(var r in __0.regions)if(set.Contains(r)&&(__1||!__instance.ClaimWillBeHostile(r))){__result=true;return false;}
   __result=false;return false;
  }catch(Exception e){Fault(5,e);return true;}
 }
 public static void AccessBegin(Nation __0,bool __1,out AccessState __state){
  __state=null;if(!Active)return;
  __state=new AccessState{Owner=current,OldEnemy=current.Enemy,OldSkip=current.SkipEnemies,Start=Start()};
  current.AccessDepth++;current.Enemy=__0;current.SkipEnemies=__1;
 }
 public static Exception AccessEnd(Exception __exception,AccessState __state){
  if(__state!=null){var s=(Scope)__state.Owner;s.AccessDepth--;s.Enemy=__state.OldEnemy;s.SkipEnemies=__state.OldSkip;Record(4,__state.Start);}
  return __exception;
 }
 public static void PathBegin(Army __instance,ref Func<Region,bool> __1,Region __2,bool __3,out PathLease __state){
  __state=null;if(!Active||current.AccessDepth<=0)return;
  var previous=lease;var s=current;
  __state=new PathLease{Owner=s,Previous=previous,Start=Start(),Pool=Use(7)&&!__3};lease=__state;
  paths++;if(previous!=null)recursivePaths++;
  // Only the original diplomacy predicate at top-level; recursive calls add restrictions and must stay distinct.
  if(!Use(6)||previous!=null||__1==null||__2!=null||__3||s.Enemy==null||__instance==null)return;
  try{
   var key=Tuple.Create(__instance,s.Enemy,s.SkipEnemies);Dictionary<Region,bool> memo;
   if(!s.Permissions.TryGetValue(key,out memo)){memo=new Dictionary<Region,bool>();s.Permissions.Add(key,memo);}
   var original=__1;int epoch=s.PermissionEpoch;
   __1=delegate(Region r){if(!Use(6)||!object.ReferenceEquals(current,s)||s.PermissionEpoch!=epoch||r==null)return original(r);
    bool v;if(memo.TryGetValue(r,out v)){Hits[6]++;return v;}
    v=original(r);Misses[6]++;memo[r]=v;return v;};
  }catch(Exception e){Fault(6,e);}
 }
 public static Exception PathEnd(Exception __exception,PathLease __state){
  if(__state!=null){try{var s=(Scope)__state.Owner;
   if(__state.Queues!=null)foreach(var q in __state.Queues){q.Clear();if(s.Queues.Count<16)s.Queues.Push(q);}
   if(__state.Sets!=null)foreach(var set in __state.Sets){set.Clear();if(s.Sets.Count<16)s.Sets.Push(set);}
  }catch(Exception e){Fault(7,e);}finally{lease=__state.Previous;Record(5,__state.Start);}}
  return __exception;
 }
 public static Queue<Region> QueueNew(){
  if(!Use(7)||lease==null||!lease.Pool||!object.ReferenceEquals(lease.Owner,current))return new Queue<Region>();
  if(lease.Queues==null)lease.Queues=new List<Queue<Region>>(2);
  Queue<Region> q;if(current.Queues.Count>0){q=current.Queues.Pop();Hits[7]++;}else{q=new Queue<Region>();Misses[7]++;}lease.Queues.Add(q);return q;
 }
 public static HashSet<Region> SetNew(){
  if(!Use(7)||lease==null||!lease.Pool||!object.ReferenceEquals(lease.Owner,current))return new HashSet<Region>();
  if(lease.Sets==null)lease.Sets=new List<HashSet<Region>>(2);
  HashSet<Region> s;if(current.Sets.Count>0){s=current.Sets.Pop();Hits[7]++;}else{s=new HashSet<Region>();Misses[7]++;}lease.Sets.Add(s);return s;
 }
 public static IEnumerable<CodeInstruction> PoolIL(IEnumerable<CodeInstruction> input){
  var a=input.ToList();int q=0,s=0;
  foreach(var x in a){if(x.opcode!=OpCodes.Newobj)continue;var c=x.operand as ConstructorInfo;if(c==null||c.GetParameters().Length!=0)continue;
   if(c.DeclaringType==typeof(Queue<Region>)){Replace(x,W("QueueNew"));q++;}else if(c.DeclaringType==typeof(HashSet<Region>)){Replace(x,W("SetNew"));s++;}}
  if(q!=2||s!=2)throw new InvalidOperationException("Path container shape "+q+"/"+s);
  return a;
 }
 public static bool EnterablePrefix(Army __instance,int ___enterableRegionsCachedFrame,ref IEnumerable<Region> __result,out CacheState __state){
  __state=null;if(!Use(9)||current.AccessDepth<=0||__instance==null||__instance.AlienMegafaunaArmy||___enterableRegionsCachedFrame==game::PavonisInteractive.TerraInvicta.TIFrameCounter.FrameCount)return true;
  var nation=__instance.homeNation;if(nation==null)return true;
  IEnumerable<Region> value;if(current.Enterable.TryGetValue(nation,out value)){Hits[9]++;__result=value;return false;}
  Misses[9]++;__state=new CacheState{Owner=current,Store=true,Nation=nation};return true;
 }
 public static void EnterablePostfix(IEnumerable<Region> __result,CacheState __state){
  if(__state!=null&&__state.Store&&Use(9)&&object.ReferenceEquals(current,__state.Owner)&&__result is HashSet<Region>)current.Enterable[__state.Nation]=__result;
 }
 public static bool PairPrefix(object __instance,Nation __0,MethodBase __originalMethod,ref bool __result){
  if(!Use(10)||__instance==null||__0==null)return true;
  Nation nation=null;bool found;
  try{
   nation=(Nation)pairNation.GetValue(__instance);if(nation==null)return true;
   var root=pairOuter.GetValue(__instance);var dict=(IDictionary)pairDictionary.GetValue(root);if(dict==null)return true;
   if(!object.ReferenceEquals(current.PairSource,dict)||current.PairCount!=dict.Count||current.PairIndex==null){
    var index=new HashSet<Tuple<Nation,Nation>>();foreach(object key in dict.Keys)index.Add(Tuple.Create((Nation)pairKeyNation.GetValue(key),(Nation)pairKeyTarget.GetValue(key)));
    current.PairSource=dict;current.PairCount=dict.Count;current.PairIndex=index;Misses[10]++;
   }else Hits[10]++;
   found=current.PairIndex.Contains(Tuple.Create(nation,__0));
  }catch(Exception e){Fault(10,e);return true;}
  __result=!found&&(__originalMethod.MetadataToken==pairAlliesToken?nation.CanEndAlliance(__0):nation.CanEndRivalry(__0));return false;
 }
 static void Config(bool save){try{string p=Path.Combine(entry.Path,"diplomacy_config.txt");if(save)File.WriteAllLines(p,On.Select(x=>x?"1":"0").ToArray());else if(File.Exists(p)){var a=File.ReadAllLines(p);for(int i=0;i<a.Length&&i<On.Length;i++)On[i]=a[i]=="1";}}catch(Exception e){entry.Logger.Error(e.Message);}}
 static double Ms(long t){return t*1000.0/Stopwatch.Frequency;}
 static string Stats(){
  string s="Diplomacy 2.1.0 | scopeReady="+scopeReady+" scopes="+scopes+" scope-stop-boundaries="+commits+" paths="+paths+" recursivePaths="+recursivePaths+"\n";
  for(int i=0;i<Names.Length;i++)s+=Names[i]+" ["+Status[i]+"] on="+On[i]+" hits="+Hits[i]+" misses="+Misses[i]+" errors="+Errors[i]+"\n";
  for(int i=0;i<Timings.Length;i++)s+=Timings[i]+" calls="+Calls[i]+" inclusive_ms="+Ms(Ticks[i]).ToString("F3")+" max_ms="+Ms(Max[i]).ToString("F3")+" >100ms="+Slow[i]+"\n";
  return s;
 }
 static void Export(string name,bool append){try{string p=Path.Combine(entry.Path,name);if(append)File.AppendAllText(p,DateTime.Now.ToString("s")+"\n"+Stats()+"\n");else File.WriteAllText(p,Stats());}catch(Exception e){entry.Logger.Error(e.Message);}}
 public static void Snapshot(string directory,string name){try{File.WriteAllText(Path.Combine(directory,name),Stats());}catch(Exception e){try{if(entry!=null)entry.Logger.Error("Diplomacy snapshot: "+e.Message);}catch{}}}
 public static void Draw(){
  GUILayout.Label("Diplomacy 2.1.0 | AI candidate phase only | "+(scopeReady?"READY":"INACTIVE"));
  for(int i=0;i<Names.Length;i++){bool b=GUILayout.Toggle(On[i],Names[i]+" ["+Status[i]+"]");if(b!=On[i]){On[i]=b;Config(true);}GUILayout.Label("Hits="+Hits[i]+" Misses="+Misses[i]+" Errors="+Errors[i]);}
  GUILayout.Label("Scopes="+scopes+" Scope stop boundaries="+commits+" Paths="+paths+" Recursive="+recursivePaths);
  for(int i=0;i<Timings.Length;i++)GUILayout.Label(Timings[i]+": "+Calls[i]+" calls | total "+Ms(Ticks[i]).ToString("F1")+" ms | max "+Ms(Max[i]).ToString("F1")+" ms");
  if(GUILayout.Button("Export diplomacy statistics"))Export("diplomacy_performance.txt",true);
  if(GUILayout.Button("Reset diplomacy counters")){for(int i=0;i<Names.Length;i++)Hits[i]=Misses[i]=Errors[i]=0;for(int i=0;i<Timings.Length;i++)Calls[i]=Ticks[i]=Max[i]=Slow[i]=0;scopes=commits=paths=recursivePaths=0;}
 }
}
}

