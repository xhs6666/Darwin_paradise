using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace DarwinPark.Genetics
{
    /// <summary>★ 新增：微生物寻找宿主、繁育节律与传播范围基础配置。</summary>
    [Serializable]
    public sealed class MicroorganismParasiteSettings
    {
        public float searchRadius = 28f;
        public float attachReach = 2.2f;
        public float scanInterval = 0.4f;
        public float microbeGestationMultiplier = 0.45f;
        public float microbeCooldownMultiplier = 0.35f;
        public float offspringSpreadRadius = 2.5f;
    }

    /// <summary>★ 新增：单种寄生状态对应的疾病表现、实体状态绑定与宿主影响规则。</summary>
    [Serializable]
    public sealed class DiseaseEntityStateEntry
    {
        public string diseaseId;
        public string displayName;
        public string parasiteStateId;
        public string entityStateId;
        public float moveSpeedMultiplier = 1f;
        public float attackMultiplier = 1f;
        public bool blocksReproduction;
        public bool replacesPopulationState;
        public string populationStatusLabel = "";
        public string drainAttribute = "";
        public bool drainFromStoredToo;
        public float hostProtectedNutrient = 0.5f;
        public float hostProtectedStoredNutrient;
        public float healthMaxDrainPerSecond;
        public float minimumHostMaxHealth;
        public float healthDrainGainRatio;
        public float gestationTimeMultiplier = 1f;
        public float cooldownTimeMultiplier = 1f;
        public int extraEmbryos;
        public float spreadRadius;
    }

    /// <summary>★ 新增：疾病与寄生绑定实体状态注册表文档。</summary>
    [Serializable]
    public sealed class DiseaseEntityStateDocument
    {
        public int version = 1;
        public string parasiteGeneId = "gene_host_parasitism";
        public string microorganismGeneId = "gene_microorganism";
        public string multipleBirthGeneId = "gene_multiple_birth";
        public string asexualGeneId = "gene_asexual";
        public MicroorganismParasiteSettings microorganismSettings = new();
        public List<DiseaseEntityStateEntry> diseases = new();
        [NonSerialized] internal Dictionary<string, DiseaseEntityStateEntry> ByParasiteState;
        [NonSerialized] internal Dictionary<string, DiseaseEntityStateEntry> ByDiseaseId;

        public DiseaseEntityStateEntry ForParasiteState(string parasiteStateId)
        {
            if (string.IsNullOrEmpty(parasiteStateId) || ByParasiteState == null) return null;
            return ByParasiteState.TryGetValue(parasiteStateId, out var entry) ? entry : null;
        }

        public DiseaseEntityStateEntry GetDisease(string diseaseId)
        {
            if (string.IsNullOrEmpty(diseaseId) || ByDiseaseId == null) return null;
            return ByDiseaseId.TryGetValue(diseaseId, out var entry) ? entry : null;
        }
    }

    /// <summary>★ 新增：管理疾病实体状态注册表，将寄生基因状态映射到宿主的实体状态与病理效果。</summary>
    public static class DiseaseEntityStateRegistry
    {
        private static string _snapshot, _json;
        private static DiseaseEntityStateDocument _current;

        public static string ConfiguredPath => Path.Combine(GeneTreeStorage.Folder, "disease_entity_states.json");

        public static DiseaseEntityStateDocument Current
        {
            get
            {
                if (_current == null)
                {
                    _json = _snapshot ?? ReadConfiguredJson();
                    _current = Parse(_json, EntityStateRegistry.Current);
                }
                return _current;
            }
        }

        public static string CurrentJson
        {
            get { _ = Current; return _json; }
        }

        public static string ReadConfiguredJson()
        {
            if (File.Exists(ConfiguredPath)) return File.ReadAllText(ConfiguredPath);
            var asset = Resources.Load<TextAsset>("Genetics/disease_entity_states");
            if (asset == null) throw new InvalidDataException("缺少疾病实体状态注册表 Genetics/disease_entity_states");
            return asset.text;
        }

        public static void UseSnapshot(string json)
        {
            _snapshot = string.IsNullOrWhiteSpace(json) ? null : json;
            _current = null;
            _json = null;
        }

        public static void ReloadConfigured()
        {
            if (_snapshot == null)
            {
                _current = null;
                _json = null;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        public static void Clear() => UseSnapshot(null);

        public static DiseaseEntityStateDocument Parse(string json, EntityStateDocument entityStates = null)
        {
            var doc = JsonUtility.FromJson<DiseaseEntityStateDocument>(json);
            if (doc == null || doc.version != 1 || doc.diseases == null || doc.diseases.Count == 0)
                throw new InvalidDataException("疾病实体状态注册表版本或内容无效");
            if (string.IsNullOrWhiteSpace(doc.parasiteGeneId) || string.IsNullOrWhiteSpace(doc.microorganismGeneId))
                throw new InvalidDataException("疾病实体状态注册表缺少核心基因引用");

            doc.microorganismSettings ??= new MicroorganismParasiteSettings();
            var stateDoc = entityStates ?? EntityStateRegistry.Current;
            var byState = new Dictionary<string, DiseaseEntityStateEntry>(StringComparer.Ordinal);
            var byDisease = new Dictionary<string, DiseaseEntityStateEntry>(StringComparer.Ordinal);

            foreach (var entry in doc.diseases)
            {
                if (entry == null || string.IsNullOrWhiteSpace(entry.diseaseId) || string.IsNullOrWhiteSpace(entry.parasiteStateId) || string.IsNullOrWhiteSpace(entry.entityStateId))
                    throw new InvalidDataException("疾病实体状态条目缺少必要标识");
                if (stateDoc.Get(entry.entityStateId) == null)
                    throw new InvalidDataException("疾病绑定的实体状态未在实体状态注册表中注册：" + entry.entityStateId);
                if (!byState.TryAdd(entry.parasiteStateId, entry))
                    throw new InvalidDataException("寄生状态重复绑定疾病：" + entry.parasiteStateId);
                if (!byDisease.TryAdd(entry.diseaseId, entry))
                    throw new InvalidDataException("疾病 ID 重复：" + entry.diseaseId);
                if (entry.gestationTimeMultiplier <= 0f) entry.gestationTimeMultiplier = 1f;
                if (entry.cooldownTimeMultiplier <= 0f) entry.cooldownTimeMultiplier = 1f;
            }

            doc.ByParasiteState = byState;
            doc.ByDiseaseId = byDisease;
            return doc;
        }
    }
}
