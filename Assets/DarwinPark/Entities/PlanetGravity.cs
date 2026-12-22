using DarwinPark.Core;
using UnityEngine;

namespace DarwinPark.Entities
{
    [RequireComponent(typeof(Rigidbody))]
    public class PlanetGravity : MonoBehaviour
    {
        public Transform planet;
        public float baseGravity = 15f;
        public float planetRadius = 300f;

        private Rigidbody _rb;
        private Collider _col;
        private PhysicsMaterial _surfaceMaterial;
        // ★ 适配：组件/地形与接地结果由独立缓存管理。
        private EntityGroundProbe _grounding;private EntityGeneController _genes;
        private EntitySurfaceAnchor _anchor;
        internal EntityManualControl ManualControl;
        internal bool ShoreBlocked;
        internal int BatchIndex = -1;
        // ★ P0 优化：缓存碰撞体包围盒半径与半高（按体型/每 16 物理步刷新），消除每物理步 1300+ 次 Unity Collider.bounds 原生跨界调用。
        internal float CachedBoundRadius = 0.65f;
        internal float CachedExtentsY = 0.55f;
        internal Vector3 CachedCenterOffset;
        internal int CachedBoundsStep = -999;
        internal int CachedBoundsRevision = -1;
        internal bool HasDynamicBody => _rb != null && !_rb.isKinematic;
        internal Vector3 RawPosition => _rb != null ? _rb.position : transform.position;
        public EntityGroundProbe Grounding=>_grounding??=new EntityGroundProbe(GetComponent<Rigidbody>());

        void Start()
        {
            if (planet == null) planet = GameObject.Find("Planet")?.transform;
            _rb = GetComponent<Rigidbody>();
            _col = GetComponent<Collider>();
            _rb.useGravity = false;
            _rb.constraints = RigidbodyConstraints.FreezeRotationX | RigidbodyConstraints.FreezeRotationZ;
            // ★ P0 优化：普通移动 AI 速度较低，默认使用 Discrete 碰撞检测替代昂贵的 ContinuousDynamic（玩家主控仍按需升级），显著降低 PhysX 求解耗时。
            _rb.collisionDetectionMode = CollisionDetectionMode.Discrete;
            _rb.interpolation = RigidbodyInterpolation.Interpolate;

            // ★ 修复（防Bug回归）：通用引力从未启用游泳光效，不为每个静止实体额外创建GameObject和Light。

            if (_col != null)
            {
                PhysicsMaterial mat = new PhysicsMaterial("PlanetHighFriction");
                mat.dynamicFriction = 1.0f;
                mat.staticFriction = 1.0f;
                mat.bounciness = 0f;
                _col.material = mat;
                _surfaceMaterial=mat;
            }
            PlanetGravityBatch.Register(this);
        }

        private void OnEnable()
        {
            if (_rb != null) PlanetGravityBatch.Register(this);
        }

        private void OnDisable() => PlanetGravityBatch.Unregister(this);

        // ★ 适配：手动 Physics.Simulate 的入口在外部驱动物理步前显式调用。
        public void AdvancePhysicsStep()
        {
            bool paused = ServiceLocator.TryGet<SimulationClock>(out var clock) && !clock.IsRunning;
            AdvancePhysics(paused);
        }

        internal bool TryAdvanceWithGroundSnapshot(in PlanetGroundFrame frame)
        {
            if(_genes==null)_genes=OptionalComponent.Read<EntityGeneController>(this);
            if(StationaryBodyRest.RemainsAsleep(_rb,_genes))return true;
            bool exact=ManualControl?.IsControlled==true;
            var position=_rb.position;
            if(!Grounding.TryReuseUnchanged(frame,position,exact,out var sample)&&
                (exact||!Grounding.TryUpdateDryPatch(frame,position,out sample)))return false;
            AdvancePhysics(false,frame,sample,awake:true);
            return true;
        }

        internal void AdvancePhysics(bool paused, PlanetGroundFrame? frame = null, EntityGroundSample? prepared = null,bool awake=false)
        {
            if (_genes == null) _genes = OptionalComponent.Read<EntityGeneController>(this);
            var sample=PlanetGroundPhysics.Advance(this, _rb, _col, _surfaceMaterial, _genes, Grounding, paused, frame, prepared,awake);
            // ★ 适配：普通实体的安全网复用本步样本。手控可能随后改写位置，继续走靠后的精确入口。
            if(frame.HasValue&&frame.Value.options.queuedGroundUpdates&&ManualControl?.IsControlled!=true&&sample.HasValue)
            {
                if(_anchor==null)_anchor=OptionalComponent.Read<EntitySurfaceAnchor>(this);
                if(_anchor!=null&&_anchor.isActiveAndEnabled)_anchor.AdvanceFromGravity(frame.Value,sample.Value);
            }
        }

        internal void RefreshCachedBounds(Collider col, EntityGeneController genes, Vector3 bodyPos, int step)
        {
            int rev = genes != null ? genes.LogicRevision : 0;
            if (CachedBoundsRevision == rev && step - CachedBoundsStep < 16) return;
            CachedBoundsRevision = rev;
            CachedBoundsStep = step;
            if (col != null)
            {
                var b = col.bounds;
                CachedBoundRadius = b.extents.magnitude;
                CachedExtentsY = b.extents.y;
                CachedCenterOffset = b.center - bodyPos;
            }
        }

        private void OnDestroy(){if(_surfaceMaterial!=null)Destroy(_surfaceMaterial);}
    }
}
