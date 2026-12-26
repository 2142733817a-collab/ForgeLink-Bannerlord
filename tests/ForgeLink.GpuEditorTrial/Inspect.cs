using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;
using TaleWorlds.ScreenSystem;
using Path = System.IO.Path;

namespace PrtLab {
 public partial class Trial : MBSubModuleBase {
    const string W="Qt5Widgets.dll",C="Qt5Core.dll",G="Qt5Gui.dll";
    [DllImport(C,EntryPoint="?children@QObject@@QEBAAEBV?$QList@PEAVQObject@@@@XZ")]static extern IntPtr Children(IntPtr o);
    [DllImport(C,EntryPoint="?objectName@QObject@@QEBA?AVQString@@XZ")]static extern IntPtr Name(IntPtr o,out IntPtr s);
    [DllImport(C,EntryPoint="?inherits@QObject@@QEBA_NPEBD@Z")][return:MarshalAs(UnmanagedType.I1)]static extern bool Is(IntPtr o,string c);
    [DllImport(C,EntryPoint="??1QString@@QEAA@XZ")]static extern void DisposeString(ref IntPtr s);
    [DllImport(C,EntryPoint="?fromUtf16@QString@@SA?AV1@PEBGH@Z",CharSet=CharSet.Unicode)]static extern IntPtr Str(out IntPtr s,string v,int n);
    [DllImport(W,EntryPoint="?isVisible@QWidget@@QEBA_NXZ")][return:MarshalAs(UnmanagedType.I1)]static extern bool Visible(IntPtr o);
    [DllImport(W,EntryPoint="?isEnabled@QWidget@@QEBA_NXZ")][return:MarshalAs(UnmanagedType.I1)]static extern bool Enabled(IntPtr o);
    [DllImport(W,EntryPoint="?text@QLabel@@QEBA?AVQString@@XZ")]static extern IntPtr Label(IntPtr o,out IntPtr s);
    [DllImport(W,EntryPoint="?text@QAbstractButton@@QEBA?AVQString@@XZ")]static extern IntPtr Caption(IntPtr o,out IntPtr s);
    [DllImport(W,EntryPoint="?title@QGroupBox@@QEBA?AVQString@@XZ")]static extern IntPtr Group(IntPtr o,out IntPtr s);
    [DllImport(W,EntryPoint="?windowTitle@QWidget@@QEBA?AVQString@@XZ")]static extern IntPtr Title(IntPtr o,out IntPtr s);
    [DllImport(W,EntryPoint="?toolTip@QWidget@@QEBA?AVQString@@XZ")]static extern IntPtr Hint(IntPtr o,out IntPtr s);
    [DllImport(W,EntryPoint="?geometry@QWidget@@QEBAAEBVQRect@@XZ")]static extern IntPtr Rect(IntPtr o);
    [DllImport(W,EntryPoint="?parentWidget@QWidget@@QEBAPEAV1@XZ")]static extern IntPtr Parent(IntPtr o);
    [DllImport(W,EntryPoint="?layout@QWidget@@QEBAPEAVQLayout@@XZ")]static extern IntPtr Layout(IntPtr o);
    [DllImport(W,EntryPoint="?click@QAbstractButton@@QEAAXXZ")]static extern void Click(IntPtr o);
    [DllImport(W,EntryPoint="?grab@QWidget@@QEAA?AVQPixmap@@AEBVQRect@@@Z")]static extern IntPtr Grab(IntPtr o,IntPtr pixmap, [In] int[] rect);
    [DllImport(G,EntryPoint="?save@QPixmap@@QEBA_NAEBVQString@@PEBDH@Z")][return:MarshalAs(UnmanagedType.I1)]static extern bool Save(IntPtr p,ref IntPtr path,IntPtr format,int quality);
    [DllImport(G,EntryPoint="??1QPixmap@@UEAA@XZ")]static extern void Drop(IntPtr p);
    delegate IntPtr Qt(IntPtr o,out IntPtr s);
    static string Text(IntPtr o,Qt fn){
        IntPtr s;fn(o,out s);
        if(s==IntPtr.Zero)return "";
        try{
            int n=Marshal.ReadInt32(s,4);
            if(n<0||n>32768)return "<long>";
            string t=Marshal.PtrToStringUni(new IntPtr(s.ToInt64()+Marshal.ReadInt64(s,16)),n);
            return t.Replace("\r","").Replace("\n"," ").Replace("\t"," ");
        }finally{DisposeString(ref s);}
    }
    static IEnumerable<IntPtr> Kids(IntPtr o) {
        IntPtr p=Children(o); if(p==IntPtr.Zero)yield break;
        IntPtr a=Marshal.ReadIntPtr(p); if(a==IntPtr.Zero)yield break;
        int b=Marshal.ReadInt32(a,8),e=Marshal.ReadInt32(a,12);
        if(b<0||e<b||e-b>20000) throw new Exception("Qt tree bounds");
        for(int j=b;j<e;j++){IntPtr child=Marshal.ReadIntPtr(a,16+j*8);if(child!=IntPtr.Zero)yield return child;}
    }
    static string TypeOf(IntPtr o){
        if(o==IntPtr.Zero)return "-";
        foreach(string c in new[]{"QDockWidget","QToolBar","QToolButton","QCheckBox","QRadioButton","QPushButton","QAbstractButton","QComboBox","QLineEdit","QLabel","QGroupBox","QScrollArea","QTreeWidget","QTreeView","QTabWidget","QStackedWidget","QSplitter","QFrame","QWidget","QVBoxLayout","QHBoxLayout","QBoxLayout","QGridLayout","QFormLayout","QLayout","QAction"})if(Is(o,c))return c;
        return ".";
    }
    static int[] Bounds(IntPtr w){
        var a=new int[4]; Marshal.Copy(Rect(w),a,0,4);a[2]=a[2]-a[0]+1;a[3]=a[3]-a[1]+1;return a;
    }
    static IEnumerable<IntPtr> Walk(IntPtr o){
        yield return o;foreach(var c in Kids(o))foreach(var v in Walk(c))yield return v;
    }
    static void Dump(StreamWriter f,IntPtr o,int depth){
        if(depth>50)return;
        string type=TypeOf(o);
        if(Is(o,"QWidget")){
            string text=Is(o,"QAbstractButton")?Text(o,Caption):Is(o,"QLabel")?Text(o,Label):Is(o,"QGroupBox")?Text(o,Group):Is(o,"QDockWidget")?Text(o,Title):"";
            f.WriteLine(new string(' ',depth*2)+type+" "+Text(o,Name)+" "+(Visible(o)?"+":"-")+(Enabled(o)?"":"!")+" "+string.Join(",",Bounds(o))+" "+TypeOf(Layout(o))+" ["+text+"] "+(Is(o,"QAbstractButton")?Text(o,Hint):""));
        }else if(type.Contains("Layout"))f.WriteLine(new string(' ',depth*2)+type+" "+Text(o,Name));
        foreach(var child in Kids(o))Dump(f,child,depth+1);
    }
    static void Shot(string path,IntPtr o) {
        IntPtr p=Marshal.AllocHGlobal(4096),s;
        Str(out s,path,path.Length);
        try{
           Grab(o,p,new[]{0,0,-2,-2});
           try{if(!Save(p,ref s,IntPtr.Zero,-1))throw new IOException("save image");}
           finally{Drop(p);}
        }finally{DisposeString(ref s);Marshal.FreeHGlobal(p);}
    }
    static Type Product(string type){
        return AppDomain.CurrentDomain.GetAssemblies().Single(x=>x.GetName().Name=="ForgeTools.Editor").GetType("ForgeLink.Editor."+type,true);
    }
    static object Call(string type,string method,params object[] args){
        return Product(type).GetMethod(method,BindingFlags.Static|BindingFlags.NonPublic|BindingFlags.Public).Invoke(null,args);
    }
    static IntPtr Editor(){return (IntPtr)Call("NativeMenu","EditorWindow");}
    static IntPtr Toolbar(string name){
        var path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"Mount and Blade II Bannerlord","Editor Files","Layouts","EditorToolbarLayout.xml");
        return ((Dictionary<string,IntPtr>)Call("NativeToolbarGuard","Resolve",Editor(),path,name=="select_mode_button"))[name];
    }
    string root,task,scene;
    int step;
    bool active;
    DateTime delay;
    void Log(string text){File.AppendAllText(Path.Combine(root,"editor.log"),DateTime.UtcNow.ToString("o")+" "+text+Environment.NewLine);}
    void Wait(int ms){delay=DateTime.UtcNow.AddMilliseconds(ms);}
    protected override void OnSubModuleLoad(){
        base.OnSubModuleLoad();
        root=Environment.GetEnvironmentVariable("PRT_TRIAL_ROOT");
        if(string.IsNullOrEmpty(root)||!String.Equals(Path.Combine(root,"bin","Win64_Shipping_wEditor"),Path.GetFullPath(AppDomain.CurrentDomain.BaseDirectory).TrimEnd('\\'),StringComparison.OrdinalIgnoreCase)||
           !String.Equals(Path.Combine(root,"profile","Documents"),Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),StringComparison.OrdinalIgnoreCase))return;
        task=File.ReadAllText(Path.Combine(root,"product-test.txt")).Trim();
        scene=File.ReadAllLines(Path.Combine(root,"cases.txt"))[0];
        if(!scene.StartsWith("prt_lab_")||!File.Exists(Path.Combine(root,"Modules","PrtLab","SceneObj",scene,"scene.xscene")))throw new InvalidOperationException("Test-only scene missing");
        active=true;Wait(12500);Log("Isolated module initialized "+task);
    }
    protected override void OnApplicationTick(float dt){
        base.OnApplicationTick(dt);
        if(!active||DateTime.UtcNow<delay)return;
        Wait(250);
        try{Next();}
        catch(Exception ex){Log("FAIL "+ex);step=step==89?89:90;}
    }
    void Next(){
        if(task=="apply-mission" || task=="apply-cycle" || task=="apply-control"){
            if(step==60){ObserveMission();return;}
            if(step==64){
                var current=Mission.Current.Scene;
                var camera=current.LastFinalRenderCameraFrame.rotation;
                Log("Photometry camera "+current.LastFinalRenderCameraPosition+" F "+camera.f+" S "+camera.s+" U "+camera.u);
                Utilities.TakeScreenshot(Path.Combine(root,"mission-"+lap+".bmp"));step=65;Wait(1200);return;
            }
            if(step==65){EndTestMission();return;}
        }
        if(step==90 && MBEditor.IsEditModeOn && File.Exists(Path.Combine(root,"Modules","PrtLab","SceneObj","prt_lab_cleanup","scene.xscene"))){
            step=89;
            Utilities.PairSceneNameToModuleName("prt_lab_cleanup","PrtLab");
            Log("Switched to small cleanup scene "+MBTestRun.OpenScene("prt_lab_cleanup")); Wait(4500);return;
        }
        if(step==89 || step==90){step=91;if(MBEditor.IsEditModeOn)Log("Leave "+MBTestRun.LeaveEditMode());Wait(3000);return;}
        if(step==91){if(MBEditor.IsEditModeOn)return;active=false;Utilities.QuitGame();return;}
        if(step==0){
            if(ScreenManager.TopScreen==null)return;
            if(!MBEditor.IsEditModeOn)MBInitialScreenBase.OnEditModeEnterPress();
            step=1;Wait(3200);return;
        }
        if(!MBEditor.IsEditModeOn||MBEditor._editorScene==null)return;
        if(step==1){
            Utilities.PairSceneNameToModuleName(scene,"PrtLab");
            Log("Open "+scene);
            if(!MBTestRun.OpenScene(scene))throw new Exception("open failed");
            step=2;Wait(3200);return;
        }
        if(task=="apply-mission" || task=="apply-control"){MissionRoundTrip();return;}
        if(task=="apply-cycle"){BakeMissionCycle();return;}
        if(MBEditor._editorScene.GetName()!=scene){throw new Exception("scene switch");}
        if(task=="zh-integrated"||task=="zh-external"){TestChinese();return;}
        if(task=="ai-delete"){TestNativeBoxDelete();return;}
        if(task=="winter-native"){NativeComparison();return;}
        if(task=="winter-control"){
            if(AppDomain.CurrentDomain.GetAssemblies().Any(a=>a.GetName().Name.StartsWith("ForgeTools") || a.GetName().Name.StartsWith("ForgeLink")))
                throw new InvalidOperationException("Control must not load ForgeLink");
            Log("Control opened winter scene without ForgeLink, no baking");
            Pass();return;
        }
        if(task=="lighting"){LightComparison();return;}
        if(step==2){
            Log("Scene path "+MBEditor._editorScene.GetModulePath());
            IntPtr button=Toolbar("precomputed_radiance_transfer");
            Log("Switch "+Text(button,Hint)+" "+Enabled(button));
            if(!Enabled(button))throw new Exception("PRT disabled");
            step=3;Click(button); Wait(2000);return;
        }
        if(step==3) {
            var top=Editor();
            if(top==IntPtr.Zero)throw new Exception("no Qt editor");
            if(task=="editdata")LightingGroups();else ExpandBake();
            using(var f=new StreamWriter(Path.Combine(root,"widgets.log")))Dump(f,top,0);
            Log("Widgets recorded");step=4;Wait(1000);return;
        }
        if(step==4){
            foreach(IntPtr d in Kids(Editor()).Where(v=>Is(v,"QDockWidget")&&Visible(v))){
                string name=Text(d,Name);Log("Dock "+name+" "+Text(d,Title));
                if(name=="inspectorDockWidget")Shot(Path.Combine(root,"dock.png"),d);
            }
            if(task=="inspect"||task=="editdata"){Pass();return;}
            step=5;Wait(1000);return;
        }
        Exercise();
    }
    void Pass(){Log("PASS all scenes stayed active after load");step=90;}
    partial void Exercise();
 }
}
