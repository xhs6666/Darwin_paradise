using System.Collections.Generic;
using System.Globalization;
using DarwinPark.Core;
using DarwinPark.Planet;
using UnityEngine;
using UnityEngine.UI;

namespace DarwinPark.UI
{
    // ★ 新增：范围、形状与持续时间保留在面板，确认前只显示预览，不修改世界。
    [DefaultExecutionOrder(100)]
    public sealed class WeatherDisasterPanel : MonoBehaviour
    {
        private static readonly string[] Shapes={"圆形","椭圆","路径"};
        private readonly List<Vector3> _points=new();
        private readonly Vector3[] _outline=new Vector3[65];
        private WeatherDisasterSettings _settings;
        private DisasterWeather? _placement;
        private CatastrophicDisasterKind? _catastrophicPlacement;
        private bool _drawingPath,_pathFixed;
        private Button _rain,_snow,_meteor,_volcano,_heatwave,_coldSnap,_confirm;
        private Button _sizeButton,_shapeButton,_durationButton;
        private RectTransform _popup;
        private Button _popupOwner;
        private Text _status;
        private int _radius=1,_shape,_startFrame;
        private float _days,_angle;
        private LineRenderer _preview;
        private Material _previewMaterial;
        private PlanetTerrainMeshBuilder _planet;
        private Texture2D _penCursor;
        private bool _penVisible;
        private int _shownCount=-1,_shownCatCount=-1;
        private bool _shownOnline,_shownSandbox=true;

        public void Build()
        {
            _settings=WeatherDisasters.Settings;
            _radius=Mathf.Min(_radius,_settings.areaPercent.Length-1);
            _days=_settings.durationDays[Mathf.Min(1,_settings.durationDays.Length-1)];
            _sizeButton=ButtonAt("DisasterSize","",18,123,ChooseSize);
            _shapeButton=ButtonAt("DisasterShape","",18,45,ChooseShape);
            UIFactory.CreateDivider(transform,105);
            _durationButton=ButtonAt("DisasterDuration","",123,84,ChooseDuration);
            UIFactory.CreateDivider(transform,210);
            _rain=ButtonAt("DisasterRain","暴雨",229,132,()=>Begin(DisasterWeather.Rain),70,56);
            _snow=ButtonAt("DisasterSnow","降雪",309,132,()=>Begin(DisasterWeather.Snow),70,56);
            _meteor=ButtonAt("DisasterMeteor","陨石",389,132,()=>BeginCatastrophic(CatastrophicDisasterKind.Meteor),70,56);
            _volcano=ButtonAt("DisasterVolcano","火山\n喷发",469,132,()=>BeginCatastrophic(CatastrophicDisasterKind.Volcano),70,56);
            _heatwave=ButtonAt("DisasterHeatwave","气温\n骤升",229,70,()=>TriggerGlobalTemp(CatastrophicDisasterKind.Heatwave),70,56);
            _coldSnap=ButtonAt("DisasterColdSnap","气温\n骤降",309,70,()=>TriggerGlobalTemp(CatastrophicDisasterKind.ColdSnap),70,56);
            _confirm=ButtonAt("DisasterConfirmPath","闭合路径",389,70,Confirm,70,56);
            _status=UIFactory.NewText("DisasterStatus",transform,"",13);
            Place(_status.rectTransform,229,18,320,26);
            UpdateLabels();
            ReadyText();
        }

        private Button ButtonAt(string id,string label,float x,float y,System.Action action,float width=70,float height=70)
        {
            var button=UIFactory.NewButton(id,transform,"",action,new Vector2(width,height));
            Place((RectTransform)button.transform,x,y,width,height);
            var text=UIFactory.NewText("Label",button.transform,label,14,TextAnchor.MiddleCenter);
            UIFactory.Stretch(text.rectTransform,4,4);
            return button;
        }

        private void UpdateLabels()
        {
            _sizeButton.GetComponentInChildren<Text>().text=_shape==(int)DisasterShape.Path?"范围\n随路径":$"范围\n{_settings.areaPercent[_radius]:0.##}%";
            _shapeButton.GetComponentInChildren<Text>().text="形状\n"+Shapes[_shape];
            _durationButton.GetComponentInChildren<Text>().text=$"持续\n{_days:0.##} 天";
            _angle=WeatherDisasters.RadiusForArea((DisasterShape)_shape,_settings.areaPercent[_radius]);
        }

        private void ChooseSize()
        {
            if(!ToggleList(_sizeButton,18,_settings.areaPercent.Length))return;
            for(int i=0;i<_settings.areaPercent.Length;i++)
            {
                int index=i;
                Option(i,$"星球表面 {_settings.areaPercent[i]:0.##}%",()=>{_radius=index;UpdateLabels();});
            }
        }

        private void ChooseShape()
        {
            if(!ToggleList(_shapeButton,18,Shapes.Length))return;
            for(int i=0;i<Shapes.Length;i++)
            {
                int index=i;
                Option(i,Shapes[i],()=>
                {
                    Cancel();
                    _shape=index;
                    UpdateLabels();
                    if(_shape==(int)DisasterShape.Path&&CanEdit)StartPath();
                });
            }
        }

        private void ChooseDuration()
        {
            if(!ToggleList(_durationButton,123,_settings.durationDays.Length+1))return;
            for(int i=0;i<_settings.durationDays.Length;i++)
            {
                float value=_settings.durationDays[i];
                Option(i,$"{value:0.##} 游戏天",()=>{_days=value;UpdateLabels();});
            }
            var custom=UIFactory.NewButton("CustomDuration",_popup,"自定义…",OpenCustom,new Vector2(168,29));
            Place((RectTransform)custom.transform,6,20,168,29);
        }

        private void OpenCustom()
        {
            OpenList(123,3);
            _popupOwner=_durationButton;
            var field=UIFactory.NewRect("DurationDays",_popup,typeof(Image),typeof(InputField)).GetComponent<InputField>();
            Place((RectTransform)field.transform,6,80,168,29);
            var input=UIFactory.NewText("Value",field.transform,"",15);
            UIFactory.Stretch(input.rectTransform,7,3);
            field.textComponent=input;
            field.contentType=InputField.ContentType.DecimalNumber;
            field.text=_days.ToString("0.##",CultureInfo.InvariantCulture);
            var error=UIFactory.NewText("Range",_popup,$"输入 0.01–{_settings.maximumCustomDays:0} 游戏天",13,TextAnchor.MiddleCenter);
            Place(error.rectTransform,6,50,168,24);
            var save=UIFactory.NewButton("ApplyDuration",_popup,"确定",()=>
            {
                if(!float.TryParse(field.text,NumberStyles.Float,CultureInfo.InvariantCulture,out float value)||
                    !float.IsFinite(value)||value<.01f||value>_settings.maximumCustomDays)
                {
                    error.color=UIVisualTheme.Text;
                    error.text="请输入范围内的天数";
                    return;
                }
                _days=value;
                UpdateLabels();
                CloseList();
            },new Vector2(168,29));
            Place((RectTransform)save.transform,6,20,168,29);
            field.ActivateInputField();
        }

        private void OpenList(float x,int rows)
        {
            CloseList();
            var go=UIFactory.NewRect("DisasterOptions",transform,typeof(Image));
            UIVisualTheme.Paint(go.GetComponent<Image>());
            _popup=(RectTransform)go.transform;
            float height=rows*32+10;
            Place(_popup,x,166+height*.5f,180,height);
        }

        private bool ToggleList(Button owner,float x,int rows)
        {
            // ★ 修复：同一按钮再次点击收起列表。更换按钮则关闭旧列表并打开新列表。
            if(_popupOwner==owner){CloseList();return false;}
            OpenList(x,rows);
            _popupOwner=owner;
            return true;
        }

        private void Option(int index,string label,System.Action choose)
        {
            var button=UIFactory.NewButton("Option"+index,_popup,label,()=>
            {
                CloseList();
                choose();
            },new Vector2(168,29));
            Place((RectTransform)button.transform,6,_popup.rect.height-21-index*32,168,29);
        }

        private void CloseList()
        {
            if(_popup==null)return;
            _popup.gameObject.SetActive(false);
            Destroy(_popup.gameObject);
            _popup=null;
            _popupOwner=null;
        }

        internal bool DismissActiveControls()
        {
            if(_popup!=null){CloseList();return true;}
            if(!_placement.HasValue&&!_catastrophicPlacement.HasValue&&!_drawingPath&&!_pathFixed)return false;
            Cancel();
            return true;
        }

        private static void Place(RectTransform rect,float x,float y,float width,float height)
        {
            rect.anchorMin=rect.anchorMax=new Vector2(0,0);
            rect.pivot=new Vector2(0,.5f);
            rect.anchoredPosition=new Vector2(x,y);
            rect.sizeDelta=new Vector2(width,height);
        }

        private bool CanEdit=>WorldRuntimeGate.Ready&&!WorldRuntimeGate.Loading&&WorldAuthority.CanSandboxEdit&&!WorldAuthority.Online;

        private void Begin(DisasterWeather weather)
        {
            if(!CanEdit||GameInputGate.Blocked)return;
            CloseList();
            _catastrophicPlacement=null;
            if(_shape==(int)DisasterShape.Path)
            {
                if(_pathFixed)
                {
                    _placement=weather;
                    Confirm();
                }
                else
                {
                    if(!_drawingPath)StartPath();
                    _placement=weather;
                    _status.text="左键加点，至少三个点后点「闭合路径」投放。";
                }
                return;
            }
            Cancel();
            _placement=weather;
            StartPicking();
            _status.text="在星球上点击投放。右键或 Esc 取消。";
        }

        private void BeginCatastrophic(CatastrophicDisasterKind kind)
        {
            if(!CanEdit||GameInputGate.Blocked)return;
            Cancel();
            _catastrophicPlacement=kind;
            StartPicking();
            string label=CatastrophicDisasters.KindLabel(kind);
            _status.text=$"在星球表面点击投放「{label}」。右键或 Esc 取消。";
        }

        private void TriggerGlobalTemp(CatastrophicDisasterKind kind)
        {
            if(!CanEdit||GameInputGate.Blocked)return;
            Cancel();
            bool ok=CatastrophicDisasters.TryStart(kind,Vector3.up,_settings.areaPercent[_radius],_days,CatastrophicDisasters.DefaultTempDelta,isGlobal:true);
            string label=CatastrophicDisasters.KindLabel(kind);
            _status.text=ok?$"已触发全球「{label}」（持续 {_days:0.##} 天）。":"无法触发，当前灾变数量已达上限。";
            _shownCatCount=-1;
        }

        private void StartPath()
        {
            _drawingPath=true;
            StartPicking();
            SetPenCursor(true);
            _status.text="左键加点，至少三个点后点「闭合路径」。";
        }

        private void StartPicking()
        {
            EntityViewController.Instance?.ExitView();
            EntityPlacementTool.Instance?.CancelPlacement();
            _startFrame=Time.frameCount;
            OrbitCamera.IsDraggingUI=true;
            _planet=FindFirstObjectByType<PlanetTerrainMeshBuilder>();
        }

        private void Update()
        {
            // ★ 修复：菜单已消费 Esc 时，不继续取消刚关闭选项列表下方的路径。
            if(GameInputGate.Blocked&&Input.GetKeyDown(KeyCode.Escape))return;
            bool available=CanEdit&&!GameInputGate.Blocked;
            _rain.interactable=_snow.interactable=_meteor.interactable=_volcano.interactable=_heatwave.interactable=_coldSnap.interactable=available;
            _sizeButton.interactable=available&&_shape!=(int)DisasterShape.Path;
            _confirm.interactable=available&&_drawingPath&&_points.Count>=3;
            if(_popup!=null)
            {
                SetPenCursor(false);
                if(Input.GetKeyDown(KeyCode.Escape)||Input.GetMouseButtonDown(1)||!available)
                {
                    CloseList();
                    return;
                }
                if(!Input.GetMouseButtonDown(0)||EntityPlacementUtility.IsPointerOverUI(Input.mousePosition))return;
                CloseList();
                return;
            }
            if(!_placement.HasValue&&!_catastrophicPlacement.HasValue&&!_drawingPath&&!_pathFixed)
            {
                ReadyText();
                return;
            }
            if(!available||Input.GetMouseButtonDown(1)||Input.GetKeyDown(KeyCode.Escape))
            {
                Cancel();
                return;
            }
            if(_pathFixed)return;
            if(Time.frameCount==_startFrame)return;
            bool overUI=EntityPlacementUtility.IsPointerOverUI(Input.mousePosition);
            SetPenCursor(_drawingPath&&!overUI);
            if(overUI||!EntityPlacementUtility.TryGetSurface(Camera.main,Input.mousePosition,out var point,out _))
            {
                if(_preview!=null&&_points.Count==0)_preview.enabled=false;
                return;
            }
            var direction=_planet.transform.InverseTransformPoint(point).normalized;
            DrawPreview(direction);
            if(!Input.GetMouseButtonDown(0))return;
            if(_catastrophicPlacement.HasValue)
            {
                var cat=_catastrophicPlacement.Value;
                bool ok=CatastrophicDisasters.TryStart(cat,direction,_settings.areaPercent[_radius],_days);
                Cancel();
                if(!ok)_status.text="无法投放灾变，当前活跃灾变已达上限。";
                return;
            }
            if(_shape!=(int)DisasterShape.Path)
            {
                _points.Add(direction);
                Confirm();
                return;
            }
            if(_points.Count<WeatherDisasters.MaxPoints &&
                (_points.Count==0||Vector3.Dot(_points[^1],direction) is > -.95f and < .999999f))
                _points.Add(direction);
        }

        private void Confirm()
        {
            if(!CanEdit)return;
            if(_drawingPath)
            {
                if(!WeatherDisasters.CanClosePath(_points.ToArray()))
                {
                    _status.text="路径需在同一半球且不能交叉。右键可重新绘制。";
                    return;
                }
                _drawingPath=false;
                _pathFixed=true;
                SetPenCursor(false);
                OrbitCamera.IsDraggingUI=false;
                DrawPreview(_points[0]);
                if(!_placement.HasValue)
                {
                    _status.text="范围已固定。请选择暴雨或降雪。";
                    return;
                }
            }
            if(!_placement.HasValue)return;
            bool success=WeatherDisasters.TryStart(_placement.Value,(DisasterShape)_shape,
                _settings.areaPercent[_radius],_days,_points.ToArray());
            Cancel();
            if(!success)_status.text="无法投放。请检查范围或等待当前灾害结束。";
        }

        private void ReadyText()
        {
            int count=WeatherDisasters.Current.Count;
            int catCount=CatastrophicDisasters.Current.Count;
            bool online=WorldAuthority.Online;
            bool sandbox=WorldAuthority.CanSandboxEdit;
            if(_shownCount==count&&_shownCatCount==catCount&&_shownOnline==online&&_shownSandbox==sandbox)return;
            _shownCount=count;
            _shownCatCount=catCount;
            _shownOnline=online;
            _shownSandbox=sandbox;
            _status.text=online?"联机世界暂不提供灾害投放。":
                !sandbox?$"生存模式已关闭手动灾害投放 · 活跃天气 {count}/{WeatherDisasters.Capacity} · 灾变 {catCount}/{CatastrophicDisasters.Capacity}":
                $"选择灾害后投放（气温骤升/骤降立即全球生效）。天气 {count}/{WeatherDisasters.Capacity} · 灾变 {catCount}/{CatastrophicDisasters.Capacity}";
        }

        private void DrawPreview(Vector3 cursor)
        {
            if(_preview==null)
            {
                var shader=Resources.Load<Shader>("PlanetFlowOverlay");
                if(shader==null||!shader.isSupported)return;
                var go=new GameObject("DisasterPreview",typeof(LineRenderer));
                go.transform.SetParent(_planet.transform,false);
                go.layer=_planet.gameObject.layer;
                _preview=go.GetComponent<LineRenderer>();
                _preview.useWorldSpace=false;
                _previewMaterial=new Material(shader);
                _preview.sharedMaterial=_previewMaterial;
                _preview.startColor=_preview.endColor=UIVisualTheme.Accent;
            }
            if(_shape==(int)DisasterShape.Path&&_points.Count>0)
            {
                int count=0;
                bool cursorPoint=!_pathFixed&&_points.Count<WeatherDisasters.MaxPoints;
                int end=_points.Count+(cursorPoint?1:0);
                for(int i=0;i<end;i++)
                {
                    var a=i<_points.Count?_points[i]:cursor;
                    int next=(i+1)%end;
                    var b=next<_points.Count?_points[next]:cursor;
                    if(Vector3.Dot(a,b)<-.95f)break;
                    for(int step=0;step<6;step++)_outline[count++]=Vector3.Slerp(a,b,step/6f).normalized;
                }
                _outline[count++]=_points[0];
                DrawLine(count,1.3f);
                return;
            }
            var east=Vector3.Cross(Mathf.Abs(cursor.y)>.98f?Vector3.right:Vector3.up,cursor).normalized;
            var north=Vector3.Cross(cursor,east);
            for(int i=0;i<_outline.Length;i++)
            {
                float theta=2*Mathf.PI*i/(_outline.Length-1);
                var offset=east*Mathf.Cos(theta)+north*(Mathf.Sin(theta)*(_shape==(int)DisasterShape.Ellipse?.5f:1));
                offset*=Mathf.Sin(_angle);
                _outline[i]=cursor*Mathf.Sqrt(1-offset.sqrMagnitude)+offset;
            }
            DrawLine(_outline.Length,.8f);
        }

        private void DrawLine(int count,float width)
        {
            _preview.positionCount=count;
            _preview.widthMultiplier=width;
            var data=_planet.Data;
            for(int i=0;i<count;i++)
            {
                var dir=_outline[i];
                float surface=Mathf.Max(PlanetCoordinate.SurfaceRadius(data,dir),PlanetCoordinate.WaterSurfaceRadius(data,dir));
                _preview.SetPosition(i,dir*(surface+1));
            }
            _preview.enabled=true;
        }

        public void Cancel()
        {
            if(_placement.HasValue||_catastrophicPlacement.HasValue||_drawingPath)OrbitCamera.IsDraggingUI=false;
            _placement=null;
            _catastrophicPlacement=null;
            _drawingPath=_pathFixed=false;
            SetPenCursor(false);
            CloseList();
            _points.Clear();
            if(_preview!=null)Destroy(_preview.gameObject);
            if(_previewMaterial!=null)Destroy(_previewMaterial);
            _preview=null;
            _previewMaterial=null;
            _shownCount=-1;
            _shownCatCount=-1;
            if(_status!=null)ReadyText();
        }

        private void OnDisable()=>Cancel();

        private void SetPenCursor(bool visible)
        {
            if(visible==_penVisible)return;
            if(visible)
            {
                _penCursor??=Resources.Load<Texture2D>("UI/Cursors/disaster_pen");
                if(_penCursor==null)
                {
                    Debug.LogWarning("[灾害] 钢笔鼠标资源缺失",this);
                    return;
                }
            }
            // ★ 适配：只有路径编辑占用鼠标，闭合或退出时恢复系统指针。
            Cursor.SetCursor(visible?_penCursor:null,visible?new Vector2(5,26):Vector2.zero,CursorMode.Auto);
            _penVisible=visible;
        }
    }
}
