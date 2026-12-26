using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using TaleWorlds.MountAndBlade;
using Newtonsoft.Json;

namespace PrtLab {
 public partial class Trial {
    [DllImport(W, EntryPoint="?setText@QLabel@@QEAAXAEBVQString@@@Z")] static extern void SetLabel(IntPtr label,ref IntPtr s);
    [DllImport(W, EntryPoint="?isChecked@QAbstractButton@@QEBA_NXZ")][return:MarshalAs(UnmanagedType.I1)]static extern bool Checked(IntPtr btn);
    static IntPtr Dock(){return Kids(Editor()).Single(x=>Is(x,"QDockWidget")&&Text(x,Name)=="inspectorDockWidget"&&Visible(x));}
    static IntPtr Field(string id){return Walk(Dock()).Single(x=>Is(x,"QWidget")&&Text(x,Name)=="ForgeLink_Prt_"+id);}
    static void Check(bool ok,string msg){if(!ok)throw new InvalidOperationException(msg);}
    static void Press(string id){
        var button=Field(id);
        Check(Is(button,"QPushButton")&&Enabled(button)&&Visible(button),"Inactive "+id);
        Click(button);
    }
    static string Status(){return Text(Field("status"),Label);}
    void ExpandBake(){
        bool localized=File.Exists(Path.Combine(root,"translate-test"));
        foreach(var widget in Walk(Dock()).Where(o=>Is(o,"QWidget")&&Text(o,Name)=="title_widget").ToArray()){
            var label=Kids(widget).FirstOrDefault(c=>Is(c,"QLabel")&&Text(c,Name)=="title_label");
            if(label==IntPtr.Zero)continue;
            string title=Text(label,Label);
            if(title.Contains("Scene Bake")||title.Contains("场景烘焙")){
                var arrow=Kids(widget).Single(x=>Is(x,"QPushButton")&&Text(x,Name)=="title_button");
                Click(arrow);
            }
            if(localized){
                string changed=title.Replace("Scene Bake","场景烘焙").Replace("Probe Operations","探针操作");
                if(changed==title)continue;
                IntPtr s;Str(out s,changed,changed.Length);
                try{SetLabel(label,ref s);}finally{DisposeString(ref s);}
            }
        }
    }
    string Capture(){
        string module=Path.Combine(root,"Modules","PrtLab"),folder=Path.Combine(module,"SceneObj",scene);
        var mode=Enum.Parse(Product("BakeChoice"),"Quick");
        var before=MBEditor._editorScene.GetUpgradeLevelMask();
        var job=Call("PrtSnapshot","Take",MBEditor._editorScene,folder,module,mode,true,null);
        Check(MBEditor._editorScene.GetUpgradeLevelMask()==before,"Capture changed mask");
        return JsonConvert.SerializeObject(job);
    }
    partial void Exercise(){
        if(task.StartsWith("bounds-")){TestBounds();return;}
        if(task=="save-probe"){ProbeSaving();return;}
        if(task.StartsWith("probe-")){TestProbeTools();return;}
        if(task.StartsWith("apply-")){ApplyLighting();return;}
        if(task=="view"){ViewChecks();return;}
        if(task=="sunlight"||task=="sun-save"){SunChecks();return;}
        if(step==5){
            Check(Checked(Field("quick")),"Quick default");
            Check(Visible(Field("body")),"Panel not visible");
            Log("Switch quality"); Press("quality");step=6;Wait(500);return;
        }
        if(step==6){
            Check(Checked(Field("quality"))&&!Checked(Field("quick"))&&Status().Contains("512"),"Quality selection");
            Press("header");step=7;Wait(500);return;
        }
        if(step==7){
            Check(!Visible(Field("body")),"Cannot fold");Press("header");step=8;Wait(500);return;
        }
        if(step==8){
            Check(Visible(Field("body"))&&Checked(Field("quality")),"Lost selection");
            Press("incremental");step=9;Wait(500);return;
        }
        if(step==9){
            Check(Checked(Field("incremental"))&&!Checked(Field("quality")),"Incremental selection");
            Press("quick");step=10;Wait(500);return;
        }
        if(task=="capture"){
            string value=Capture();
            File.WriteAllText(Path.Combine(root,"capture"+step+".json"),value);
            Log("Live snapshot "+value.Length);
            if(step==10){step=11;Wait(1200);return;}
            Check(File.ReadAllText(Path.Combine(root,"capture10.json"))==value,"Unstable snapshot");
            Pass();return;
        }
        RunProduct();
    }
    partial void RunProduct();
 }
}
