using DarwinPark.Genetics;
using DarwinPark.Core;
using DarwinPark.Entities.Simulation;
using DarwinPark.Entities.Ecology;
using DarwinPark.Planet;
using UnityEngine;
namespace DarwinPark.Entities.Logic
{
    // ★ 新增：行动执行中枢指令，集中处理运动模式、路径、转向与物理速度；不自行选择食物或感知目标。
    public class LocomotionGeneLogic : IGeneLogic
    {
        private EntityGeneController _controller;private Rigidbody _rb;private Collider _collider;private PlanetGravity _gravity;private PlanetTerrainMeshBuilder _planet;private LocomotionSettings _settings;private readonly LandRoutePlan _landRoute=new();
        public virtual void Initialize(EntityGeneController controller,GeneInstance gene){_controller=controller;_rb=controller.GetComponent<Rigidbody>();_collider=controller.GetComponent<Collider>();_gravity=controller.GetComponent<PlanetGravity>();_planet=EcologyQueries.Planet??Object.FindFirstObjectByType<PlanetTerrainMeshBuilder>();_settings=LocomotionSettings.Load();}
        public void OnUpdate(float dt){}
        internal Vector3 WanderDestination(Vector3 heading,float distance)
        {
            Vector3 current=_rb!=null?_rb.position:_controller.transform.position;
            if(_planet==null)return current;
            var transform=_planet.transform;
            var radial=(current-transform.position).normalized;
            var tangent=Vector3.ProjectOnPlane(heading,radial).normalized;
            var graph=_planet.Data?.Navigation;
            if(graph==null||_controller.GetAttribute("swimSpeed")>0)return current+tangent*distance;
            var start=PlanetTerrainSampler.WorldToLocalDirection(transform,current);
            float reach=Mathf.Min(distance,graph.Settings.waypointArrival*3.5f);
            for(int attempt=0;attempt<6;attempt++)
            {
                var offset=Quaternion.AngleAxis(attempt*137.5f,radial)*tangent*(reach*(1-attempt*.12f));
                var goal=PlanetTerrainSampler.WorldToLocalDirection(transform,current+offset);
                // ★ 修复（防Bug回归）：漫游目标额外检查岸线缓冲，避免陆生实体把漫游点选在水岸边缘。
                if(graph.Segment(start,goal)&&EntityWaterNavigation.HasSafeShoreBuffer(graph,goal,1.5f))
                    return transform.TransformPoint(goal*PlanetCoordinate.SurfaceRadius(graph.Terrain,goal));
            }
            return current;
        }
        public void Move(Vector3 position, float speed, float dt)
        {
            if(_rb==null)_rb=_controller.GetComponent<Rigidbody>();if(_planet==null)_planet=EcologyQueries.Planet;if(_rb==null||_planet==null)return;
            // ★ 适配：同一物理位置不重复写刚体或执行邻居避让，累计步长保持转向平滑度。
            if(!Simulation.ActionMotionBatch.Consume(_controller,ref dt))return;
            var cap = _controller.Capabilities;
            bool frozenSea = IceAgeSystem.IsSeaFrozenAt(_rb.position);
            bool landOnly = cap.BaseSwimSpeed <= 0 && !frozenSea;
            bool aquaticOnly = !landOnly && cap.IsStrictlyAquatic;
            Vector3 current=_rb.position;
            Vector3 radial = (current-_planet.transform.position).normalized;
            float scale = ServiceLocator.TryGet<SimulationClock>(out var clock) ? clock.MotionTimeScale : 1;
            float speedLimit=EntityMovementLimits.Speed(speed)*scale;

            // ★ 新增：水中体力条联动——体力耗尽无法游泳（停止水中推进）；未耗尽且水中体力不足 45% 或陆生落水时全力游向最近干地求生。
            var waterStamina=OptionalComponent.Read<Vitals.EntityWaterStamina>(_controller);
            bool inOpenWater=!frozenSea&&_planet.IsSubmerged(current);
            if(inOpenWater&&waterStamina!=null&&!waterStamina.IsExempt)
            {
                if(waterStamina.IsExhausted)
                {
                    if(!_rb.isKinematic)EntityGroundProbe.Velocity(_rb,radial*Mathf.Min(0,Vector3.Dot(_rb.linearVelocity,radial)));
                    return;
                }
                if((landOnly||waterStamina.NeedsShoreEscape)&&EntityWaterNavigation.TryFindNearestDryWorldDirection(_planet,current,out var escapeDir))
                {
                    float emergencyRatio=cap.BaseSwimSpeed>0?0.80f:0.55f;
                    float escapeSpeed=Mathf.Clamp(speedLimit*emergencyRatio,1.8f,_settings.maximumMoveSpeed*scale);
                    if(_rb.isKinematic)
                    {
                        var owner=Simulation.ActiveSimulationBatch.Read<DarwinEntity>(_controller);
                        if(owner!=null&&owner.SimHandle.IsValid)CoreSim.EntitySimStore.SetVelocity(owner.SimHandle,escapeDir*escapeSpeed);
                        return;
                    }
                    if(escapeDir.sqrMagnitude>1e-6f)_rb.MoveRotation(Quaternion.RotateTowards(_rb.rotation,Quaternion.LookRotation(escapeDir,radial),_settings.turnDegreesPerSecond*dt));
                    float inwardEscape=Mathf.Min(0,Vector3.Dot(_rb.linearVelocity,radial));
                    _rb.linearVelocity=escapeDir*escapeSpeed+radial*inwardEscape;
                    return;
                }
            }

            if(landOnly&&!_landRoute.Resolve(_planet,current,position,out position))
            {
                // ★ 修复（防Bug回归）：陆生实体若已在浅水/非干地，不再原地清零速度等溺亡，而是主动朝最近干地脱困。
                var graph=_planet.Data?.Navigation;
                if(graph!=null&&!graph.Dry(PlanetTerrainSampler.WorldToLocalDirection(_planet.transform,current))&&
                   EntityWaterNavigation.TryFindNearestDryWorldDirection(_planet,current,out var escapeDir))
                {
                    float escapeSpeed=Mathf.Clamp(speedLimit*.72f,1.5f,_settings.maximumMoveSpeed*scale);
                    if(_rb.isKinematic)
                    {
                        var owner=Simulation.ActiveSimulationBatch.Read<DarwinEntity>(_controller);
                        if(owner!=null&&owner.SimHandle.IsValid)CoreSim.EntitySimStore.SetVelocity(owner.SimHandle,escapeDir*escapeSpeed);
                        return;
                    }
                    if(escapeDir.sqrMagnitude>1e-6f)_rb.MoveRotation(Quaternion.RotateTowards(_rb.rotation,Quaternion.LookRotation(escapeDir,radial),_settings.turnDegreesPerSecond*dt));
                    float inwardEscape=Mathf.Min(0,Vector3.Dot(_rb.linearVelocity,radial));
                    _rb.linearVelocity=escapeDir*escapeSpeed+radial*inwardEscape;
                    return;
                }
                if(!_rb.isKinematic)EntityGroundProbe.Velocity(_rb,radial*Mathf.Min(0,Vector3.Dot(_rb.linearVelocity,radial)));
                return;
            }
            Vector3 toward = Vector3.ProjectOnPlane(position-current, radial);
            Vector3 heading=toward.normalized;
            // ★ 修复（防Bug回归）：分片合并步 dt 大于单帧 Time.deltaTime 时，按实际步长限速，避免冲过航点后下一轮掉头来回闪跳。
            float stepDuration = Mathf.Max(dt, Time.deltaTime, .001f);
            float physicalSpeed = Mathf.Min(speedLimit, toward.magnitude / stepDuration);
            Vector3 desired = heading * physicalSpeed;
            // ★ Phase III 优化：若该远景实体已从 PhysX 卸载（isKinematic），直接将期望速度写入 EntitySimStore，
            // 由多核 Burst SphericalKinematicStepJob 完成切向移动、O(1) 内陆梯度避水与球面贴地，零 Rigidbody 警告。
            if (_rb.isKinematic)
            {
                var owner = Simulation.ActiveSimulationBatch.Read<DarwinEntity>(_controller);
                if (owner != null && owner.SimHandle.IsValid)
                    CoreSim.EntitySimStore.SetVelocity(owner.SimHandle, Vector3.ClampMagnitude(desired, _settings.maximumMoveSpeed * scale));
                return;
            }
            if(toward.sqrMagnitude>1e-8f)_rb.MoveRotation(Quaternion.RotateTowards(_rb.rotation,Quaternion.LookRotation(heading,radial),_settings.turnDegreesPerSecond*dt));
            // ★ 适配：同群成员保持身体间距，重叠列也向侧面走开，不向王后头顶施加吸附或垂直速度。
            desired=ColonyFormation.Avoid(_controller,desired,speedLimit);
            Vector3 velocity = _rb.linearVelocity;
            float inward = Mathf.Min(0,Vector3.Dot(velocity,radial));
            Vector3 tangent = Vector3.Lerp(Vector3.ProjectOnPlane(velocity,radial),desired,1-Mathf.Exp(-_settings.steering*dt));
            // ★ 适配：接入前瞻式岸线扇形绕行与纯水生防搁浅导航，避免避让/惯性把实体推入水体或岸边死锁。
            float bodyRadius=_collider!=null?_collider.bounds.extents.magnitude:0.4f;
            if(landOnly||aquaticOnly)
            {
                var steered=EntityWaterNavigation.SteerSafeVelocity(_planet,current,tangent,bodyRadius,landOnly,aquaticOnly,out bool blocked,_controller);
                if(landOnly&&(blocked||(_gravity!=null&&_gravity.ShoreBlocked)))_landRoute.Invalidate();
                tangent=steered;
            }
            _rb.linearVelocity = Vector3.ClampMagnitude(tangent,_settings.maximumMoveSpeed*scale) + radial * inward;
        }
        public virtual string GetTooltipInfo()=>"游泳状态可手动入水推进。自主游泳需表达游泳基因。陆地速度与跳跃分别由属性决定。中枢负责自主行为。";
    }
}
