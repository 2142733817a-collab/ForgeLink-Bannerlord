using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;
using Path = System.IO.Path;

namespace PrtLab {
 public partial class Trial {
    DateTime expires, waitForUi;
    string previousStatus;
    string quickHash,qualityHash,relightHash;
    uint initialLayer;
    string Output {get{return Path.Combine(root,"Modules","PrtLab","SceneObj",scene,"prt_data.bin");}}
    string BakeDirectory {get{return Directory.GetDirectories(Path.Combine(root,"profile","Documents","Mount and Blade II Bannerlord","ForgeTools","GpuBake")).Single();}}
    string HashOutput(){return FileDigest(Output);}
    string FileDigest(string path){
        using(var f=File.OpenRead(path))using(var h=SHA256.Create())return BitConverter.ToString(h.ComputeHash(f)).Replace("-","");
    }
    void BeginBake(string id,int next){
        previousStatus=Status();
        Log("Press "+id+" "+previousStatus);Press(id);step=next;
        waitForUi=DateTime.UtcNow.AddSeconds(10);
        expires=DateTime.UtcNow.AddMinutes(12);Wait(500);
    }
    bool Finished(string expect){
        if(DateTime.UtcNow>expires)throw new TimeoutException("Bake timeout "+Status());
        if(Visible(Field("cancel"))){
            Check(!Enabled(Field("single"))&&!Enabled(Field("all"))&&!Enabled(Field("quality")),"Busy controls unlocked");
            if(!File.Exists(Path.Combine(root,"progress.png")))Shot(Path.Combine(root,"progress.png"),Dock());
            return false;
        }
        string text=Status();
        // The command is consumed at the next Qt refresh. Large scene snapshots
        // can take longer than the first polling interval on the editor thread.
        if(text==previousStatus&&DateTime.UtcNow<waitForUi&&!text.Contains(expect))return false;
        Log("Finished "+step+" "+text);
        Check(text.Contains(expect),"Expected "+expect+" got "+text);
        Check(MBEditor.GetEditorSceneView().GetScene().GetUpgradeLevelMask()==initialLayer,"Level changed");
        if(text.StartsWith("已烘焙") || text.StartsWith("已复用缓存")){
            // Keep the full sequence in the test harness only. The module now
            // replaces one result and retains at most one rollback per scene.
            var dir=BakeDirectory;
            var result=File.ReadAllText(Path.Combine(dir,"result.txt")).TrimEnd();
            Check(result.Split('\t')[0]==HashOutput(),"Result does not match runtime file");
            File.AppendAllText(Path.Combine(root,"results.tsv"),result+Environment.NewLine);
            Check(Directory.GetDirectories(dir).Count(d=>Path.GetFileName(d)!="cache")<=1,"Bake history accumulated");
        }
        return true;
    }
    void ChangeLamp(){
        var list=new List<GameEntity>();
        MBEditor._editorScene.GetEntities(ref list);
        var target=list.Select(x=>x.GetLight()).Where(x=>x!=null&&x.IsValid&&x.Radius>0).Skip(11).First();
        Log("Change lamp "+target.Intensity);
        target.Intensity=target.Intensity*1.4f;
    }
    void Reopen(){
        Log("Reopening generated PRT "+HashOutput());
        Check(MBTestRun.OpenScene(scene),"Reopen failed");
        step=78;Wait(4000);
    }
    partial void RunProduct(){
        if(step==10){
            int native=Walk(Dock()).Count(x=>Is(x,"QPushButton")&&Enabled(x)&&Visible(x)&&
                (Text(x,Caption).Contains("Bake - ")||Text(x,Caption).StartsWith("完整烘焙")||Text(x,Caption).StartsWith("仅烘焙光照")));
            Check(native==4,"Native bake buttons missing "+native);
            initialLayer=MBEditor._editorScene.GetUpgradeLevelMask();
            if(task=="town"){BeginBake("all",50);return;}
            BeginBake("single",11);return;
        }
        if(step==11){
            if(!Finished("已烘焙"))return;
            quickHash=HashOutput();Log("Quick "+quickHash);
            File.Copy(Output,Path.Combine(root,"quick.bin"));
            Shot(Path.Combine(root,"complete.png"),Dock());
            if(task=="portable"){
                Check(Visible(Field("saveLighting")),"Missing runtime export");
                Press("saveLighting");step=81;Wait(1500);return;
            }
            if(task=="save"){
                Log("Save after bake "+MBTestRun.SaveScene());
                step=70;Wait(4000);return;
            }
            if(task=="smoke"){Reopen();return;}
            Press("quality");step=12;Wait(450);return;
        }
        if(step==12){BeginBake("all",13);return;}
        if(step==13){
            if(!Finished("已烘焙"))return;
            qualityHash=HashOutput();Check(qualityHash!=quickHash,"Quality and quick match");
            File.Copy(Output,Path.Combine(root,"quality.bin"));
            Press("incremental");step=14;Wait(500);return;
        }
        if(step==14){BeginBake("single",15);return;}
        if(step==15){
            if(!Finished("已复用缓存"))return;Check(HashOutput()==qualityHash,"Reuse wrote different bytes");
            ChangeLamp();step=16;Wait(600);return;
        }
        if(step==16){BeginBake("all",17);return;}
        if(step==17){
            if(!Finished("重算"))return;
            relightHash=HashOutput();Check(relightHash!=qualityHash,"Changed lamp ignored");
            File.Copy(Output,Path.Combine(root,"incremental.bin"));
            Press("quality");step=18;Wait(500);return;
        }
        if(step==18){BeginBake("single",19);return;}
        if(step==19){
            if(!Finished("已烘焙"))return;
            Check(HashOutput()==relightHash,"Recomputation differs");
            Log("Incremental matches full "+relightHash);
            BeginBake("all",20);return;
        }
        if(step==20){Press("cancel");step=21;Wait(600);return;}
        if(step==21){
            if(!Finished("已取消"))return;
            Check(HashOutput()==relightHash,"Cancellation modified output");Press("restore");step=22;Wait(700);return;
        }
        if(step==22){
            Check(Status().Contains("已撤销")&&HashOutput()==qualityHash,"Undo failed "+Status());
            BeginBake("single",23);return;
        }
        if(step==23){ChangeLamp();step=24;Wait(500);return;}
        if(step==24){
            if(!Finished("未写回"))return;
            Check(HashOutput()==qualityHash,"Live scene change overwritten");
            var select=Walk(Editor()).First(x=>Is(x,"QToolButton")&&(Text(x,Hint)=="Select Entities"||Text(x,Hint)=="选择实体")&&Visible(x));
            Click(select);step=25;Wait(1300);return;
        }
        if(step==25){
            Check(!Walk(Dock()).Any(x=>Is(x,"QWidget")&&Text(x,Name)=="ForgeLink_Prt_panel"&&Visible(x)),"Panel outside PRT");
            Click(Toolbar("precomputed_radiance_transfer"));step=26;Wait(1500);return;
        }
        if(step==26){
            Check(Visible(Field("panel")),"Panel did not return");Reopen();return;
        }
        if(step==50){
            if(!Finished("已烘焙 6 层"))return;
            File.Copy(Output,Path.Combine(root,"all.bin"));Shot(Path.Combine(root,"town.png"),Dock());
            MBEditor._editorScene.SetUpgradeLevelVisibility(37u);
            initialLayer=37u;Press("quality");step=51;Wait(1200);return;
        }
        if(step==51){BeginBake("single",52);return;}
        if(step==52){
            if(!Finished("已烘焙 1 层"))return;
            File.Copy(Output,Path.Combine(root,"single.bin"));Reopen();return;
        }
        if(step==81 || step==82){CheckExport();return;}
        if(step==70){
            Log("Saved hash "+(File.Exists(Output)?HashOutput():"missing"));
            Check(File.Exists(Output)&&HashOutput()==quickHash,"Manual SaveScene changed PRT");
            Reopen();return;
        }
        if(step==78){
            Check(File.Exists(Output)&&new FileInfo(Output).Length>16,"PRT missing on reopen");
            Log("Active after reopen "+HashOutput());
            var panel=Walk(Dock()).Where(x=>Is(x,"QWidget")&&Text(x,Name)=="ForgeLink_Prt_panel"&&Visible(x)).ToArray();
            if(panel.Length==0)Click(Toolbar("precomputed_radiance_transfer"));
            step=79;Wait(2500);return;
        }
        if(step==79){
            Check(Visible(Field("panel")),"PRT missing after reload");
            Shot(Path.Combine(root,"reopened.png"),Dock());Pass();return;
        }
        throw new InvalidOperationException("Unknown test step "+step);
    }
 }
}
