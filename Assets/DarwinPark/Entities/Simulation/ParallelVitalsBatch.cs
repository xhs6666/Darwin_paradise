using System;
using System.Collections.Generic;
using DarwinPark.Core;
using DarwinPark.Entities.Vitals;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;

namespace DarwinPark.Entities.Simulation
{
    /// <summary>
    /// ★ 升级（阶段 4.3 帧间双缓冲异步管线 + 阶段 4.4 Burst & NativeArray SIMD）：
    /// - 采用非托管 NativeArray&lt;T&gt; 替代托管数组，零 GC 且无边界检查开销；
    /// - 使用 [BurstCompile] IJobParallelFor 编译为 AVX2/NEON SIMD 原生指令；
    /// - 帧末异步派发 JobHandle，下一帧首 CompletePending() 零等待提交，与 Unity PhysX 物理及 URP 渲染完全重叠。
    /// </summary>
    public static class ParallelVitalsBatch
    {
        [BurstCompile]
        private struct LinearMetabolismJob : IJobParallelFor
        {
            [ReadOnly] public NativeArray<float> Rates;
            [ReadOnly] public NativeArray<float> Nutrients;
            [WriteOnly] public NativeArray<float> Deltas;
            [WriteOnly] public NativeArray<byte> FastLinear;
            // ★ 新增（Phase B/C Burst SIMD 4 维特殊营养衰减与门控位掩码同步计算）
            public NativeArray<Vector4> SpecialNutrients;
            [WriteOnly] public NativeArray<byte> GateMasks;
            public float Dt;

            public void Execute(int i)
            {
                float consumed = Rates[i] * Dt;
                Deltas[i] = consumed;
                FastLinear[i] = (Nutrients[i] - consumed > 4.0f) ? (byte)1 : (byte)0;

                float d = 0.035f * Dt;
                Vector4 sp = SpecialNutrients[i];
                sp.x = sp.x > d ? sp.x - d : 0f;
                sp.y = sp.y > d ? sp.y - d : 0f;
                float dz = d * 0.8f;
                sp.z = sp.z > dz ? sp.z - dz : 0f;
                float dw = d * 0.9f;
                sp.w = sp.w > dw ? sp.w - dw : 0f;
                SpecialNutrients[i] = sp;

                byte m = 0;
                if (sp.x < 20f) m |= 1;
                if (sp.y < 20f) m |= 2;
                if (sp.z < 20f) m |= 4;
                if (sp.w < 20f) m |= 8;
                GateMasks[i] = m;
            }
        }

        private const int ParallelThreshold = 256;
        private const int BatchCount = 32;

        private static EntityVitals[] _items = Array.Empty<EntityVitals>();
        private static NativeArray<float> _rates;
        private static NativeArray<float> _nutrients;
        private static NativeArray<float> _deltas;
        private static NativeArray<byte> _fastLinear;
        private static NativeArray<Vector4> _specialNutrients;
        private static NativeArray<byte> _gateMasks;

        private static JobHandle _pendingHandle;
        private static bool _hasPending;
        private static int _pendingCount;
        private static float _pendingDt;
        private static bool _hookedQuit;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            DisposeNative();
            _items = Array.Empty<EntityVitals>();
            if (!_hookedQuit)
            {
                _hookedQuit = true;
                Application.quitting += DisposeNative;
            }
        }

        public static void DisposeNative()
        {
            if (_hasPending)
            {
                _pendingHandle.Complete();
                _hasPending = false;
                _pendingCount = 0;
            }
            if (_rates.IsCreated) _rates.Dispose();
            if (_nutrients.IsCreated) _nutrients.Dispose();
            if (_deltas.IsCreated) _deltas.Dispose();
            if (_fastLinear.IsCreated) _fastLinear.Dispose();
            if (_specialNutrients.IsCreated) _specialNutrients.Dispose();
            if (_gateMasks.IsCreated) _gateMasks.Dispose();
        }

        private static void EnsureCapacity(int needed)
        {
            if (_rates.IsCreated && _rates.Length >= needed) return;
            int cap = Mathf.Max(512, needed + (needed >> 2));
            DisposeNative();
            _items = new EntityVitals[cap];
            _rates = new NativeArray<float>(cap, Allocator.Persistent);
            _nutrients = new NativeArray<float>(cap, Allocator.Persistent);
            _deltas = new NativeArray<float>(cap, Allocator.Persistent);
            _fastLinear = new NativeArray<byte>(cap, Allocator.Persistent);
            _specialNutrients = new NativeArray<Vector4>(cap, Allocator.Persistent);
            _gateMasks = new NativeArray<byte>(cap, Allocator.Persistent);
        }

        /// <summary>在帧首或世界切换时完成并提交上一帧异步派发的 Burst 代谢结果（通常已后台完成，耗时 &lt;0.05ms）。</summary>
        public static void CompletePending()
        {
            if (!_hasPending) return;
            _pendingHandle.Complete();
            _hasPending = false;

            int count = _pendingCount;
            float dt = _pendingDt;
            _pendingCount = 0;

            for (int i = 0; i < count; i++)
            {
                var v = _items[i];
                _items[i] = null;
                if (v == null || !v.isActiveAndEnabled) continue;
                if (_fastLinear[i] == 1)
                    v.CommitFastLinearMetabolism(_deltas[i], _specialNutrients[i], _gateMasks[i]);
                else
                    v.TickFromBatch(dt);
            }
        }

        public static bool TryExecute(List<EntityVitals> vitals, float dt, int mask, int activeSlice)
        {
            // 先零阻塞提交上一帧异步 Burst 计算结果
            CompletePending();

            if (vitals == null || vitals.Count < ParallelThreshold || !SimulationOptimization.Current.multicoreGeneEvaluation)
                return false;

            // ★ Phase I 修复：移除旧版 `steps != 1` 串行回退漏洞！
            // 帧率偏低或加速时 dt 会跨越多个子步，只要饱食度在扣减后仍高于 4.0，线性代谢与 4 维特殊营养衰减在多子步下数学等价，
            // 100% 走 Burst SIMD，不再出现“越卡越回退主线程串行”的负反馈。
            if (dt <= 0f || dt > 2.0f) return false;

            int total = vitals.Count;
            EnsureCapacity(total);

            // 1) 主线程收集本分片所有待处理实体至非托管 NativeArray
            int count = 0;
            for (int i = total - 1; i >= 0; i--)
            {
                if (i >= vitals.Count) continue;
                var v = vitals[i];
                if (v == null || !v.isActiveAndEnabled) continue;
                if (mask != 0 && (v.GetInstanceID() & mask) != activeSlice) continue;
                if (v.TryGatherLinearInput(out float rate, out float nut, out Vector4 special))
                {
                    _items[count] = v;
                    _rates[count] = rate;
                    _nutrients[count] = nut;
                    _specialNutrients[count] = special;
                    count++;
                }
                else
                {
                    v.TickFromBatch(dt);
                }
            }

            if (count == 0) return true;

            // 2) 异步派发 Burst SIMD IJobParallelFor，与本帧后续物理/渲染重叠执行，下一帧首提交
            var job = new LinearMetabolismJob
            {
                Rates = _rates,
                Nutrients = _nutrients,
                Deltas = _deltas,
                FastLinear = _fastLinear,
                SpecialNutrients = _specialNutrients,
                GateMasks = _gateMasks,
                Dt = dt
            };
            _pendingHandle = job.Schedule(count, BatchCount);
            _pendingCount = count;
            _pendingDt = dt;
            _hasPending = true;
            JobHandle.ScheduleBatchedJobs();
            return true;
        }
    }
}
