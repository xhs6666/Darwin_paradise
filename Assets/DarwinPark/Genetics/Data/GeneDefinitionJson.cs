using System;
using System.Collections.Generic;

namespace DarwinPark.Genetics
{
    [Serializable]
    public class GeneDefinitionJson
    {
        public string id;
        // ★ 新增：第二内容纪元直接使用新结构，拒绝旧定义，不安装兼容适配层。
        public int schemaVersion;
        public float bodyColorWeight;
        public List<PartBinding> partBindings=new();
        public List<PartModifier> partModifiers=new();
        public List<string> requiresGenes=new();
        public string displayName;
        public string category;
        public string parentGeneId = "";
        public string baseGeneId = "";
        public bool isBaseGene;
        // ★ 适配：繁殖变体可声明仅孕育时抑制，不能在幼年永久压住生长。
        public bool suppressionOnlyWhileGestating;
        public int tier;
        // ★ 新增：基因优先级，决定多个候选变异目标冲突时的判定顺序（数值越大优先级越高）。
        public int priority;
        // ★ 新增：标记多值肤色基因（每个部位对应 3 个 RGB 基因值）。
        public bool isMultiPartColor;
        public string logicScriptId = ""; // 基因逻辑脚本
        public string aiModuleId = "";
        // ★ 适配：标签引用独立实体状态注册表；空列表可显式关闭能力，版本字段区分旧档缺字段。
        public int entityStateTagVersion;
        public List<string> entityStateTags = new List<string>();
        // ★ 适配：区分旧默认抑制矩阵与用户明确保存的生态配置，避免升级覆盖自定义调参。
        public int ecologyBalanceVersion;

        // ★ 核心修复：添加属性曲线字段
        public List<AttributeCurveJson> attributeCurves = new List<AttributeCurveJson>();
        public List<AttributeLinkage> attributeLinkages = new List<AttributeLinkage>(); // ★ 新增
        public List<GeneStateJson> states = new List<GeneStateJson>();
        public List<GeneSuppressionJson> suppressionRules = new List<GeneSuppressionJson>();
    }

    // ★ 新增：属性曲线 JSON 结构
    [Serializable]
    public class AttributeCurveJson
    {
        public string attributeId;
        public float minValue;
        public float maxValue;
    }

    [Serializable]
    public class GeneStateJson
    {
        public string stateId;
        public string displayName;
        public float center;
        public float[] color;
        public int tier;
        public string baseGeneId = "";
        public string aiModuleId = "";
        // 之前的 AttributeEffects 可以保留，也可以删掉，因为现在用曲线了，但留着不影响
        public List<AttributeEffect> attributeEffects = new List<AttributeEffect>();
        public List<string> allowedNextStates = new List<string>();
    }

    [Serializable]
    public class GeneSuppressionJson
    {
        public string targetGeneId;
        public float coefficient = 1000f;
    }



}
