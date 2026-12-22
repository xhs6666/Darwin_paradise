using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;

namespace DarwinPark.Entities.CoreSim
{
    /// <summary>
    /// ★ Phase III（零 PhysX 解析球面运动学 Burst Job）：
    /// 对已卸载 PhysX 刚体与碰撞体的远景移动实体，在多核 Burst SIMD 中完成：
    /// 1) 切向速度投影与 O(1) 内陆梯度避水偏转；
    /// 2) 球面位移积分与 O(1) 等距柱状地表半径双线性贴地；
    /// 3) 静止植物与睡眠体在入口零开销跳过。
    /// </summary>
    [BurstCompile]
    public struct SphericalKinematicStepJob : IJobParallelFor
    {
        public NativeArray<SimTransform> Transforms;
        [ReadOnly] public NativeArray<float> SurfaceRadii;
        [ReadOnly] public NativeArray<float> ShoreDistance;
        [ReadOnly] public NativeArray<Vector3> InlandGradient;

        public Matrix4x4 WorldToLocal;
        public Matrix4x4 LocalToWorld;
        public Vector3 PlanetCenter;
        public int Width;
        public int Height;
        public float WaterRadius;
        public float CellSpacing;
        public float Dt;

        public void Execute(int i)
        {
            SimTransform tr = Transforms[i];
            // 仅推进已从 PhysX 卸载且存活、可移动的非玩家实体
            if ((tr.Flags & (uint)SimEntityFlags.ProxyOffloaded) == 0) return;
            if ((tr.Flags & (uint)(SimEntityFlags.Sessile | SimEntityFlags.Dead | SimEntityFlags.PlayerControlled | SimEntityFlags.Dormant)) != 0)
                return;

            Vector3 vel = tr.Velocity;
            if (vel.sqrMagnitude < 1e-6f) return;

            Vector3 rel = tr.Position - PlanetCenter;
            float distSq = rel.sqrMagnitude;
            if (distSq < 1e-4f) return;

            float dist = Mathf.Sqrt(distSq);
            Vector3 up = rel / dist;

            // 1) 将速度投影到球面切平面
            float radialComp = Vector3.Dot(vel, up);
            Vector3 tangent = vel - up * radialComp;
            float speedSq = tangent.sqrMagnitude;
            if (speedSq < 1e-6f) return;

            Vector3 localPos = WorldToLocal.MultiplyPoint3x4(tr.Position);
            float localMag = localPos.magnitude;
            if (localMag < 1e-4f) return;
            Vector3 localDir = localPos / localMag;

            int cell = DirectionToCell(localDir, Width, Height);
            bool canSwim = (tr.Flags & (uint)(SimEntityFlags.CanSwim | SimEntityFlags.AquaticOnly)) != 0;

            // 2) 非游泳陆生实体：O(1) 内陆梯度主动避水，避免远景实体走入水域
            if (!canSwim && (uint)cell < (uint)ShoreDistance.Length)
            {
                float shoreDist = ShoreDistance[cell];
                float safeBuf = tr.BodyRadius + CellSpacing * 0.75f;
                if (shoreDist < safeBuf)
                {
                    Vector3 localInland = InlandGradient[cell];
                    if (localInland.sqrMagnitude > 0.25f)
                    {
                        Vector3 worldInland = LocalToWorld.MultiplyVector(localInland);
                        worldInland -= up * Vector3.Dot(worldInland, up);
                        float inSq = worldInland.sqrMagnitude;
                        if (inSq > 1e-6f)
                        {
                            worldInland /= Mathf.Sqrt(inSq);
                            float towardInland = Vector3.Dot(tangent, worldInland);
                            if (towardInland < 0f)
                            {
                                float speed = Mathf.Sqrt(speedSq);
                                Vector3 deflected = tangent - worldInland * towardInland + worldInland * (speed * 0.5f);
                                deflected -= up * Vector3.Dot(deflected, up);
                                float dSq = deflected.sqrMagnitude;
                                if (dSq > 1e-6f)
                                    tangent = deflected * (speed * 0.85f / Mathf.Sqrt(dSq));
                            }
                        }
                    }
                }
            }

            // 3) 推进切向位置并按 O(1) 地表半径贴合球面
            Vector3 nextWorld = tr.Position + tangent * Dt;
            Vector3 nextLocal = WorldToLocal.MultiplyPoint3x4(nextWorld);
            float nextMag = nextLocal.magnitude;
            if (nextMag < 1e-4f) return;
            Vector3 nextDir = nextLocal / nextMag;

            float surfaceR = SampleSurfaceRadius(nextDir, SurfaceRadii, Width, Height);
            bool aquaticOnly = (tr.Flags & (uint)SimEntityFlags.AquaticOnly) != 0;
            float targetR;
            if (aquaticOnly && WaterRadius > surfaceR + tr.BodyRadius)
                targetR = WaterRadius - tr.BodyRadius * 0.6f;
            else
                targetR = surfaceR + tr.BodyRadius * 0.55f;

            Vector3 snappedLocal = nextDir * targetR;
            Vector3 snappedWorld = LocalToWorld.MultiplyPoint3x4(snappedLocal);
            Vector3 newUp = (snappedWorld - PlanetCenter).normalized;

            tr.Position = snappedWorld;
            tr.Velocity = tangent * 0.96f; // 轻量阻尼，防止无 AI 写入时无限滑行
            tr.SurfaceNormal = newUp;
            tr.Altitude = 0f;
            Transforms[i] = tr;
        }

        private static int DirectionToCell(Vector3 dir, int w, int h)
        {
            float u = Mathf.Atan2(dir.z, dir.x) * (0.5f / Mathf.PI) + 0.5f;
            float v = Mathf.Asin(Mathf.Clamp(dir.y, -1f, 1f)) * (1f / Mathf.PI) + 0.5f;
            int x = Mathf.Clamp((int)(u * w), 0, w - 1);
            int y = Mathf.Clamp((int)(v * h), 0, h - 1);
            return y * w + x;
        }

        private static float SampleSurfaceRadius(Vector3 dir, NativeArray<float> radii, int w, int h)
        {
            float u = Mathf.Atan2(dir.z, dir.x) * (0.5f / Mathf.PI) + 0.5f;
            float v = Mathf.Asin(Mathf.Clamp(dir.y, -1f, 1f)) * (1f / Mathf.PI) + 0.5f;

            float fx = u * w - 0.5f;
            float fy = v * h - 0.5f;
            int x0 = Mathf.FloorToInt(fx);
            int y0 = Mathf.Clamp(Mathf.FloorToInt(fy), 0, h - 1);
            int x1 = (x0 + 1) % w;
            if (x0 < 0) x0 += w; else if (x0 >= w) x0 -= w;
            if (x1 < 0) x1 += w;
            int y1 = Mathf.Min(y0 + 1, h - 1);

            float tx = Mathf.Clamp01(fx - Mathf.Floor(fx));
            float ty = Mathf.Clamp01(fy - Mathf.Floor(fy));

            float r00 = radii[y0 * w + x0];
            float r10 = radii[y0 * w + x1];
            float r01 = radii[y1 * w + x0];
            float r11 = radii[y1 * w + x1];

            float r0 = r00 + (r10 - r00) * tx;
            float r1 = r01 + (r11 - r01) * tx;
            return r0 + (r1 - r0) * ty;
        }
    }
}
