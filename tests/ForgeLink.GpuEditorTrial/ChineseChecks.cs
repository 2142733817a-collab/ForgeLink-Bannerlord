using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using TaleWorlds.MountAndBlade;

namespace PrtLab {
 public partial class Trial {
    [DllImport(W,EntryPoint="?trigger@QAction@@QEAAXXZ")]static extern void TriggerSaveSettings(IntPtr action);
    [DllImport(W,EntryPoint="?reject@QDialog@@UEAAXXZ")]static extern void CancelSaveDialog(IntPtr dialog);
    [DllImport(W,EntryPoint="?value@QSpinBox@@QEBAHXZ")]static extern int ReadSpin(IntPtr widget);
    [DllImport(W,EntryPoint="?text@QAction@@QEBA?AVQString@@XZ")]static extern IntPtr ActionCaption(IntPtr o,out IntPtr s);
    private DateTime saveDeadline;
    private string originalFile;
    private void TestChinese(){
        var ui=Editor();
        Check(ui!=IntPtr.Zero && scene.StartsWith("prt_lab_fl_"),"Private editor scene required");
        var legacy=task=="zh-external";
        var id=legacy?"EditorChinese.AutoSave.":"ForgeLink.SoloSave.";
        var map=Path.Combine(root,"Modules","PrtLab","SceneObj",scene,"scene.xscene");
        var solo=Path.Combine(root,"Modules","ForgeTools","AutoSave");
        string config=Path.Combine(solo,"Settings.xml");
        if(step==2) {
            var actions=Walk(ui).Where(o=>Is(o,"QAction")).Select(o=>Text(o,ActionCaption)).ToArray();
            Check(actions.Count(a=>a=="ForgeTools 连接")==1 && !actions.Contains("ForgeLink 连接"),"Room menu title or count");
            Check(actions.Count(a=>a=="AI 助手")==1,"AI menu missing or duplicated");
            Log("Verified single ForgeTools room, AI and save menu entries");
            var items=Walk(ui).Where(o=>Is(o,"QAction")&&Text(o,ActionCaption)=="保存设置").ToArray();
            Check(items.Length==1,"Save settings actions = "+items.Length);
            Check(Text(items[0],Name)==id+"Action","Unexpected settings owner");
            var dialogs=Walk(ui).Where(o=>Is(o,"QDialog")&&Text(o,Title)=="保存设置").ToArray();
            Check(dialogs.Length==1 && Text(dialogs[0],Name)==id+"Dialog","Duplicate settings dialogs");
            Check(!File.Exists(config)==legacy,"Config ownership");
            var bar=Walk(ui).FirstOrDefault(o=>Is(o,"QMenuBar")&&Visible(o));
            Check(bar!=IntPtr.Zero,"No visible menu");
            Shot(Path.Combine(root,"menu.png"),bar);
            var dialog=dialogs[0];
            step=3;
            TriggerSaveSettings(items[0]);
            try {
                Check(Visible(dialog),"Dialog was not visible");
                var values=Walk(dialog).Where(o=>Is(o,"QSpinBox")).ToDictionary(o=>Text(o,Name),o=>ReadSpin(o));
                Check(values[id+"Minutes"]==10 && values[id+"Idle"]==3,"Migration of timer settings failed");
                Check(Checked(Walk(dialog).Single(o=>Text(o,Name)==id+"Enabled")),"Auto save off");
                Shot(Path.Combine(root,"save-options.png"),dialog);
                Log("Verified 1 Chinese settings action, owner "+id+" 10 minutes idle 3");
            } finally { CancelSaveDialog(dialog); }
            Wait(1050);return;
        }
        if(step==3){
            if(legacy){step=5;Click(Toolbar("precomputed_radiance_transfer"));Wait(1800);return;}
            Check(File.Exists(map) && MBEditor._editorScene.GetModulePath().TrimEnd('/','\\').EndsWith("PrtLab"),
                "Only a private PrtLab scene may be saved");
            var flags=BindingFlags.Instance|BindingFlags.NonPublic;
            var type=Product("SoloSave.SoloSaveController");
            var controller=type.GetField("active",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null);
            var session=type.GetField("session",flags).GetValue(controller);
            Check(session!=null,"No active private save session");
            originalFile=FileDigest(map);
            File.WriteAllText(Path.Combine(root,"original.sha256"),originalFile);
            // Expedite only this private session. The actual backup, native
            // write and validation still run through the packaged module.
            session.GetType().GetField("activity",flags).SetValue(session,true);
            session.GetType().GetField("due",flags).SetValue(session,0L);
            step=4;saveDeadline=DateTime.UtcNow.AddSeconds(30);Wait(1000);return;
        }
        if(step==4){
            var output=File.ReadAllText(Path.Combine(solo,"AutoSave.log"));
            Check(!output.Contains("自动保存失败"),output);
            if(!output.Contains("写盘已核实 "+scene)){
                Check(DateTime.UtcNow<saveDeadline,"Verification timeout "+output);return;
            }
            Check(File.Exists(Path.Combine(solo,"Backups","PrtLab",scene+".zip")),"No backup");
            Log("Verified one real backup and editor save in private map");
            step=5;Click(Toolbar("precomputed_radiance_transfer"));Wait(1800);return;
        }
        if(step==5){ExpandBake();step=6;Wait(1000);return;}
        if(step==6){
            Shot(Path.Combine(root,"inspector.png"),Dock());
            // The native translator draws the translated caption at paint time.
            // The underlying inspector values must remain available in English.
            string caption=Text(Dock(),Title);
            Log("Inspector title "+caption);
            Check(caption.Contains("属性面板"),"Missing Chinese Inspector title");
            Check(Walk(Dock()).Where(o=>Is(o,"QLabel")).Select(o=>Text(o,Label))
                .Any(t=>t.Contains("Scene Bake") || t.Contains("场景烘焙")),"Native Scene Bake section missing");
            Check(Visible(Field("quick")) && Visible(Field("all")),"Missing GPU actions");
            Check(Text(Field("header"),Caption).Contains("ForgeTools"),"GPU header title missing");
            Log("Verified native Chinese PRT and ForgeTools GPU buttons");Pass();
        }
    }
 }
}
