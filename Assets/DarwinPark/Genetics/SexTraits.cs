using System;
using System.IO;
using UnityEngine;

namespace DarwinPark.Genetics
{
    public enum ReproductiveSex { Unspecified, Male, Female }

    // ★ 新增：性别作为与活动状态并行的个体特征，出生后不因环境抑制或选择器切换而重抽。
    public static class SexTraits
    {
        public const string GeneId="gene_sex_determination";
        [Serializable] private sealed class Bonus {public string attribute;public float amount;public bool requireExisting;}
        [Serializable] private sealed class Settings
        {
            public string fatherState,motherState,gestationCapability;
            public Bonus[] maleBonuses;
        }
        private static readonly object ConfigLock = new object();
        private static volatile Settings _settings;
        private static Settings Config
        {
            get
            {
                var cached = _settings;
                if (cached != null) return cached;
                lock (ConfigLock)
                {
                    if (_settings != null) return _settings;
                    var asset = Resources.Load<TextAsset>("Genetics/sex_traits");
                    var config = asset == null ? null : JsonUtility.FromJson<Settings>(asset.text);
                    if (config == null || string.IsNullOrWhiteSpace(config.fatherState) || string.IsNullOrWhiteSpace(config.motherState) ||
                        config.fatherState == config.motherState || string.IsNullOrWhiteSpace(config.gestationCapability) ||
                        config.maleBonuses == null || Array.Exists(config.maleBonuses, bonus => bonus == null || string.IsNullOrWhiteSpace(bonus.attribute) || !float.IsFinite(bonus.amount)))
                        throw new InvalidDataException("性别配置无效：Genetics/sex_traits");
                    _settings = config;
                    return config;
                }
            }
        }

        // ★ 新增：多核批处理前在主线程预热只读配置，防止工作线程触发 Resources.Load。
        public static void Warmup() => _ = Config;

        private static GeneInstance Carrier(Genome genome)
        {
            if(genome==null)return null;
            GeneInstance selected=null;
            foreach(var gene in genome.Genes)
                if(gene.Enabled&&gene.DefinitionId==GeneId&&(selected==null||gene.Value>selected.Value))selected=gene;
            return selected;
        }

        internal static void ValidateDefinition(GeneDefinitionJson gene)
        {
            if(gene.id!=GeneId)return;
            var config=Config;
            if(gene.states?.Count!=2||
                !gene.states.Exists(state=>state?.stateId==config.fatherState)||
                !gene.states.Exists(state=>state?.stateId==config.motherState))
                throw new InvalidDataException("两性基因须包含注册的父系和母系决定状态");
        }

        public static void Initialize(Genome genome)
        {
            if(genome==null||genome.Sex!=ReproductiveSex.Unspecified||Carrier(genome)==null)return;
            genome.Sex=UnityEngine.Random.value<.5f?ReproductiveSex.Male:ReproductiveSex.Female;
        }

        // ★ 新增：多线程确定性性别初始化重载，不访问 UnityEngine.Random。
        public static void Initialize(Genome genome, ref DeterministicRng rng)
        {
            if(genome==null||genome.Sex!=ReproductiveSex.Unspecified||Carrier(genome)==null)return;
            genome.Sex=rng.NextFloat01()<.5f?ReproductiveSex.Male:ReproductiveSex.Female;
        }

        public static void AssignOffspring(Genome child,bool hasFather)
        {
            var carrier=Carrier(child);
            if(carrier==null){child.Sex=ReproductiveSex.Unspecified;return;}
            bool maternalVariant=UnityEngine.Random.value<.5f;
            if(!hasFather)
            {
                child.Sex=maternalVariant?ReproductiveSex.Female:ReproductiveSex.Male;
                return;
            }
            string state=GeneDatabase.Get(GeneId)?.ResolveState(carrier)?.StateId;
            child.Sex=FromGametes(state,UnityEngine.Random.value<.5f,maternalVariant);
        }

        public static void AssignOffspring(Genome child,bool hasFather,ref DeterministicRng rng)
        {
            var carrier=Carrier(child);
            if(carrier==null){child.Sex=ReproductiveSex.Unspecified;return;}
            bool maternalVariant=rng.NextFloat01()<.5f;
            if(!hasFather)
            {
                child.Sex=maternalVariant?ReproductiveSex.Female:ReproductiveSex.Male;
                return;
            }
            string state=GeneDatabase.Get(GeneId)?.ResolveState(carrier)?.StateId;
            child.Sex=FromGametes(state,rng.NextFloat01()<.5f,maternalVariant);
        }

        public static ReproductiveSex FromGametes(string state,bool paternalY,bool maternalW)
        {
            var config=Config;
            if(!string.IsNullOrEmpty(state)&&state!=config.fatherState&&state!=config.motherState)
                throw new InvalidDataException("性别决定方式未配置："+state);
            bool male=state==config.motherState?!maternalW:paternalY;
            return male?ReproductiveSex.Male:ReproductiveSex.Female;
        }

        internal static void Apply(Genome genome,GenomeEvaluation evaluation)
        {
            if(genome==null||genome.Sex==ReproductiveSex.Unspecified||Carrier(genome)==null)return;
            evaluation.Sex=genome.Sex;
            if(genome.Sex!=ReproductiveSex.Male)return;
            foreach(var gene in evaluation.Genes)
            {
                if(!gene.IsActive||gene.Definition.Id!=GeneId)continue;
                foreach(var bonus in Config.maleBonuses)
                {
                    if(!evaluation.Attributes.TryGetValue(bonus.attribute,out float current)&&bonus.requireExisting)continue;
                    evaluation.Attributes[bonus.attribute]=current+bonus.amount;
                    gene.AttributeContributions.TryGetValue(bonus.attribute,out float contribution);
                    gene.AttributeContributions[bonus.attribute]=contribution+bonus.amount;
                }
                break;
            }
        }

        public static bool CanGestate(Genome genome,GenomeEvaluation evaluation)=>
            evaluation.Sex==ReproductiveSex.Unspecified||
            evaluation.Sex==ReproductiveSex.Female&&MorphologyRegistry.HasCapability(genome,evaluation,Config.gestationCapability);

        public static bool AcceptsMate(GenomeEvaluation mother,GenomeEvaluation mate)=>
            mother.Sex==ReproductiveSex.Female?mate.Sex==ReproductiveSex.Male:mate.Sex!=ReproductiveSex.Female;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()=>_settings=null;
    }
}
