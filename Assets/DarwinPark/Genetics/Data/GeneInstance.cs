using System;
using System.Collections.Generic;
using UnityEngine;

namespace DarwinPark.Genetics
{
    /// <summary>
    /// ★ 新增：单个部件对应的 RGB 三个基因值（范围 0~100，分别映射 R/G/B 通道 0~1）。
    /// </summary>
    [Serializable]
    public struct PartColorChannelValues
    {
        public string slotId;
        public float r;
        public float g;
        public float b;
    }

    [Serializable]
    public class GeneInstance
    {
        public string InstanceId;
        public string DefinitionId;
        // ★ 适配：保留旧存档字段用于往返，表达状态由基因值重新推导。
        public string StateId;
        public float Value = 50f;
        public int Tier;
        public bool Enabled = true;
        public List<string> MissingStateIds = new();
        public string OriginInstanceId;
        // ★ 新增：隐藏基因来源 ID（格式：8位随机实体16进制ID_基因注册表ID），仅记录最早变异出处，不在 UI 显示。
        public string OriginGeneId;
        public float CopyStrength = 1f;
        public Vector3 InteractionPosition;
        // ★ 新增：多值基因（如肤色基因）按部件槽位存储的 RGB 基因值列表，每部件 3 个值。
        public List<PartColorChannelValues> PartColorValues = new();

        public static string FormatOriginGeneId(string entityHexId, string definitionId)
            => string.IsNullOrEmpty(entityHexId) || string.IsNullOrEmpty(definitionId) ? "" : entityHexId + "_" + definitionId;

        internal GeneInstance Snapshot()
        {
            var copy=(GeneInstance)MemberwiseClone();
            copy.MissingStateIds=MissingStateIds==null?null:new List<string>(MissingStateIds);
            copy.PartColorValues=PartColorValues==null?new List<PartColorChannelValues>():new List<PartColorChannelValues>(PartColorValues);
            return copy;
        }

        public static GeneInstance Create(string defId, float value, int tier)
        {
            return new GeneInstance
            {
                InstanceId = Guid.NewGuid().ToString("N"),
                DefinitionId = defId,
                Value = Mathf.Clamp(value, 0f, 100f),
                Tier = tier,
                InteractionPosition = UnityEngine.Random.insideUnitSphere * 50f // 简化版位置采样
            };
        }

        // ★ 新增：多线程确定性创建重载，使用 SplitMix64 在单位球内均匀采样，避免子线程访问 UnityEngine.Random。
        public static GeneInstance Create(string defId, float value, int tier, ref DeterministicRng rng)
        {
            float z = rng.Range(-1f, 1f);
            float angle = rng.Range(0f, Mathf.PI * 2f);
            float radius = Mathf.Pow(rng.NextFloat01(), 1f / 3f);
            float xy = Mathf.Sqrt(Mathf.Max(0f, 1f - z * z)) * radius;
            return new GeneInstance
            {
                InstanceId = Guid.NewGuid().ToString("N"),
                DefinitionId = defId,
                Value = Mathf.Clamp(value, 0f, 100f),
                Tier = tier,
                InteractionPosition = new Vector3(xy * Mathf.Cos(angle), xy * Mathf.Sin(angle), z * radius) * 50f
            };
        }
    }
}
