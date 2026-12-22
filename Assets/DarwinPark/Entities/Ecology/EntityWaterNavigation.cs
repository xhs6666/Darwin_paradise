using System.Runtime.CompilerServices;
using DarwinPark.Genetics;
using DarwinPark.Planet;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    /// <summary>
    /// ★ 新增：重构实体涉水/防溺水寻路与岸线避让导航器。
    /// 解决原版仅 1 物理步预测 + 90°硬停 + 落水切向速度归零导致的大量陆生实体溺亡，
    /// 同时防止纯水生实体搁浅陆地。
    /// </summary>
    public static class EntityWaterNavigation
    {
        private static readonly float[] LandSteerAngles = { 30f, -30f, 60f, -60f, 90f, -90f, 125f, -125f, 160f, -160f, 180f };
        private static readonly float[] AquaticSteerAngles = { 35f, -35f, 70f, -70f, 110f, -110f, 150f, -150f, 180f };
        private sealed class SteerMemory { public int Sign; public float Until; }
        private static ConditionalWeakTable<object, SteerMemory> _steerMemory = new();
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetCache() => _steerMemory = new();

        /// <summary>判断实体是否为纯水生（仅水下呼吸且非两栖，直接读取强类型能力快照）。</summary>
        public static bool IsStrictlyAquatic(EntityGeneController genes)
            => genes != null && genes.Capabilities.IsStrictlyAquatic;

        /// <summary>
        /// 检验漫游/寻路落点周围是否存在干燥岸线安全缓冲，避免陆生实体把落点选在水岸边缘。
        /// </summary>
        public static bool HasSafeShoreBuffer(LandNavigationGraph graph, Vector3 localDir, float bufferMeters = 1.6f)
        {
            if (graph == null) return true;
            Vector3 dir = localDir.normalized;
            // ★ 优化：先查预计算海岸距离场（O(1)），明确处于内陆安全区时直接放行，免去 5 次地形/水位采样。
            if (graph.ShoreDistance != null)
            {
                int cell = graph.Cell(dir);
                float shoreDist = graph.ShoreDistance[cell];
                if (shoreDist >= bufferMeters + graph.CellSpacingMeters)
                    return true;
                if (shoreDist <= -graph.CellSpacingMeters)
                    return false;
            }
            if (!graph.Dry(dir)) return false;

            float planetR = Mathf.Max(1f, graph.Terrain.Radius + graph.Terrain.SeaLevel * graph.Terrain.HeightScale);
            float angStep = bufferMeters / planetR;
            Vector3 refAxis = Mathf.Abs(dir.y) > 0.92f ? Vector3.right : Vector3.up;
            Vector3 t1 = Vector3.Cross(dir, refAxis).normalized * angStep;
            Vector3 t2 = Vector3.Cross(dir, t1).normalized * angStep;

            return graph.Dry((dir + t1).normalized)
                && graph.Dry((dir - t1).normalized)
                && graph.Dry((dir + t2).normalized)
                && graph.Dry((dir - t2).normalized);
        }

        /// <summary>
        /// 当陆生实体因碰撞、斜坡滑落或出生偏差进入浅水/水体时，在陆地导航图上螺旋搜索最近干燥陆地格，
        /// 返回指向最近干地的世界切向逃生方向。
        /// </summary>
        public static bool TryFindNearestDryWorldDirection(
            PlanetTerrainMeshBuilder planet,
            Vector3 currentWorldPos,
            out Vector3 escapeWorldDir,
            int maxRings = 6)
        {
            escapeWorldDir = Vector3.zero;
            var graph = planet?.Data?.Navigation;
            if (graph == null) return false;

            Vector3 localPos = planet.transform.InverseTransformPoint(currentWorldPos);
            if (!TryFindNearestDryLocalDirection(graph, localPos, out Vector3 dryLocalDir, maxRings))
                return false;

            Vector3 radialWorld = (currentWorldPos - planet.transform.position).normalized;
            Vector3 targetWorld = planet.transform.TransformPoint(dryLocalDir * localPos.magnitude);
            Vector3 tangent = Vector3.ProjectOnPlane(targetWorld - currentWorldPos, radialWorld);
            if (tangent.sqrMagnitude < 1e-6f) return false;
            escapeWorldDir = tangent.normalized;
            return true;
        }

        /// <summary>在导航图局部方向上螺旋搜索最近可通行干地格。</summary>
        public static bool TryFindNearestDryLocalDirection(
            LandNavigationGraph graph,
            Vector3 localPos,
            out Vector3 dryLocalDir,
            int maxRings = 6)
        {
            dryLocalDir = Vector3.zero;
            if (graph == null || localPos.sqrMagnitude < 1e-6f) return false;

            Vector3 dir = localPos.normalized;
            int cell = graph.Cell(dir);
            // ★ 优化：优先 O(1) 读取预计算的最近可通行干地格，仅当超出预计算范围时回退螺旋搜索。
            if (graph.NearestDryCell != null)
            {
                int precomputed = graph.NearestDryCell[cell];
                if (precomputed >= 0 && precomputed != cell)
                {
                    dryLocalDir = graph.Directions[precomputed];
                    return true;
                }
            }
            int cx = cell % graph.Width;
            int cy = cell / graph.Width;

            int best = -1;
            float bestDistSq = float.PositiveInfinity;

            for (int ring = 1; ring <= maxRings; ring++)
            {
                for (int dy = -ring; dy <= ring; dy++)
                {
                    int ny = cy + dy;
                    if (ny < 0 || ny >= graph.Height) continue;
                    for (int dx = -ring; dx <= ring; dx++)
                    {
                        if (Mathf.Abs(dx) != ring && Mathf.Abs(dy) != ring) continue;
                        int nx = (cx + dx + graph.Width) % graph.Width;
                        int idx = ny * graph.Width + nx;
                        if (!graph.Walkable[idx]) continue;
                        float dSq = (graph.Directions[idx] - dir).sqrMagnitude;
                        if (dSq < bestDistSq)
                        {
                            bestDistSq = dSq;
                            best = idx;
                        }
                    }
                }
                if (best >= 0) break;
            }

            if (best < 0) return false;
            dryLocalDir = graph.Directions[best];
            return true;
        }

        /// <summary>
        /// 统一前瞻式岸线避让与脱困转向：
        /// - 陆生实体：按多帧前瞻距离检测水体，遇水沿 11 档扇形角平滑绕行；若已落水则自动朝最近干地脱困。
        /// - 纯水生实体：前瞻检测干地，避免搁浅陆地窒息。
        /// </summary>
        public static Vector3 SteerSafeVelocity(
            PlanetTerrainMeshBuilder planet,
            Vector3 currentWorldPos,
            Vector3 desiredTangent,
            float bodyRadius,
            bool landOnly,
            bool aquaticOnly,
            out bool shoreBlocked,
            object ownerKey = null)
        {
            shoreBlocked = false;
            if (planet == null || planet.Data?.Navigation == null) return desiredTangent;
            if (!landOnly && !aquaticOnly) return desiredTangent;

            var graph = planet.Data.Navigation;
            var toLocal = planet.transform.worldToLocalMatrix;
            var toWorld = planet.transform.localToWorldMatrix;
            Vector3 startLocal = toLocal.MultiplyPoint3x4(currentWorldPos);
            Vector3 startDir = startLocal.normalized;
            Vector3 radialWorld = (currentWorldPos - planet.transform.position).normalized;

            float speed = desiredTangent.magnitude;

            if (landOnly)
            {
                // ★ 适配：冰期或局部海面结冰时允许陆生生物沿海冰陆桥渡海迁徙，不触发岸线阻挡。
                if (IceAgeSystem.IsSeaFrozenAt(currentWorldPos))
                    return desiredTangent;

                // 1) 若实体已处于非干地（被推入浅滩/河床），优先朝最近干地脱困，绝不原地锁死等溺亡。
                if (!graph.Dry(startDir))
                {
                    shoreBlocked = true;
                    if (TryFindNearestDryWorldDirection(planet, currentWorldPos, out Vector3 escapeDir))
                        return escapeDir * Mathf.Max(speed * 0.72f, 1.8f);
                    return Vector3.zero;
                }

                if (speed < 1e-4f) return desiredTangent;

                // ★ 新增（阶段 4.2 多核优化）：优先命中本帧并行海岸前瞻缓存，免去主线程 11 角度 Segment 遍历。
                if (ownerKey != null && ParallelShoreLookahead.TryConsume(ownerKey, desiredTangent / speed, speed, out Vector3 cachedVel, out shoreBlocked))
                    return cachedVel;

                // ★ Phase II 优化：O(1) 内陆安全距离与内陆梯度主动避水通道。
                // 1) 处于内陆安全区时直接放行，零 Segment/Dry 调用；
                // 2) 靠近岸线且朝水移动时，单次内陆梯度投影平滑偏转回内陆，避免触发 11 角度主线程扫描与碰撞体 ShoreGuard。
                float lookDist = Mathf.Clamp(Mathf.Max(speed * 0.35f, bodyRadius + 1.25f), 0.6f, 3.2f);
                Vector3 baseDir = desiredTangent / speed;
                if (graph.TryGetInlandGradient(startLocal.normalized, out float shoreDist, out Vector3 localInland))
                {
                    if (shoreDist > lookDist + bodyRadius + graph.CellSpacingMeters)
                        return desiredTangent;
                    Vector3 worldInland = Vector3.ProjectOnPlane(toWorld.MultiplyVector(localInland), radialWorld).normalized;
                    if (worldInland.sqrMagnitude > 0.25f)
                    {
                        float towardInland = Vector3.Dot(baseDir, worldInland);
                        if (towardInland >= 0.10f && shoreDist > bodyRadius + 0.8f)
                            return desiredTangent;
                        // ★ 修复（防来回抖动）：仅当真正贴岸（<2.5m）且明显朝水域移动（towardInland < -0.15）时平滑切向偏转，
                        // 且平滑滑行不触发 shoreBlocked，避免每帧 Invalidate 寻路路径导致前进又后退的反复折返。
                        if (shoreDist < 2.5f && towardInland < -0.15f)
                        {
                            float inlandBias = shoreDist < 1.2f ? 0.45f : 0.25f;
                            Vector3 slide = Vector3.ProjectOnPlane(baseDir - worldInland * towardInland + worldInland * inlandBias, radialWorld).normalized;
                            if (slide.sqrMagnitude > 0.25f && IsLandDirectionSafe(graph, toLocal, toWorld, startLocal, slide, lookDist, bodyRadius))
                            {
                                return slide * (speed * 0.90f);
                            }
                        }
                    }
                }
                else if (graph.QueryInteriorSafeMargin(startLocal) > lookDist + bodyRadius + graph.CellSpacingMeters)
                {
                    return desiredTangent;
                }

                // 2) 多帧前瞻检查（至少 0.35s 或身体半径 + 1.25m，上限 3.2m）
                if (IsLandDirectionSafe(graph, toLocal, toWorld, startLocal, baseDir, lookDist, bodyRadius))
                    return desiredTangent;

                // 3) 扇形角度平滑绕岸：优先按上次成功绕岸侧尝试，降低 60%+ 地形段检测并消除凹岸抖动
                shoreBlocked = true;
                int preferSign = 1;
                SteerMemory mem = null;
                if (ownerKey != null)
                {
                    mem = _steerMemory.GetOrCreateValue(ownerKey);
                    if (mem.Sign != 0 && Time.unscaledTime <= mem.Until) preferSign = mem.Sign;
                }
                for (int i = 0; i < LandSteerAngles.Length; i++)
                {
                    float angle = LandSteerAngles[i] * preferSign;
                    Vector3 candDir = Vector3.ProjectOnPlane(Quaternion.AngleAxis(angle, radialWorld) * baseDir, radialWorld).normalized;
                    if (candDir.sqrMagnitude < 0.5f) continue;
                    float candLook = Mathf.Abs(angle) > 100f ? lookDist * 0.75f : lookDist;
                    if (IsLandDirectionSafe(graph, toLocal, toWorld, startLocal, candDir, candLook, bodyRadius))
                    {
                        if (mem != null && Mathf.Abs(angle) < 179f) { mem.Sign = angle >= 0f ? 1 : -1; mem.Until = Time.unscaledTime + 1.5f; }
                        float speedScale = Mathf.Abs(angle) <= 60f ? 0.90f : (Mathf.Abs(angle) <= 100f ? 0.78f : 0.65f);
                        return candDir * (speed * speedScale);
                    }
                }

                // 4) 极端半岛/狭角兜底：退回陆地安全方向
                if (TryFindNearestDryWorldDirection(planet, currentWorldPos, out Vector3 inlandDir))
                    return inlandDir * (speed * 0.55f);

                return Vector3.zero;
            }

            // 纯水生实体：防止游上岸搁浅窒息
            if (aquaticOnly && speed > 1e-4f)
            {
                float lookDist = Mathf.Clamp(Mathf.Max(speed * 0.35f, bodyRadius + 1.1f), 0.6f, 3.0f);
                if (IsAquaticDirectionSafe(graph, toLocal, startLocal, desiredTangent.normalized, lookDist))
                    return desiredTangent;

                Vector3 baseDir = desiredTangent.normalized;
                for (int i = 0; i < AquaticSteerAngles.Length; i++)
                {
                    Vector3 candDir = Vector3.ProjectOnPlane(Quaternion.AngleAxis(AquaticSteerAngles[i], radialWorld) * baseDir, radialWorld).normalized;
                    if (candDir.sqrMagnitude < 0.5f) continue;
                    if (IsAquaticDirectionSafe(graph, toLocal, startLocal, candDir, lookDist))
                        return candDir * (speed * 0.85f);
                }
            }

            return desiredTangent;
        }

        private static bool IsLandDirectionSafe(
            LandNavigationGraph graph,
            in Matrix4x4 toLocal,
            in Matrix4x4 toWorld,
            Vector3 startLocal,
            Vector3 worldDir,
            float lookDistance,
            float bodyRadius)
        {
            Vector3 localDelta = toLocal.MultiplyVector(worldDir * lookDistance);
            Vector3 endLocal = startLocal + localDelta;
            if (!graph.Segment(startLocal, endLocal)) return false;

            if (bodyRadius > 0.05f)
            {
                Vector3 axis = Vector3.Cross(endLocal, localDelta);
                if (axis.sqrMagnitude > 1e-8f)
                {
                    axis.Normalize();
                    Vector3 side = axis * (bodyRadius / Mathf.Max(0.0001f, toWorld.MultiplyVector(axis).magnitude));
                    if (!graph.Dry((endLocal + side).normalized) || !graph.Dry((endLocal - side).normalized))
                        return false;
                }
            }
            return true;
        }

        private static bool IsAquaticDirectionSafe(
            LandNavigationGraph graph,
            in Matrix4x4 toLocal,
            Vector3 startLocal,
            Vector3 worldDir,
            float lookDistance)
        {
            Vector3 endLocal = startLocal + toLocal.MultiplyVector(worldDir * lookDistance);
            return !graph.Dry(endLocal.normalized);
        }
    }
}
