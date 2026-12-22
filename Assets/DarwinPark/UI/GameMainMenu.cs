using System;
using System.Collections.Generic;
using DarwinPark.Core;
using DarwinPark.Planet;
using UnityEngine;
using UnityEngine.UI;

namespace DarwinPark.UI
{
    // ★ 新增：菜单只负责导航；世界生成、存档和背景视频各自独立，首次启动不生成世界。
    [DefaultExecutionOrder(-1100)]
    [RequireComponent(typeof(GeneTreeWorkbench), typeof(WorldSessionManager), typeof(MainMenuBackground))]
    public sealed class GameMainMenu : MonoBehaviour
    {
        private string _page = "main", _settingsBack = "main", _message = "";
        private bool _visible = true, _wasRunning = true, _hudCaptured;
        private GeneTreeWorkbench _tools;
        private WorldSessionManager _session;
        private MainMenuBackground _background;
        private UIRoot _root;
        private bool _canvasEnabled, _worldCanvasEnabled, _raycasterEnabled;
        private GraphicRaycaster _raycaster;
        private float _volume = 1, _land = .5f, _temperature = 20, _humidity = 44;
        private string _worldName = "", _seed = "";
        private WorldGameMode _selectedGameMode = WorldGameMode.Free;
        private string _dayColor="#329AD9",_twilightColor="#FF7138",_nightColor="#02040B";
        private List<WorldSaveEntry> _saves = new List<WorldSaveEntry>();
        private Vector2 _scroll,_createScroll;
        private int _settingsTab;
        private readonly ControlSettingsPage _controls=new ControlSettingsPage();
        private readonly SoakTestSettingsPage _soakSettings=new SoakTestSettingsPage();
        private Vector2 _settingsScroll;
        private readonly WorldSaveDetailsPage _saveDetails=new WorldSaveDetailsPage();
        private readonly Dictionary<string,Rect> _saveCardRects=new Dictionary<string,Rect>();
        private readonly Dictionary<string,Rect> _saveButtonRects=new Dictionary<string,Rect>();
        private Rect _saveHitViewport;
        public Rect SettingsWindowRect=>new Rect((Screen.width-Mathf.Min(480,Screen.width-32))/2,(Screen.height-Mathf.Min(560,Screen.height-32))/2,Mathf.Min(480,Screen.width-32),Mathf.Min(560,Screen.height-32));
        public Rect SettingsReturnRect {get{var r=SettingsWindowRect;return new Rect(r.x+8,r.yMax-48,r.width-16,38);}}
        public bool Visible => _visible;

        private void Awake()
        {
            // ★ 修复（防Bug回归）：必须早于星球 Start 设置门控，菜单之前不能同步生成高精度地形。
            WorldRuntimeGate.Managed = true; WorldRuntimeGate.Ready = false;
            GameInputGate.Blocked = true;
            _tools = GetComponent<GeneTreeWorkbench>();
            _session = GetComponent<WorldSessionManager>();
            _background = GetComponent<MainMenuBackground>();

            // ★ 适配：局域网和RTS各用独立组件，菜单只提供入口。
            LanSession.Ensure(gameObject);
            // ★ 新增：FPS独立于模拟与菜单Canvas，即使暂停或打开菜单也显示实际渲染帧率。
            if(GetComponent<FrameRateDisplay>()==null)gameObject.AddComponent<FrameRateDisplay>();
            // ★ 新增：生存模式 HUD 与开局随机附身控制器随主菜单常驻，仅在生存模式世界就绪时激活。
            if(GetComponent<SurvivalModeHUD>()==null)gameObject.AddComponent<SurvivalModeHUD>();
            // ★ 新增：水中体力条 HUD 与游戏内长时压测控制器随主菜单常驻。
            if(GetComponent<WaterStaminaBarHUD>()==null)gameObject.AddComponent<WaterStaminaBarHUD>();
            RuntimeSoakTestRunner.Ensure(gameObject);
            _volume = PlayerPrefs.GetFloat("MasterVolume", 1); AudioListener.volume = _volume;
            // ★ 适配：启动时生成可编辑配置，避免第一次打开设置之前找不到数值文件。
            _=GameplayTuning.Current;
            if (PlayerPrefs.HasKey("FullScreen")) Screen.fullScreen = PlayerPrefs.GetInt("FullScreen") != 0;
            if (PlayerPrefs.HasKey("QualityLevel")) QualitySettings.SetQualityLevel(Mathf.Clamp(PlayerPrefs.GetInt("QualityLevel"), 0, QualitySettings.names.Length - 1), true);
            SimulationClock.LoadDayNightPreferences();
            // ★ 适配：在画质恢复之后应用锁帧，避免画质档位覆盖帧率节奏。
            FramePacingSettings.Apply();RuntimePerformanceCapture.Ensure(this);
        }
        // ★ 适配：在UIRoot初始化后安装读档输入恢复，旧开关快照不能成为HUD永久不可点击的状态。
        // ★ 修复（防Bug回归）：脚本重载不会重跑Awake，普通C#事件也不会持久化；每次启用成对重绑读档完成通知。
        private void OnEnable()
        {
            if(_session==null)_session=GetComponent<WorldSessionManager>();
            _session.Loaded-=OnWorldLoaded;_session.Loaded+=OnWorldLoaded;
            _session.Failed-=OnLoadFailed;_session.Failed+=OnLoadFailed;
        }
        private void OnDisable()
        {if(_session!=null){_session.Loaded-=OnWorldLoaded;_session.Failed-=OnLoadFailed;}}
        private void Start() { WorldHudInputLifecycle.Ensure(this);Capture(); }
        private void Capture()
        {
            RenderDecouplingRuntime.SetMenuBlocked(true);
            if (ServiceLocator.TryGet<SimulationClock>(out var clock)) { _wasRunning = clock.IsRunning;if(LanSession.Instance?.Online!=true)clock.Pause(); }
            // ★ 修复（防Bug回归）：暂停保留实体视角，只释放鼠标和攻击输入，返回游戏仍操控原实体。
            GetComponent<EntityPossessionInput>()?.Suspend();
            EntityPlacementTool.Instance?.CancelPlacement();
            HideHud(); Cursor.lockState = CursorLockMode.None; Cursor.visible = true;
        }
        private void HideHud()
        {
            if (_hudCaptured || !ServiceLocator.TryGet<UIRoot>(out _root) || _root.MainCanvas == null) return;
            _hudCaptured = true; _canvasEnabled = _root.MainCanvas.enabled; _root.MainCanvas.enabled = false;
            if (_root.WorldCanvas != null) { _worldCanvasEnabled = _root.WorldCanvas.enabled; _root.WorldCanvas.enabled = false; }
            _raycaster = _root.MainCanvas.GetComponent<GraphicRaycaster>();
            if (_raycaster != null) { _raycasterEnabled = _raycaster.enabled; _raycaster.enabled = false; }
        }
        private void Update()
        {
            GameplayTuning.Poll();
            // ★ 适配：优化配置也由唯一全局入口轮询，避免逐体磁盘开销。
            SimulationOptimization.Poll();
            if (_visible)
            {
                HideHud();
                if (LanSession.Instance?.Online!=true&&ServiceLocator.TryGet<SimulationClock>(out var clock) && clock.IsRunning) clock.Pause();
            }
            // ★ 修复（防Bug回归）：Esc 由最早更新的菜单消费，同一帧不再触发退出操控或底层工具取消；F10 无动作。
            // ★ 适配：参数进度与存档设置自行处理输入，Esc不能再打开叠加的暂停菜单。
            if (EntityEditPopup.Instance?.Visible==true || _controls.Waiting.HasValue || !Input.GetKeyDown(KeyCode.Escape) || _session.Busy || WorldRuntimeGate.Loading || WorldGameSettingsPanel.Instance?.Visible==true || PopulationWorkbench.Instance?.Visible==true || GlobalEntityStatisticsWorkbench.Instance?.Visible==true || DisasterEventWorkbench.Instance?.Visible==true || RandomSpawnWorkbench.Instance?.Visible==true || EcologicalNicheWorkbench.Instance?.Visible==true || ReadOnlyGeneTreeUI.Instance?.Visible==true || SurvivalMutationPopupUI.Instance?.Visible==true || SurvivalCombatDiplomacyUI.Instance?.Visible==true || SurvivalVictoryUI.Instance?.Visible==true || WorldRuntimeGate.Recording) return;
            // ★ 修复（防Bug回归）：Esc先收起下拉，不能同帧打开暂停菜单、关闭HUD后留下独立排序的列表。
            if(PlacementQuantityPopup.Visible){PlacementQuantityPopup.CloseAll();GameInputGate.ConsumeEscape();return;}
            if(RuntimeDropdownDismissal.CloseOpenPopups()){GameInputGate.ConsumeEscape();return;}
            if(FindFirstObjectByType<WeatherDisasterPanel>()?.DismissActiveControls()==true){GameInputGate.ConsumeEscape();return;}
            if (!_visible && WorldRuntimeGate.Ready) ShowPause();
            else if (_visible && _page == "pause") Resume();
            else if (_visible && _page == "settings") ReturnFromSettings();
            // ★ 新增：Esc先取消删除确认，再从详情返回列表，不穿透到主菜单或游戏。
            else if (_visible && _page == "savedetails") {if(_saveDetails.Upgrading)return;if(_saveDetails.Confirming)_saveDetails.CancelConfirmation();else {RefreshSaves();_page="saves";}}
            else if (_visible && _page == "multiplayer" && LanSession.Instance?.Online==true) LanSession.Instance.LeaveToMenu("已取消连接");
            else if (_visible && (_page == "saves" || _page == "create" || _page == "multiplayer")) _page = "main";
            GameInputGate.ConsumeEscape();
        }
        public void ShowPause()
        {
            if (_session.Busy || !WorldRuntimeGate.Ready || _visible) return;
            _visible = true; _page = "pause"; _message = ""; GameInputGate.Blocked = true; Capture();
        }
        private void ReturnFromSettings()
        {
            // ★ 修复（防Bug回归）：设置在自身页面配置按键，返回只回原菜单；不再提供误加的底栏入口。
            _controls.Cancel();_page=_settingsBack;_message="";
            if(_page!="main"&&_page!="pause")_page=WorldRuntimeGate.Ready?"pause":"main";
        }
        private void Resume()
        {
            if (!WorldRuntimeGate.Ready || _session.Busy) return;
            _visible = false; _tools.Close(); GameInputGate.Blocked = false;
            RenderDecouplingRuntime.SetMenuBlocked(false);
            RestoreHud();
            // ★ 适配：恢复发生在菜单释放遮挡之后，不依赖Loaded事件订阅顺序或等到下一帧才可点击。
            GetComponent<WorldHudInputLifecycle>()?.Recover();
            if (_wasRunning && LanSession.Instance?.Online!=true&&ServiceLocator.TryGet<SimulationClock>(out var clock)) clock.Play();
        }
        private void RestoreHud()
        {
            if (!_hudCaptured) return;
            if (_root != null) { _root.MainCanvas.enabled = _canvasEnabled; if (_root.WorldCanvas != null) _root.WorldCanvas.enabled = _worldCanvasEnabled; }
            if (_raycaster != null) _raycaster.enabled = _raycasterEnabled;
            _hudCaptured = false;
        }
        private void OnWorldLoaded() { _wasRunning = _session.Current.running; Resume(); }
        private void OnLoadFailed(string error) { _page = "saves"; _message = error; RefreshSaves(); }
        private void RefreshSaves()
        {
            _saveCardRects.Clear();
            _saveButtonRects.Clear();
            try { _saves = WorldSaveStore.List(); }
            catch (Exception ex) { _message = "无法读取存档目录：" + ex.Message; Debug.LogException(ex); }
        }
        private void NewWorldForm()
        {
            _seed = UnityEngine.Random.Range(1, int.MaxValue).ToString(); _worldName = "";
            _land = _session.defaultLand; _temperature = _session.defaultTemperature; _humidity = _session.defaultHumidity;
            ResetAtmosphereColors();
            _createScroll=Vector2.zero;
            _message = ""; _page = "create";
        }
        private void TryStart(Action action)
        {
            try { action(); if (_session.Busy) { _page = "loading"; _message = ""; } }
            catch (Exception ex) { _message = ex.Message; Debug.LogWarning("[世界] " + ex.Message); }
        }
        private void OnGUI()
        {
            if (WorldRuntimeGate.Recording || !_visible) return;
            if(_page=="settings")_controls.HandleEvent(Event.current);else _controls.Cancel();
            GUI.depth = -1000; RuntimeMenuTheme.Apply();
            // ★ 修复（防Bug回归）：在禁用/绘制任何按钮之前处理右键；使用上一绘制帧的真实屏幕区域，避开 GUILayout 输入阶段的占位矩形。
            if(_page=="saves"&&HandleSaveContext(Event.current))return;
            bool inGame = _session.Current != null && WorldRuntimeGate.Ready;
            if (!inGame) _background.Draw(new Rect(0, 0, Screen.width, Screen.height));
            // ★ 适配：保持实时/预录星球背景，只降低遮罩浓度，让新主题与样图的太空背景融合。
            GUI.color = new Color(.025f, .04f, .065f, inGame ? .62f : .12f);
            GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.whiteTexture); GUI.color = Color.white;
            // ★ 修复（防Bug回归）：设置恢复480×560，分页内容独立滚动；返回固定在滚动区之外，避免溢出内容抢占点击。
            if(_page=="settings"){DrawSettingsWindow();return;}
            if (_page == "tools") { _tools.Draw(new Rect(10, 10, Screen.width - 20, Screen.height - 20), () => { _tools.Close(); _page = "main"; }); return; }
            float width = Mathf.Min(_page == "saves" || _page=="savedetails" ? 650 : _page == "main" ? 320 : 480, Screen.width - 32);
            float height = Mathf.Min(_page == "create" || _page == "saves" || _page=="savedetails" ? 680 : 560, Screen.height - 32);
            // ★ 适配：宽屏主菜单按钮放在右侧，给左边的星球及太阳轨道留出空间。
            bool rightAligned=_session.Busy||_page=="loading"||_page=="saves"||_page=="savedetails"||_page=="main"&&Screen.width>=900;
            float left=rightAligned?Mathf.Max(16,Screen.width-width-Mathf.Clamp(Screen.width*.06f,16,96)):(Screen.width-width)*.5f;
            var menuRect=new Rect(left,(Screen.height-height)/2,width,height);
            // ★ 修复（防Bug回归）：滚动后屏幕外卡片仍有布局坐标，右键菜单背景不能误命中被裁掉的卡片。
            GUILayout.BeginArea(menuRect, _page=="main"?GUIStyle.none:GUI.skin.box);
            if(_page=="create"&&!_session.Busy)
            {
                DrawCreateWindow();
                GUILayout.EndArea();
                return;
            }
            _scroll = GUILayout.BeginScrollView(_scroll);
            GUILayout.Space(18);
            DrawPageHeading(); GUILayout.Space(22);
            if (_page == "loading" || _session.Busy) DrawLoading();
            else if (_page == "main")
            {
                if (RuntimeMenuTheme.MenuButton("单人游戏 · 存档","play",true)) { RefreshSaves(); _page = "saves"; _message = ""; }
                if (RuntimeMenuTheme.MenuButton("多人游戏","people")) _page = "multiplayer";
                if (RuntimeMenuTheme.MenuButton("工具 · 基因树编辑器","dna")) { _tools.Open(); if (_tools.Visible) _page = "tools"; else _message = "基因配置加载失败：" + (string.IsNullOrEmpty(_tools.LastError) ? "请检查 Console" : _tools.LastError); }
                if (RuntimeMenuTheme.MenuButton("设置","gear")) { _settingsBack = "main"; _page = "settings"; }
                if (RuntimeMenuTheme.MenuButton("退出游戏","exit")) Quit();
            }
            else if (_page == "saves") DrawSaves();
            else if (_page == "pause")
            {
                GUILayout.Label(_session.Current.name, new GUIStyle(RuntimeMenuTheme.Muted) { alignment = TextAnchor.MiddleCenter });
                if (RuntimeMenuTheme.Button("返回游戏","play",true,50)) Resume();
                if (RuntimeMenuTheme.Button("设置","gear",false,50)) { _settingsBack = "pause"; _page = "settings"; }
                GetComponent<LanLobbyUI>().DrawPause();
                if (RuntimeMenuTheme.Button(LanSession.Instance?.IsClient==true?"离开联机并返回主界面":"保存并返回主界面","home",false,50)) ReturnToMainMenu();
                if (RuntimeMenuTheme.Button("退出游戏",null,false,50,true)) Quit();
                GUILayout.Label(_session.SaveStatus);
                GUILayout.Label("Esc  返回游戏",new GUIStyle(RuntimeMenuTheme.Muted){alignment=TextAnchor.MiddleCenter});
            }
            else if (_page == "multiplayer") {GetComponent<LanLobbyUI>().DrawJoin();Back("main");}
            else if (_page == "savedetails") _saveDetails.Draw(_session.Current?.id,()=>{RefreshSaves();_page="saves";_scroll=Vector2.zero;},()=>{RefreshSaves();_page="saves";_scroll=Vector2.zero;_message="存档已删除，已保留恢复副本";},()=>{RefreshSaves();_page="saves";_scroll=Vector2.zero;_message="已从备份恢复为新存档，原存档保留";},
                world=>TryStart(()=>_session.Open(world)));
            if (!string.IsNullOrEmpty(_message)) GUILayout.Label(_message, new GUIStyle(GUI.skin.label) { wordWrap = true });
            GUILayout.EndScrollView();
            if(_page=="saves"&&Event.current.type==EventType.Repaint)_saveHitViewport=GUIUtility.GUIToScreenRect(GUILayoutUtility.GetLastRect());
            GUILayout.EndArea();
        }
        private bool HandleSaveContext(Event evt)
        {
            // ★ 修复（防Bug回归）：非主键的控件事件可被 Unity 标记为 Ignore，原始 MouseDown 仍有效；已消费的事件仍不得重用。
            // ★ 新增：支持右键任意区域或左键双击卡片空白处（避开内部按钮）打开存档详情页。
            if(evt.rawType!=EventType.MouseDown||evt.type==EventType.Used||_session.Busy)return false;
            bool isRightClick=evt.button==1;
            bool isDoubleClick=evt.button==0&&evt.clickCount>=2;
            if(!isRightClick&&!isDoubleClick)return false;
            var screen=GUIUtility.GUIToScreenPoint(evt.mousePosition);if(!_saveHitViewport.Contains(screen))return false;
            foreach(var entry in _saves)
            {
                if(!_saveCardRects.TryGetValue(entry.path,out var rect)||!rect.Contains(screen))continue;
                if(isDoubleClick&&_saveButtonRects.TryGetValue(entry.path,out var btnRect)&&btnRect.Contains(screen))return false;
                _saveDetails.Open(entry);_page="savedetails";_scroll=Vector2.zero;evt.Use();return true;
            }
            return false;
        }
        private void DrawPageHeading()
        {
            // ★ 新增：标题使用真实线条图标，页面标题与原品牌标题占用相同的区域。
            string title=_page=="main"?"达尔文乐园":_page=="pause"?(LanSession.Instance?.Online==true?"联机菜单":"游戏已暂停"):_page=="saves"?"选择存档":_page=="create"?"创建新世界":_page=="settings"?"设置":_page=="multiplayer"?"多人游戏":"正在准备世界";
            if(_page=="savedetails")title="存档详细信息";
            string icon=_page=="settings"?"gear":_page=="multiplayer"?"network":"planet";
            var style=new GUIStyle(RuntimeMenuTheme.Title){fontSize=_page=="main"?30:26,alignment=TextAnchor.MiddleCenter,padding=new RectOffset(42,0,0,0)};
            GUILayout.Label(title,style,GUILayout.Height(38));var rect=GUILayoutUtility.GetLastRect();
            float titleWidth=style.CalcSize(new GUIContent(title)).x;
            RuntimeMenuTheme.Icon(new Rect(rect.center.x-titleWidth*.5f-4,rect.center.y-18,36,36),icon,UIVisualTheme.Accent);
            GUILayout.Label("D A R W I N   P A R A D I S E",new GUIStyle(RuntimeMenuTheme.Subtitle){alignment=TextAnchor.MiddleCenter},GUILayout.Height(26));
        }
        private void DrawSaves()
        {
            GUILayout.Label("选择一个世界，继续演化 · 右键或双击卡片空白处查看详情和删除",RuntimeMenuTheme.Muted);
            if (RuntimeMenuTheme.Button("创建新世界",null,true,44)) NewWorldForm();
            if (_saves.Count == 0) GUILayout.Label("还没有存档，创建一个新世界开始游戏。");
            foreach (var entry in _saves)
            {
                GUILayout.BeginVertical(GUI.skin.box);
                string savedModeTag = entry.data?.gameSettings?.gameMode == WorldGameMode.Survival ? "  [生存模式]" : "  [自由模式]";
                GUILayout.Label(entry.name + (entry.error == null ? savedModeTag : ""),new GUIStyle(GUI.skin.label){fontSize=18,fontStyle=FontStyle.Bold,padding=new RectOffset(30,0,0,0)});
                var nameRect=GUILayoutUtility.GetLastRect();RuntimeMenuTheme.Icon(new Rect(nameRect.x,nameRect.y,24,24),"planet",UIVisualTheme.Accent);
                if (entry.error != null) GUILayout.Label("无法读取：" + entry.error);
                else
                {
                    string seedText="种子 "+entry.data.seed;
                    var metadataStyle=new GUIStyle(RuntimeMenuTheme.Muted){padding=new RectOffset(26,0,0,0)};
                    GUILayout.Label(seedText+"        游戏时间 "+TimeSpan.FromSeconds(entry.data.gameTime).ToString(@"hh\:mm\:ss"),metadataStyle);
                    var metadataRect=GUILayoutUtility.GetLastRect();RuntimeMenuTheme.Icon(new Rect(metadataRect.x,metadataRect.y,20,20),"leaf",UIVisualTheme.Accent);
                    float clockX=metadataRect.x+new GUIStyle(RuntimeMenuTheme.Muted).CalcSize(new GUIContent(seedText)).x+32;
                    RuntimeMenuTheme.Icon(new Rect(clockX,metadataRect.y,20,20),"clock",UIVisualTheme.Muted);
                    // ★ 适配：旧档从列表进入详情升级，不会触发旧地貌加载；游戏模式与存档永久绑定，读取时不可更改。
                    if (entry.RequiresTerrainUpgrade)
                    {
                        if(RuntimeMenuTheme.Button("需要升级 · 查看详情","save",true,38)){_saveDetails.Open(entry);_page="savedetails";_scroll=Vector2.zero;}
                    }
                    else if (RuntimeMenuTheme.Button("进入世界","play",true,38)) TryStart(() => _session.Open(WorldSaveStore.Read(entry.path)));
                    if(Event.current.type==EventType.Repaint)
                        _saveButtonRects[entry.path]=GUIUtility.GUIToScreenRect(GUILayoutUtility.GetLastRect());
                }
                GUILayout.EndVertical();
                // ★ 修复（防Bug回归）：只缓存 Repaint 完成后的整张卡片，标题、元数据和进入按钮共用同一点击区域。
                if(Event.current.type==EventType.Repaint)
                {
                    var card=GUILayoutUtility.GetLastRect();card=Rect.MinMaxRect(Mathf.Min(card.xMin,nameRect.xMin),Mathf.Min(card.yMin,nameRect.yMin),Mathf.Max(card.xMax,nameRect.xMax),Mathf.Max(card.yMax,nameRect.yMax));
                    _saveCardRects[entry.path]=GUIUtility.GUIToScreenRect(card);
                }
            }
            if (RuntimeMenuTheme.Button("刷新列表","refresh",false,36)) RefreshSaves();
            Back("main");
        }
        // ★ 修复（防Bug回归）：创建页独立保存纵向滚动，创建和返回按钮固定在窗底。
        private void DrawCreateWindow()
        {
            DrawPageHeading();
            _createScroll=GUILayout.BeginScrollView(_createScroll,false,false,GUIStyle.none,GUI.skin.verticalScrollbar,GUILayout.ExpandHeight(true));
            DrawCreate();
            if(!string.IsNullOrEmpty(_message))GUILayout.Label(_message,new GUIStyle(GUI.skin.label){wordWrap=true});
            GUILayout.EndScrollView();
            if(RuntimeMenuTheme.Button("创建并进入","play",true,46))TryStart(CreateWorldFromForm);
            Back("saves");
        }
        private void DrawGameModeSelector()
        {
            GUILayout.BeginVertical(GUI.skin.box);
            GUILayout.BeginHorizontal();
            GUILayout.Label("游戏模式", GUILayout.Width(72));
            bool free = _selectedGameMode == WorldGameMode.Free;
            if (GUILayout.Button(free ? "● 自由模式" : "○ 自由模式", free ? RuntimeMenuTheme.Selected : GUI.skin.button, GUILayout.Height(30)))
                _selectedGameMode = WorldGameMode.Free;
            if (GUILayout.Button(!free ? "● 生存模式" : "○ 生存模式", !free ? RuntimeMenuTheme.Selected : GUI.skin.button, GUILayout.Height(30)))
                _selectedGameMode = WorldGameMode.Survival;
            GUILayout.EndHorizontal();
            string desc = free
                ? "自由模式：开放放置实体、添加基因、编辑实体状态与参数调节（创建后与存档永久绑定）。"
                : "生存模式：开局默认100生态实体并随机分配操控；关闭放置/加基因/编辑状态，自动启用比例维持，目标提高操控谱系占比（创建后与存档永久绑定）。";
            GUILayout.Label(desc, new GUIStyle(RuntimeMenuTheme.Muted) { wordWrap = true });
            GUILayout.EndVertical();
        }
        private void DrawCreate()
        {
            DrawGameModeSelector();
            GUILayout.Label("世界参数",RuntimeMenuTheme.Muted); GUILayout.Label("世界种子（整数或文字）"); _seed = GUILayout.TextField(_seed, 128);
            if (RuntimeMenuTheme.Button("随机种子","dice",false,32)) _seed = UnityEngine.Random.Range(1, int.MaxValue).ToString();
            GUILayout.Label("世界名字（留空使用默认名字）"); _worldName = GUILayout.TextField(_worldName, 128);
            GUILayout.Label("默认：" + WorldSaveStore.DefaultName(WorldSaveStore.SeedFromText(_seed)), new GUIStyle(GUI.skin.label) { wordWrap = true });
            GUILayout.Label("陆地比例 " + Mathf.RoundToInt(_land * 100) + "%"); _land = RuntimeMenuTheme.Slider(_land, _session.landRange.x, _session.landRange.y);
            GUILayout.Label("平均温度 " + _temperature.ToString("F1") + " °C"); _temperature = RuntimeMenuTheme.Slider(_temperature, _session.temperatureRange.x, _session.temperatureRange.y);
            GUILayout.Label("平均湿度 " + _humidity.ToString("F0") + "%"); _humidity = RuntimeMenuTheme.Slider(_humidity, _session.humidityRange.x, _session.humidityRange.y);
            // ★ 新增：创建前可预览输入配色，提交时校验并写入该世界，不改写设备的默认配色。
            GUILayout.Space(8);
            GUILayout.Label("大气颜色（#RRGGBB）",RuntimeMenuTheme.Muted);
            _dayColor=AtmosphereField("白天",_dayColor);
            _twilightColor=AtmosphereField("晨昏",_twilightColor);
            _nightColor=AtmosphereField("夜间",_nightColor);
            if(RuntimeMenuTheme.Button("恢复默认配色",null,false,32))ResetAtmosphereColors();

        }
        private void CreateWorldFromForm()=>_session.Create(_worldName,WorldSaveStore.SeedFromText(_seed),_land,_temperature,_humidity,
            AtmospherePalette.CreateSnapshot(_dayColor,_twilightColor,_nightColor),_selectedGameMode);
        private void ResetAtmosphereColors()
        {
            var palette=AtmospherePalette.Configured;
            _dayColor=palette.dayColor;_twilightColor=palette.twilightColor;_nightColor=palette.nightColor;
        }
        private static string AtmosphereField(string label,string value)
        {
            GUILayout.BeginHorizontal();
            GUILayout.Label(label,GUILayout.Width(40));
            value=GUILayout.TextField(value,7,GUILayout.ExpandWidth(true));
            var swatch=GUILayoutUtility.GetRect(24,20,GUILayout.Width(24));
            if(Event.current.type==EventType.Repaint&&value.Length==7&&ColorUtility.TryParseHtmlString(value,out var color))
            {
                var previous=GUI.color;GUI.color=color;GUI.DrawTexture(swatch,Texture2D.whiteTexture);GUI.color=previous;
            }
            GUILayout.EndHorizontal();
            return value;
        }
        private void DrawLoading()
        {
            // ★ 适配：进场与原世界参数更新共用加载动画。
            WorldLoadingView.Draw(_session.Status,_session.Progress);
            // ★ 适配：联机加载使用已验证的取消/清场入口，用户不必等待网络超时才能返回。
            if(LanSession.Instance?.IsClient==true&&RuntimeMenuTheme.Button("取消加入",null,false,38))LanSession.Instance.LeaveToMenu("已取消加入");
        }
        private void DrawSettingsWindow()
        {
            var rect=SettingsWindowRect;GUI.Box(rect,GUIContent.none);
            GUILayout.BeginArea(new Rect(rect.x+8,rect.y+18,rect.width-16,86));DrawPageHeading();GUILayout.EndArea();
            float navWidth=Mathf.Min(104,rect.width*.25f),bodyHeight=Mathf.Max(100,rect.height-174);
            GUILayout.BeginArea(new Rect(rect.x+8,rect.y+112,navWidth,bodyHeight));
            string[] tabs={"声音与画面","按键控制","日志与诊断","长时压测"};
            for(int i=0;i<tabs.Length;i++)if(GUILayout.Button(tabs[i],i==_settingsTab?RuntimeMenuTheme.Primary:GUI.skin.button,GUILayout.Height(36))){_settingsTab=i;_settingsScroll=Vector2.zero;_controls.Cancel();}
            GUILayout.EndArea();
            GUILayout.BeginArea(new Rect(rect.x+navWidth+18,rect.y+112,rect.width-navWidth-26,bodyHeight));
            _settingsScroll=GUILayout.BeginScrollView(_settingsScroll);
            if(_settingsTab==1)_controls.Draw();else if(_settingsTab==0)DrawDisplaySettings();else if(_settingsTab==2)DrawDiagnosticSettings();else _soakSettings.Draw(_session,Resume);
            if(!string.IsNullOrEmpty(_message))GUILayout.Label(_message,new GUIStyle(GUI.skin.label){wordWrap=true});
            GUILayout.EndScrollView();GUILayout.EndArea();
            if(GUI.Button(SettingsReturnRect,"←       返回",GUI.skin.button))ReturnFromSettings();
        }
        private void DrawDisplaySettings()
        {
            GUILayout.Label("主音量 " + Mathf.RoundToInt(_volume * 100) + "%"); _volume = RuntimeMenuTheme.Slider(_volume, 0, 1); AudioListener.volume = _volume;
            GUILayout.BeginHorizontal();GUILayout.Label("全屏显示");GUILayout.FlexibleSpace();
            bool full=Screen.fullScreen;if(GUILayout.Button(full?"●  开":"○  关",full?RuntimeMenuTheme.Primary:GUI.skin.button,GUILayout.Width(80),GUILayout.Height(30)))full=!full;
            GUILayout.EndHorizontal();if (full != Screen.fullScreen) Screen.fullScreen = full;
            GUILayout.Label("画质"); var names = QualitySettings.names; int quality=QualitySettings.GetQualityLevel();
            GUILayout.BeginHorizontal();for(int i=0;i<names.Length;i++)if(GUILayout.Button(names[i],i==quality?RuntimeMenuTheme.Primary:GUI.skin.button,GUILayout.Height(36)))quality=i;GUILayout.EndHorizontal();
            if (quality != QualitySettings.GetQualityLevel()){QualitySettings.SetQualityLevel(quality,true);FramePacingSettings.Apply();}
            FramePacingSettings.Draw();
            GUILayout.BeginHorizontal();
            GUILayout.Label("解耦画面渲染与计算");
            GUILayout.FlexibleSpace();
            bool decoupled = RenderDecouplingRuntime.Enabled;
            if (GUILayout.Button(decoupled ? "●  开" : "○  关", decoupled ? RuntimeMenuTheme.Primary : GUI.skin.button, GUILayout.Width(80), GUILayout.Height(30)))
                RenderDecouplingRuntime.SetEnabled(!decoupled);
            GUILayout.EndHorizontal();
            if (RenderDecouplingRuntime.Enabled)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label("渲染抽帧间隔");
                GUILayout.FlexibleSpace();
                if (GUILayout.Button("‹", GUILayout.Width(32), GUILayout.Height(28))) RenderDecouplingRuntime.CycleInterval(-1);
                if (GUILayout.Button($"每 {RenderDecouplingRuntime.RenderInterval} 帧渲染", GUILayout.Width(104), GUILayout.Height(28))) RenderDecouplingRuntime.CycleInterval(1);
                if (GUILayout.Button("›", GUILayout.Width(32), GUILayout.Height(28))) RenderDecouplingRuntime.CycleInterval(1);
                GUILayout.EndHorizontal();
            }
            GUILayout.Label("开启后模拟持续推进，静止观察时按间隔抽帧提交 3D 渲染；操作镜头或菜单时自动恢复满帧。", new GUIStyle(RuntimeMenuTheme.Muted) { wordWrap = true });
            GUILayout.BeginHorizontal();
            GUILayout.Label("昼夜视觉与逻辑解耦");
            GUILayout.FlexibleSpace();
            bool sunDecouple = SimulationClock.SunVisualDecoupleEnabled;
            if (GUILayout.Button(sunDecouple ? "●  开" : "○  关", sunDecouple ? RuntimeMenuTheme.Primary : GUI.skin.button, GUILayout.Width(80), GUILayout.Height(30)))
                SimulationClock.SetSunVisualDecoupleEnabled(!sunDecouple);
            GUILayout.EndHorizontal();
            GUILayout.Label("开启：高倍速下限速视觉太阳防止天空盒闪烁（若规则中开启「控制模式24分钟昼夜」则由规则覆盖）；关闭：视觉与逻辑不解耦。", new GUIStyle(RuntimeMenuTheme.Muted) { wordWrap = true });
            GUILayout.Label($"视角移动速度 {Mathf.RoundToInt(OrbitCamera.MovementSpeed*100)}%");
            OrbitCamera.MovementSpeed=RuntimeMenuTheme.Slider(OrbitCamera.MovementSpeed,.25f,3f);
            if (RuntimeMenuTheme.Button("保存设置","save",true,40)) { FramePacingSettings.Save(); RenderDecouplingRuntime.Save(); SimulationClock.SaveSunVisualDecoupleSetting(); OrbitCamera.SaveMovementSpeed(); PlayerPrefs.SetFloat("MasterVolume", _volume); PlayerPrefs.SetInt("FullScreen", Screen.fullScreen ? 1 : 0); PlayerPrefs.SetInt("QualityLevel", QualitySettings.GetQualityLevel()); PlayerPrefs.Save(); _message = "设置已保存"; }
            GUILayout.Label("游戏数值配置："+GameplayTuning.FilePath,new GUIStyle(RuntimeMenuTheme.Muted){wordWrap=true});
            if(RuntimeMenuTheme.Button("重新载入数值配置",null,false,32)){GameplayTuning.Reload();_message="已载入有效配置；外部修改也会自动生效";}
        }
        private void DrawDiagnosticSettings()
        {
            // ★ 新增：测试日志只在设置中提供定位入口，不新增遮挡游戏的日志面板。
            if(!string.IsNullOrEmpty(RuntimeFileLog.DirectoryPath))
            {
                GUILayout.Label("日志目录："+RuntimeFileLog.DirectoryPath,new GUIStyle(RuntimeMenuTheme.Muted){wordWrap=true});
                if(RuntimeMenuTheme.Button("打开日志文件夹",null,false,36))RuntimeFileLog.OpenDirectory();
            }
            // ★ 适配：写盘启动失败也必须在设置里显示原因，不能以目录为空为由隐藏故障。
            RuntimeDiagnosticsUI.Draw();RuntimePerformanceCapture.Draw();
        }
        private void Back(string page) { if (RuntimeMenuTheme.Button("返回","back",false,38)) { if(_page=="multiplayer"&&LanSession.Instance?.Online==true)LanSession.Instance.LeaveToMenu("已取消连接");else{_page = page; _message = "";} } }
        // ★ 修复（防Bug回归）：暂停页原先只有退出程序，补齐保存并卸载世界的导航路径。
        public void ReturnToMainMenu()
        {
            if(!_visible||_page!="pause"||_session.Busy)return;
            if(LanSession.Instance?.IsClient==true){EntityViewController.Instance?.ExitView(autoPause:false);LanSession.Instance.LeaveToMenu();return;}
            if(LanSession.Instance?.IsHost==true)LanSession.Instance.CloseHost();
            try
            {
                // ★ 修复（控制模式退出重进镜头错位）：保存并卸载世界前先退出第一人称实体操控，
                // 让轨道相机回归实体上方安全视角并恢复 nearClip，避免把 0.3m 贴地眼位写入存档导致下次进入镜头穿地错位。
                EntityViewController.Instance?.ExitView(autoPause:false);
                _session.ReturnToMenu(_wasRunning);
                _page="main";_settingsBack="main";_message="世界已保存";_scroll=Vector2.zero;
                Cursor.lockState=CursorLockMode.None;Cursor.visible=true;
            }
            catch(Exception ex){_message="保存失败，尚未返回主界面："+ex.Message;Debug.LogException(ex);}
        }
        // ★ 适配：远端断线/离开只卸载副本，不显示“世界已保存”或误写管理员存档。
        public void ShowNetworkMain(string message)
        {_visible=true;_page="main";_message=message;_scroll=Vector2.zero;GameInputGate.Blocked=true;Capture();}
        private void Quit()
        {
            // ★ 修复（防Bug回归）：保存失败必须留在游戏内显示原因，避免退出时静默丢失进度；退出前先退出实体操控以保存有效轨道镜头。
            try { if (_session.Current != null) { EntityViewController.Instance?.ExitView(autoPause:false); _session.SaveNow(_visible ? _wasRunning : (bool?)null); } }
            catch (Exception ex) { _message = "保存失败，尚未退出：" + ex.Message; Debug.LogException(ex); return; }
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }
        private void OnDestroy()
        {
            if (_session != null) { _session.Loaded -= OnWorldLoaded; _session.Failed -= OnLoadFailed; }
            GameInputGate.Blocked = false; RestoreHud();
        }
    }
}
