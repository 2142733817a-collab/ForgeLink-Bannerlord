using System;
using System.IO;
using TaleWorlds.Engine;
using TaleWorlds.MountAndBlade;
using Vec3=TaleWorlds.Library.Vec3;
using Path=System.IO.Path;

namespace PrtLab {
 public partial class Trial {
    Vec3 sun;
    string originalPrt;
    int hideAttempts;
    void Snap(string name){
        var s=MBEditor._editorScene;
        Log(name+" camera "+s.LastFinalRenderCameraPosition+" back "+s.LastFinalRenderCameraFrame.rotation.u+" sun "+s.GetSunDirection());
        Check((sun-s.GetSunDirection()).Length<.0001f,"Shadow switch changed sun direction");
        Check(originalPrt==(File.Exists(Output)?HashOutput():"-"),"View switch changed PRT");
        Utilities.TakeScreenshot(Path.Combine(root,name+".bmp"));
    }
    void SunChecks(){
        var s=MBEditor._editorScene;
        if(step==5 && MBEditor.HelpersEnabled() && hideAttempts<2){
            ViewSize(Editor(),1580,950);
            HideHelpers();hideAttempts++;step=80;Wait(175);return;
        }
        if(step==80){if(hidingHelpers){HelperKey(false);hidingHelpers=false;}step=5;Wait(500);return;}
        switch(step++){
            case 5:
                sun=s.GetSunDirection();
                originalPrt=File.Exists(Output)?HashOutput():"-";
                Log("Sun "+sun+" indoor "+s.IsAtmosphereIndoor+" camera "+s.LastFinalRenderCameraPosition);
                MBEditor.GetEditorSceneView().SetAcceptGlobalDebugRenderObjects(false);
                Log("Helper overlays "+MBEditor.HelpersEnabled());
                var target=new Vec3(217f,189f,0.2f);
                MBEditor.ApplyDeltaToEditorCamera(target+s.LastFinalRenderCameraFrame.rotation.u*9f-s.LastFinalRenderCameraPosition);
                Press("shadowOn");Wait(3200);return;
            case 6:Check(Status().Contains("实时阴影已开启"),Status());Snap("sun-before");Wait(1400);return;
            case 7:Press("shadowOff");Wait(2000);return;
            case 8:Check(Status().Contains("实时阴影已隐藏"),Status());Snap("sun-off");Wait(1400);return;
            case 9:Press("shadowOn");Wait(2000);return;
            case 10:Check(Status().Contains("实时阴影已开启"),Status());Snap("sun-on");Wait(1400);return;
            case 11:
                Shot(Path.Combine(root,"shadow-panel.png"),Dock());
                if(task=="sun-save"){task="save";step=5;Wait(750);return;}
                Pass();return;
            default:throw new Exception("Sun stage");
        }
    }
 }
}
