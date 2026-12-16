using System;
using System.Collections.Generic;
using UnityEngine;

namespace DarwinPark.Genetics.Mutation
{
    [Serializable]
    public class GeneMutationSettings
    {
        // ★ 修复（防Bug回归）：成功触发变异后的类型权重，数值 90%、复制 5%、缺失 5%，不再随机插入。
        public float ErrorWeight = 0.90f;
        public float DuplicateWeight = 0.05f;
        public float DeletionWeight = 0.05f;
        public float InsertionWeight = 0f;
        public string[] ProtectedGeneIds=Array.Empty<string>();
        private static readonly object SettingsLock = new object();
        private static volatile HashSet<string> _protectedGenes;
        private static volatile GeneMutationSettings _defaultTemplate;
        // ★ 修复（防Bug回归）：必须保留的基础类型独立配置；树根标记也包含可演化的行动基因，不能混作保护名单。
        public static bool IsProtected(string id)
        {
            var set = _protectedGenes;
            if (set == null)
            {
                lock (SettingsLock)
                {
                    if (_protectedGenes == null)
                    {
                        var configured = CreateDefault().ProtectedGeneIds;
                        if (configured == null || configured.Length == 0 || Array.Exists(configured, string.IsNullOrWhiteSpace)) throw new InvalidOperationException("mutation_settings 缺少有效的 ProtectedGeneIds");
                        _protectedGenes = new HashSet<string>(configured, StringComparer.Ordinal);
                    }
                    set = _protectedGenes;
                }
            }
            return set.Contains(id);
        }

        // ★ 新增：在主线程预热保护基因集合与默认突变配置模板，供工作线程无 Resources.Load 安全复用。
        public static void Warmup()
        {
            _ = CreateDefault();
            _ = IsProtected(string.Empty);
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Reset()
        {
            _protectedGenes = null;
            _defaultTemplate = null;
        }

        public static GeneMutationSettings CreateDefault()
        {
            var template = _defaultTemplate;
            if (template == null)
            {
                lock (SettingsLock)
                {
                    if (_defaultTemplate == null)
                    {
                        var json = Resources.Load<TextAsset>("Entities/mutation_settings");
                        if (json == null)
                        {
                            Debug.LogError("缺少 Entities/mutation_settings，使用 90/5/5 默认权重");
                            _defaultTemplate = new GeneMutationSettings();
                        }
                        else
                        {
                            _defaultTemplate = JsonUtility.FromJson<GeneMutationSettings>(json.text);
                        }
                    }
                    template = _defaultTemplate;
                }
            }
            return new GeneMutationSettings
            {
                ErrorWeight = template.ErrorWeight,
                DuplicateWeight = template.DuplicateWeight,
                DeletionWeight = template.DeletionWeight,
                InsertionWeight = template.InsertionWeight,
                ProtectedGeneIds = template.ProtectedGeneIds,
                MaxErrorDelta = template.MaxErrorDelta,
                ErrorBiasPower = template.ErrorBiasPower,
                MaxInteractionDistance = template.MaxInteractionDistance,
                DuplicateMinStrength = template.DuplicateMinStrength,
                DuplicateMaxStrength = template.DuplicateMaxStrength,
                AdaptationGeneId = template.AdaptationGeneId,
                AdaptationMutationChance = template.AdaptationMutationChance,
                AdaptationTargetValue = template.AdaptationTargetValue
            };
        }

        public float MaxErrorDelta = 15f;
        public float ErrorBiasPower = 3f;
        public float MaxInteractionDistance = 25f;
        public float DuplicateMinStrength = 0.5f;
        public float DuplicateMaxStrength = 1.5f;

        [Header("环境选择压力")]
        [Tooltip("压力下优先变异的环境适应基因 id")]
        public string AdaptationGeneId = "";
        [Tooltip("选择该基因进行变异的概率；0 表示关闭压力偏置")]
        [Range(0f, 1f)] public float AdaptationMutationChance = 0f;
        [Tooltip("该基因的目标值（耐寒/耐热状态中心）；<0 表示随机偏移")]
        public float AdaptationTargetValue = -1f;
    }
}
