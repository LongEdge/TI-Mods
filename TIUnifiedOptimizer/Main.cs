using System;
using System.IO;
using UnityEngine;
using UnityModManagerNet;
namespace TIUnifiedOptimizer {
public static class Main {
 static UnityModManager.ModEntry entry;
 static bool master=true;
 static bool[] on={true,true,true,false,true,true};
 static bool[] loaded=new bool[6];
 static string[] labels={"Fleet Value","Formation","AI Low-frame","Invasion MC","Diagnostics","Diplomacy"};
 static int page;
 static string message="";
 static string PathConfig{get{return Path.Combine(entry.Path,"modules.txt");}}
 static void Config(bool save){
  try{if(save){var s=new string[on.Length];for(int i=0;i<s.Length;i++)s[i]=on[i]?"1":"0";File.WriteAllLines(PathConfig,s);}
  else if(File.Exists(PathConfig)){var s=File.ReadAllLines(PathConfig);for(int i=0;i<s.Length&&i<on.Length;i++)on[i]=s[i]=="1";}}
  catch(Exception e){message=e.Message;}
 }
 static void Apply(int i){
  if(!loaded[i])return;
  bool b=master&&on[i];
  try{
   switch(i){
    case 0:TIFleetValueApprox.Main.Toggle(entry,b);break;
    case 1:TIFormationOptimizer.Main.Toggle(entry,b);break;
    case 2:LowFrame.Enabled=b;break;
    case 3:TIInvasionMCIndulgence.Main.Toggle(entry,b);break;
    case 4:TISimCompanion.Main.Toggle(entry,b);break;
    case 5:Diplomacy.Enabled=b;break;
   }
  }catch(Exception e){message=labels[i]+": "+e.Message;entry.Logger.Error(e.ToString());}
 }
 public static bool Load(UnityModManager.ModEntry m){
  entry=m;Config(false);
  Func<UnityModManager.ModEntry,bool>[] loaders={TIFleetValueApprox.Main.Load,TIFormationOptimizer.Main.Load,LowFrame.Load,TIInvasionMCIndulgence.Main.Load,TISimCompanion.Main.Load,Diplomacy.Load};
  for(int i=0;i<loaders.Length;i++){try{loaded[i]=loaders[i](m);}catch(Exception e){m.Logger.Error(labels[i]+": "+e);loaded[i]=false;}Apply(i);}
  m.OnGUI=Draw;m.OnUpdate=Update;m.OnToggle=Toggle;
  return true;
 }
 static bool Toggle(UnityModManager.ModEntry m,bool value){master=value;for(int i=0;i<on.Length;i++)Apply(i);return true;}
 static void Update(UnityModManager.ModEntry m,float dt){
  if(loaded[0]&&on[0])TIFleetValueApprox.Main.Update(m,dt);
  if(loaded[1]&&on[1])TIFormationOptimizer.Main.Update(m,dt);
  if(loaded[2]&&on[2])LowFrame.Update();
  if(loaded[4]&&on[4])TISimCompanion.Main.Update(m,dt);
  if(loaded[5]&&on[5])Diplomacy.Update();
 }
 static void Draw(UnityModManager.ModEntry m){
  GUILayout.Label("TI Unified Optimizer 2.1.0");
  for(int i=0;i<on.Length;i++){bool b=GUILayout.Toggle(on[i],labels[i]+(loaded[i]?"":" [LOAD FAILED]"));if(b!=on[i]){on[i]=b;Apply(i);Config(true);}}
  page=GUILayout.SelectionGrid(page,labels,3);
  if(!loaded[page]){GUILayout.Label("Module load failed. See UMM log.");return;}
  if(!on[page]){GUILayout.Label("Module OFF. Enable above to configure.");return;}
  switch(page){
   case 0:TIFleetValueApprox.Main.Draw(m);break;
   case 1:TIFormationOptimizer.Main.Draw(m);break;
   case 2:LowFrame.Draw();break;
   case 3:TIInvasionMCIndulgence.Main.Draw(m);break;
   case 4:TISimCompanion.Main.Draw(m);break;
   case 5:Diplomacy.Draw();break;
  }
  GUILayout.Label(message);
 }
}
}

