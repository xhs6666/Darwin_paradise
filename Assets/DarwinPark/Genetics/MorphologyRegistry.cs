using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
namespace DarwinPark.Genetics
{
    // ★ 新增：一次装载并校验部件/形体注册表；拒绝缺少模型定义、循环父子关系与无限部件展开。
    public static class MorphologyRegistry
    {
        private static readonly object RegistryLock = new object();
        private static Dictionary<string,PartDefinition> _parts;private static Dictionary<string,BodyDefinition> _bodies;
        private static MorphologySnapshot _snapshot;
        // ★ 新增：共享网格绑定注册表实例，切换世界或配置快照后不能串用旧模型。
        public static object Identity {get{Ensure();return _settings;}}
        public static PartCatalog Settings {get{Ensure();return _settings;}}private static volatile PartCatalog _settings;
        private static T Read<T>(string path)
        {
            if(_snapshot!=null){object value=typeof(T)==typeof(PartCatalog)?_snapshot.settings:typeof(T)==typeof(PartDefinition)?_snapshot.parts.Find(p=>p.id==Path.GetFileName(path)):(object)_snapshot.bodies.Find(b=>b.id==Path.GetFileName(path));if(value==null)throw new InvalidDataException("形体快照缺少："+path);return (T)value;}
            string external=Path.Combine(DarwinPark.Core.GamePaths.Mods,"BodyPartsV2",path+".json");
            if(File.Exists(external))return JsonUtility.FromJson<T>(File.ReadAllText(external));
            var asset=Resources.Load<TextAsset>(path);if(asset==null)throw new InvalidDataException("缺少形体配置："+path);return JsonUtility.FromJson<T>(asset.text);
        }
        // ★ 修复（数据驱动注册）：允许的基础图元类型完全由 Morphology/registry.json 的 primitives 数组声明，
        // 旧存档快照缺少该字段时自动回退读取默认 registry.json，杜绝在 C# 中硬编码部件 ID 或图元白名单。
        private static HashSet<string> BuildAllowedPrimitives(PartCatalog settings)
        {
            var set = new HashSet<string>(StringComparer.Ordinal);
            if (settings?.primitives != null && settings.primitives.Count > 0)
            {
                for (int i = 0; i < settings.primitives.Count; i++)
                    if (!string.IsNullOrWhiteSpace(settings.primitives[i])) set.Add(settings.primitives[i]);
                return set;
            }
            var defaultAsset = Resources.Load<TextAsset>("Morphology/registry");
            if (defaultAsset != null)
            {
                var defCatalog = JsonUtility.FromJson<PartCatalog>(defaultAsset.text);
                if (defCatalog?.primitives != null)
                {
                    for (int i = 0; i < defCatalog.primitives.Count; i++)
                        if (!string.IsNullOrWhiteSpace(defCatalog.primitives[i])) set.Add(defCatalog.primitives[i]);
                }
            }
            if (set.Count == 0) { set.Add("sphere"); set.Add("cube"); set.Add("capsule"); }
            return set;
        }
        private static bool Finite(Vector3 value)=>float.IsFinite(value.x)&&float.IsFinite(value.y)&&float.IsFinite(value.z);
        public static void Warmup() => Ensure();
        public static void Ensure()
        {
            if(_parts!=null)return;
            lock(RegistryLock)
            {
            if(_parts!=null)return;var settings=Read<PartCatalog>("Morphology/registry");
            if(settings.version!=2||settings.maximumParts<1||settings.maximumParts>64||!float.IsFinite(settings.refreshMilliseconds)||settings.refreshMilliseconds<=0||!float.IsFinite(settings.farDistance)||settings.farDistance<=0)throw new InvalidDataException("形体注册表版本或预算无效");
            var efficiencies=new HashSet<string>();var parts=new Dictionary<string,PartDefinition>();var bodies=new Dictionary<string,BodyDefinition>();var allowedPrimitives=BuildAllowedPrimitives(settings);
            foreach(string id in settings.parts){if(!System.Text.RegularExpressions.Regex.IsMatch(id??"","^[A-Za-z0-9_-]+$"))throw new InvalidDataException("部件ID无效");var part=Read<PartDefinition>("Morphology/Parts/"+id);if(part.id!=id||parts.ContainsKey(id)||!ColorUtility.TryParseHtmlString(part.color,out part.ParsedColor)||!ColorUtility.TryParseHtmlString(part.efficientColor,out part.ParsedEfficientColor)||!Finite(part.minimumScale)||!Finite(part.maximumScale)||part.minimumScale.x<=0||part.minimumScale.y<=0||part.minimumScale.z<=0||part.maximumScale.x<part.minimumScale.x||part.maximumScale.y<part.minimumScale.y||part.maximumScale.z<part.minimumScale.z||!float.IsFinite(part.efficiencyMaximum)||part.efficiencyMaximum<=0)throw new InvalidDataException("部件定义无效："+id);if(string.IsNullOrEmpty(part.modelResource)&&!allowedPrimitives.Contains(part.primitive))throw new InvalidDataException("部件模型类型无效："+id);parts.Add(id,part);if(!string.IsNullOrEmpty(part.efficiencyAttribute))efficiencies.Add(part.efficiencyAttribute);}
            foreach(string id in settings.bodies)
            {
                if(!System.Text.RegularExpressions.Regex.IsMatch(id??"","^[A-Za-z0-9_-]+$"))throw new InvalidDataException("形体ID无效");var body=Read<BodyDefinition>("Morphology/Bodies/"+id);if(body.id!=id||body.version!=2||body.slots==null||body.slots.Count>settings.maximumParts)throw new InvalidDataException("实体形体无效："+id);
                body.SlotsById=new Dictionary<string,BodySlot>();foreach(var slot in body.slots){if(string.IsNullOrEmpty(slot.id)||body.SlotsById.ContainsKey(slot.id)||!parts.ContainsKey(slot.partId)||!Finite(slot.position)||!Finite(slot.rotation)||!Finite(slot.scale)||!float.IsFinite(slot.surfaceOffset)||slot.attachment=="surface"&&slot.position.sqrMagnitude<1e-8f||slot.id!="body"&&string.IsNullOrEmpty(slot.parent)||slot.scale.x<=0||slot.scale.y<=0||slot.scale.z<=0||slot.id==slot.parent||!string.IsNullOrEmpty(slot.parent)&&!body.SlotsById.ContainsKey(slot.parent)||slot.attachment!="socket"&&slot.attachment!="surface")throw new InvalidDataException("部位必须有序、有限且无父子环："+slot.id);ValidateActivation(slot.activation);body.SlotsById.Add(slot.id,slot);}if(!body.SlotsById.ContainsKey("body"))throw new InvalidDataException("缺少body根部位");
                body.ConditionalSlots=body.slots.Where(slot=>HasActivation(slot.activation)).ToArray();
                if(parts[body.SlotsById["body"].partId].hidden||HasActivation(body.SlotsById["body"].activation))
                    throw new InvalidDataException("根部件必须始终可见："+id);
                foreach(var rule in body.stateModifiers??Enumerable.Empty<PartModifier>())
                {
                    if(rule==null||string.IsNullOrEmpty(rule.slotId)||!body.SlotsById.ContainsKey(rule.slotId)||!HasActivation(rule.activation))
                        throw new InvalidDataException("形体状态修饰缺少槽位或条件："+id);
                    ValidateModifier(rule);
                }
                bodies.Add(id,body);
            }
            if(!parts.ContainsKey(settings.simplifiedPartId))throw new InvalidDataException("简化部件未注册");settings.EfficiencyAttributes=new string[efficiencies.Count];efficiencies.CopyTo(settings.EfficiencyAttributes);_settings=settings;_bodies=bodies;_parts=parts;
            }
        }
        public static PartDefinition Part(string id){Ensure();return _parts.TryGetValue(id,out var part)?part:throw new InvalidDataException("未注册部件："+id);}
        // ★ 修复：提供非抛异常部件查询，避免旧存档快照缺少新增植物部件时阻塞渲染或存档。
        public static bool TryPart(string id,out PartDefinition part){Ensure();return _parts.TryGetValue(id,out part);}
        public static BodyDefinition Body(string id){Ensure();return _bodies.TryGetValue(id,out var body)?body:throw new InvalidDataException("未注册形体："+id);}
        // ★ 新增：形体/部件定义按世界只保存一份，不在每个活体重复写大量JSON，也不依赖后续资源文件变动。
        public static string Capture(){Ensure();return JsonUtility.ToJson(new MorphologySnapshot{settings=_settings,parts=new List<PartDefinition>(_parts.Values),bodies=new List<BodyDefinition>(_bodies.Values)});}
        public static string CaptureDefaults()
        {
            var source=_snapshot;var parts=_parts;var bodies=_bodies;var settings=_settings;try{_snapshot=null;_parts=null;_bodies=null;_settings=null;return Capture();}finally{_snapshot=source;_parts=parts;_bodies=bodies;_settings=settings;}
        }
        public static void UseSnapshot(string raw)
        {
            var next=JsonUtility.FromJson<MorphologySnapshot>(raw);if(next?.version!=2||next.settings==null||next.parts==null||next.bodies==null)throw new InvalidDataException("形体快照版本或列表无效");
            UpgradeSexSlots(next);
            UpgradeBuiltinParts(next);
            var source=_snapshot;var parts=_parts;var bodies=_bodies;var settings=_settings;try{_snapshot=next;_parts=null;_bodies=null;_settings=null;Ensure();}catch{_snapshot=source;_parts=parts;_bodies=bodies;_settings=settings;throw;}
        }
        // ★ 修复（数据驱动注册）：不再硬编码内置部件列表；自动读取默认 Morphology/registry.json 的 parts 与 primitives，
        // 后续在 JSON 新增任意部件都会自动补齐旧存档快照，彻底杜绝旧档保存报错「未注册部件」。
        private static void UpgradeBuiltinParts(MorphologySnapshot snapshot)
        {
            if (snapshot?.settings?.parts == null || snapshot.parts == null) return;
            var defaultAsset = Resources.Load<TextAsset>("Morphology/registry");
            if (defaultAsset == null) return;
            var defaultCatalog = JsonUtility.FromJson<PartCatalog>(defaultAsset.text);
            if (defaultCatalog == null) return;
            if (defaultCatalog.primitives != null && defaultCatalog.primitives.Count > 0)
            {
                snapshot.settings.primitives ??= new List<string>();
                for (int i = 0; i < defaultCatalog.primitives.Count; i++)
                {
                    string prim = defaultCatalog.primitives[i];
                    if (!string.IsNullOrWhiteSpace(prim) && !snapshot.settings.primitives.Contains(prim))
                        snapshot.settings.primitives.Add(prim);
                }
            }
            if (defaultCatalog.parts == null) return;
            for (int i = 0; i < defaultCatalog.parts.Count; i++)
            {
                string partId = defaultCatalog.parts[i];
                if (string.IsNullOrWhiteSpace(partId)) continue;
                if (snapshot.settings.parts.Contains(partId) && snapshot.parts.Any(p => p != null && p.id == partId)) continue;
                var asset = Resources.Load<TextAsset>("Morphology/Parts/" + partId);
                if (asset == null) continue;
                var def = JsonUtility.FromJson<PartDefinition>(asset.text);
                if (def == null) continue;
                if (!snapshot.parts.Any(p => p != null && p.id == partId)) snapshot.parts.Add(def);
                if (!snapshot.settings.parts.Contains(partId)) snapshot.settings.parts.Add(partId);
            }
        }
        // ★ 适配：只扩展旧档的基础身体，不覆盖现有槽位或自定义体型。
        private static void UpgradeSexSlots(MorphologySnapshot snapshot)
        {
            if(snapshot.settings.sexTraitVersion>0)return;
            var body=snapshot.bodies.Find(item=>item?.id=="organism_basic");
            if(body?.slots!=null&&snapshot.settings.parts!=null&&body.slots.Count<snapshot.settings.maximumParts)
            {
                var source=JsonUtility.FromJson<BodyDefinition>(Resources.Load<TextAsset>("Morphology/Bodies/organism_basic").text);
                if(!body.slots.Any(slot=>slot?.id=="uterus")&&!snapshot.parts.Any(part=>part?.id=="uterus_internal")&&!snapshot.settings.parts.Contains("uterus_internal"))
                {
                    snapshot.parts.Add(JsonUtility.FromJson<PartDefinition>(Resources.Load<TextAsset>("Morphology/Parts/uterus_internal").text));
                    snapshot.settings.parts.Add("uterus_internal");
                    body.slots.Add(source.slots.Find(slot=>slot.id=="uterus"));
                    body.stateModifiers??=new();
                    body.stateModifiers.AddRange(source.stateModifiers);
                }
            }
            snapshot.settings.sexTraitVersion=1;
        }

        internal static bool HasActivation(PartActivation activation)=>!string.IsNullOrEmpty(activation?.trait);

        internal static bool IsActive(PartActivation activation,GenomeEvaluation evaluation)
        {
            if(!HasActivation(activation))return false;
            if(activation.trait=="sex"&&evaluation.Sex!=(activation.value=="male"?ReproductiveSex.Male:ReproductiveSex.Female))
                return false;
            bool required=string.IsNullOrEmpty(activation.requireGene);
            foreach(var gene in evaluation.Genes)
            {
                if(!gene.IsActive)continue;
                if(gene.Definition.Id==activation.forbidGene)return false;
                if(gene.Definition.Id==activation.requireGene&&(activation.trait!="geneState"||gene.State?.StateId==activation.value))
                    required=true;
            }
            return required;
        }

        public static bool HasCapability(Genome genome,GenomeEvaluation evaluation,string capability)
        {
            var body=Body(genome.BodyPlanId);
            foreach(var slot in body.ConditionalSlots)
            {
                if(Part(slot.partId).capability!=capability||!IsActive(slot.activation,evaluation))continue;
                var current=slot;
                while(!string.IsNullOrEmpty(current.parent))
                {
                    current=body.SlotsById[current.parent];
                    if(HasActivation(current.activation)&&!IsActive(current.activation,evaluation))break;
                }
                if(string.IsNullOrEmpty(current.parent))return true;
            }
            return false;
        }

        private static void ValidateActivation(PartActivation condition)
        {
            if(!HasActivation(condition))return;
            bool valid=condition.trait=="sex"&&(condition.value=="male"||condition.value=="female")||
                condition.trait=="geneState"&&!string.IsNullOrWhiteSpace(condition.requireGene)&&!string.IsNullOrWhiteSpace(condition.value);
            if(!valid)
                throw new InvalidDataException("形体激活状态未注册："+condition.trait+"/"+condition.value);
        }

        private static void ValidateModifier(PartModifier modifier)
        {
            ValidateActivation(modifier.activation);
            if(modifier.parameter!="scaleX"&&modifier.parameter!="scaleY"&&modifier.parameter!="scaleZ"&&modifier.parameter!="colorBrightness"||
                !float.IsFinite(modifier.minimum)||!float.IsFinite(modifier.maximum)||modifier.minimum<=0||modifier.maximum<modifier.minimum||
                !float.IsFinite(modifier.rangeMin)||!float.IsFinite(modifier.rangeMax)||modifier.rangeMax<=modifier.rangeMin)
                throw new InvalidDataException("形体参数曲线无效："+modifier.slotId);
        }
        public static void ValidateSnapshot(string raw)
        {var source=_snapshot;var parts=_parts;var bodies=_bodies;var settings=_settings;try{UseSnapshot(raw);}finally{_snapshot=source;_parts=parts;_bodies=bodies;_settings=settings;}}
        public static void ValidateGenome(Genome genome,BodyDefinition definition=null)
        {
            if(genome?.Genes==null||genome.BodyOverrides==null||(uint)genome.Sex>2)throw new InvalidDataException("实体形体或性别数据无效");var body=definition??Body(genome.BodyPlanId);var seen=new HashSet<string>();foreach(var change in genome.BodyOverrides)if(change==null||!seen.Add(change.slotId)||!body.slots.Exists(s=>s.id==change.slotId)||!Finite(change.scale)||!Finite(change.position)||!Finite(change.rotation)||change.position.sqrMagnitude>64||Mathf.Abs(change.rotation.x)>360||Mathf.Abs(change.rotation.y)>360||Mathf.Abs(change.rotation.z)>360||change.scale.x<=0||change.scale.y<=0||change.scale.z<=0||change.scale.x>16||change.scale.y>16||change.scale.z>16)throw new InvalidDataException("实体部位参数无效");
        }
        public static void Clear(){_snapshot=null;_parts=null;_bodies=null;_settings=null;}
        public static void ValidateGene(GeneDefinitionJson gene)
        {
            Ensure();if(gene.schemaVersion!=2)throw new InvalidDataException("不支持旧版基因定义："+gene.id);
            if(!float.IsFinite(gene.bodyColorWeight)||gene.bodyColorWeight<0||gene.bodyColorWeight>1)throw new InvalidDataException("基因配色权重无效");
            if(gene.partBindings==null||gene.partModifiers==null||gene.requiresGenes==null)throw new InvalidDataException("部位规则不能为空："+gene.id);
            if(System.Enum.TryParse<GeneCategory>(gene.category,true,out var category)&&category==GeneCategory.Reproduction&&gene.partBindings.Count!=0)throw new InvalidDataException("生殖类基因不生成器官："+gene.id);
            foreach(var binding in gene.partBindings){Part(binding.partId);if(string.IsNullOrEmpty(binding.slotId))throw new InvalidDataException("部位缺少槽位");}
            foreach(var modifier in gene.partModifiers)ValidateModifier(modifier);
            SexTraits.ValidateDefinition(gene);
        }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]private static void Reset()=>Clear();
    }
}
