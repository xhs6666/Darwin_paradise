using DarwinPark.Planet;
using Unity.Collections;
using UnityEngine;

namespace DarwinPark.Entities.CoreSim
{
    /// <summary>
    /// ★ Phase III（零 PhysX 球面解析物理底座）：
    /// 将当前星球的 LandNavigationGraph（地表半径、海岸距离场、内陆梯度场）一次性拷贝为只读非托管 NativeArray，
    /// 供 [BurstCompile] SphericalKinematicJob 在工作线程中 O(1) 纳秒级查表，彻底脱离 MeshCollider 射线与 PhysX。
    /// </summary>
    public static class PlanetBurstFieldCache
    {
        private static LandNavigationGraph _sourceGraph;
        private static NativeArray<float> _surfaceRadii;
        private static NativeArray<float> _shoreDistance;
        private static NativeArray<Vector3> _inlandGradient;
        private static int _width;
        private static int _height;
        private static float _waterRadius;
        private static float _cellSpacingMeters;
        private static bool _hookedQuit;

        // ★ 阶段 A（Hybrid DOD M1）：缓存当前星球原始三角面顶点与索引到非托管 NativeArray，
        // 供 [BurstCompile] BurstGravityProbeJob 在工作线程零 GC、无锁执行精确 Möller–Trumbore 射线求交，彻底替代 .NET Parallel.For。
        private static PlanetTerrainData _sourceTerrainData;
        private static NativeArray<Vector3> _terrainVertices;
        private static NativeArray<int> _terrainTriangles;
        private static int _terrainSubdivisions;

        public static bool IsReady => _surfaceRadii.IsCreated && _width > 0 && _height > 0;
        public static bool IsTerrainMeshReady => _terrainVertices.IsCreated && _terrainTriangles.IsCreated && _terrainSubdivisions >= 2;
        public static NativeArray<float> SurfaceRadii => _surfaceRadii;
        public static NativeArray<float> ShoreDistance => _shoreDistance;
        public static NativeArray<Vector3> InlandGradient => _inlandGradient;
        public static NativeArray<Vector3> TerrainVertices => _terrainVertices;
        public static NativeArray<int> TerrainTriangles => _terrainTriangles;
        public static int TerrainSubdivisions => _terrainSubdivisions;
        public static int Width => _width;
        public static int Height => _height;
        public static float WaterRadius => _waterRadius;
        public static float CellSpacingMeters => _cellSpacingMeters;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetStatic()
        {
            DisposeAll();
            if (!_hookedQuit)
            {
                _hookedQuit = true;
                Application.quitting += DisposeAll;
            }
        }

        private static void DisposeNavField()
        {
            if (_surfaceRadii.IsCreated) _surfaceRadii.Dispose();
            if (_shoreDistance.IsCreated) _shoreDistance.Dispose();
            if (_inlandGradient.IsCreated) _inlandGradient.Dispose();
            _sourceGraph = null;
            _width = 0;
            _height = 0;
            _waterRadius = 0f;
            _cellSpacingMeters = 1f;
        }

        public static void DisposeAll()
        {
            DisposeNavField();
            if (_terrainVertices.IsCreated) _terrainVertices.Dispose();
            if (_terrainTriangles.IsCreated) _terrainTriangles.Dispose();
            _sourceTerrainData = null;
            _terrainSubdivisions = 0;
        }

        /// <summary>
        /// ★ 阶段 A（Hybrid DOD M1）：将星球 Cube-Sphere 顶点与三角形一次性拷贝至非托管内存，供 BurstGravityProbeJob 精确采样。
        /// </summary>
        public static bool EnsureTerrainMeshBaked(PlanetTerrainData data)
        {
            if (data == null || data.Vertices == null || data.Triangles == null || data.Subdivisions < 2)
                return false;
            if (data.Triangles.Length != 36 * data.Subdivisions * data.Subdivisions)
                return false;
            if (ReferenceEquals(_sourceTerrainData, data) && _terrainVertices.IsCreated && _terrainTriangles.IsCreated)
                return true;

            if (_terrainVertices.IsCreated) _terrainVertices.Dispose();
            if (_terrainTriangles.IsCreated) _terrainTriangles.Dispose();

            _terrainVertices = new NativeArray<Vector3>(data.Vertices, Allocator.Persistent);
            _terrainTriangles = new NativeArray<int>(data.Triangles, Allocator.Persistent);
            _terrainSubdivisions = data.Subdivisions;
            _sourceTerrainData = data;
            return true;
        }

        public static bool EnsureBaked(PlanetTerrainMeshBuilder planet)
        {
            var graph = planet?.Data?.Navigation;
            if (graph == null || graph.Points == null || graph.ShoreDistance == null || graph.ShoreInlandGradient == null)
                return false;

            if (ReferenceEquals(_sourceGraph, graph) && _surfaceRadii.IsCreated)
                return true;

            // ★ 修复（防 NativeArray 已释放异常）：烘焙导航场时仅释放导航数组，严禁连带释放刚烘焙的 _terrainVertices/_terrainTriangles。
            DisposeNavField();

            int n = graph.Points.Length;
            if (n <= 0) return false;

            _surfaceRadii = new NativeArray<float>(n, Allocator.Persistent);
            _shoreDistance = new NativeArray<float>(n, Allocator.Persistent);
            _inlandGradient = new NativeArray<Vector3>(n, Allocator.Persistent);

            for (int i = 0; i < n; i++)
            {
                _surfaceRadii[i] = graph.Points[i].magnitude;
                _shoreDistance[i] = graph.ShoreDistance[i];
                _inlandGradient[i] = graph.ShoreInlandGradient[i];
            }

            _sourceGraph = graph;
            _width = graph.Width;
            _height = graph.Height;
            _waterRadius = planet.WaterRadius;
            _cellSpacingMeters = graph.CellSpacingMeters;
            return true;
        }
    }
}
