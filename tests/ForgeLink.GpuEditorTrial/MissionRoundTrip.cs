using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;
using Path=System.IO.Path;

namespace PrtLab {
 public partial class Trial {
    DateTime missionDeadline;
    bool missionEnding;
    int lap;
    string PreviewPrt;
    bool PreloadedControl {get{return task=="apply-control" && File.Exists(Path.Combine(root,"preloaded-control.txt"));}}
    string TemporaryScene(string module) {
        return Path.GetFullPath(Path.Combine(root,"Modules",module,"SceneObj","temp_mission_scene"));
    }
    void CheckPreviewRestored() {
        foreach(string module in new[]{"Native","PrtLab"}){
            string file=Path.Combine(TemporaryScene(module),"prt_data.bin");
            if(PreloadedControl && module=="Native")Check(File.Exists(file) && FileDigest(file)==HashOutput(),"Control PRT changed");
            else Check(!File.Exists(file),"Unexpected temporary PRT in "+module);
        }
    }
    void DescribeWeather(string stage,Scene view) {
        int grade=view.GetSceneColorGradeIndex();
        string[] grades=(view.GetAllColorGradeNames()??"").Split(new[]{"*/*"},StringSplitOptions.RemoveEmptyEntries);
        Log("Atmosphere "+stage+" time="+view.TimeOfDay+" indoor="+view.IsAtmosphereIndoor+
            " fog="+view.GetFog()+" snow="+view.GetSnowDensity()+" rain="+view.GetRainDensity()+
            " sun="+view.GetSunDirection()+" grade="+grade+
            " name="+(grade>=0 && grade<grades.Length?grades[grade]:"unknown"));
    }
    delegate void TestTimer(IntPtr hwnd,uint message,UIntPtr id,uint time);
    [DllImport("user32.dll")] static extern UIntPtr SetTimer(IntPtr hwnd,UIntPtr id,uint period,TestTimer fn);
    [DllImport("user32.dll")] static extern bool KillTimer(IntPtr hwnd,UIntPtr id);
    [DllImport(W,EntryPoint="?activeModalWidget@QApplication@@SAPEAVQWidget@@XZ")]static extern IntPtr ActiveTestDialog();
    delegate bool WindowVisitor(IntPtr window,IntPtr data);
    [DllImport("user32.dll")] static extern bool EnumThreadWindows(uint id,WindowVisitor callback,IntPtr data);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport(W,EntryPoint="?find@QWidget@@SAPEAV1@_K@Z")]static extern IntPtr TrialWidget(UIntPtr hwnd);
    static IntPtr ControlStartButton() {
        // No ForgeLink DLL or toolbar helper in the control. Only inspect
        // visible Qt windows on this private process's own editor thread.
        var windows=new System.Collections.Generic.List<IntPtr>();
        EnumThreadWindows(GetCurrentThreadId(),(hwnd,data)=>{windows.Add(hwnd);return true;},IntPtr.Zero);
        return windows.Select(h=>TrialWidget(new UIntPtr(unchecked((ulong)h.ToInt64()))))
            .Where(x=>x!=IntPtr.Zero && Is(x,"QMainWindow") && Visible(x))
            .SelectMany(w=>Walk(w)).Single(x=>Is(x,"QToolButton") && Visible(x) && Text(x,Hint)=="Start Mission (Alt+4)");
    }
    TestTimer saveTimer;
    UIntPtr missionTimer;
    string lastModal;
    void CheckMissionDialog(IntPtr hwnd,uint message,UIntPtr id,uint time) {
        // The test scene omits gameplay extensions. Only handle the specific
        // scene-validation and save dialogs in this private process.
        try {
            IntPtr modal=ActiveTestDialog();
            if(modal==IntPtr.Zero)return;
            string title=Text(modal,Title);
            var labels=Walk(modal).Where(c=>Is(c,"QLabel")).Select(c=>Text(c,Label)).ToArray();
            var buttons=Walk(modal).Where(c=>Is(c,"QPushButton")&&Visible(c)&&Enabled(c)).ToArray();
            string description=title+" "+string.Join(" ",labels)+" ["+string.Join(",",buttons.Select(c=>Text(c,Caption)))+"]";
            if(lastModal!=description){ Log("Private test dialog "+description);lastModal=description; }
            if(!scene.StartsWith("prt_lab_fl_") || !File.Exists(Path.Combine(root,"Modules","PrtLab","SceneObj",scene,"scene.xscene")))return;
            if((title=="错误" || title=="Error") && labels.Contains("There were some errors in the scene. You can view the errors in the Editor Console below. Would you like to continue and try running it anyway?")){
                var ok=buttons.SingleOrDefault(c=>Text(c,Caption)=="OK");
                if(ok!=IntPtr.Zero){Log("Continue scene validation on isolated copy");Click(ok);}
                return;
            }
            if(title!="保存" && title!="Save")return;
            if(!labels.Any(s=>s=="Do you want to save the scene?"||s=="是否保存场景?"||s=="是否保存场景？"))return;
            var accept=buttons.SingleOrDefault(c=>{string t=Text(c,Caption).Replace("&","");return t=="Yes"||t=="是"||t=="是(Y)"||t=="是（Y）";});
            if(accept==IntPtr.Zero)return;
            Log("Confirm save on private copy "+scene);
            Click(accept);
        } catch(Exception e) { Log("Private dialog check "+e.Message); }
    }
    string DescribeMap(Scene current) {
        if(current==null||current.Pointer==UIntPtr.Zero)return "null";
        string name=current.GetName(), path="";
        if(!string.IsNullOrWhiteSpace(name)) Utilities.TryGetFullFilePathOfScene(name,out path);
        return current.Pointer+" name="+name+" module="+current.GetModulePath()+" index="+path;
    }
    void RecordPlace(string stage) {
        var v=MBEditor.GetEditorSceneView();
        Log(stage+" editor "+DescribeMap(MBEditor._editorScene));
        Log(stage+" view "+DescribeMap(v==null||v.Pointer==UIntPtr.Zero?null:v.GetScene()));
    }
    string lastApplied;
    void BakeMissionCycle() {
        if(step==61){MissionRoundTrip();return;}
        var current=MBEditor.GetEditorSceneView().GetScene();
        Check(current!=null && current.GetName()==scene,"Missing current viewport");
        if(step==2 || step==6) {
            if(step==6) {
                RecordPlace("Applied");
                Check(HasFlag(true) && HashOutput()==lastApplied,"PRT changed during one-click application");
                Check(current.Pointer!=openPtr,"No automatic reopen. See product log.");
            }
            if(!Walk(Editor()).Any(x=>Is(x,"QWidget") && Text(x,Name)=="ForgeLink_Prt_panel" && Visible(x)))
                Click(Toolbar("precomputed_radiance_transfer"));
            step=step==2?3:7;Wait(2000);return;
        }
        if(step==3) {
            Check(Visible(Field("panel")) && Enabled(Field("all")),"PRT controls not restored");
            Press(lap==0?"quick":lap==1?"quality":"incremental");
            step=4;Wait(600);return;
        }
        if(step==4) {
            initialLayer=current.GetUpgradeLevelMask();
            BeginBake(lap==0?"single":"all",5);return;
        }
        if(step==5 || step==8) {
            if(step==5 && Visible(Field("cancel"))) {
                var copy=Path.Combine(root,"inputs-"+lap+".json");
                if(!File.Exists(copy)){
                    string input=Directory.GetDirectories(BakeDirectory).Select(d=>Path.Combine(d,"request.json")).SingleOrDefault(File.Exists);
                    if(input!=null && new FileInfo(input).Length>0) {
                        File.Copy(input,copy);
                        foreach(string name in new[]{"terrain.bin","flora.bin","navmesh.bin"}) {
                            string path=Path.Combine(Path.GetDirectoryName(input),name);
                            if(File.Exists(path))Log("Input "+lap+" "+name+" "+FileDigest(path));
                        }
                    }
                }
            }
            if(!Finished(step==8?"已复用缓存":lap==2?"重算":"已烘焙"))return;
            string hash=HashOutput();
            if(lap==1)Check(hash!=lastApplied,"No lighting change after selecting Quality");
            if(lap==2 && step==5) {
                // An actual engine save can change geometry or terrain. Cache
                // reuse is mandatory on the immediately repeated identical job.
                relightHash=hash;
                BeginBake("all",8);return;
            }
            if(step==8)Check(hash==relightHash && Status().Contains("重算 0/"),"Cache reuse changed PRT");
            lastApplied=hash;
            Check(HasFlag(true) && !Visible(Field("confirmReload")) &&
                Text(Field("reload"),Caption).StartsWith("应用光照"),"Missing direct apply");
            Log("One click lap "+lap+" PRT "+hash);
            Shot(Path.Combine(root,"ready-"+lap+".png"),Dock());
            openPtr=current.Pointer;
            Press("reload");step=6;Wait(4500);return;
        }
        if(step==7) {
            Log("Application result "+Status());
            Check(Status().Contains("已保存并重开地图") && !Visible(Field("confirmReload")),"One-click application failed");
            Check(Enabled(Field("all")) && Enabled(Field("single")),"Next bake still locked");
            Shot(Path.Combine(root,"applied-"+lap+".png"),Dock());
            step=6;MissionRoundTrip();return;
        }
        throw new InvalidOperationException("Unexpected cycle step "+step);
    }
    void MissionRoundTrip() {
        if(step==2 || step==6) {
            Check(MBEditor.GetEditorSceneView().GetScene().GetName()==scene && HasFlag(true) && File.Exists(Output),"Mission needs a saved, lit private scene");
            CheckPreviewRestored();
            DescribeWeather("editor",MBEditor.GetEditorSceneView().GetScene());
            missionEnding=false;
            RecordPlace("Before");
            quickHash=HashOutput();
            step=60;
            missionDeadline=DateTime.UtcNow.AddSeconds(85);
            IntPtr start=task=="apply-control"?ControlStartButton():Toolbar("start_mission_button");
            Check(start!=IntPtr.Zero && Enabled(start),"Test mission button is unavailable");
            Log("Triggering editor mission "+Text(start,Hint));
            saveTimer=CheckMissionDialog;
            missionTimer=SetTimer(IntPtr.Zero,UIntPtr.Zero,400,saveTimer);
            Check(missionTimer!=UIntPtr.Zero,"No test dialog timer");
            Click(start);
            Log("Mission button returned");
            Wait(350);
            return;
        }
        if(step==61) {
            RecordPlace("After");
            Check(quickHash==HashOutput(),"Mission changed source PRT");
            CheckPreviewRestored();
            Check(!MBEditor.IsEditorMissionOn() && MBEditor.GetEditorSceneView().GetScene().GetName()==scene,"Mission didn't return to editor");
            if(task=="apply-cycle" && ++lap<3){step=2;Wait(500);return;}
            Pass();return;
        }
        throw new InvalidOperationException("Unexpected mission step "+step);
    }
    void ObserveMission() {
        if(lastMissionTrace<DateTime.UtcNow){
            lastMissionTrace=DateTime.UtcNow.AddSeconds(5);
            Log("Mission stage edit="+MBEditor.IsEditModeOn+" playing="+MBEditor.IsEditorMissionOn()+" current="+(Mission.Current==null?"null":Mission.Current.CurrentState.ToString()));
        }
        if(DateTime.UtcNow>missionDeadline)throw new TimeoutException("No mission return");
        var m=Mission.Current;
        if(!missionEnding && m!=null && m.CurrentState==Mission.State.Continuing) {
            if(missionTimer!=UIntPtr.Zero){ KillTimer(IntPtr.Zero,missionTimer); missionTimer=UIntPtr.Zero; GC.KeepAlive(saveTimer); }
            Log("Loaded mission "+m.SceneName+" live="+DescribeMap(m.Scene));
            Check(m.SceneName=="temp_mission_scene" && m.Scene.GetName()==m.SceneName,"Mission loaded a different map");
            string liveModule=m.Scene.GetModulePath().Replace('\\','/').TrimEnd('/');
            string folder=new[]{"Native","PrtLab"}.Single(x=>String.Equals(liveModule,"$BASE/Modules/"+x,StringComparison.OrdinalIgnoreCase));
            string expected=Path.Combine(root,"expected-preview-module.txt");
            if(File.Exists(expected))Check(File.ReadAllText(expected).Trim()==folder,"Mission not using expected module "+folder);
            PreviewPrt=Path.Combine(TemporaryScene(folder),"prt_data.bin");
            string actual;
            Check(Utilities.TryGetFullFilePathOfScene(m.SceneName,out actual),"Mission missing from scene index");
            string liveXml=Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,actual));
            string loadedXml=Path.Combine(Path.GetDirectoryName(PreviewPrt),"scene.xscene");
            if(!String.Equals(liveXml,loadedXml,StringComparison.OrdinalIgnoreCase))Log("Stale scene index "+liveXml+" actual "+loadedXml);
            liveXml=loadedXml;
            foreach(string other in new[]{"Native","PrtLab"}.Where(x=>x!=folder))
                Check(!File.Exists(Path.Combine(TemporaryScene(other),"prt_data.bin")),"Lit the unselected module "+other);
            Check(File.ReadLines(liveXml).First(x=>x.Contains("gi_data_exists")).Contains("value=\"true\""),"Mission GI disabled");
            string atmosphere=Path.Combine(Path.GetDirectoryName(liveXml),"atmosphere.xml");
            string saved=Path.Combine(Path.GetDirectoryName(Output),"atmosphere.xml");
            Check(File.Exists(atmosphere) && FileDigest(atmosphere)==FileDigest(saved),"Mission did not preserve saved atmosphere");
            Log("Verified live mission atmosphere "+FileDigest(atmosphere));
            DescribeWeather("mission",m.Scene);
            if(task=="apply-control") {
                Check(!AppDomain.CurrentDomain.GetAssemblies().Any(a=>a.GetName().Name.StartsWith("ForgeTools") || a.GetName().Name.StartsWith("ForgeLink")),"Control loaded ForgeLink");
                if(PreloadedControl) {
                    Check(File.Exists(PreviewPrt) && FileDigest(PreviewPrt)==quickHash,"Control did not keep the preloaded PRT");
                    Log("Control without ForgeLink, preloaded PRT "+quickHash);
                }else{
                    Check(!File.Exists(PreviewPrt),"Control unexpectedly has a runtime PRT");
                    Log("Control without ForgeLink or temporary PRT, source "+quickHash);
                }
            }else{
                Check(File.Exists(PreviewPrt) && FileDigest(PreviewPrt)==quickHash,"Mission PRT missing or obsolete");
                Log("Verified live mission PRT "+quickHash);
            }
            step=64;Wait(3200);return;
        }
        if(missionEnding && m==null && MBEditor.IsEditModeOn && MBEditor._editorScene!=null) {
            step=61;Wait(2100);
        }
    }
    DateTime lastMissionTrace;
    void EndTestMission() {
        var m=Mission.Current;
        if(m==null)throw new InvalidOperationException("Mission already ended");
        Log("Ending isolated mission "+m.SceneName);
        missionEnding=true;step=60;
        // The editor leaves through its own mission controller. EndMission
        // alone leaves the managed "playing" flag set after the map returns.
        MBEditor.LeaveEditMissionMode();
    }
 }
}
