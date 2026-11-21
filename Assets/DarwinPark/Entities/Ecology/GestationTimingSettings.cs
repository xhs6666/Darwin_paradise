using System;
using System.Collections.Generic;
using System.IO;
using DarwinPark.Core;
using DarwinPark.Genetics;
using UnityEngine;

namespace DarwinPark.Entities.Ecology
{
    [Serializable]
    public sealed class GestationGeneGroup
    {
        public string id;
        public string[] genes;
        public GestationGeneState[] stateMatches;
        public float daysAtLowStrength,daysAtHighStrength;
    }

    [Serializable]
    public sealed class GestationGeneState
    {
        public string gene;
        public string[] states;
    }

    // ★ 新增：配表定义基准孕育时间和基因影响。同一组取最强有效表达，避免复制及进化分支重复延时。
    [Serializable]
    public sealed class GestationTimingSettings
    {
        public int version;
        public float baseDays,minimumDays,maximumDays;
        public float lowStrength,highStrength;
        public float minimumSizeMultiplier,maximumSizeMultiplier;
        public float minimumSpeedMultiplier,maximumSpeedMultiplier;
        public float minimumEfficiencyMultiplier,maximumEfficiencyMultiplier;
        public float maximumFoodPressureMultiplier;
        public GestationGeneGroup[] groups;
        private static GestationTimingSettings _current;

        public static string FilePath=>Path.Combine(GamePaths.Root,"config","gestation_timing.json");
        public static GestationTimingSettings Current=>_current??=Load();

        private static GestationTimingSettings Load()
        {
            if(File.Exists(FilePath))
            {
                try{return Parse(File.ReadAllText(FilePath));}
                catch(Exception error) when(error is IOException or InvalidDataException or ArgumentException or UnauthorizedAccessException)
                {Debug.LogWarning("[孕育时长] 外部配置无效，使用内置配置："+error.Message);}
            }
            var asset=Resources.Load<TextAsset>("Entities/gestation_timing");
            if(asset==null)throw new InvalidDataException("缺少 Entities/gestation_timing");
            return Parse(asset.text);
        }

        public static GestationTimingSettings Parse(string json)
        {
            var value=JsonUtility.FromJson<GestationTimingSettings>(CommentedJson.Strip(json));
            if(value==null||value.version!=1||!Range(value.minimumDays,value.maximumDays)||
                !float.IsFinite(value.baseDays)||value.baseDays<value.minimumDays||value.baseDays>value.maximumDays||
                !float.IsFinite(value.lowStrength)||!float.IsFinite(value.highStrength)||
                value.lowStrength<0||value.highStrength<=value.lowStrength||
                !Range(value.minimumSizeMultiplier,value.maximumSizeMultiplier)||
                !Range(value.minimumSpeedMultiplier,value.maximumSpeedMultiplier)||
                !Range(value.minimumEfficiencyMultiplier,value.maximumEfficiencyMultiplier)||
                !float.IsFinite(value.maximumFoodPressureMultiplier)||value.maximumFoodPressureMultiplier<1||value.groups==null)
                throw new InvalidDataException("孕育时长基准、范围或表达区间无效");

            var ids=new HashSet<string>(StringComparer.Ordinal);
            var genes=new HashSet<string>(StringComparer.Ordinal);
            var states=new HashSet<(string gene,string state)>();
            foreach(var group in value.groups)
            {
                if(group==null||string.IsNullOrWhiteSpace(group.id)||!ids.Add(group.id)||group.genes==null||group.genes.Length==0||
                    !float.IsFinite(group.daysAtLowStrength)||!float.IsFinite(group.daysAtHighStrength))
                    throw new InvalidDataException("孕育基因组规则缺失、重复或数值无效");
                foreach(string gene in group.genes)
                    if(string.IsNullOrWhiteSpace(gene)||!genes.Add(gene))
                        throw new InvalidDataException("孕育基因规则有空 ID 或基因重复归组："+gene);
                if(group.stateMatches==null)continue;
                foreach(var match in group.stateMatches)
                {
                    if(match==null||string.IsNullOrWhiteSpace(match.gene)||match.states==null||match.states.Length==0)
                        throw new InvalidDataException("孕育基因状态规则无效");
                    foreach(var state in match.states)
                        if(string.IsNullOrWhiteSpace(state)||!states.Add((match.gene,state)))
                            throw new InvalidDataException("孕育基因状态为空或重复归组："+match.gene+"/"+state);
                }
            }
            return value;
        }

        private static bool Range(float minimum,float maximum)=>
            float.IsFinite(minimum)&&float.IsFinite(maximum)&&minimum>0&&maximum>=minimum;

        public float DaysFor(GenomeEvaluation evaluation)
        {
            float days=baseDays;
            foreach(var group in groups)
            {
                float strongest=0;bool matched=false;
                if(evaluation!=null)
                    foreach(var gene in evaluation.Genes)
                    {
                        if(!gene.IsActive||gene.Definition==null||!Matches(group,gene))continue;
                        strongest=Mathf.Max(strongest,gene.EffectiveStrength);matched=true;
                    }
                if(matched)days+=Mathf.Lerp(group.daysAtLowStrength,group.daysAtHighStrength,
                    Mathf.InverseLerp(lowStrength,highStrength,strongest));
            }
            return Mathf.Max(minimumDays,days);
        }

        // ★ 新增：基础基因与有效状态可分别贡献时长，同组的状态和专门化分支只取一次。
        private static bool Matches(GestationGeneGroup group,GeneEvaluation gene)
        {
            string id=gene.Definition.Id;
            if(Array.IndexOf(group.genes,id)>=0)return true;
            if(group.stateMatches!=null&&gene.State!=null)
                foreach(var match in group.stateMatches)
                    if(match.gene==id&&Array.IndexOf(match.states,gene.State.StateId)>=0)return true;
            return false;
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()=>_current=null;
    }
}
