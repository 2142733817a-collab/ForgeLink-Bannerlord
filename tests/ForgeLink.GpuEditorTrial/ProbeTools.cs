using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;
using Path=System.IO.Path;

namespace PrtLab {
 public partial class Trial {
    string EditPath{get{return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),"Mount and Blade II Bannerlord","PrtEditData",scene,"prt_edit_data.bin");}}
    static IntPtr NamedButton(string title){
        return Walk(Dock()).Single(x=>Is(x,"QPushButton")&&Text(x,Caption)==title&&Visible(x));
    }
    static IntPtr TitledGroup(string caption){
        return Parent(Parent(Walk(Dock()).First(x=>Is(x,"QLabel")&&Text(x,Name)=="title_label"&&Text(x,Label).Contains(">"+caption+"<")&&Visible(x))));
    }
    void ExpandGroup(string caption){
        var group=TitledGroup(caption);
        var title=Kids(group).Single(c=>Text(c,Name).StartsWith("title_widget"));
        if(Text(title,Name)=="title_widget"&&Enabled(title))
            Click(Kids(title).Single(c=>Text(c,Name)=="title_button"));
    }
    string GroupValues(string caption){
        return string.Join(" / ",Walk(TitledGroup(caption)).Where(x=>Is(x,"QLabel")&&Text(x,Name)!="title_label").Select(x=>Text(x,Label)));
    }
    void ProbeInspect(string stage) {
        string info=GroupValues("General Info"),selected=GroupValues("Selected Probe Parameters");
        var load=NamedButton("Load From Local");
        var save=NamedButton("Save To Local");
        Log(stage+" info "+info+" selected "+selected+" load "+Enabled(load)+" save "+Enabled(save));
        using(var output=new StreamWriter(Path.Combine(root,"probe-"+stage+".log")))Dump(output,Dock(),0);
        Shot(Path.Combine(root,"probe-"+stage+".png"),Dock());
    }
    void PrivateProbeClick(string title){
        Check(scene.StartsWith("prt_lab_")&&File.Exists(EditPath),"Only seeded test data");
        using(var f=new BinaryReader(File.OpenRead(EditPath))){
            Check(new string(f.ReadChars(4))=="PRT5"&&f.ReadInt32()==f.BaseStream.Length-12,"Wrong lab input");
        }
        var btn=NamedButton(title);
        Log("Testing private "+title+" parent "+Enabled(Parent(btn))+" container "+Enabled(Parent(Parent(btn))));
        Check(Enabled(Parent(Parent(btn))),"Container disabled");
        Check(Enabled(btn),"Native button disabled"); Click(btn);
    }
    void TestProbeTools(){
        if(task=="probe-flow" || task=="probe-extract" || task=="probe-manual" || task=="probe-multi" || task=="probe-winter"){
            ProbeFlow();return;
        }
        switch(step++){
            case 5:
                ViewSize(Editor(),1500,974);ExpandGroup("General Info");ExpandGroup("Save-Load");
                ExpandGroup("Selection Tools");ExpandGroup("Visibility Tools");
                Wait(1100);return;
            case 6:
                ProbeInspect("before");
                if(task=="probe-original" || task=="probe-auto" || task=="probe-levels"){
                    Check(File.ReadAllText(Path.Combine(root,"Modules","Native","engine_module.ini")).Contains(Path.Combine(root,"prt_edit")+"\\"),"Local folder required");
                    if(task=="probe-levels")Click(NamedButton("Full Bake - All Levels"));
                    else if(task=="probe-original")Click(NamedButton("Full Bake - Single Level"));
                    else Utilities.DoFullBakeSingleLevelAutomated("PrtLab",scene);
                    step=30;expires=DateTime.UtcNow.AddMinutes(10);Wait(5000);return;
                }
                if(task=="probe-import"){
                    Check(!File.Exists(EditPath)&&!Enabled(NamedButton("Load From Local")),"Test name already in use");
                    Directory.CreateDirectory(Path.GetDirectoryName(EditPath));
                    File.Copy(Path.Combine(root,"import.bin"),EditPath);
                    step=16;Wait(2200);return;
                }
                goto case 16;
            case 16:
                if(task=="probe-import"&&!Enabled(NamedButton("Load From Local"))){
                    Log("Refreshing the inspector by switching tools");
                    Click(Toolbar("select_mode_button"));step=17;Wait(700);return;
                }
                goto case 19;
            case 17:
                Click(Toolbar("precomputed_radiance_transfer"));Wait(700);return;
            case 18:
                ExpandGroup("General Info");ExpandGroup("Save-Load");ExpandGroup("Selection Tools");ExpandGroup("Visibility Tools");Wait(750);return;
            case 19:
                step=7;
                PrivateProbeClick("Load From Local");
                Wait(4000);return;
            case 7:
                ProbeInspect("loaded");
                Check(GroupValues("General Info").Contains("Active probe count:"),"Editor has no active probe data");
                var show=Walk(TitledGroup("Visibility Tools")).First(c=>Is(c,"QCheckBox"));
                Log("Show active probes "+Checked(show));
                if(!Checked(show))Click(show);
                step=13;Wait(1200);return;
            case 13:
                var select=NamedButton("Select All");Check(Enabled(select),"selection disabled");Click(select);
                step=8;Wait(1300);return;
            case 8:
                ExpandGroup("Selected Probe Parameters");Wait(1100);return;
            case 9:
                ProbeInspect("selected");
                var info=GroupValues("Selected Probe Parameters");
                Check(!info.Contains("total count:0")&&info.Contains("total count:"),"No native probe selection");
                ExpandGroup("Probe Operations");
                step=14;Wait(800);return;
            case 14:
                var center=Walk(Dock()).Single(c=>Is(c,"QPushButton")&&Text(c,Caption)=="Move To Grid Center");
                Log("Move enabled "+Enabled(center));
                if(Enabled(center)&&GroupValues("General Info").Contains("Total probe count: 125 "))Click(center);
                step=10;Wait(1000);return;
            case 10:
                ProbeInspect("moved");
                PrivateProbeClick("Save To Local");Wait(4200);return;
            case 11:
                ProbeInspect("saved");Pass();return;
            case 30:
                if(task=="probe-auto"&&!Utilities.DidAutomatedGIBakeFinished()){
                    if(DateTime.UtcNow>expires)throw new TimeoutException("Native task timed out");
                    step=30;Wait(1250);return;
                }
                ProbeInspect("native");
                if(GroupValues("General Info").Contains("No GI data")){Pass();return;}
                if(Enabled(NamedButton("Save To Local"))){
                    Log("Native save from inspector");
                    Click(NamedButton("Save To Local"));Wait(3000);return;
                }
                step=7;Wait(1200);return;
            case 31:
                ProbeInspect("native-save");
                if(task=="probe-levels"){Log("Saved "+MBTestRun.SaveScene());Wait(2500);return;}
                step=7;Wait(1000);return;
            case 32:
                Pass();return;
        }
    }
 }
}
