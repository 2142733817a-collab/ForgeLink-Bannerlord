using System;
using System.IO;
using System.Reflection;
using System.Linq;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;
using Path = System.IO.Path;

namespace PrtLab {
 public partial class Trial {
    object CurrentBox() {
        return Product("AiEditorBridge").GetField("boxHandle",BindingFlags.NonPublic|BindingFlags.Static).GetValue(null);
    }
    void TestNativeBoxDelete() {
        var map=MBEditor._editorScene;
        string data=(string)Call("AiEditorBridge","DataRoot");
        Check(scene.StartsWith("prt_lab_fl_")&&data.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase),"Private AI data only");
        if(step==2) {
            Call("AiEditorBridge","EnsureModel");
            Call("AiEditorBridge","PlaceBoxAt",map,new TaleWorlds.Library.Vec3(8,24,2));
            Check(CurrentBox()!=null,"Missing temporary handle");
            step=3;Wait(1200);return;
        }
        var saved=Directory.GetFiles(data,"*.json",SearchOption.AllDirectories).Where(f=>Path.GetFileName(Path.GetDirectoryName(f))=="boxes").ToArray();
        if(step==3) {
            Check(saved.Length==1,"No persisted test box");
            Check(MBTestRun.OpenScene(scene),"Reopen failed");
            step=4;Wait(3500);return;
        }
        var entities=new System.Collections.Generic.List<GameEntity>();
        map.GetEntities(ref entities);
        var helpers=entities.Where(e=>e.Name=="ForgeLink_AI_Box").ToArray();
        Log("Box stage "+step+" helpers="+helpers.Length+" saved="+saved.Length);
        if(step==4) {
            Check(CurrentBox()!=null&&helpers.Length==1&&saved.Length==1,"Ordinary reload lost or duplicated the Box");
            // Remove the native entity without going through the mod's Clear button.
            helpers[0].Remove(0);
            step=5;Wait(1300);return;
        }
        Check(CurrentBox()==null&&helpers.Length==0&&saved.Length==0,"Native Delete left a saved or live Box");
        if(step==5) {
            Check(MBTestRun.OpenScene(scene),"Final reopen failed");
            step=6;Wait(3500);return;
        }
        Pass();
    }
 }
}
