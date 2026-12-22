using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using DarwinPark.Core;
using DarwinPark.Entities.Stats;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    /// <summary>
    /// ★ 多核优化（P0）：CSR 压缩稀疏行扁平空间网格 + 静态分块无锁并行邻域感知。
    /// 1) 主线程 Gather：打平存活实体坐标/体型/角色标志，一次计数排序建成连续 CSR 空间网格（零字典、零 GC）；
    /// 2) 多核 Parallel.For（ChunkSize=32 防 64B 伪共享）：所有活跃移动生物并发单趟计算拥挤度、重伤威胁与幼体威胁；
    /// 3) EntityPerceptionCache 直接 O(1) 读取预计算结果，高人口下消除主线程串行空间网格扫描。
    /// </summary>
    public static class ParallelPerceptionBatch
    {
        public struct Result
        {
            public Vector3 Origin;
            public int CrowdingCount;
            public int InjuredThreatCount;
            public Vector3 InjuredThreatCenter;
            public int JuvenileThreatCount;
            public Vector3 JuvenileThreatCenter;
        }

        private const int BucketCount = 2048;
        private const int BucketMask = BucketCount - 1;
        private const float CellSize = 18f;
        private const float InvCellSize = 1f / CellSize;
        private const float ScanRadiusSq = 18f * 18f;
        private const float InjuredRadiusSq = 11f * 11f;
        private const float JuvenileRadiusSq = 8.5f * 8.5f;
        private const int ChunkSize = 32;
        private const int MinEntitiesForParallel = 250;

        private const byte FlagMobileNonMicrobe = 1 << 0;
        private const byte FlagJuvenile = 1 << 1;

        private static EntityGeneController[] _genes = Array.Empty<EntityGeneController>();
        private static Vector3[] _pos = Array.Empty<Vector3>();
        private static float[] _size = Array.Empty<float>();
        private static byte[] _flags = Array.Empty<byte>();
        private static int[] _selfHash = Array.Empty<int>();
        private static int[] _parentHash = Array.Empty<int>();
        private static int[] _cellX = Array.Empty<int>();
        private static int[] _cellY = Array.Empty<int>();
        private static int[] _cellZ = Array.Empty<int>();
        private static int[] _bucketOf = Array.Empty<int>();
        private static int[] _sortedIndices = Array.Empty<int>();
        private static int[] _mobileWorkList = Array.Empty<int>();
        // ★ 新增（阶段 4.3 帧间双缓冲异步管线）：前后台结果双缓冲，后台 Task.Run 并行计算与主线程物理/渲染完全重叠，零 Fork-Join 阻塞。
        private static Result[] _resultsFront = Array.Empty<Result>();
        private static Result[] _resultsBack = Array.Empty<Result>();
        private static EntityGeneController[] _pendingGenes = Array.Empty<EntityGeneController>();

        private static readonly int[] BucketStart = new int[BucketCount];
        private static readonly int[] BucketCountArr = new int[BucketCount];
        private static readonly int[] BucketWrite = new int[BucketCount];
        private static readonly Dictionary<EntityGeneController, int> ResultLookup = new(512);

        private static Task _pendingTask;
        private static int _pendingMobileCount;
        private static float _pendingDispatchTime = -999f;
        private static float _lastRunTime = -999f;
        private static float _lastDispatchTime = -999f;
        private static int _lastMobileCount;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            if (_pendingTask != null)
            {
                try { _pendingTask.Wait(200); } catch { }
                _pendingTask = null;
            }
            ResultLookup.Clear();
            _pendingMobileCount = 0;
            _pendingDispatchTime = -999f;
            _lastRunTime = -999f;
            _lastDispatchTime = -999f;
            _lastMobileCount = 0;
        }

        private static int Hash3D(int x, int y, int z)
        {
            unchecked
            {
                return ((x * 73856093) ^ (y * 19349663) ^ (z * 83492791)) & BucketMask;
            }
        }

        private static void EnsureCapacity(int needed)
        {
            if (_genes.Length >= needed) return;
            int cap = Mathf.Max(512, _genes.Length * 2);
            while (cap < needed) cap *= 2;
            _genes = new EntityGeneController[cap];
            _pos = new Vector3[cap];
            _size = new float[cap];
            _flags = new byte[cap];
            _selfHash = new int[cap];
            _parentHash = new int[cap];
            _cellX = new int[cap];
            _cellY = new int[cap];
            _cellZ = new int[cap];
            _bucketOf = new int[cap];
            _sortedIndices = new int[cap];
            _mobileWorkList = new int[cap];
            _resultsFront = new Result[cap];
            _resultsBack = new Result[cap];
            _pendingGenes = new EntityGeneController[cap];
        }

        /// <summary>★ 升级（阶段 4.3）：帧间双缓冲异步多核感知——后台完成即无锁交换缓冲，零主线程 Fork-Join 等待。</summary>
        public static void UpdateIfNeeded(float gameTime)
        {
            if (WorldAuthority.IsReplica || !SimulationOptimization.Current.multicoreGeneEvaluation) return;

            // 1) 若上一轮后台异步感知已完成，主线程零阻塞交换前后台缓冲并刷新 O(1) 查表
            if (_pendingTask != null)
            {
                if (!_pendingTask.IsCompleted) return;
                bool ok = !_pendingTask.IsFaulted;
                _pendingTask = null;
                if (ok)
                {
                    var tmp = _resultsFront;
                    _resultsFront = _resultsBack;
                    _resultsBack = tmp;

                    ResultLookup.Clear();
                    int doneCount = _pendingMobileCount;
                    for (int m = 0; m < doneCount; m++)
                    {
                        var g = _pendingGenes[m];
                        _pendingGenes[m] = null;
                        if (g != null) ResultLookup[g] = m;
                    }
                    _lastMobileCount = doneCount;
                    _lastRunTime = _pendingDispatchTime;
                }
            }

            int totalRegistry = EntityRegistry.All.Count;
            if (totalRegistry < MinEntitiesForParallel) return;

            float interval = totalRegistry > 1400 ? 0.85f : 0.45f;
            if (gameTime - _lastDispatchTime < interval) return;
            _lastDispatchTime = gameTime;

            EnsureCapacity(totalRegistry);
            Array.Clear(BucketCountArr, 0, BucketCount);

            // 2) 主线程 Gather：打平存活实体为连续 SoA 数组，同时统计 CSR 桶计数
            int count = 0;
            int mobileCount = 0;
            foreach (var e in EntityRegistry.All)
            {
                if (e == null || !EcologyQueries.Alive(e) || e.Genes == null) continue;
                var g = e.Genes;
                var cap = g.Capabilities;
                Vector3 p = e.transform.position;

                _genes[count] = g;
                _pos[count] = p;
                var stats = e.CachedStats;
                _size[count] = stats != null && stats.TryGet("size", out float s) ? s : 1f;

                byte fl = 0;
                bool mobileNonMicrobe = cap.BaseMoveSpeed > 0f && !cap.IsMicrobe;
                if (mobileNonMicrobe)
                {
                    fl |= FlagMobileNonMicrobe;
                    _mobileWorkList[mobileCount++] = count;
                }
                if (g.CurrentAge == AgeState.Infant) fl |= FlagJuvenile;
                _flags[count] = fl;

                _selfHash[count] = string.IsNullOrEmpty(e.EntityHexId) ? 0 : StringComparer.Ordinal.GetHashCode(e.EntityHexId);
                _parentHash[count] = string.IsNullOrEmpty(e.ParentEntityHexId) ? 0 : StringComparer.Ordinal.GetHashCode(e.ParentEntityHexId);

                int cx = Mathf.FloorToInt(p.x * InvCellSize);
                int cy = Mathf.FloorToInt(p.y * InvCellSize);
                int cz = Mathf.FloorToInt(p.z * InvCellSize);
                _cellX[count] = cx;
                _cellY[count] = cy;
                _cellZ[count] = cz;

                int b = Hash3D(cx, cy, cz);
                _bucketOf[count] = b;
                BucketCountArr[b]++;
                count++;
            }

            if (mobileCount == 0)
            {
                ResultLookup.Clear();
                _lastMobileCount = 0;
                return;
            }

            // 2) 前缀和构建只读 CSR 扁平网格（O(N + BucketCount)，零 GC）
            int offset = 0;
            for (int b = 0; b < BucketCount; b++)
            {
                BucketStart[b] = offset;
                BucketWrite[b] = offset;
                offset += BucketCountArr[b];
            }
            for (int i = 0; i < count; i++)
            {
                int b = _bucketOf[i];
                _sortedIndices[BucketWrite[b]++] = i;
            }

            // 3) 静态分块无锁 Parallel.For（每块 32 个活跃移动体，杜绝 64B 伪共享）
            var posArr = _pos;
            var sizeArr = _size;
            var flagsArr = _flags;
            var selfHashArr = _selfHash;
            var parentHashArr = _parentHash;
            var cxArr = _cellX;
            var cyArr = _cellY;
            var czArr = _cellZ;
            var sorted = _sortedIndices;
            var workList = _mobileWorkList;
            var outResults = _resultsBack;
            var bStart = BucketStart;
            var bCount = BucketCountArr;

            for (int m = 0; m < mobileCount; m++)
                _pendingGenes[m] = _genes[workList[m]];
            _pendingMobileCount = mobileCount;
            _pendingDispatchTime = gameTime;

            int capturedMobile = mobileCount;
            int chunks = (capturedMobile + ChunkSize - 1) / ChunkSize;
            _pendingTask = Task.Run(() =>
            {
                Parallel.For(0, chunks, chunkIdx =>
                {
                    int mStart = chunkIdx * ChunkSize;
                    int mEnd = mStart + ChunkSize;
                    if (mEnd > capturedMobile) mEnd = capturedMobile;

                    for (int m = mStart; m < mEnd; m++)
                    {
                        int selfIdx = workList[m];
                        Vector3 selfPos = posArr[selfIdx];
                        float ownSize = sizeArr[selfIdx];
                        float threatSizeThreshold = ownSize * 1.08f;
                        bool isJuv = (flagsArr[selfIdx] & FlagJuvenile) != 0;
                        int pHash = parentHashArr[selfIdx];

                        int scx = cxArr[selfIdx];
                        int scy = cyArr[selfIdx];
                        int scz = czArr[selfIdx];

                        int crowding = 0;
                        int injCount = 0;
                        Vector3 injCenter = Vector3.zero;
                        int juvCount = 0;
                        Vector3 juvCenter = Vector3.zero;

                        for (int dx = -1; dx <= 1; dx++)
                        for (int dy = -1; dy <= 1; dy++)
                        for (int dz = -1; dz <= 1; dz++)
                        {
                            int bucket = Hash3D(scx + dx, scy + dy, scz + dz);
                            int start = bStart[bucket];
                            int len = bCount[bucket];
                            for (int k = 0; k < len; k++)
                            {
                                int otherIdx = sorted[start + k];
                                if (otherIdx == selfIdx) continue;

                                Vector3 oPos = posArr[otherIdx];
                                float ddx = oPos.x - selfPos.x;
                                float ddy = oPos.y - selfPos.y;
                                float ddz = oPos.z - selfPos.z;
                                float distSq = ddx * ddx + ddy * ddy + ddz * ddz;
                                if (distSq > ScanRadiusSq) continue;

                                crowding++;

                                if ((flagsArr[otherIdx] & FlagMobileNonMicrobe) == 0 || distSq > InjuredRadiusSq)
                                    continue;

                                injCenter.x += oPos.x;
                                injCenter.y += oPos.y;
                                injCenter.z += oPos.z;
                                injCount++;

                                if (isJuv && distSq <= JuvenileRadiusSq)
                                {
                                    if (pHash != 0 && selfHashArr[otherIdx] == pHash)
                                        continue;
                                    if (sizeArr[otherIdx] > threatSizeThreshold)
                                    {
                                        juvCenter.x += oPos.x;
                                        juvCenter.y += oPos.y;
                                        juvCenter.z += oPos.z;
                                        juvCount++;
                                    }
                                }
                            }
                        }

                        outResults[m] = new Result
                        {
                            Origin = selfPos,
                            CrowdingCount = crowding,
                            InjuredThreatCount = injCount,
                            InjuredThreatCenter = injCenter,
                            JuvenileThreatCount = juvCount,
                            JuvenileThreatCenter = juvCenter
                        };
                    }
                });
            });
        }

        public static bool TryRead(EntityGeneController genes, float now, out Result result)
        {
            if (genes != null && _lastMobileCount > 0 && now - _lastRunTime < 1.85f && ResultLookup.TryGetValue(genes, out int idx) && idx < _lastMobileCount)
            {
                result = _resultsFront[idx];
                return true;
            }
            result = default;
            return false;
        }
    }
}
