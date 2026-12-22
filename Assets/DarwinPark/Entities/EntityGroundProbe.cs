using DarwinPark.Core;
using DarwinPark.Planet;
using UnityEngine;
namespace DarwinPark.Entities
{
    public readonly struct EntityGroundSample
    {
        public readonly Vector3 position,center,up,point,normal;public readonly float distance,altitude,immersion;public readonly bool hasSurface,underwater;public readonly MeshCollider ground;
        public EntityGroundSample(Vector3 position,Vector3 center,Vector3 up,Vector3 point,Vector3 normal,float distance,bool hasSurface,bool underwater,MeshCollider ground,float immersion=0)
        {this.position=position;this.center=center;this.up=up;this.point=point;this.normal=normal;this.distance=distance;this.hasSurface=hasSurface;this.underwater=underwater;this.ground=ground;this.immersion=immersion;altitude=hasSurface?Vector3.Dot(position-point,up):0;}
    }
    // ★ 新增：重力、地表安全网和操控穿地修正共享同一物理位置的地形样本，传送/重建/缩放立即失效。
    public sealed class EntityGroundProbe
    {
        private readonly GroundSurfacePatch _patch=new();private float _next;private Vector3 _samplePosition;
        private readonly Rigidbody _body;private readonly GravityProbeCache _legacy=new();private Transform _planet;private PlanetTerrainMeshBuilder _builder;private MeshCollider _ground;private PlanetTerrainData _data;private Mesh _mesh;private Matrix4x4 _matrix;private Vector3 _position;private float _stamp=float.NaN,_radius,_height,_water;private EntityGroundSample _sample;private bool _enabled,_direct;
        public static long CrossStepReused;
        public static long UnchangedSamples,ShoreCertificateHits,DryPatchUpdates;
        public static long DirectSamples,Raycasts,ReusedSamples,RotationWrites,VelocityWrites,SkippedWrites,Steps;
        internal PlanetTerrainMeshBuilder Builder => _builder;
        internal Vector3 LocalPosition {get;private set;}
        private float _shoreClearance=float.PositiveInfinity;
        private LandNavigationGraph _sweepGraph;
        private Vector3 _sweepCenter;
        private float _sweepRadius,_sweepClearance,_sweepWaterUpper;
        private bool _exactWater,_hasLastDry;
        private Vector3 _lastDryPosition;
        private float _lastRecoverTime = -10f;
        internal bool NearWater(float distance)=>_sample.underwater||_shoreClearance<=distance;
        // ★ 新增：记录非游泳陆生个体最近一次确认干爽的坐标；若在相邻移动中被碰撞推入浅水，可瞬间回退岸上避免原地溺死锁。
        internal void RecordDryPosition(in EntityGroundSample sample)
        {
            if(sample.hasSurface&&!sample.underwater&&_shoreClearance>.25f)
            {
                _hasLastDry=true;
                _lastDryPosition=sample.position;
            }
        }
        internal bool TryRecoverShallowShore(in EntityGroundSample sample,Vector3 current,out Vector3 dryPosition)
        {
            dryPosition=default;
            // ★ 修复（防原地闪退）：限制浅滩回退冷却（0.45s），防止河岸处逐物理步反复瞬移拉回造成鬼畜抖动。
            if(!_hasLastDry||!sample.underwater||sample.immersion>.75f||Time.fixedTime-_lastRecoverTime<0.45f)return false;
            if((current-_lastDryPosition).sqrMagnitude>16f){_hasLastDry=false;return false;}
            _lastRecoverTime=Time.fixedTime;
            dryPosition=_lastDryPosition;
            return true;
        }
        public EntityGroundProbe(Rigidbody body){_body=body;}
        private bool SameTerrain(in PlanetGroundFrame frame) =>
            ReferenceEquals(_planet,frame.planet)&&ReferenceEquals(_builder,frame.builder)&&
            ReferenceEquals(_ground,frame.ground)&&ReferenceEquals(frame.data,_data)&&ReferenceEquals(frame.mesh,_mesh)&&
            frame.toWorld.Equals(_matrix)&&frame.radius==_radius&&frame.height==_height&&frame.water==_water&&
            frame.enabled==_enabled&&frame.direct==_direct;

        // ★ 新增：位置和地形完全相同时，样本对后续固定步同样有效；速度不改变当前位置的地表或水位。
        internal bool TryReuseUnchanged(in PlanetGroundFrame frame,Vector3 position,bool needsExactWater,out EntityGroundSample sample)
        {
            sample=_sample;
            if((!_exactWater&&(needsExactWater||!frame.options.certifiedLandMotion||_shoreClearance<=frame.options.shorePriorityDistance))||
                !position.Equals(_position)||!SameTerrain(frame))return false;
            _stamp=frame.fixedTime;UnchangedSamples++;ReusedSamples++;
            return true;
        }

        // ★ 新增：陆块证实水面上界、三角形证实当前位置时，仅重新投影，不查水系或地形索引。
        internal bool TryUpdateDryPatch(in PlanetGroundFrame frame,Vector3 position,out EntityGroundSample sample)
        {
            sample=default;
            if(!frame.direct||!frame.options.certifiedLandMotion||_sweepRadius<=0||
                _sweepGraph!=frame.data?.Navigation||_sweepGraph.Settings.shoreClearance!=_sweepClearance||
                !SameTerrain(frame))return false;
            var local=frame.toLocal.MultiplyPoint3x4(position);
            if((local-_sweepCenter).sqrMagnitude>=_sweepRadius*_sweepRadius)return false;
            float localRadius=local.magnitude;
            float waterMargin=localRadius-_sweepWaterUpper;
            if(!(waterMargin>0))return false;
            var offset=position-frame.center;
            float distance=offset.magnitude;
            if(!(distance>0))return false;
            var up=offset/distance;
            if(!_patch.TryReadInterior(frame.center,up,out var point,out var normal))return false;
            float clearance=frame.toLocal.MultiplyPoint3x4(point).magnitude-_sweepWaterUpper;
            if(!(clearance>frame.options.shorePriorityDistance))return false;
            _stamp=frame.fixedTime;_position=position;LocalPosition=local;_shoreClearance=clearance;_exactWater=false;
            sample=_sample=new EntityGroundSample(position,frame.center,up,point,normal,distance,true,false,frame.ground,-waterMargin);
            DryPatchUpdates++;CrossStepReused++;ReusedSamples++;
            return true;
        }

        // ★ 新增：速度或身体尺寸变化后也重新验证整个扫掠终点。离开已认证范围才查新区域。
        internal bool ReuseDrySweep(LandNavigationGraph graph,in Matrix4x4 toLocal,Vector3 tangent,float bodyRadius)
        {
            var start=LocalPosition;
            var relativeEnd=toLocal.MultiplyVector(tangent)*Mathf.Max(.0001f,Time.fixedDeltaTime);
            if(_sweepGraph==graph&&_sweepClearance==graph.Settings.shoreClearance)
            {
                float available=_sweepRadius-bodyRadius;
                var offset=start-_sweepCenter;
                if(available>0&&offset.sqrMagnitude<available*available&&
                    (offset+relativeEnd).sqrMagnitude<available*available)
                {
                    ShoreCertificateHits++;
                    return true;
                }
                if(start.Equals(_sweepCenter))return false;
            }
            _sweepGraph=graph;_sweepCenter=start;_sweepClearance=graph.Settings.shoreClearance;
            if(!graph.TryDryMotionRadius(start,out _sweepRadius,out _sweepWaterUpper))return false;
            float reach=_sweepRadius-bodyRadius;
            return reach>0&&relativeEnd.sqrMagnitude<reach*reach;
        }
        internal EntityGroundSample ReadForAnchor(Transform planet)
        {
            // Late physics callers share this step's sample, but teleports and terrain changes invalidate it.
            if(_exactWater&&_stamp==Time.fixedTime&&_planet==planet&&_body.position.Equals(_position)&&
                _builder!=null&&ReferenceEquals(_builder.Data,_data)&&_ground!=null&&
                _ground.sharedMesh==_mesh&&_ground.enabled==_enabled&&planet.localToWorldMatrix==_matrix)
            {ReusedSamples++;return _sample;}
            return Read(planet);
        }
        // ★ 新增：多线程纯数值预解直接地形与水位采样，不触碰 Unity 组件或共享写缓存，随后在主线程落盘并填充三角形平面补丁。
        internal static void ComputeDirectSampleParallel(
            in PlanetGroundFrame frame,
            Vector3 position,
            out EntityGroundSample sample,
            out Vector3 localPosition,
            out RadialSurfaceHit surface,
            out float localWater,
            out bool found)
        {
            var offset = position - frame.center;
            float distance = offset.magnitude;
            Vector3 up = distance > 0 ? offset / distance : Vector3.up;
            localPosition = frame.toLocal.MultiplyPoint3x4(position);
            float localRadius = localPosition.magnitude;
            Vector3 direction = localRadius > 1e-6f ? localPosition / localRadius : Vector3.up;
            localWater = frame.data != null
                ? PlanetCoordinate.WaterSurfaceRadius(frame.data, direction)
                : 0f;

            Vector3 point = default, normal = up;
            found = RadialTerrainSurface.TrySampleLocal(frame.data, localPosition, out surface);
            if (found)
            {
                point = frame.toWorld.MultiplyPoint3x4(surface.point);
                normal = (frame.rotation * surface.normal).normalized;
            }
            float immersion = frame.data != null ? localWater - localRadius : frame.water - distance;
            sample = new EntityGroundSample(position, frame.center, up, point, normal, distance, found, immersion > 0, frame.ground, immersion);
        }

        internal void CommitParallelDirectSample(
            in PlanetGroundFrame frame,
            Vector3 position,
            in EntityGroundSample sample,
            Vector3 localPosition,
            in RadialSurfaceHit surface,
            float localWater,
            bool found)
        {
            Steps++;
            LocalPosition = localPosition;
            if (found)
            {
                DirectSamples++;
                _patch.Capture(frame.data, frame.toWorld, frame.center, surface.triangle);
                _next = frame.fixedTime + frame.options.groundProbeSeconds;
                _samplePosition = position;
            }
            else
            {
                _patch.Clear();
            }
            _planet = frame.planet;
            _builder = frame.builder;
            _ground = frame.ground;
            _position = position;
            _matrix = frame.toWorld;
            _data = frame.data;
            _mesh = frame.mesh;
            _radius = frame.radius;
            _height = frame.height;
            _water = frame.water;
            _enabled = frame.enabled;
            _direct = frame.direct;
            _stamp = frame.fixedTime;
            _exactWater = true;
            _shoreClearance = found && frame.data != null
                ? frame.toLocal.MultiplyPoint3x4(sample.point).magnitude - localWater
                : float.PositiveInfinity;
            _sample = sample;
        }

        public EntityGroundSample Read(Transform planet)
            => planet == null ? default : Read(new PlanetGroundFrame(planet,SimulationOptimization.Current));

        internal EntityGroundSample Read(in PlanetGroundFrame frame)
        {
            using var performance=PerformanceTimings.Measure(PerformanceTimings.Area.GroundQuery);
            Steps++;
            var position=_body.position;
            bool unchanged=SameTerrain(frame);
            if(_exactWater&&unchanged&&_stamp==frame.fixedTime&&position.Equals(_position))
            {
                ReusedSamples++;
                return _sample;
            }

            var offset=position-frame.center;
            float distance=offset.magnitude;
            Vector3 up=distance>0?offset/distance:Vector3.up;
            var local=frame.toLocal.MultiplyPoint3x4(position);
            LocalPosition=local;
            float localRadius=local.magnitude;
            Vector3 direction=localRadius>1e-6f?local/localRadius:Vector3.up;
            float localWater=frame.data!=null
                ? frame.data.Navigation?.WaterRadius(direction)??PlanetCoordinate.WaterSurfaceRadius(frame.data,direction)
                : 0;
            bool found=false;
            Vector3 point=default,normal=up;
            var tuning=frame.options;
            // ★ 适配：近乎不动的身体继续复用当前三角形；每个物理步共享同一网格及坐标变换。
            bool canReuse=unchanged&&frame.direct&&_sample.hasSurface;
            bool reuse=canReuse&&(tuning.certifiedLandMotion
                ? _patch.TryReadInterior(frame.center,up,out point,out normal)
                : frame.fixedTime<_next&&
                    (position-_samplePosition).sqrMagnitude<=tuning.groundProbeMoveTolerance*tuning.groundProbeMoveTolerance&&
                    Mathf.Abs(Vector3.Dot(_body.linearVelocity,up))<=tuning.groundProbeVerticalSpeed&&
                    _patch.TryRead(frame.center,up,out point,out normal));
            if(reuse)
            {
                found=true;
                ReusedSamples++;
                CrossStepReused++;
            }
            else if(frame.direct&&RadialTerrainSurface.TrySampleLocal(frame.data,local,out var surface))
            {
                found=true;
                DirectSamples++;
                point=frame.toWorld.MultiplyPoint3x4(surface.point);
                normal=(frame.rotation*surface.normal).normalized;
                _patch.Capture(frame.data,frame.toWorld,frame.center,surface.triangle);
                _next=frame.fixedTime+tuning.groundProbeSeconds;
                _samplePosition=position;
            }
            else
            {
                _patch.Clear();
                // ★ 适配：自定义网格、非均匀缩放与无效三角形继续经过原射线路径。
                if(frame.enabled)
                {
                    Raycasts++;
                    var ray=new Ray(frame.center+up*(frame.boundsRadius+distance),-up);
                    found=frame.ground.Raycast(ray,out var hit,frame.boundsRadius+distance*2);
                    point=found?hit.point:default;
                    normal=found?hit.normal:up;
                }
            }

            _planet=frame.planet;
            _builder=frame.builder;
            _ground=frame.ground;
            _position=position;
            _matrix=frame.toWorld;
            _data=frame.data;
            _mesh=frame.mesh;
            _radius=frame.radius;
            _height=frame.height;
            _water=frame.water;
            _enabled=frame.enabled;
            _direct=frame.direct;
            _stamp=frame.fixedTime;
            _exactWater=true;
            float immersion=frame.data!=null?localWater-localRadius:frame.water-distance;
            _shoreClearance=found&&frame.data!=null
                ? frame.toLocal.MultiplyPoint3x4(point).magnitude-localWater
                : float.PositiveInfinity;
            return _sample=new EntityGroundSample(position,frame.center,up,point,normal,distance,found,immersion>0,frame.ground,immersion);
        }
        // ★ 适配：沿用原摩擦变更缓存，不再由多个组件各写一次相同材质。
        public void Friction(PhysicsMaterial material,float value)=>_legacy.Friction(material,value);
        public static void Velocity(Rigidbody body,Vector3 value)
            => Velocity(body,body.linearVelocity,value);
        // ★ 适配：重力批已读取当前速度，同一物理步的岸线修正可复用它，避免再次跨原生边界查询。
        internal static void Velocity(Rigidbody body,Vector3 current,Vector3 value)
        {float epsilon=SimulationOptimization.Current.groundVelocityEpsilon;if(value.sqrMagnitude==0?current.sqrMagnitude==0:(current-value).sqrMagnitude<=epsilon*epsilon){SkippedWrites++;return;}body.linearVelocity=value;VelocityWrites++;}
        public static void Align(Rigidbody body,Vector3 normal,float rate)
        {
            var rotation=body.rotation;var up=rotation*Vector3.up;float angle=SimulationOptimization.Current.groundNormalAngleDegrees;
            if(Vector3.Dot(up,normal)>=Mathf.Cos(angle*Mathf.Deg2Rad)){SkippedWrites++;return;}
            var target=Quaternion.FromToRotation(up,normal)*rotation;body.MoveRotation(Quaternion.Slerp(rotation,target,Time.fixedDeltaTime*rate));RotationWrites++;
        }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]private static void Reset(){DryPatchUpdates=UnchangedSamples=ShoreCertificateHits=CrossStepReused=DirectSamples=Raycasts=ReusedSamples=RotationWrites=VelocityWrites=SkippedWrites=Steps=0;}
    }
}
