using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using DarwinPark.Core;
using DarwinPark.Genetics;
using DarwinPark.Genetics.Mutation;

namespace DarwinPark.Entities.Simulation
{
    // ★ 新增：多核批处理基因求值协调器；主线程收集不可变输入 -> Parallel.For 纯 C# 求值 -> 主线程按序提交。
    public static class ParallelGeneEvaluator
    {
        private static readonly List<EntityGeneController> GatherControllers = new List<EntityGeneController>(128);
        private static EntityGeneController.PureEvaluationInput[] _inputs = Array.Empty<EntityGeneController.PureEvaluationInput>();
        private static EntityGeneController.PureEvaluationResult[] _results = Array.Empty<EntityGeneController.PureEvaluationResult>();

        private static void EnsureCapacity(int count)
        {
            if (_inputs.Length < count)
            {
                _inputs = new EntityGeneController.PureEvaluationInput[count];
                _results = new EntityGeneController.PureEvaluationResult[count];
            }
        }

        internal static void WarmupCatalogs()
        {
            GeneDatabase.EnsureLoaded();
            SexTraits.Warmup();
            JointGeneMutation.Warmup();
        }

        public static void RecalculateBatch(IReadOnlyList<EntityGeneController> controllers, ulong batchSeed = 1UL)
        {
            if (controllers == null || controllers.Count == 0) return;

            var opt = SimulationOptimization.Current;
            int total = controllers.Count;
            if (!opt.multicoreGeneEvaluation || total < opt.geneParallelBatchThreshold)
            {
                for (int i = 0; i < total; i++) controllers[i]?.Recalculate();
                return;
            }

            WarmupCatalogs();
            GatherControllers.Clear();
            EnsureCapacity(total);

            int count = 0;
            for (int i = 0; i < total; i++)
            {
                var c = controllers[i];
                if (c == null) continue;
                ulong seed = DeterministicRng.Mix(batchSeed, (uint)i + 1UL);
                if (c.TryBeginGather(true, seed, out var input))
                {
                    GatherControllers.Add(c);
                    _inputs[count++] = input;
                }
            }

            if (count == 0) return;

            if (count < opt.geneParallelBatchThreshold)
            {
                for (int i = 0; i < count; i++)
                {
                    var res = EntityGeneController.EvaluatePure(in _inputs[i]);
                    GatherControllers[i].ApplyEvaluated(in res, in _inputs[i]);
                }
                GatherControllers.Clear();
                return;
            }

            var inputs = _inputs;
            var results = _results;
            Parallel.For(0, count, i =>
            {
                results[i] = EntityGeneController.EvaluatePure(in inputs[i]);
            });

            for (int i = 0; i < count; i++)
            {
                GatherControllers[i].ApplyEvaluated(in results[i], in inputs[i]);
            }
            GatherControllers.Clear();
        }
    }
}
