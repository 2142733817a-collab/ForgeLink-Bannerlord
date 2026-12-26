using System;
using System.IO;
using System.Linq;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;
using Path=System.IO.Path;

namespace PrtLab {
 public partial class Trial {
    string rollingId;
    void CheckRolling(string expectedRuntime, string expectedEdit, bool same=false){
        var dir=BakeDirectory;
        string id=File.ReadLines(Path.Combine(dir,"last.txt")).First();
        if(rollingId!=null)Check((rollingId==id)==same,"Incorrect rollback rotation");
        rollingId=id;
        string job=Path.Combine(dir,id);
        Check(File.Exists(Path.Combine(job,"rolling-undo.txt")),"Missing rollback");
        Check(File.ReadAllBytes(Path.Combine(job,"prt_data.bin")).SequenceEqual(File.ReadAllBytes(Path.Combine(root,expectedRuntime))),"Incorrect PRT backup");
        if(File.Exists(Path.Combine(root,expectedEdit)))
            Check(File.ReadAllBytes(Path.Combine(job,"prior-probes.bin")).SequenceEqual(File.ReadAllBytes(Path.Combine(root,expectedEdit))),"Incorrect local backup");
    }
    void TestBounds(){
        switch(step){
            case 5:
                Check(scene.StartsWith("prt_lab_fl_")&&scene.Length==19&&!File.Exists(EditPath),"Private trial only");
                initialLayer=MBEditor._editorScene.GetUpgradeLevelMask();
                ViewSize(Editor(),1550,1060);
                ViewSize(Dock(),480,960);
                Check(Checked(Field("autoBounds"))&&!Checked(Field("twoBounds")),"Expected automatic bounds");
                var xml=File.ReadAllText(LightingFile);
                Check(xml.Contains("border_soft")&&xml.Contains("prt_border_probe")== (task=="bounds-winter"),"Incorrect fixture");
                File.WriteAllText(Path.Combine(root,"capture-stones.json"),Capture());
                Log("Native soft boundary vertices "+MBEditor._editorScene.GetSoftBoundaryVertexCount());
                File.Copy(Output,Path.Combine(root,"prior.bin"));
                if(File.Exists(Path.Combine(root,"import.bin"))){
                    Directory.CreateDirectory(Path.GetDirectoryName(EditPath));
                    File.Copy(Path.Combine(root,"import.bin"),EditPath);
                }
                if(task=="bounds-winter")Press("quality");
                step=6;Wait(1200);return;
            case 6:
                Shot(Path.Combine(root,"bounds.png"),Dock());BeginBake("all",7);return;
            case 7:
                if(!Finished("已烘焙"))return;
                Check(Status().Contains("边界石")&&Status().Contains("多边形"),"Not clipping by stones");
                CheckRolling("prior.bin","import.bin");
                Shot(Path.Combine(root,"done.png"),Dock());
                File.Copy(Output,Path.Combine(root,"stones.bin"));
                File.Copy(EditPath,Path.Combine(root,"stones-edit.bin"));
                quickHash=HashOutput();Press("incremental");step=8;Wait(600);return;
            case 8:
                BeginBake("all",9);return;
            case 9:
                if(!Finished("已复用缓存"))return;
                Check(HashOutput()==quickHash,"No-op modified result");
                CheckRolling("prior.bin","import.bin",true);
                if(task=="bounds-stones"){
                    Press("reload");step=31;Wait(4500);return;
                }
                Press("twoBounds");step=10;Wait(650);return;
            case 10:
                Check(!Checked(Field("autoBounds"))&&Checked(Field("twoBounds")),"Cannot switch to two probes");
                Press("quick");step=11;Wait(650);return;
            case 11:
                BeginBake("single",12);return;
            case 12:
                if(!Finished("已烘焙"))return;
                Check(Status().Contains("PRT 双点")&&HashOutput()!=quickHash,"Bounds did not change");
                CheckRolling("stones.bin","stones-edit.bin");
                Shot(Path.Combine(root,"dual.png"),Dock());
                File.Copy(Output,Path.Combine(root,"pair.bin"));
                File.Copy(EditPath,Path.Combine(root,"pair-edit.bin"));
                Press("restore");step=13;Wait(1800);return;
            case 13:
                Check(Status().Contains("已撤销")&&HashOutput()==quickHash,"Undo did not restore last bake "+Status());
                Check(File.ReadAllBytes(EditPath).SequenceEqual(File.ReadAllBytes(Path.Combine(root,"stones-edit.bin"))),"Edit file was not restored");
                Check(!Visible(Field("restore")),"Unexpected second undo");
                Check(!File.Exists(Path.Combine(BakeDirectory,"last.txt"))&&Directory.GetDirectories(BakeDirectory).All(d=>Path.GetFileName(d)=="cache"),"Undo not consumed");
                Pass();return;
            case 31:
                Check(HashOutput()==quickHash&&HasFlag(true),"Changed after reopening without border probes");
                if(!Walk(Dock()).Any(x=>Is(x,"QWidget")&&Text(x,Name)=="ForgeLink_Prt_panel"&&Visible(x)))Click(Toolbar("precomputed_radiance_transfer"));
                step=32;Wait(1600);return;
            case 32:
                Check(!File.ReadAllText(LightingFile).Contains("prt_border_probe"),"Introduced border probes");
                Shot(Path.Combine(root,"after.png"),Dock());Pass();return;
        }
    }
 }
}
