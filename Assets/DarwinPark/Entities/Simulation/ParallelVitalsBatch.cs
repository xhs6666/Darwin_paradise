using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using DarwinPark.Core;
using DarwinPark.Entities.Stats;
using DarwinPark.Entities.Vitals;
using UnityEngine;

namespace DarwinPark.Entities.Simulation
{
    /// <summary>
    /// ★ 新增（阶段 4.1 多核优化）：生命代谢（Vitals）SoA 并行批处理内核。
    /// 高人口（>=400）下执行三段式：
    /// 1) 主线程紧凑收集当前分片存活实体的速率/营养/生命至复用连续数组（零 GC）；
    /// 2) Parallel.For（静态 32 分块，零 Unity API）并行结算纯数学代谢与稳态判定；
    /// 3) 主线程单趟回写稳态营养扣减，非稳态（需仓库补给/修复/饥饿致死）走原完整分支。
    /// </summary>
    public static class ParallelVitalsBatch
    {
        private const int ParallelThreshold = 400;
        private const int ChunkSize = 32;

        private static EntityVitals[] _items = Array.Empty<EntityVitals>();
        private static float[] _rates = Array.Empty<float>();
        private static float[] _nutrients = Array.Empty<float>();
        private static float[] _deltas = Array.Empty<float>();
        private static byte[] _fastLinear = Array.Empty<byte>();

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            _items = Array.Empty<EntityVitals>();
            _rates = Array.Empty<float>();
            _nutrients = Array.Empty<float>();
            _deltas = Array.Empty<float>();
            _fastLinear = Array.Empty<byte>();
        }

        public static bool TryExecute(List<EntityVitals> vitals, float dt, int mask, int activeSlice)
        {
            if (vitals == null || vitals.Count < ParallelThreshold || !SimulationOptimization.Current.multicoreGeneEvaluation)
                return false;

            int steps = SimulationSubsteps.Count(dt);
            if (steps != 1) return false;

            int total = vitals.Count;
            if (_items.Length < total)
            {
                int cap = Mathf.Max(512, total + (total >> 2));
                _items = new EntityVitals[cap];
                _rates = new float[cap];
                _nutrients = new float[cap];
                _deltas = new float[cap];
                _fastLinear = new byte[cap];
            }

            // 1) 主线程收集本分片所有待处理实体
            int count = 0;
            for (int i = total - 1; i >= 0; i--)
            {
                if (i >= vitals.Count) continue;
                var v = vitals[i];
                if (v == null || !v.isActiveAndEnabled) continue;
                if (mask != 0 && (v.GetInstanceID() & mask) != activeSlice) continue;
                if (v.TryGatherLinearInput(out float rate, out float nut))
                {
                    _items[count] = v;
                    _rates[count] = rate;
                    _nutrients[count] = nut;
                    _fastLinear[count] = 1;
                    count++;
                }
                else
                {
                    // 休眠/孵蛋/非满血或需复杂处理个体直接走原路径
                    v.TickFromBatch(dt);
                }
            }

            if (count == 0) return true;

            // 2) 多核并行纯数学计算本步营养消耗与稳态判定（零 Unity API）
            var rates = _rates;
            var nutrients = _nutrients;
            var deltas = _deltas;
            var fast = _fastLinear;
            int chunks = (count + ChunkSize - 1) / ChunkSize;

            if (count >= 128)
            {
                Parallel.For(0, chunks, c =>
                {
                    int start = c * ChunkSize;
                    int end = start + ChunkSize;
                    if (end > count) end = count;
                    for (int i = start; i < end; i++)
                    {
                        float consumed = rates[i] * dt;
                        deltas[i] = consumed;
                        // 若扣粮后仍严格 > 4.0（无需触发仓库提取与饥饿掉血），走零分支快速提交
                        fast[i] = (nutrients[i] - consumed > 4.0f) ? (byte)1 : (byte)0;
                    }
                });
            }
            else
            {
                for (int i = 0; i < count; i++)
                {
                    float consumed = rates[i] * dt;
                    deltas[i] = consumed;
                    fast[i] = (nutrients[i] - consumed > 4.0f) ? (byte)1 : (byte)0;
                }
            }

            // 3) 主线程单趟回写
            for (int i = 0; i < count; i++)
            {
                var v = _items[i];
                _items[i] = null;
                if (v == null || !v.isActiveAndEnabled) continue;
                if (_fastLinear[i] == 1)
                    v.CommitFastLinearMetabolism(_deltas[i]);
                else
                    v.TickFromBatch(dt);
            }
            return true;
        }
    }
}
