using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace DarwinPark.Genetics
{
    public enum SpawnHabitat { Land = 0, Water = 1, Amphibious = 2 }

    /// <summary>★ 新增：数据驱动生成区域规则，按基因 ID 与可选状态 ID 覆盖默认陆地生成区域。</summary>
    [Serializable]
    public sealed class SpawnHabitatRule
    {
        public string geneId;
        public string stateId = "";
        public string habitat = "Land";
        public int priority;
        [NonSerialized] internal SpawnHabitat ParsedHabitat;
    }

    [Serializable]
    public sealed class SpawnHabitatDocument
    {
        public int version = 1;
        public string defaultHabitat = "Land";
        public List<SpawnHabitatRule> rules = new();
        [NonSerialized] internal SpawnHabitat ParsedDefault = SpawnHabitat.Land;
    }

    /// <summary>
    /// ★ 新增：生成区域数据驱动注册表。
    /// 默认陆地生成，通过 Genetics/spawn_habitats.json 检测特定基因或基因状态切换为水生/两栖生成区域。
    /// </summary>
    public static class SpawnHabitatRegistry
    {
        private static string _snapshot, _json;
        private static SpawnHabitatDocument _current;

        public static string ConfiguredPath => Path.Combine(GeneTreeStorage.Folder, "spawn_habitats.json");

        public static SpawnHabitatDocument Current
        {
            get
            {
                if (_current == null)
                {
                    _json = _snapshot ?? ReadConfiguredJson();
                    _current = Parse(_json);
                }
                return _current;
            }
        }

        public static string ReadConfiguredJson()
        {
            if (File.Exists(ConfiguredPath)) return File.ReadAllText(ConfiguredPath);
            var asset = Resources.Load<TextAsset>("Genetics/spawn_habitats");
            if (asset == null) throw new InvalidDataException("缺少生成区域配置 Genetics/spawn_habitats");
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

        public static SpawnHabitatDocument Parse(string json)
        {
            var doc = JsonUtility.FromJson<SpawnHabitatDocument>(json);
            if (doc == null || doc.version != 1 || doc.rules == null)
                throw new InvalidDataException("生成区域配置版本或规则无效");
            if (!Enum.TryParse(doc.defaultHabitat, true, out doc.ParsedDefault))
                throw new InvalidDataException("生成区域默认栖息地无效：" + doc.defaultHabitat);
            foreach (var rule in doc.rules)
            {
                if (rule == null || string.IsNullOrWhiteSpace(rule.geneId) || !Enum.TryParse(rule.habitat, true, out rule.ParsedHabitat))
                    throw new InvalidDataException("生成区域规则缺少基因或栖息地无效：" + rule?.geneId);
            }
            return doc;
        }

        public static SpawnHabitat Resolve(Genome genome)
        {
            if (genome == null) return Current.ParsedDefault;
            return Resolve(GeneValueResolver.Resolve(genome));
        }

        public static SpawnHabitat Resolve(GenomeEvaluation evaluation, SpawnHabitatDocument doc = null)
        {
            doc ??= Current;
            var result = doc.ParsedDefault;
            if (evaluation?.Genes == null) return result;

            int bestPriority = int.MinValue;
            var genes = evaluation.Genes;
            var rules = doc.rules;
            for (int r = 0; r < rules.Count; r++)
            {
                var rule = rules[r];
                if (rule.priority < bestPriority) continue;
                for (int i = 0; i < genes.Count; i++)
                {
                    var eval = genes[i];
                    if (!eval.IsActive || eval.Definition == null) continue;
                    if (!string.Equals(eval.Definition.Id, rule.geneId, StringComparison.Ordinal)) continue;
                    if (!string.IsNullOrEmpty(rule.stateId) && !string.Equals(eval.State?.StateId, rule.stateId, StringComparison.Ordinal)) continue;
                    bestPriority = rule.priority;
                    result = rule.ParsedHabitat;
                    break;
                }
            }
            return result;
        }

        public static bool Allows(SpawnHabitat habitat, bool submerged) => habitat switch
        {
            SpawnHabitat.Water => submerged,
            SpawnHabitat.Amphibious => true,
            _ => !submerged
        };
    }
}
