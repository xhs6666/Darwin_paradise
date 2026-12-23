using DarwinPark.Core;
using DarwinPark.Entities.Logic;
using DarwinPark.Planet;
using UnityEngine;
namespace DarwinPark.Entities
{
    // ★ 新增：每物理步只计算一次径向/水位/地面及移动资格，独立保留真实重力、入水下沉和接触制动。
    public static class PlanetGroundPhysics
    {
        public static void Advance(PlanetGravity owner,Rigidbody body,Collider collider,PhysicsMaterial material,EntityGeneController genes,EntityGroundProbe probe)
            => Advance(owner,body,collider,material,genes,probe,ServiceLocator.TryGet<SimulationClock>(out var clock)&&!clock.IsRunning,null);

        internal static EntityGroundSample? Advance(PlanetGravity owner,Rigidbody body,Collider collider,PhysicsMaterial material,
            EntityGeneController genes,EntityGroundProbe probe,bool paused,PlanetGroundFrame? frame,EntityGroundSample? prepared=null,bool awake=false)
        {
            using var performance=PerformanceTimings.Measure(PerformanceTimings.Area.Gravity);
            if(body==null||!awake&&body.isKinematic)return null;
            if(paused)
            {EntityGroundProbe.Velocity(body,Vector3.zero);if(body.angularVelocity!=Vector3.zero)body.angularVelocity=Vector3.zero;return null;}
            if(owner.planet==null||!awake&&StationaryBodyRest.RemainsAsleep(body,genes))return null;
            var ground=prepared??(frame.HasValue?probe.Read(frame.Value):probe.Read(owner.planet));var inward=-ground.up;
            Vector3? contactExtents=null;
            // ★ P0 优化：使用严格递增的物理步序号，驱动缓存 Bounds 与非玩家移动体 4 步错峰 Align。
            int fixedStep = PlanetGravityBatch.StepCounter;
            bool isPlayerControlled = owner.ManualControl != null && owner.ManualControl.IsControlled;
            // 基础表达为0时所有移动修饰仍为0，不必为静止实体遍历群体、角色和附着组件。
            float moveSpeed=GroundMotionSnapshot.Speed(genes);
            // ★ 适配：同一物理回调内的重力 AddForce 由 PhysX 在求解时应用，摩擦与岸线可共享求解前的速度和投影。
            var velocity=body.linearVelocity;
            float radialSpeed=Vector3.Dot(velocity,ground.up);
            var tangent=velocity-ground.up*radialSpeed;
            float tangentSquared=tangent.sqrMagnitude;
            if(material!=null){var settings=LocomotionSettings.Load();bool moving=moveSpeed>0&&tangentSquared>settings.frictionMotionThreshold*settings.frictionMotionThreshold;probe.Friction(material,moving?settings.movingFriction:settings.stationaryFriction);}
            float ratio=owner.planetRadius/Mathf.Max(ground.distance,owner.planetRadius);float multiplier=Mathf.Clamp(ratio*ratio,.45f,1),assist=!ground.underwater&&ground.distance>owner.planetRadius+60?Mathf.Min(20,(ground.distance-owner.planetRadius-60)*.25f):0;
            // ★ 适配：使用强类型能力快照跳过无游泳能力实体的字典查表。
            float swimSpeed=0;
            if(genes!=null&&genes.Capabilities.BaseSwimSpeed>0)
                swimSpeed=genes.GetAttribute("swimSpeed");
            if(swimSpeed<=0&&owner.ManualControl!=null)swimSpeed=owner.ManualControl.SwimmingSpeed;
            // ★ 修复：陆生实体在水中且水中体力条未耗尽时，具备应急游泳浮力与推进，不再像石头一样沉底卡死。
            if(swimSpeed<=0&&ground.underwater&&genes!=null&&moveSpeed>0)
            {
                var stamina=Simulation.ActiveSimulationBatch.Read<Vitals.EntityWaterStamina>(genes);
                if(stamina!=null&&!stamina.IsExempt&&!stamina.IsExhausted)
                    swimSpeed=moveSpeed;
            }
            owner.ShoreBlocked=false;
            bool swimming=ground.underwater&&swimSpeed>0;
            if(swimming)
            {
                float swimRadialSpeed=owner.ManualControl!=null?Mathf.Clamp((ground.immersion-.28f)*2.8f,-.75f,.75f):0;
                EntityGroundProbe.Velocity(body,velocity,tangent+ground.up*swimRadialSpeed);
            }
            else body.AddForce(inward*(owner.baseGravity*multiplier+assist),ForceMode.Acceleration);
            if(ground.underwater&&!swimming)
            {
                // ★ 适配：冰期或海面结冰时形成海冰陆桥，陆生生物可直接在冰面行走渡海迁徙而不下沉。
                if(IceAgeSystem.IsSeaFrozenAt(ground.position))
                {
                    if(ground.immersion>0.05f)
                        body.position+=ground.up*Mathf.Min(ground.immersion,0.6f);
                    EntityGroundProbe.Velocity(body,velocity,tangent+ground.up*Mathf.Max(0,radialSpeed));
                    return ground;
                }
                if(owner.ManualControl?.IsControlled==true)
                {
                    // ★ 修复：保留玩家水底上坡/爬岸的正向径向速度，避免被强行压回水底导致卡在水里上不了岸。
                    float clampedRadial = Mathf.Clamp(radialSpeed, -8f, 4.5f);
                    EntityGroundProbe.Velocity(body,velocity,tangent+ground.up*clampedRadial);
                }
                else
                {
                    // ★ 修复（防Bug回归）：非游泳陆生实体落水后，先尝试浅滩瞬间回退；若无缓存干点或水稍深，只要具备移动能力且附近有干地，则施加朝岸挣扎速度与轻浮力脱困，避免原地清零溺亡。
                    if(SimulationOptimization.Current.shoreEscapeGuard&&
                        probe.TryRecoverShallowShore(in ground,body.position,out var dryPos))
                    {
                        owner.ShoreBlocked=true;
                        body.position=dryPos;
                        var recover=(dryPos-ground.position);
                        recover-=ground.up*Vector3.Dot(recover,ground.up);
                        EntityGroundProbe.Velocity(body,velocity,recover.sqrMagnitude>1e-6f?recover.normalized*Mathf.Min(1.5f,tangent.magnitude+.5f):inward*Mathf.Max(0,-radialSpeed));
                        return ground;
                    }
                    if(moveSpeed>0&&Ecology.EntityWaterNavigation.TryFindNearestDryWorldDirection(probe.Builder,ground.position,out var escapeDir))
                    {
                        float scrambleSpeed=Mathf.Clamp(moveSpeed*0.65f,1.6f,4.5f);
                        float lift=Mathf.Clamp(ground.immersion*1.2f,0f,0.9f);
                        EntityGroundProbe.Velocity(body,velocity,escapeDir*scrambleSpeed+ground.up*lift);
                        return ground;
                    }
                    EntityGroundProbe.Velocity(body,velocity,inward*Mathf.Max(0,-radialSpeed));
                }
            }
            else if(genes != null && swimSpeed <= 0)
            {
                probe.RecordDryPosition(in ground);
                // ✦ 修复：玩家手动操控不施加海岸空气墙阻挡；AI 实体继续保留海岸防误入水守卫。
                // ★ P0 优化：复用 PlanetGravity 缓存的碰撞体尺寸（每 16 步或基因变更刷新），彻底消除每物理步千次 Collider.bounds 原生跨界；
                // 仍完整执行精确的 ReuseDrySweep / ContainsDryMotionSweep 河道与岸线认证（遵循规则 4 防原地闪退）。
                if(!isPlayerControlled&&tangentSquared>=1e-8f)
                {
                    owner.RefreshCachedBounds(collider, genes, ground.position, fixedStep);
                    float bodyRadius = owner.CachedBoundRadius;
                    var safe=frame.HasValue
                        ? GuardVelocityCached(owner,body,ground,probe,tangent,frame.Value,bodyRadius,owner.CachedExtentsY,owner.CachedCenterOffset)
                        : LandRoutePlan.SafeVelocity(probe.Builder,ground.position,tangent,bodyRadius);
                    owner.ShoreBlocked=safe.sqrMagnitude==0;
                    if(!safe.Equals(tangent))EntityGroundProbe.Velocity(body,velocity,safe+ground.up*radialSpeed);
                }

            }
            // 与旧20米向内射线保持同一资格；穿地由共享安全网处理，不能把地下误当成已接触。
            if(!ground.hasSurface||ground.altitude<0||ground.altitude>20)return ground;
            // ★ P0 优化：使用缓存的 CachedExtentsY，且非玩家移动实体每 4 个物理步执行一次高速 Align，削减 75% MoveRotation 原生跨界且贴地姿态仍平滑。
            float radius=contactExtents?.y??owner.CachedExtentsY;
            bool doAlign = isPlayerControlled || moveSpeed <= 0 || (((owner.BatchIndex + fixedStep) & 3) == 0);
            float alignRate = isPlayerControlled || moveSpeed <= 0 ? 15f : 36f;
            if(ground.altitude<=radius+.5f)
            {
                if(moveSpeed<=0)
                {
                    var contactVelocity=body.linearVelocity;var contactTangent=contactVelocity-ground.normal*Vector3.Dot(contactVelocity,ground.normal);
                    if(contactTangent.sqrMagnitude>.01f)EntityGroundProbe.Velocity(body,contactVelocity,contactVelocity-contactTangent*.9f);
                    EntityGroundProbe.Align(body,ground.normal,15);
                    StationaryBodyRest.TryRest(body,genes,collider,ground,owner.planet,moveSpeed);
                }
                else if(doAlign) EntityGroundProbe.Align(body,ground.normal,alignRate);
            }
            else if(doAlign) EntityGroundProbe.Align(body,ground.up,isPlayerControlled ? 5f : 10f);
            return ground;
        }

        private static Vector3 GuardVelocityCached(PlanetGravity owner,Rigidbody body,EntityGroundSample ground,
            EntityGroundProbe probe,Vector3 tangent,in PlanetGroundFrame frame,float radius,float extentsY,Vector3 centerOffset)
        {
            var graph=frame.data?.Navigation;
            float? localSweepRadius=null;
            if(graph!=null&&frame.options.certifiedLandMotion&&frame.direct&&ground.hasSurface&&
                radius>0&&ground.altitude>=0&&ground.altitude<=extentsY+.5f&&
                owner.ManualControl?.IsControlled!=true)
            {
                // ★ P0 优化：复用已缓存的 centerOffset 保守包络，消除每物理步 1000+ 次 body.worldCenterOfMass 原生跨界。
                float envelope=radius+centerOffset.magnitude*3f;
                localSweepRadius=envelope*frame.localRadiusScale;
                if(frame.options.queuedGroundUpdates&&probe.ReuseDrySweep(graph,frame.toLocal,tangent,localSweepRadius.Value))
                    return tangent;
            }
            return LandRoutePlan.SafeVelocityLocal(graph,frame.toLocal,frame.toWorld,probe.LocalPosition,tangent,radius,localSweepRadius);
        }

        private static Vector3 GuardVelocity(PlanetGravity owner,Rigidbody body,EntityGroundSample ground,
            EntityGroundProbe probe,Vector3 tangent,in PlanetGroundFrame frame,Bounds? bounds,float radius)
        {
            var graph=frame.data?.Navigation;
            float? localSweepRadius=null;
            if(graph!=null&&frame.options.certifiedLandMotion&&frame.direct&&ground.hasSurface&&
                bounds.HasValue&&radius>0&&ground.altitude>=0&&ground.altitude<=bounds.Value.extents.y+.5f&&
                owner.ManualControl?.IsControlled!=true)
            {
                // ★ 适配：从刚体中心计算整个身体扫掠，异形碰撞体与偏心旋转需要额外保守余量。
                float envelope=radius+(bounds.Value.center-ground.position).magnitude+
                    2*(body.worldCenterOfMass-ground.position).magnitude;
                localSweepRadius=envelope*frame.localRadiusScale;
                if(frame.options.queuedGroundUpdates&&probe.ReuseDrySweep(graph,frame.toLocal,tangent,localSweepRadius.Value))
                    return tangent;
            }
            return LandRoutePlan.SafeVelocityLocal(graph,frame.toLocal,frame.toWorld,probe.LocalPosition,tangent,radius,localSweepRadius);
        }


        // ★ 新增：操控实体的穿地修正与引力共用真实接触面，不重复从球外发射长射线。
        public static bool ResolvePenetration(Rigidbody body,Collider collider,EntityGroundSample sample,out bool cancelJump)
        {
            cancelJump=false;if(!sample.hasSurface||collider==null)return false;var bounds=collider.bounds;var up=sample.up;
            float support=Vector3.Dot(bounds.extents,new Vector3(Mathf.Abs(up.x),Mathf.Abs(up.y),Mathf.Abs(up.z))),gap=Vector3.Dot(bounds.center-sample.point,up)-support;if(gap>=0)return false;
            body.position+=up*(-gap+Physics.defaultContactOffset);float radial=Vector3.Dot(body.linearVelocity,up);
            if(radial<0){EntityGroundProbe.Velocity(body,body.linearVelocity-up*radial);cancelJump=true;}return true;
        }

        // ★ 新增：安全网复用真实三角形地表；接地时不再重复采样高度，高空拉回仍逐物理步累计。
        public static void AdvanceAnchor(EntitySurfaceAnchor settings,Rigidbody body,EntityGroundSample surface,ref float airTime)
        {
            if(!surface.hasSurface||surface.distance<1)return;if(surface.underwater){airTime=0;return;}
            float altitude=surface.altitude;var up=surface.up;
            if(altitude< -2){body.position=surface.point+up*.5f;EntityGroundProbe.Velocity(body,Vector3.ProjectOnPlane(body.linearVelocity,up));airTime=0;return;}
            if(altitude<=settings.maxAltitude){airTime=0;return;}
            airTime+=Time.fixedDeltaTime;var velocity=body.linearVelocity;float outward=Vector3.Dot(velocity,up);
            if(outward>0)EntityGroundProbe.Velocity(body,velocity-up*outward);
            float pull=Mathf.Min(settings.pullAcceleration,4+(altitude-settings.maxAltitude)*8);body.AddForce(-up*pull,ForceMode.Acceleration);
            if(airTime>=settings.rescueDelay||altitude>settings.rescueAltitude){body.position=surface.point+up;EntityGroundProbe.Velocity(body,Vector3.ProjectOnPlane(body.linearVelocity,up)*.5f);airTime=0;}
        }

        // ★ 修复（防Bug回归）：径向落点可能离斜坡真正接触点较远；只有实际星球表面接触才能休眠，不接受延长平面或其他实体。
        public static bool VerifyRestContact(Collider body,Collider ground,Vector3 point,Vector3 normal,float slack)
        {
            if((body.ClosestPoint(point)-point).sqrMagnitude<=slack*slack)return true;
            var bounds=body.bounds;EntityGroundProbe.Raycasts++;
            return ground.Raycast(new Ray(bounds.center,-normal),out var actual,bounds.extents.magnitude+slack)&&(body.ClosestPoint(actual.point)-actual.point).sqrMagnitude<=slack*slack;
        }
    }
}
