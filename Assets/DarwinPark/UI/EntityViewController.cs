using DarwinPark.Core;
using DarwinPark.Entities;
using DarwinPark.Entities.Stats;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace DarwinPark.UI
{
    /// <summary>★ 新增：双击实体进入锁定第一人称视角；输入、跟随和退出恢复独立于轨道相机。</summary>
    [DefaultExecutionOrder(200)]
    [RequireComponent(typeof(EntityPossessionInput))]
    public sealed class EntityViewController : MonoBehaviour
    {
        public static EntityViewController Instance { get; private set; }
        public DarwinEntity Target { get; private set; }
        public float doubleClickInterval = .35f;
        public float followDistance = 8, followHeight = 4, aimHeight = .5f;
        public float shoulderOffset=1.2f, aimForwardOffset=2f;
        public float minFollowDistance = 3, maxFollowDistance = 25, cameraClearance = .5f;
        public KeyCode exitKey = KeyCode.Escape;
        public LayerMask pickMask = ~0;
        private Camera _camera;
        private OrbitCamera _orbit;
        private EntityManualControl _manual;
        private Vector3 _savedPosition, _forward;
        private Quaternion _savedRotation;
        private Transform _planet;
        private MeshCollider _terrain;
        private float _distance, _height, _lastClickTime = -10;
        private DarwinEntity _lastClicked;
        private bool _active;
        private bool _pausedByExitView;
        private EntityPossessionInput _input;
        private EntityFirstPersonCamera _firstPerson;
        private void Awake() { Instance = this; _input = GetComponent<EntityPossessionInput>(); _firstPerson = gameObject.AddComponent<EntityFirstPersonCamera>();
            // ★ 适配：无界面的Q输入独立接入，不再安装免费生成补给的按钮工具。
            if(GetComponent<EnergyBlockInput>()==null)gameObject.AddComponent<EnergyBlockInput>();
            // ★ 适配：控制模式下在屏幕右下方显示快捷键图标提示列，并挂载顶部居中准星目标简略信息面板与命中反馈。
            if(GetComponent<PossessionHotkeyHUD>()==null)gameObject.AddComponent<PossessionHotkeyHUD>();
            if(GetComponent<TargetCrosshairInfoHUD>()==null)gameObject.AddComponent<TargetCrosshairInfoHUD>(); }
        private void Update()
        {
            if (_active && (Target == null || !Target.isActiveAndEnabled ||
                (Target.GetComponent<EntityStats>() is EntityStats stats && stats.TryGet("health",out float hp) && hp <= 0)))
            { ExitView(); return; }
            if(GameInputGate.Blocked){if(_active)_input.Suspend();return;}
            bool typing = IsTyping();
            // ★ 适配：有暂停菜单时 Esc 专用于暂停，Tab 退出实体操控，防止锁鼠标后无法返回轨道视角。
            // ★ 适配：退出实体视角与设置页绑定一致，Esc继续专用于菜单。
            var viewExitKey = ControlBindings.Get(ControlAction.ExitView);
            if (_active && Input.GetKeyDown(viewExitKey)) { ExitView(); return; }
            bool overUI = EventSystem.current != null && EventSystem.current.IsPointerOverGameObject();
            bool placing = OrbitCamera.IsDraggingUI || (EntityPlacementTool.Instance != null && EntityPlacementTool.Instance.IsPlacing);
            if (!_active && !WorldAuthority.RtsMode && !typing && !overUI && !placing && Input.GetMouseButtonDown(0))
            {
                var camera = Camera.main;
                if (camera != null && Physics.Raycast(camera.ScreenPointToRay(Input.mousePosition),out var hit,camera.farClipPlane,pickMask,QueryTriggerInteraction.Ignore))
                    RegisterClick(hit.collider.GetComponentInParent<DarwinEntity>(),Time.unscaledTime);
                else RegisterClick(null,Time.unscaledTime);
            }
            if (!_active) return;
            // ★ 适配：捕获鼠标后左键只攻击，准星不参与 UI 射线，世界双击拾取不再抢占。
            bool blocked = typing || placing;
            Vector3 up = (Target.transform.position-_planet.position).normalized;
            _forward=EntityFirstPersonCamera.LookDirection(up,_forward,0);
            _input.Tick(blocked,up,ref _forward,ref _height,ref _distance,minFollowDistance,maxFollowDistance);
        }
        // ★ 新增：同一实体的双击才切换，UI/空白点击不会沿用上一次命中。
        public void RegisterClick(DarwinEntity entity, float time)
        {
            bool twice = entity != null && entity == _lastClicked && time-_lastClickTime <= doubleClickInterval && time >= _lastClickTime;
            _lastClicked = entity; _lastClickTime = time;
            if (twice) { _lastClicked = null; EnterView(entity); }
        }
        public bool EnterView(DarwinEntity entity)
        {
            if (entity == null || !entity.isActiveAndEnabled) return false;
            // ★ 适配：联机选择先经服务端分配，成员不能借双击切换到其他玩家实体。
            if(LanSession.Instance?.AllowView(entity)==false)return false;
            // ★ 新增：生存模式限制只能控制本种群实体或当前主控实体三代以内的实体。
            if(!DarwinPark.Entities.Ecology.PlayerLineageTracker.CanControlInSurvival(entity,out string denyReason))
            {
                SurvivalModeHUD.NotifyDenied(denyReason);
                return false;
            }
            var camera = Camera.main; var orbit = camera != null ? camera.GetComponent<OrbitCamera>() : null;
            if (orbit == null || orbit.target == null) { Log.Error(Log.Tag.UI,"实体视角需要主相机与星球轨道目标"); return false; }
            if (entity.GetComponent<Rigidbody>() == null || entity.GetComponent<EntityGeneController>() == null) return false;
            if (_active) ExitView(autoPause: false);
            EntityPlacementTool.Instance?.CancelPlacement();
            _camera = camera; _orbit = orbit; _planet = orbit.target; _terrain = _planet.GetComponent<MeshCollider>();
            _savedPosition = camera.transform.position; _savedRotation = camera.transform.rotation;
            _forward=EntityFirstPersonCamera.LookDirection((entity.transform.position-_planet.position).normalized,camera.transform.up,0);
            _distance = followDistance; _height = followHeight;
            Target = entity; _manual = entity.GetComponent<EntityManualControl>() ?? entity.gameObject.AddComponent<EntityManualControl>();
            _manual.BeginControl(_planet); _active = true; _orbit.EntityViewActive = true;
            SimulationClock.ControlModeActive = true;
            DarwinPark.Entities.Ecology.PlayerLineageTracker.EnsureInitial(entity);
            // ★ 适配：清理旧输入框焦点，进入时立即锁鼠标并生成准星。
            EventSystem.current?.SetSelectedGameObject(null);
            _input.Begin(_manual,_planet,_height,_distance);
            // ★ 适配：锁定眼位，不再用偏肩追随镜头。
            _firstPerson.Begin(entity, camera);
            // ★ 修复：退出控制模式自动暂停后，重新进入实体控制时自动恢复时间流动。
            if (_pausedByExitView && !WorldAuthority.Online && WorldRuntimeGate.Ready && !WorldRuntimeGate.Loading
                && ServiceLocator.TryGet<SimulationClock>(out var resumeClock) && !resumeClock.IsRunning)
            {
                resumeClock.Play();
            }
            _pausedByExitView = false;
            // ★ 修复（防Bug回归）：按用户要求不创建操控提示栏或按钮，仅保留键盘操作。
            return true;
        }
        private void LateUpdate()
        {
            if (!_active || Target == null || _camera == null || _planet == null) return;
            Vector3 up = (Target.transform.position-_planet.position).normalized;
            Vector3 forward=EntityFirstPersonCamera.LookDirection(up,_forward,0);
            // ★ 适配：最终相机和攻击射线由同一个眼位/朝向生成。
            _firstPerson.Apply(up,forward,_input.Pitch,_manual);
        }
        public void ExitView() => ExitView(autoPause: true);

        public void ExitView(bool autoPause)
        {
            if (!_active) return;
            _active = false;
            SimulationClock.ControlModeActive = false;
            _input?.End();
            _firstPerson?.End();
            if (_manual != null) _manual.Release();
            if (_orbit != null) _orbit.EntityViewActive = false;
            // ★ 修复（防Bug回归）：操控后实体已经离开出生处，退出应对准其当前位置，不能恢复旧镜头而丢失实体。
            if (_orbit != null && Target != null) _orbit.ReturnToEntity(Target.transform.position);
            else if (_camera != null) _camera.transform.SetPositionAndRotation(_savedPosition,_savedRotation);
            Target = null; _manual = null; _lastClicked = null;

            // ★ 新增：脱离实体控制后自动暂停游戏（联机或切换控制目标时不暂停）。
            if (autoPause && !WorldAuthority.Online && WorldRuntimeGate.Ready && !WorldRuntimeGate.Loading
                && ServiceLocator.TryGet<SimulationClock>(out var clock) && clock.IsRunning)
            {
                clock.Pause();
                _pausedByExitView = true;
            }
        }
        private static bool IsTyping()
        {
            var selected = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
            return selected != null && selected.GetComponentInParent<InputField>() is InputField input && input.isFocused;
        }
        private void OnDisable() => ExitView(autoPause: false);
        private void OnDestroy() { ExitView(autoPause: false); if (Instance == this) Instance = null; }
    }
}
