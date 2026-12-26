using System;
using System.IO;
using System.Linq;
using TaleWorlds.MountAndBlade;
using Path=System.IO.Path;

namespace PrtLab {
 public partial class Trial {
    void ProbeFlow(){
        switch(step){
            case 5:
                Check(scene.StartsWith("prt_lab_fl_") && scene.Length==19,"Unique scene name required");
                if(task=="probe-multi")MBEditor._editorScene.SetUpgradeLevelVisibility(37u);
                initialLayer=MBEditor._editorScene.GetUpgradeLevelMask();
                ViewSize(Editor(),1536,1080);ExpandGroup("Save-Load");ExpandGroup("Selection Tools");
                step=6;Wait(800);return;
            case 6:
                ProbeInspect("start");
                Check(!Enabled(NamedButton("Select All")),"Selection unsafe without GI");
                if(task=="probe-manual"){
                    Check(!File.Exists(EditPath),"Old lab working copy");
                    Directory.CreateDirectory(Path.GetDirectoryName(EditPath));
                    File.Copy(Path.Combine(root,"import.bin"),EditPath);
                    step=8;Wait(1600);return;
                }
                Check(!File.Exists(EditPath),"Existing local edits!");
                if(task=="probe-extract"||task=="probe-winter"){quickHash=HashOutput();BeginBake("extractProbes",7);return;}
                BeginBake("all",7);return;
            case 7:
                if(!Finished(task=="probe-extract"||task=="probe-winter"?"已提取":"已烘焙"))return;
                if(task=="probe-extract"||task=="probe-winter")Check(quickHash==HashOutput(),"Extract changed the map");
                ProbeInspect("ready");
                Check(File.Exists(EditPath),"No original PRT5 output "+Status());
                File.Copy(EditPath,Path.Combine(root,"generated.bin"));
                if(task=="probe-multi"){Press("quality");step=20;Wait(500);return;}
                step=8;Wait(800);return;
            case 8:
                Press("loadProbes");step=9;waitForUi=DateTime.UtcNow.AddMinutes(2);Wait(1200);return;
            case 9:
                ExpandGroup("Selection Tools");ExpandGroup("Save-Load");ExpandGroup("General Info");
                if(!Visible(Field("showProbes")) && DateTime.UtcNow<waitForUi){Wait(500);return;}
                ProbeInspect("loaded");
                Check(GroupValues("General Info").Contains("Active probe count:"),"No native probes after load "+Status());
                Check(Enabled(NamedButton("Save To Local"))&&Enabled(NamedButton("Select All")),"Native tools still blocked");
                Press("showProbes");step=10;Wait(1150);return;
            case 10:
                ProbeInspect("shown");
                var shown=Walk(TitledGroup("Visibility Tools")).First(c=>Is(c,"QCheckBox"));
                Check(Checked(shown),"Native active visibility did not change "+Status());
                if(task=="probe-winter")Check(GroupValues("General Info").Contains("111100"),"Expected real winter map");
                if(task=="probe-multi")Check(GroupValues("General Info").Contains("level_3 siege"),"Missing named layers");
                if(task=="probe-extract" || task=="probe-multi" || task=="probe-winter"){Pass();return;}
                if(task=="probe-manual"){step=13;return;}
                Click(NamedButton("Select All"));step=11;Wait(1000);return;
            case 11:
                ExpandGroup("Selected Probe Parameters");ProbeInspect("selected");
                string stats=GroupValues("Selected Probe Parameters");
                Check(stats.Contains("total count:")&&!stats.Contains("total count:0"),"No selection");
                Check(GroupValues("General Info").Contains("Total probe count: 125"),"Only move in tiny grid");
                Click(NamedButton("Move To Grid Center"));step=12;Wait(800);return;
            case 12:
                ProbeInspect("moved");PrivateProbeClick("Save To Local");step=13;Wait(1500);return;
            case 13:
                File.Copy(EditPath,Path.Combine(root,"edited.bin"));
                Press("probeMode");step=14;Wait(800);return;
            case 14:
                Check(Checked(Field("probeMode")),"Probe mode not selected "+Status());
                Press("incremental");step=15;Wait(500);return;
            case 15:
                BeginBake("single",16);return;
            case 16:
                if(!Finished("已烘焙"))return;
                File.Copy(EditPath,Path.Combine(root,"relit-edit.bin"));
                File.Copy(Output,Path.Combine(root,"relit.bin"));
                ProbeInspect("relit");
                BeginBake("single",17);return;
            case 17:
                if(!Finished("已复用缓存"))return;
                Check(File.ReadAllBytes(Output).SequenceEqual(File.ReadAllBytes(Path.Combine(root,"relit.bin"))),"Unexpected change on cache hit");
                Check(File.ReadAllBytes(EditPath).SequenceEqual(File.ReadAllBytes(Path.Combine(root,"relit-edit.bin"))),"Probe file changed on cache hit");
                if(task=="probe-manual"){
                    // Alter one lighting coefficient, leaving all placement,
                    // visibility and per-probe metadata identical to the cache.
                    var stale=File.ReadAllBytes(EditPath);
                    Check(stale.Length<100000&&BitConverter.ToInt32(stale,72)==0,"Tiny base level only");
                    int pos=80;
                    while(pos<stale.Length&&stale[pos]==0)pos+=18;
                    Check(pos+426<=stale.Length&&stale[pos]==1,"Missing active cell");
                    stale[pos+18]^=1;
                    File.WriteAllBytes(Path.Combine(root,"stale.bin"),stale);
                    File.WriteAllBytes(EditPath,stale);
                    BeginBake("single",23);return;
                }
                Press("probeMode");step=18;Wait(750);return;
            case 23:
                if(!Finished("已复用缓存"))return;
                Check(File.ReadAllBytes(EditPath).SequenceEqual(File.ReadAllBytes(Path.Combine(root,"relit-edit.bin"))),"Stale manual lighting on cache hit");
                Check(File.ReadAllBytes(Output).SequenceEqual(File.ReadAllBytes(Path.Combine(root,"relit.bin"))),"Unnecessary runtime change");
                Press("restore");step=24;Wait(1200);return;
            case 24:
                Check(File.ReadAllBytes(EditPath).SequenceEqual(File.ReadAllBytes(Path.Combine(root,"stale.bin"))),"Probe-only undo failed");
                Check(!Visible(Field("restore")),"Probe-only undo not consumed");
                BeginBake("single",25);return;
            case 25:
                if(!Finished("已复用缓存"))return;
                Check(File.ReadAllBytes(EditPath).SequenceEqual(File.ReadAllBytes(Path.Combine(root,"relit-edit.bin"))),"Missing receipt not repaired");
                Press("probeMode");step=18;Wait(750);return;
            case 18:
                Check(!Checked(Field("probeMode")),"Cannot turn off manual mode");
                BeginBake("all",19);return;
            case 19:
                if(!Finished("已烘焙"))return;
                Check(!File.ReadAllBytes(EditPath).SequenceEqual(File.ReadAllBytes(Path.Combine(root,"relit-edit.bin"))),"Automatic placement kept stale probes");
                Press("restore");step=22;Wait(1300);return;
            case 22:
                Check(File.ReadAllBytes(EditPath).SequenceEqual(File.ReadAllBytes(Path.Combine(root,"relit-edit.bin"))),"Previous native probe file not restored");
                Check(File.ReadAllBytes(Output).SequenceEqual(File.ReadAllBytes(Path.Combine(root,"relit.bin"))),"Previous lighting not restored");
                Check(!Visible(Field("restore")),"More than one undo available");
                Pass();return;
            case 20:
                BeginBake("single",21);return;
            case 21:
                if(!Finished("已烘焙 1 层"))return;
                File.Copy(EditPath,Path.Combine(root,"single-edit.bin"));
                step=8;Wait(500);return;
        }
    }
 }
}
