using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using DarwinPark.Core;
using UnityEngine;

namespace DarwinPark.Genetics
{
    public static class MorphologyExpression
    {
        private static readonly ThreadLocal<Resolver> ThreadResolvers = new ThreadLocal<Resolver>(() => new Resolver());

        public static List<ExpressedPart> Resolve(Genome genome, GenomeEvaluation evaluation) =>
            new Resolver().Resolve(genome, evaluation, null);

        // ★ 新增：工作线程本地复用形态解析器，允许安全地跨核心批量预解析部位组成。
        public static List<ExpressedPart> ResolveThreadSafe(Genome genome, GenomeEvaluation evaluation, bool measureTiming = false) =>
            ThreadResolvers.Value.Resolve(genome, evaluation, null, null, measureTiming);

        public static void ResolveBatch(IReadOnlyList<Genome> genomes, IReadOnlyList<GenomeEvaluation> evaluations, List<ExpressedPart>[] outputs)
        {
            if (genomes == null || evaluations == null || outputs == null) return;
            int count = Math.Min(genomes.Count, Math.Min(evaluations.Count, outputs.Length));
            if (count == 0) return;

            var opt = SimulationOptimization.Current;
            if (!opt.multicoreGeneEvaluation || count < opt.geneParallelBatchThreshold)
            {
                var resolver = ThreadResolvers.Value;
                for (int i = 0; i < count; i++)
                    outputs[i] = genomes[i] != null && evaluations[i] != null
                        ? resolver.Resolve(genomes[i], evaluations[i], null, null, true)
                        : null;
                return;
            }

            MorphologyRegistry.Warmup();
            // 预暖 CatalogStamps 避免首批多线程并发写入 Capture 字符串表
            _ = MorphologyRegistry.Capture();

            Parallel.For(0, count, i =>
            {
                var g = genomes[i];
                var e = evaluations[i];
                outputs[i] = g != null && e != null ? ThreadResolvers.Value.Resolve(g, e, null, null, false) : null;
            });
        }

        // Each view retains the inputs and result of its last successful expression.
        public sealed class Cache
        {
            internal object Catalog;
            internal string BodyPlan;
            internal List<(object source, float first, float second)> Inputs = new();
            internal List<(string slot, Vector3 scale, Vector3 position, Vector3 rotation)> Overrides = new();
            internal List<ExpressedPart> Parts;
        }

        // The client reuses one workspace while draining its main-thread appearance queue.
        public sealed class Resolver
        {
            private sealed class CatalogStamp { public long value; }
            private static readonly ConditionalWeakTable<PartCatalog,CatalogStamp> CatalogStamps=new();
            private readonly HashSet<string> _active = new();
            private readonly List<(object source, float first, float second)> _inputs = new();
            private readonly List<(string slot, Vector3 scale, Vector3 position, Vector3 rotation)> _overrides = new();
            private readonly Dictionary<string, string> _requested = new();
            private readonly Dictionary<string, ExpressedPart> _placed = new();
            private readonly Dictionary<string, List<(PartModifier rule, float factor)>> _modifiers = new();
            private readonly Stack<List<(PartModifier rule, float factor)>> _modifierLists = new();

            public List<ExpressedPart> Resolve(Genome genome, GenomeEvaluation evaluation, Cache cache, SavedBodyComposition saved = null)
                => Resolve(genome, evaluation, cache, saved, true);

            internal List<ExpressedPart> Resolve(Genome genome, GenomeEvaluation evaluation, Cache cache, SavedBodyComposition saved, bool measureTiming)
            {
                var catalog = MorphologyRegistry.Settings;
                var body=MorphologyRegistry.Body(genome.BodyPlanId);
                _active.Clear();
                _inputs.Clear();
                _overrides.Clear();
                foreach (var gene in evaluation.Genes)
                    if (gene.IsActive) _active.Add(gene.Definition.Id);
                // ★ 修复：纯自养实体（具备光合/矿质/水中自养且无异养基因）不表达眼睛、口器、动物头部等异养感官部位。
                bool isPureAutotroph = (_active.Contains("gene_photosynthesis") ||
                                        _active.Contains("gene_mineral_autotrophy") ||
                                        _active.Contains("gene_aquatic_autotrophy")) &&
                                       !_active.Contains("gene_heterotrophy");
                foreach(var slot in body.ConditionalSlots)
                    if(MorphologyRegistry.IsActive(slot.activation,evaluation))_inputs.Add((slot,0,0));
                if(body.stateModifiers!=null)
                    foreach(var modifier in body.stateModifiers)
                        if(MorphologyRegistry.IsActive(modifier.activation,evaluation))AddModifier(modifier,modifier.minimum);

                foreach (var gene in evaluation.Genes)
                {
                    if (!gene.IsActive) continue;
                    foreach (var binding in gene.Definition.PartBindings)
                    {
                        if (isPureAutotroph && IsAnimalFacialSlot(binding.slotId)) continue;
                        if ((!string.IsNullOrEmpty(binding.stateId) && binding.stateId != gene.State?.StateId) ||
                            !Applies(binding.requireGene, binding.forbidGene)||
                            body.SlotsById.TryGetValue(binding.slotId,out var slot)&&
                            MorphologyRegistry.HasActivation(slot.activation)&&!MorphologyRegistry.IsActive(slot.activation,evaluation)) continue;
                        _inputs.Add((binding, 0, 0));
                    }
                    foreach (var rule in gene.Definition.PartModifiers)
                    {
                        if(MorphologyRegistry.HasActivation(rule.activation)&&!MorphologyRegistry.IsActive(rule.activation,evaluation))continue;
                        AddModifier(rule,gene.EffectiveStrength);
                    }
                    if (gene.Definition.BodyColorWeight > 0 && gene.State != null)
                        _inputs.Add((gene.State, gene.EffectiveStrength, gene.Definition.BodyColorWeight * gene.Gene.CopyStrength));
                    // ★ 新增：多值肤色基因的各部件 RGB 数值纳入形态缓存键，任一通道变化均触发网格重建。
                    if (SkinColorGene.IsMultiPartColor(gene.Definition) && gene.Gene?.PartColorValues != null)
                    {
                        var colorValues = gene.Gene.PartColorValues;
                        for (int ci = 0; ci < colorValues.Count; ci++)
                        {
                            var cv = colorValues[ci];
                            _inputs.Add((gene.Gene, cv.r, cv.g));
                            _inputs.Add((cv.slotId ?? string.Empty, cv.b, ci));
                        }
                    }
                }
                foreach (string attribute in catalog.EfficiencyAttributes)
                {
                    evaluation.Attributes.TryGetValue(attribute, out float value);
                    _inputs.Add((attribute, value, 0));
                }
                // ★ 新增：将实体表达体型按 0.1 量化分桶纳入形态缓存键，既让各部位尺寸随个体体型动态变化，又保持高网格复用率。
                evaluation.Attributes.TryGetValue("sys_size", out float rawSysSize);
                if (rawSysSize <= 0f) rawSysSize = 1f;
                float sizePartFactor = Mathf.Clamp(Mathf.Round(Mathf.Pow(rawSysSize, 0.45f) * 10f) / 10f, 0.7f, 1.4f);
                _inputs.Add(("sys_size_bucket", sizePartFactor, 0));
                foreach (var change in genome.BodyOverrides)
                    _overrides.Add((change.slotId, change.scale, change.position, change.rotation));

                if (cache?.Parts != null && cache.Catalog == catalog && cache.BodyPlan == genome.BodyPlanId &&
                    Same(cache.Inputs, _inputs) && Same(cache.Overrides, _overrides))
                    return cache.Parts;

                var parts = saved?.Parts != null && saved.Key == CompositionKey(genome.BodyPlanId)
                    ? saved.Parts : Assemble(body, evaluation, measureTiming);
                if (cache != null)
                {
                    cache.Catalog = catalog;
                    cache.BodyPlan = genome.BodyPlanId;
                    cache.Inputs.Clear();
                    cache.Inputs.AddRange(_inputs);
                    cache.Overrides.Clear();
                    cache.Overrides.AddRange(_overrides);
                    cache.Parts = parts;
                }
                return parts;

                void AddModifier(PartModifier rule,float value)
                {
                    if(string.IsNullOrEmpty(rule.slotId)||!Applies(rule.requireGene,rule.forbidGene))return;
                    if(!string.IsNullOrEmpty(rule.attributeId))evaluation.Attributes.TryGetValue(rule.attributeId,out value);
                    _inputs.Add((rule,Mathf.Lerp(rule.minimum,rule.maximum,Mathf.InverseLerp(rule.rangeMin,rule.rangeMax,value)),0));
                }
            }

            public SavedBodyComposition Capture(Genome genome, GenomeEvaluation evaluation, Cache cache = null)
            {
                var parts=Resolve(genome,evaluation,cache);
                return new SavedBodyComposition { Key=CompositionKey(genome.BodyPlanId), Parts=parts };
            }

            // Stable across processes. Include values that change the assembled result, in assembly order.
            private long CompositionKey(string bodyPlan)
            {
                ulong hash=14695981039346656037UL;
                void Add(int value){hash=unchecked((hash^(uint)value)*1099511628211UL);}
                void Number(float value)=>Add(System.BitConverter.SingleToInt32Bits(value));
                void Text(string value)
                {
                    Add(value?.Length??-1);
                    if(value!=null)foreach(char character in value)Add(character);
                }
                void Vector(Vector3 value){Number(value.x);Number(value.y);Number(value.z);}
                Add(2);
                long catalog=CatalogStamps.GetValue(MorphologyRegistry.Settings,_=>
                {
                    ulong stamp=14695981039346656037UL;
                    foreach(char character in MorphologyRegistry.Capture())
                        stamp=unchecked((stamp^character)*1099511628211UL);
                    return new CatalogStamp{value=unchecked((long)stamp)};
                }).value;
                Add(unchecked((int)catalog));Add(unchecked((int)(catalog>>32)));
                Text(bodyPlan);
                foreach(var input in _inputs)
                {
                    switch(input.source)
                    {
                        case PartBinding binding: Add(1);Text(binding.slotId);Text(binding.partId);break;
                        case BodySlot slot: Add(6);Text(slot.id);Text(slot.partId);break;
                        case PartModifier rule: Add(2);Text(rule.slotId);Text(rule.parameter);Number(input.first);break;
                        case GeneStateDefinition state:
                            Add(3);
                            var color=state.GetDisplayColor(input.first);
                            Number(color.r);Number(color.g);Number(color.b);Number(color.a);Number(input.second);
                            break;
                        case string attribute: Add(4);Text(attribute);Number(input.first);break;
                        case GeneInstance skinGene:
                            Add(7);
                            if (skinGene.PartColorValues != null)
                            {
                                Add(skinGene.PartColorValues.Count);
                                foreach (var cv in skinGene.PartColorValues)
                                {
                                    Text(cv.slotId);
                                    Number(cv.r);
                                    Number(cv.g);
                                    Number(cv.b);
                                }
                            }
                            break;
                    }
                }
                Add(5);
                foreach(var change in _overrides)
                {Text(change.slot);Vector(change.scale);Vector(change.position);Vector(change.rotation);}
                return unchecked((long)hash);
            }

            private static bool IsAnimalFacialSlot(string slotId) =>
                slotId == "eye_left" || slotId == "eye_right" || slotId == "head" || slotId == "mouth";

            private bool Applies(string required, string forbidden) =>
                (string.IsNullOrEmpty(required) || _active.Contains(required)) &&
                (string.IsNullOrEmpty(forbidden) || !_active.Contains(forbidden));

            private static bool Same<T>(List<T> previous, List<T> current) where T : System.IEquatable<T>
            {
                if (previous.Count != current.Count) return false;
                for (int i = 0; i < previous.Count; i++)
                    if (!previous[i].Equals(current[i])) return false;
                return true;
            }

            private List<ExpressedPart> Assemble(BodyDefinition body, GenomeEvaluation evaluation, bool measureTiming)
            {
                using var performance = measureTiming ? Core.PerformanceTimings.Measure(Core.PerformanceTimings.Area.BodyResolve) : default;
                _requested.Clear();
                _placed.Clear();
                foreach (var list in _modifiers.Values)
                {
                    list.Clear();
                    _modifierLists.Push(list);
                }
                _modifiers.Clear();
                _requested.Add("body", body.SlotsById["body"].partId);
                Color mixed = Color.clear;
                float weight = 0;
                GeneInstance activeSkinColorGene = null;
                foreach (var geneEval in evaluation.Genes)
                {
                    if (geneEval.IsActive && SkinColorGene.IsMultiPartColor(geneEval.Definition))
                    {
                        activeSkinColorGene = geneEval.Gene;
                        break;
                    }
                }
                foreach (var input in _inputs)
                {
                    switch (input.source)
                    {
                        case BodySlot slot:
                            _requested[slot.id]=slot.partId;
                            break;
                        case PartBinding binding:
                            if (!body.SlotsById.ContainsKey(binding.slotId))
                                throw new InvalidDataException("形体缺少槽位：" + binding.slotId);
                            if (_requested.TryGetValue(binding.slotId, out string prior) && prior != binding.partId)
                                throw new InvalidDataException("同一槽位请求了不同部件：" + binding.slotId);
                            _requested[binding.slotId] = binding.partId;
                            break;
                        case PartModifier rule:
                            if (!_modifiers.TryGetValue(rule.slotId, out var modifiers))
                            {
                                modifiers = _modifierLists.Count > 0 ? _modifierLists.Pop() : new();
                                _modifiers.Add(rule.slotId, modifiers);
                            }
                            modifiers.Add((rule, input.first));
                            break;
                        case GeneStateDefinition state:
                            mixed += state.GetDisplayColor(input.first) * input.second;
                            weight += input.second;
                            break;
                    }
                }

                // Parents precede their children in the validated catalog. Expand from leaves up.
                for (int i = body.slots.Count - 1; i >= 0; i--)
                {
                    var slot = body.slots[i];
                    if (_requested.ContainsKey(slot.id) && !string.IsNullOrEmpty(slot.parent))
                    {
                        var parent=body.SlotsById[slot.parent];
                        if(!MorphologyRegistry.HasActivation(parent.activation)||MorphologyRegistry.IsActive(parent.activation,evaluation))
                            _requested.TryAdd(slot.parent,parent.partId);
                    }
                }
                evaluation.Attributes.TryGetValue("sys_size", out float assembleSize);
                if (assembleSize <= 0f) assembleSize = 1f;
                float partSizeScale = Mathf.Clamp(Mathf.Round(Mathf.Pow(assembleSize, 0.45f) * 10f) / 10f, 0.7f, 1.4f);
                var result = new List<ExpressedPart>(_requested.Count);
                foreach (var slot in body.slots)
                {
                    if (!_requested.TryGetValue(slot.id, out string id)) continue;
                    if(!string.IsNullOrEmpty(slot.parent)&&!_placed.ContainsKey(slot.parent))continue;
                    var definition = MorphologyRegistry.Part(id);
                    Vector3 scale = slot.scale * partSizeScale;
                    if (_modifiers.TryGetValue(slot.id, out var modifiers))
                    {
                        foreach (var (rule, factor) in modifiers)
                        {
                            if (rule.parameter == "scaleX") scale.x *= factor;
                            else if (rule.parameter == "scaleY") scale.y *= factor;
                            else if(rule.parameter=="scaleZ")scale.z*=factor;
                        }
                    }
                    foreach (var change in _overrides)
                        if (change.slot == slot.id) scale = Vector3.Scale(scale, change.scale);
                    scale = new Vector3(
                        Mathf.Clamp(scale.x, definition.minimumScale.x, definition.maximumScale.x),
                        Mathf.Clamp(scale.y, definition.minimumScale.y, definition.maximumScale.y),
                        Mathf.Clamp(scale.z, definition.minimumScale.z, definition.maximumScale.z));

                    Color color = definition.ParsedColor;
                    if (!string.IsNullOrEmpty(definition.efficiencyAttribute))
                    {
                        evaluation.Attributes.TryGetValue(definition.efficiencyAttribute, out float efficiency);
                        color = Color.Lerp(color, definition.ParsedEfficientColor, Mathf.Clamp01(efficiency / definition.efficiencyMaximum));
                    }
                    if (slot.id == "body" && weight > 0) color = mixed / weight;
                    // ★ 新增：多值肤色基因按部件槽位覆盖对应的 RGB 颜色。
                    if (activeSkinColorGene != null && SkinColorGene.TryGetPartColor(activeSkinColorGene, slot.id, out Color skinColor))
                        color = skinColor;
                    if(modifiers!=null)foreach(var (rule,factor) in modifiers)
                        if(rule.parameter=="colorBrightness")color=new Color(color.r*factor,color.g*factor,color.b*factor,color.a);

                    var part = new ExpressedPart
                    {
                        slotId = slot.id,
                        partId = id,
                        scale = scale,
                        color = color,
                        position = slot.position,
                        rotation = Quaternion.Euler(slot.rotation)
                    };
                    if (!string.IsNullOrEmpty(slot.parent))
                    {
                        var parent = _placed[slot.parent];
                        Vector3 offset = slot.position;
                        if (slot.attachment == "surface")
                        {
                            Vector3 direction = offset.normalized;
                            offset = Vector3.Scale(direction, parent.scale) * .5f;
                            Vector3 normal = new Vector3(direction.x / parent.scale.x, direction.y / parent.scale.y, direction.z / parent.scale.z).normalized;
                            offset += normal * slot.surfaceOffset;
                            part.rotation = parent.rotation * Quaternion.LookRotation(normal, Mathf.Abs(normal.y) > .95f ? Vector3.forward : Vector3.up) * part.rotation;
                        }
                        else part.rotation = parent.rotation * part.rotation;
                        part.position = parent.position + parent.rotation * offset;
                    }
                    foreach (var change in _overrides)
                    {
                        if (change.slot != slot.id) continue;
                        part.position += change.position;
                        part.rotation *= Quaternion.Euler(change.rotation);
                    }
                    _placed.Add(slot.id, part);
                    result.Add(part);
                }
                // ★ 适配：木本植物优先使用树木形态；其余纯自养固着实体使用草本植物形态。
                if (WoodyPlantMorphology.IsWoodyPlant(_active))
                    WoodyPlantMorphology.Apply(result, evaluation, activeSkinColorGene);
                else if (HerbaceousPlantMorphology.IsSessileAutotroph(_active))
                    HerbaceousPlantMorphology.Apply(result, evaluation, activeSkinColorGene);
                // ★ 新增（阶段 2.5）：高辨识度生态/战斗/免疫/树皮基因特征部件（獠牙/背鳍/食腐喙/触角/领袖冠/厚树皮甲）。
                GeneFeatureMorphology.Apply(result, evaluation, _active, MorphologyRegistry.Settings.maximumParts);
                // ★ 新增：在主线程形态解析时同步肤色基因的部件列表，使基因值数量严格等于 3 * 可见部件数。
                if (activeSkinColorGene != null && measureTiming)
                {
                    var visibleSlots = new List<string>(result.Count);
                    var partIds = new Dictionary<string, string>(result.Count, StringComparer.Ordinal);
                    for (int i = 0; i < result.Count; i++)
                    {
                        var p = result[i];
                        var partDef = MorphologyRegistry.Part(p.partId);
                        if (partDef != null && partDef.hidden) continue;
                        visibleSlots.Add(p.slotId);
                        partIds[p.slotId] = p.partId;
                    }
                    SkinColorGene.SyncWithSlots(activeSkinColorGene, visibleSlots, partIds, randomizeNew: false);
                }
                return result;
            }
        }
    }
}
