using System;
using System.Collections;
using System.IO;
using DarwinPark.Core;
using DarwinPark.Planet;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine.Rendering;
using DarwinPark.UI;
using UnityEngine;
using static UnityEngine.Object;
namespace DarwinPark.EditorTools
{
    // ★ 新增：星球固定在左侧，逐帧拍摄真实太阳盘绕行和同步移动的昼夜边缘。
    [InitializeOnLoad] public sealed class MainMenuBackgroundRecorder
    {
        private static MainMenuBackgroundRecorder _active;
        public int width=1920,height=1080,fps=24,seconds=12;
        private const string BatchKey="DarwinPark.MainMenuRecording";
        private static double _loadDeadline;
        private static bool _creating;
        static MainMenuBackgroundRecorder(){EditorApplication.update+=PollBatch;}
        public static void RunBatch()
        {
            Application.runInBackground=true;
            SessionState.SetBool(BatchKey,true);
            EditorSceneManager.OpenScene("Assets/Scenes/SampleScene.unity");
            EditorApplication.EnterPlaymode();
        }
        private static void PollBatch()
        {
            if(!Application.isPlaying||!SessionState.GetBool(BatchKey,false))return;
            var session=FindFirstObjectByType<WorldSessionManager>();
            if(session==null)return;
            if(!_creating)
            {
                _creating=true;
                _loadDeadline=EditorApplication.timeSinceStartup+120;
                session.Create("菜单录制",17395,.5f,18,55);
            }
            else if(!session.Busy&&WorldRuntimeGate.Ready)
            {
                SessionState.SetBool(BatchKey,false);
                Record();
            }
            else if(EditorApplication.timeSinceStartup>_loadDeadline)EditorApplication.Exit(1);
        }
        public float cameraDistance=1350,planetViewportX=.31f,solarOrbitRadius=540,solarOrbitTilt=38,solarStartAngle=135;
        private Camera _camera;private OrbitCamera _orbit;private bool _orbitEnabled,_hud,_worldHud,_blocked;
        private Vector3 _position;private Quaternion _rotation,_planetRotation;private Transform _planet;private SunSystem _sun;
        private float _sunAngle,_aspect;private bool _running;private RenderTexture _target;private Texture2D _frame;private System.Diagnostics.Process _encoder;
        [MenuItem("Tools/Darwin Park/Record Menu Background %&F7")]
        public static void Record()
        {
            if(!Application.isPlaying||FindFirstObjectByType<PlanetTerrainMeshBuilder>()?.Data==null){Debug.LogError("请先加载一个世界");return;}
            if(_active!=null)return;
            _active=new MainMenuBackgroundRecorder();
            FindFirstObjectByType<DarwinPark.UI.WorldSessionManager>().StartCoroutine(RecordFrames());
        }
        private static IEnumerator RecordFrames()
        {
            var recorder=_active;
            var operation=recorder.Capture();
            while(true)
            {
                bool next;object current=null;
                try{next=operation.MoveNext();if(next)current=operation.Current;}
                catch(Exception ex){Debug.LogException(ex);recorder.Cleanup();_active=null;if(Application.isBatchMode)EditorApplication.Exit(1);yield break;}
                if(!next)break;yield return current;
            }
            recorder.Cleanup();_active=null;Debug.Log("[MenuRecording] PASS: 预录背景完成");if(Application.isBatchMode)EditorApplication.Exit(0);
        }
        private IEnumerator Capture()
        {
            _camera=Camera.main;_orbit=_camera.GetComponent<OrbitCamera>();_orbitEnabled=_orbit.enabled;_orbit.enabled=false;
            _position=_camera.transform.position;_rotation=_camera.transform.rotation;_aspect=_camera.aspect;
            _planet=FindFirstObjectByType<PlanetTerrainMeshBuilder>().transform;_planetRotation=_planet.rotation;
            _sun=FindFirstObjectByType<SunSystem>();_sunAngle=_sun.OrbitAngle;
            var root=ServiceLocator.Get<UIRoot>();_hud=root.MainCanvas.enabled;_worldHud=root.WorldCanvas.enabled;root.MainCanvas.enabled=false;root.WorldCanvas.enabled=false;
            _blocked=GameInputGate.Blocked;GameInputGate.Blocked=true;WorldRuntimeGate.Recording=true;var clock=ServiceLocator.Get<SimulationClock>();_running=clock.IsRunning;clock.Pause();
            _camera.transform.position=_planet.position+new Vector3(0,.72f,-1).normalized*cameraDistance;
            _camera.transform.LookAt(_planet.position);
            // ★ 适配：使用真实游戏相机超采样，缩至 1080p 前滤掉地形、行星轮廓与星点的锯齿。
            int renderWidth=width*4/3,renderHeight=height*4/3;
            _camera.aspect=width/(float)height;
            // ★ 适配：沿相机横轴移动构图，保证星球和太阳轨道处在菜单按钮左侧。
            float halfWidth=cameraDistance*Mathf.Tan(_camera.fieldOfView*.5f*Mathf.Deg2Rad)*_camera.aspect;
            _camera.transform.position+=_camera.transform.right*((.5f-planetViewportX)*2*halfWidth);
            Vector3 orbitRight=_camera.transform.right;
            Vector3 orbitUp=Quaternion.AngleAxis(solarOrbitTilt,orbitRight)*_camera.transform.up;
            _target=new RenderTexture(renderWidth,renderHeight,24,RenderTextureFormat.ARGB32);
            _target.Create();
            _frame=new Texture2D(renderWidth,renderHeight,TextureFormat.RGB24,false);
            var request=new RenderPipeline.StandardRequest{destination=_target};
            if(!RenderPipeline.SupportsRenderRequest(_camera,request))throw new InvalidOperationException("游戏相机不支持渲染录制");
            var buffer=new byte[renderWidth*renderHeight*3];
            string folder=Path.Combine(Application.streamingAssetsPath,"Menu");
            Directory.CreateDirectory(folder);
            string output=Path.Combine(folder,"earth-orbit.recording.webm");
            string recording=Path.Combine("Artifacts","WorldFlowReview","recording.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(recording));
            var args=$"-y -hide_banner -loglevel error -f rawvideo -pixel_format rgb24 -video_size {renderWidth}x{renderHeight} -framerate {fps} -i - -an -vf vflip,scale={width}:{height}:flags=lanczos -c:v libvpx -deadline good -cpu-used 3 -threads 6 -crf 10 -b:v 9M -g {fps*2} -pix_fmt yuv420p -color_primaries bt709 -color_trc bt709 -colorspace bt709 \"{output}\"";
            _encoder=new System.Diagnostics.Process{StartInfo=new System.Diagnostics.ProcessStartInfo("ffmpeg",args){UseShellExecute=false,CreateNoWindow=true,RedirectStandardInput=true}};
            _encoder.Start();
            int frames=fps*seconds;
            for(int i=0;i<frames;i++)
            {
                float angle=(solarStartAngle+360f*i/frames)*Mathf.Deg2Rad;
                yield return null;
                // ★ 修复（防Bug回归）：在模拟更新后锁住星球姿态，并使用同一太阳位置驱动光盘和光照。
                _planet.rotation=_planetRotation;
                _sun.ApplyCapturePose(solarOrbitRadius*(Mathf.Cos(angle)*orbitRight+Mathf.Sin(angle)*orbitUp));
                var previousActive=RenderTexture.active;
                try
                {
                    RenderPipeline.SubmitRenderRequest(_camera,request);
                    RenderTexture.active=_target;
                    _frame.ReadPixels(new Rect(0,0,renderWidth,renderHeight),0,0,false);
                    _frame.GetRawTextureData<byte>().CopyTo(buffer);
                    _encoder.StandardInput.BaseStream.Write(buffer,0,buffer.Length);
                    if(i==0)File.WriteAllBytes(Path.Combine(folder,"earth-orbit.recording.jpg"),_frame.EncodeToJPG(96));
                }
                finally{RenderTexture.active=previousActive;}
                if(i%fps==0)File.WriteAllText(recording,$"{i}/{frames}");
            }
            _encoder.StandardInput.Close();
            while(!_encoder.HasExited)yield return null;
            if(_encoder.ExitCode!=0)throw new InvalidOperationException("背景视频编码失败");
            File.Copy(output,Path.Combine(folder,"earth-orbit.webm"),true);
            File.Copy(Path.Combine(folder,"earth-orbit.recording.jpg"),Path.Combine(folder,"earth-orbit.jpg"),true);
            File.Delete(output);
            File.Delete(Path.Combine(folder,"earth-orbit.recording.jpg"));
            File.WriteAllText(recording,$"PASS: {width}x{height}, {fps}fps, {seconds}s; fixed planet at x={planetViewportX:F2}, solar orbit=360°");
            AssetDatabase.Refresh();
        }
        private void Cleanup()
        {
            if(_encoder!=null){if(!_encoder.HasExited)_encoder.StandardInput.Close();_encoder.Dispose();_encoder=null;}
            if(_camera!=null){_camera.aspect=_aspect;_camera.transform.SetPositionAndRotation(_position,_rotation);}if(_orbit!=null)_orbit.enabled=_orbitEnabled;
            if(_planet!=null)_planet.rotation=_planetRotation;
            if(_sun!=null){_sun.OrbitAngle=_sunAngle;_sun.RestoreCapturePose();}
            if(ServiceLocator.TryGet<UIRoot>(out var root)){root.MainCanvas.enabled=_hud;root.WorldCanvas.enabled=_worldHud;}
            WorldRuntimeGate.Recording=false;GameInputGate.Blocked=_blocked;
            if(_running&&ServiceLocator.TryGet<SimulationClock>(out var clock))clock.Play();
            if(_target!=null){_target.Release();Destroy(_target);}if(_frame!=null)Destroy(_frame);
        }

    }
}
