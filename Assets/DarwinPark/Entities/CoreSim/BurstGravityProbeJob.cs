using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;

namespace DarwinPark.Entities.CoreSim
{
    /// <summary>
    /// ★ 阶段 A（Hybrid DOD M1）：Burst 并行地形直采输出结构（blittable，零托管对象）。
    /// </summary>
    public struct BurstGravityProbeOutput
    {
        public Vector3 LocalPosition;
        public Vector3 Up;
        public Vector3 SurfacePointLocal;
        public Vector3 SurfaceNormalLocal;
        public Vector3 SurfacePointWorld;
        public Vector3 SurfaceNormalWorld;
        public float Distance;
        public float LocalRadius;
        public float ShoreDistance;
        public int TriangleIndex;
        public byte Found;
    }

    /// <summary>
    /// ★ 阶段 A（Hybrid DOD M1）：
    /// 使用 [BurstCompile] IJobParallelFor 替代 PlanetGravityBatch 中的 .NET Parallel.For 线程池，
    /// 直接对星球 Cube-Sphere 非托管顶点/三角形数组执行与 RadialTerrainSurface.TrySampleLocal 完全一致的 Möller–Trumbore 求交，
    /// 同时顺带查询海岸距离场（若已烘焙）以辅助主线程跳过远离水体的精确河网扫描。
    /// </summary>
    [BurstCompile]
    public struct BurstGravityProbeJob : IJobParallelFor
    {
        [ReadOnly] public NativeArray<Vector3> WorldPositions;
        [ReadOnly] public NativeArray<Vector3> TerrainVertices;
        [ReadOnly] public NativeArray<int> TerrainTriangles;
        [ReadOnly] public NativeArray<float> ShoreDistanceField;

        public Matrix4x4 ToLocal;
        public Matrix4x4 ToWorld;
        public Quaternion PlanetRotation;
        public Vector3 PlanetCenter;
        public int Subdivisions;
        public int NavWidth;
        public int NavHeight;
        public byte HasShoreField;

        public NativeArray<BurstGravityProbeOutput> Outputs;

        public void Execute(int i)
        {
            Vector3 position = WorldPositions[i];
            Vector3 offset = position - PlanetCenter;
            float distance = offset.magnitude;
            Vector3 up = distance > 0f ? offset / distance : Vector3.up;

            Vector3 local = ToLocal.MultiplyPoint3x4(position);
            float localRadius = local.magnitude;
            Vector3 direction = localRadius > 1e-6f ? local / localRadius : Vector3.up;

            float shoreDist = 0f;
            if (HasShoreField != 0 && NavWidth > 0 && NavHeight > 0)
            {
                // ★ 修复（防原地闪退）：与 PlanetTerrainSampler.DirectionToUV 完全一致使用 Atan2(x, z) + Repeat，严禁写反导致经度错位 90°。
                float uNav = Mathf.Repeat(Mathf.Atan2(direction.x, direction.z) / (2f * Mathf.PI) + 0.5f, 1f);
                float vNav = Mathf.Clamp01(Mathf.Asin(Mathf.Clamp(direction.y, -1f, 1f)) / Mathf.PI + 0.5f);
                int ix = Mathf.Clamp((int)(uNav * NavWidth), 0, NavWidth - 1);
                int iy = Mathf.Clamp((int)(vNav * NavHeight), 0, NavHeight - 1);
                int navIdx = iy * NavWidth + ix;
                if (navIdx >= 0 && navIdx < ShoreDistanceField.Length)
                    shoreDist = ShoreDistanceField[navIdx];
            }

            Vector3 surfPtLocal = default;
            Vector3 surfNLocal = up;
            int triIdx = -1;
            byte found = 0;

            // 与 RadialTerrainSurface.TrySampleLocal 完全一致的 Cube-Sphere 面投影 + 双三角形求交
            float ax = Mathf.Abs(local.x);
            float ay = Mathf.Abs(local.y);
            float az = Mathf.Abs(local.z);
            int face;
            float fu, fv, largest;
            if (ax >= ay && ax >= az)
            {
                face = local.x >= 0f ? 0 : 1;
                fu = local.z;
                fv = local.y;
                largest = face == 0 ? local.x : -local.x;
            }
            else if (ay >= az)
            {
                face = local.y >= 0f ? 2 : 3;
                fu = local.x;
                fv = local.z;
                largest = face == 2 ? local.y : -local.y;
            }
            else
            {
                face = local.z >= 0f ? 4 : 5;
                fu = local.x;
                fv = local.y;
                largest = face == 4 ? local.z : -local.z;
            }

            if (largest >= 0.00001f)
            {
                int n = Subdivisions;
                int x = Mathf.Clamp(Mathf.FloorToInt((fu / largest + 1f) * 0.5f * n), 0, n - 1);
                int y = Mathf.Clamp(Mathf.FloorToInt((fv / largest + 1f) * 0.5f * n), 0, n - 1);
                int baseIndex = (face * n * n + y * n + x) * 6;
                int vertCount = TerrainVertices.Length;

                for (int t = 0; t < 2; t++)
                {
                    int idx = baseIndex + t * 3;
                    int ia = TerrainTriangles[idx];
                    int ib = TerrainTriangles[idx + 1];
                    int ic = TerrainTriangles[idx + 2];
                    if ((uint)ia >= (uint)vertCount || (uint)ib >= (uint)vertCount || (uint)ic >= (uint)vertCount)
                        continue;

                    Vector3 a = TerrainVertices[ia];
                    Vector3 e1 = TerrainVertices[ib] - a;
                    Vector3 e2 = TerrainVertices[ic] - a;
                    Vector3 p = Vector3.Cross(direction, e2);
                    float det = Vector3.Dot(e1, p);
                    if (Mathf.Abs(det) < 1e-12f) continue;

                    float inv = 1f / det;
                    Vector3 origin = -a;
                    float u = Vector3.Dot(origin, p) * inv;
                    if (u < -0.00001f || u > 1.00001f) continue;

                    Vector3 q = Vector3.Cross(origin, e1);
                    float v = Vector3.Dot(direction, q) * inv;
                    if (v < -0.00001f || u + v > 1.00001f) continue;

                    float distHit = Vector3.Dot(e2, q) * inv;
                    if (distHit <= 0f) continue;

                    Vector3 triN = Vector3.Cross(e1, e2).normalized;
                    if (triN.sqrMagnitude <= 0.5f) continue;

                    surfPtLocal = direction * distHit;
                    surfNLocal = triN;
                    triIdx = baseIndex / 3 + t;
                    found = 1;
                    break;
                }
            }

            Vector3 surfPtWorld = found != 0 ? ToWorld.MultiplyPoint3x4(surfPtLocal) : default;
            Vector3 surfNWorld = found != 0 ? (PlanetRotation * surfNLocal).normalized : up;

            Outputs[i] = new BurstGravityProbeOutput
            {
                LocalPosition = local,
                Up = up,
                SurfacePointLocal = surfPtLocal,
                SurfaceNormalLocal = surfNLocal,
                SurfacePointWorld = surfPtWorld,
                SurfaceNormalWorld = surfNWorld,
                Distance = distance,
                LocalRadius = localRadius,
                ShoreDistance = shoreDist,
                TriangleIndex = triIdx,
                Found = found
            };
        }
    }
}
