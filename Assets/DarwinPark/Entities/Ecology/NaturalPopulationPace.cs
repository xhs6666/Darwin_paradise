using System;
using System.IO;
using DarwinPark.Core;
using DarwinPark.Entities.Simulation;
using UnityEngine;
namespace DarwinPark.Entities.Ecology
{
    // ★ 新增：少量实体的自然代际节奏；没有人口强制增长/补员，年限仅用于参考基因的标定。
    [Serializable]public sealed class NaturalPopulationSettings
    {
        public int version=1,initialPopulation=10;public bool enabled=true;
        public float maturityYears=0.3f,elderYears=2.5f,lifespanYears=3.5f,referenceGrowthSpeed=1.8f,referenceAgingSpeed=1.8f;
        public float minimumGestationDays=6,maximumGestationDays=90,producerGestationDays=15,consumerGestationDays=14,queenGestationDays=15;
        public float postpartumYears=0.12f,producerPostpartumDays=15,consumerPostpartumDays=16,queenCooldownDays=30,workerMaturityDays=12,consumerMaturityDays=45;
        public float chronicStressReferenceSecondsPerDay=1;
        // ★ 修复（防Bug回归）：默认移动种源改用异养移动模板，避免会行动类实体自带自养基因。
        public string producerTemplate="producer",mobileTemplate="mobile";
        // ★ 新增：初始植物分布模式选项——true 为全球多点集群（每个宜居斑块成簇生成，避免孤株被啃灭），false 为全局均匀单株铺开。
        public bool clusteredInitialPlants=true;
    }
    public static class NaturalPopulationPace
    {
        private static NaturalPopulationSettings _current;private static long _stamp;private static float _nextPoll;
        public static NaturalPopulationSettings Current{get{if(_current==null)Reload();return _current;}}
        public static string FilePath=>Path.Combine(GamePaths.Root,"config","natural_population.json");
        public static void Reload()
        {
            var previous=_current;
            try{Load();}
            catch(Exception ex){if(previous==null){var fallback=Resources.Load<TextAsset>("Entities/natural_population");if(fallback==null)throw;_current=Parse(fallback.text);}Debug.LogWarning("[自然种群] 配置无效，保留有效值："+ex.Message);}
        }
        public static void Poll()
        {if(Time.unscaledTime<_nextPoll)return;_nextPoll=Time.unscaledTime+2;try{long stamp=File.GetLastWriteTimeUtc(FilePath).Ticks;if(_current==null||stamp!=_stamp){Reload();_stamp=File.GetLastWriteTimeUtc(FilePath).Ticks;}}catch(Exception ex){Debug.LogWarning("[自然种群] 无法重新载入："+ex.Message);}}
        private static void Load()
        {
            var asset=Resources.Load<TextAsset>("Entities/natural_population");if(asset==null)throw new InvalidDataException("缺少natural_population");string raw=File.Exists(FilePath)?File.ReadAllText(FilePath):asset.text;var value=Parse(raw);
            _current=value;if(!File.Exists(FilePath)){Directory.CreateDirectory(Path.GetDirectoryName(FilePath));File.WriteAllText(FilePath,asset.text,new System.Text.UTF8Encoding(false));}
            _stamp=File.GetLastWriteTimeUtc(FilePath).Ticks;
        }
        public static NaturalPopulationSettings Parse(string raw)
        {
            // ★ 适配：已有自然年限配置缺少慢性压力参考日长时使用新默认，显式的零值仍参与原校验。
            var value=new NaturalPopulationSettings{version=0};
            JsonUtility.FromJsonOverwrite(CommentedJson.Strip(raw),value);
            if(value==null||value.version!=1||value.initialPopulation<2||value.initialPopulation>1000||value.maturityYears<=0||value.elderYears<=value.maturityYears||value.lifespanYears<=value.elderYears||value.minimumGestationDays<=0||value.maximumGestationDays<value.minimumGestationDays)throw new InvalidDataException("自然种群年限或初始数量无效");
            foreach(var field in typeof(NaturalPopulationSettings).GetFields())if(field.FieldType==typeof(float)){float n=(float)field.GetValue(value);if(!float.IsFinite(n)||n<=0)throw new InvalidDataException("自然种群参数须为正有限数："+field.Name);}
            if(string.IsNullOrWhiteSpace(value.producerTemplate)||string.IsNullOrWhiteSpace(value.mobileTemplate))throw new InvalidDataException("初始种源模板不能为空");
            return value;
        }
        public static float LifeSpeed(EntityGeneController genes)
        {
            var life=LifeCycleSettings.Load();var cfg=Current;float year=life.secondsPerDay*365;
            if(!cfg.enabled)return genes.CurrentAge==DarwinPark.Entities.AgeState.Elder?Mathf.Max(life.minimumAgingSpeed,genes.GetAttribute("agingSpeed"))*life.agingProgressScale:Mathf.Max(0,genes.GetAttribute("growthSpeed"))*life.growthProgressScale;
            // ★ 适配：只读当前阶段需要的速度；老年寿命不依赖工蚁成熟时间。
            var age=genes.CurrentAge;
            if(age!=AgeState.Infant&&age!=AgeState.Adult)
            {
                float aging=Mathf.Max(life.minimumAgingSpeed,genes.GetAttribute("agingSpeed"))/cfg.referenceAgingSpeed;
                return (life.deathProgress-life.elderProgress)/((cfg.lifespanYears-cfg.elderYears)*year)*aging;
            }
            var member=ActiveSimulationBatch.Read<AntColonyMember>(genes);
            bool isMobileConsumer=!EcologyEnergyBudget.IsProducer(genes)&&genes.Capabilities.BaseMoveSpeed>0f;
            float mature=member!=null&&member.Active&&member.Role==AntRole.Worker
                ? cfg.workerMaturityDays/365f
                : (isMobileConsumer?cfg.consumerMaturityDays/365f:cfg.maturityYears);
            if(age==AgeState.Infant)
            {
                float growth=Mathf.Max(0,genes.GetAttribute("growthSpeed"))/cfg.referenceGrowthSpeed;
                return life.adultProgress/(mature*year)*growth;
            }
            float adultAging=Mathf.Max(life.minimumAgingSpeed,genes.GetAttribute("agingSpeed"))/cfg.referenceAgingSpeed;
            return (life.elderProgress-life.adultProgress)/((cfg.elderYears-mature)*year)*adultAging;
        }
        // ★ 修复（防Bug回归）：自然年限启用后，慢性失血与季节推进必须使用相同日长；溺水和战斗不走此换算。
        public static float ChronicStressScale
        {
            get
            {
                var settings=Current;
                return settings.enabled?Mathf.Min(1,settings.chronicStressReferenceSecondsPerDay/LifeCycleSettings.Load().secondsPerDay):1;
            }
        }
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]private static void Reset(){_current=null;_stamp=0;_nextPoll=0;}
    }
}
