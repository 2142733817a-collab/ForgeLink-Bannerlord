using System;
using System.IO;
using System.Linq;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;
using Vec3=TaleWorlds.Library.Vec3;
using Path=System.IO.Path;

namespace PrtLab {
 public partial class Trial {
    string LightingFile{get{return Path.Combine(Path.GetDirectoryName(Output),"scene.xscene");}}
    void PrintSceneFiles(string label){
        string actual;
        Utilities.TryGetFullFilePathOfScene(scene,out actual);
        Log(label+" "+actual+" "+MBEditor._editorScene.Pointer+" "+File.GetLastWriteTimeUtc(LightingFile).Ticks+" "+
            File.ReadLines(LightingFile).First(x=>x.Contains("gi_data_exists")).Trim()+" "+(File.Exists(Output)?HashOutput():"-"));
    }
    void ProbeSaving(){
        switch(step++){
            case 5:
                PrintSceneFiles("Opened");
                var s=MBEditor._editorScene;
                MBEditor.ApplyDeltaToEditorCamera(lightingEyes[1]-s.LastFinalRenderCameraPosition);
                HideHelpers();Wait(350);return;
            case 6:
                if(hidingHelpers){HelperKey(false);hidingHelpers=false;}
                Wait(2400);return;
            case 7:
                Log("Helpers "+MBEditor.HelpersEnabled());
                Utilities.TakeScreenshot(Path.Combine(root,"old-view.bmp"));Wait(900);return;
            case 8:
                PrintSceneFiles("Before");
                Log("Native save returned "+MBTestRun.SaveScene());
                PrintSceneFiles("Immediate");
                Wait(3800);return;
            case 9:
                PrintSceneFiles("After");
                Utilities.TakeScreenshot(Path.Combine(root,"saved-view.bmp"));Wait(900);return;
            case 10:
                Check(MBTestRun.OpenScene(scene),"Open saved copy");
                PrintSceneFiles("Reopened");
                Wait(4500);return;
            case 11:
                PrintSceneFiles("Settled");
                Log("Camera "+MBEditor._editorScene.LastFinalRenderCameraPosition+" helpers "+MBEditor.HelpersEnabled());
                Utilities.TakeScreenshot(Path.Combine(root,"loaded-view.bmp"));Wait(1100);return;
            case 12:
                // Release the large scene before leaving the disposable editor.
                Pass();return;
        }
    }
    int lightingIndex,lightingPhoto;
    void NativeComparison(){
        var current=MBEditor._editorScene;
        var label=lightingIndex==0?"baked":lightingIndex==1?"empty":"repeat";
        switch(step){
            case 2:
                Check(!AppDomain.CurrentDomain.GetAssemblies().Any(a=>a.GetName().Name.StartsWith("ForgeTools") || a.GetName().Name.StartsWith("ForgeLink")),"Loaded ForgeLink");
                Check(!File.Exists(EditPath),"Local PRT5 exists");
                Check(File.Exists(Output)==(lightingIndex!=1)&&HasFlag(lightingIndex!=1),"Unexpected GI state");
                PrintSceneFiles("Native viewer, no ForgeLink and no PRT5, "+label);
                MBEditor.GetEditorSceneView().SetAcceptGlobalDebugRenderObjects(false);
                step=3;Wait(1800);return;
            case 3:
                MBEditor.ApplyDeltaToEditorCamera(lightingEyes[1]-current.LastFinalRenderCameraPosition);
                step=4;Wait(4000);return;
            case 4:
                Photo(label);step=5;Wait(1800);return;
            case 5:
                if(++lightingIndex==3){Pass();return;}
                scene=File.ReadAllLines(Path.Combine(root,"cases.txt"))[lightingIndex%2];
                Utilities.PairSceneNameToModuleName(scene,"PrtLab");
                if(!MBTestRun.OpenScene(scene))throw new Exception("Reopening native file");
                step=2;Wait(3800);return;
        }
    }
    readonly Vec3[] lightingEyes={
        new Vec3(345.044f,421.053f,156.283f),
        new Vec3(566.827f,571.87f,153.59f),
        new Vec3(567.5f,573f,152.2f),
        new Vec3(566.83f,571.87f,168.5f)
    };
    void LightingGroups(){
        foreach(var w in Walk(Dock()).Where(o=>Is(o,"QWidget") && Text(o,Name)=="title_widget").ToArray()){
            var label=Kids(w).FirstOrDefault(c=>Is(c,"QLabel")&&Text(c,Name)=="title_label");
            if(label==IntPtr.Zero)continue;
            string title=Text(label,Label).Replace("<b>","").Replace("</b>","").Trim();
            if(title=="General Info"||title=="常规信息"||title=="Save-Load")
                Click(Kids(w).Single(x=>Is(x,"QPushButton")&&Text(x,Name)=="title_button"));
        }
    }
    void LightComparison(){
        var state=MBEditor._editorScene;
        switch(step){
            case 2:
                Log("Lighting "+scene+" PRT "+(File.Exists(Output)?HashOutput():"none")+" start "+
                    state.LastFinalRenderCameraPosition+" sun "+state.GetSunDirection());
                if(lightingIndex==0)ViewSize(Editor(),1540,910);
                step=3;Wait(1000);return;
            case 3:
                if(MBEditor.HelpersEnabled())HideHelpers();
                step=4;Wait(300);return;
            case 4:
                if(hidingHelpers){HelperKey(false);hidingHelpers=false;}
                MBEditor.GetEditorSceneView().SetAcceptGlobalDebugRenderObjects(false);
                Log("Helpers "+MBEditor.HelpersEnabled());
                step=5;Wait(1000);return;
            case 5:
                MBEditor.ApplyDeltaToEditorCamera(lightingEyes[lightingPhoto]-state.LastFinalRenderCameraPosition);
                step=6;Wait(3100);return;
            case 6:case 7:
                var name=scene+"_"+lightingPhoto+"_"+(step-6);
                Log("Picture "+name+" at "+state.LastFinalRenderCameraPosition+" back "+state.LastFinalRenderCameraFrame.rotation.u);
                Utilities.TakeScreenshot(Path.Combine(root,name+".bmp"));
                step++;Wait(1250);return;
            case 8:
                if(++lightingPhoto<lightingEyes.Length){step=5;return;}
                Click(Toolbar("precomputed_radiance_transfer"));step=9;Wait(1250);return;
            case 9:
                LightingGroups();step=10;Wait(1200);return;
            case 10:
                using(var output=new StreamWriter(Path.Combine(root,scene+"-prt.log")))Dump(output,Dock(),0);
                Shot(Path.Combine(root,scene+"-prt.png"),Dock());
                var scenes=File.ReadAllLines(Path.Combine(root,"cases.txt"));
                if(++lightingIndex==scenes.Length){Pass();return;}
                Click(Walk(Editor()).First(x=>Is(x,"QToolButton")&&(Text(x,Hint)=="Select Entities"||Text(x,Hint)=="选择实体")&&Visible(x)));
                step=11;Wait(700);return;
            case 11:
                scene=File.ReadAllLines(Path.Combine(root,"cases.txt"))[lightingIndex];
                Check(scene.StartsWith("prt_lab_"),"Not an isolated scene");
                lightingPhoto=0;step=1;Wait(500);return;
        }
    }
 }
}
