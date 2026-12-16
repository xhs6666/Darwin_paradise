using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;
using System.Text;
using System.Collections.Generic;
using System.Globalization;
using DarwinPark.Core;
using DarwinPark.Entities;
using DarwinPark.Entities.Stats;
using DarwinPark.Genetics;
using DarwinPark.Planet;

namespace DarwinPark.UI
{
    // ✦ 新增：基因列表控件与刷新绑定，单独维护列表表现。
    public partial class GeneInspectorUI
    {
        // ★ 新增：记录已双击展开多值（全部部件 RGB）的肤色基因实例 ID；默认仅显示头部红色基因值。
        private readonly HashSet<string> _expandedSkinColorGenes = new HashSet<string>();

        private void RefreshMutations()
        {
            if (_mutationContainer == null) return;
            foreach (Transform child in _mutationContainer.transform) Destroy(child.gameObject);

            if (_allMutations.Count == 0)
            {
                var noMut = UIFactory.NewText("NoMut", _mutationContainer.transform, "<color=#888888>暂无变异基因</color>", 14, TextAnchor.UpperLeft);
                noMut.gameObject.AddComponent<LayoutElement>().preferredHeight = 20;
                return;
            }

            // ★ 修复（防Bug回归）：一次列出所有变异基因，由现有 ScrollRect 滚轮浏览，不再按四条分页。
            foreach(var mutation in _allMutations)
                CreateGeneRow(mutation,_currentEntity.GetComponent<EntityGeneController>(),_mutationContainer.transform);
        }
        private void CreateGeneRow(GeneEvaluation eval, EntityGeneController controller, Transform parent)
        {
            if (eval == null || eval.Definition == null) return;

            // ★ 新增：行背景与图标只装饰原有基因行，不改变编辑、滚动或双击命中。
            var geneBlock = UIFactory.NewRect("Block_" + eval.Definition.Id + "_" + eval.Gene.InstanceId.Substring(0, 4), parent,typeof(Image));
            UIVisualTheme.Paint(geneBlock.GetComponent<Image>(),"button");geneBlock.GetComponent<Image>().raycastTarget=false;
            bool isMultiColor = SkinColorGene.IsMultiPartColor(eval.Definition);
            if (isMultiColor && controller != null && (eval.Gene.PartColorValues == null || eval.Gene.PartColorValues.Count == 0))
                SkinColorGene.InitializeForGenome(eval.Gene, controller.Genome, false);
            bool expanded = isMultiColor && _expandedSkinColorGenes.Contains(eval.Gene.InstanceId);
            int partColorCount = isMultiColor && eval.Gene.PartColorValues != null ? eval.Gene.PartColorValues.Count : 0;
            // ★ 适配：失效原因保留在原提示内容中，触发区域扩展为整个基因卡；肤色基因双击展开/收起全部部件 RGB 值。
            GeneHoverSurface.Bind(geneBlock,()=>ShowGeneTooltip(eval),()=>{if(_tooltipPanel!=null)_tooltipPanel.SetActive(false);},()=>
            {
                if (isMultiColor)
                {
                    if (!_expandedSkinColorGenes.Add(eval.Gene.InstanceId))
                        _expandedSkinColorGenes.Remove(eval.Gene.InstanceId);
                    RefreshDisplayedInfo();
                    return;
                }
                ShowGeneTree(eval.Definition.Id);
            });
            var blockLE = geneBlock.AddComponent<LayoutElement>();
            // ★ 适配：带标签的基因增加独立一行，基因倾向与实体能力不会互相覆盖。
            float baseHeight = eval.Definition.EntityStateTags.Count>0?94:70;
            blockLE.minHeight=blockLE.preferredHeight=expanded && partColorCount > 0 ? baseHeight + partColorCount * 24 + 6 : baseHeight;
            if(eval.Definition.EntityStateTags.Count>0)
            {
                var tag=UIFactory.NewText("EntityStateTags",geneBlock.transform,EntityStatePresentation.GeneTags(eval.Definition),12,TextAnchor.MiddleLeft);
                tag.rectTransform.anchorMin=new Vector2(0,1);tag.rectTransform.anchorMax=Vector2.one;tag.rectTransform.pivot=new Vector2(.5f,1);
                tag.rectTransform.anchoredPosition=new Vector2(0,-66);tag.rectTransform.sizeDelta=new Vector2(-16,20);
            }

            var row1 = UIFactory.NewRect("Row1", geneBlock.transform);
            var r1rt = row1.GetComponent<RectTransform>();
            r1rt.anchorMin = new Vector2(0, 1); r1rt.anchorMax = new Vector2(1, 1); r1rt.pivot = new Vector2(0, 1);
            r1rt.anchoredPosition=new Vector2(8,-6);r1rt.sizeDelta = new Vector2(-16, 28);

            var colorGO = UIFactory.NewRect("Color", row1.transform, typeof(Image));
            var crt = colorGO.GetComponent<RectTransform>();
            crt.anchorMin = new Vector2(0, 0.5f); crt.anchorMax = new Vector2(0, 0.5f); crt.pivot = new Vector2(0, 0.5f);
            crt.anchoredPosition = Vector2.zero; crt.sizeDelta = new Vector2(24, 24);
            var geneIcon=colorGO.GetComponent<Image>();geneIcon.sprite=UIIconRegistry.Get(UIVisualTheme.GeneIcon(eval.Definition.Id));
            geneIcon.color=eval.IsActive?UIVisualTheme.Accent:UIVisualTheme.Muted;geneIcon.preserveAspect=true;geneIcon.raycastTarget=false;

            string activeStr = eval.IsActive ? (controller==null?"<color=#4EE5B5>生前生效</color>":"<color=#4EE5B5>生效中</color>") : "<color=#FF6B6B>失效 · "+GeneFailureReasons.Summary(eval)+"</color>";
            var nameTxt = UIFactory.NewText("Name", row1.transform, $"<b>{eval.Definition.DisplayName}</b> {activeStr}", 14, TextAnchor.MiddleLeft);
            var ntrt = nameTxt.rectTransform;
            ntrt.anchorMin = new Vector2(0, 0); ntrt.anchorMax = new Vector2(1, 1);
            ntrt.offsetMin = new Vector2(34, 0); ntrt.offsetMax = new Vector2(0, 0);nameTxt.horizontalOverflow=HorizontalWrapMode.Overflow;

            // ★ 修复（防Bug回归）：标题双击、提示和滚轮统一交给卡片，不再每行额外挂 EventTrigger。
            var row2 = UIFactory.NewRect("Row2", geneBlock.transform);
            var r2rt = row2.GetComponent<RectTransform>();
            r2rt.anchorMin = new Vector2(0, 1); r2rt.anchorMax = new Vector2(1, 1); r2rt.pivot = new Vector2(0, 1);
            r2rt.sizeDelta = new Vector2(-16, 24); r2rt.anchoredPosition = new Vector2(8,-38);

            var valLabel = UIFactory.NewText("ValLabel", row2.transform, isMultiColor ? "头R:" : "值:", 14, TextAnchor.MiddleLeft);
            var vlrt = valLabel.rectTransform;
            vlrt.anchorMin = new Vector2(0, 0); vlrt.anchorMax = new Vector2(0, 1); vlrt.pivot = new Vector2(0, 0.5f);
            vlrt.sizeDelta = new Vector2(isMultiColor ? 32 : 25, 0); vlrt.anchoredPosition = Vector2.zero;

            var inputGO = UIFactory.NewRect("Input", row2.transform, typeof(Image), typeof(InputField));
            var inrt = inputGO.GetComponent<RectTransform>();
            inrt.anchorMin = new Vector2(0, 0.5f); inrt.anchorMax = new Vector2(0, 0.5f); inrt.pivot = new Vector2(0, 0.5f);
            inrt.sizeDelta = new Vector2(50, 20); inrt.anchoredPosition = new Vector2(isMultiColor ? 34 : 30, 0);
            UIVisualTheme.Paint(inputGO.GetComponent<Image>(),"field");

            float initialDisplayVal = isMultiColor ? SkinColorGene.GetHeadRedValue(eval.Gene) : eval.Gene.Value;
            var inputText = UIFactory.NewText("Text", inputGO.transform, initialDisplayVal.ToString("F1"), 14, TextAnchor.MiddleCenter);
            UIFactory.Stretch(inputText.rectTransform, 2, 2);
            var inputField = inputGO.GetComponent<InputField>();
            inputField.textComponent = inputText; inputField.text = initialDisplayVal.ToString("F1");
            inputField.contentType = InputField.ContentType.DecimalNumber;inputField.readOnly=controller==null||!WorldAuthority.CanSandboxEdit;
            inputField.interactable=controller!=null&&WorldAuthority.CanSandboxEdit;

            string stateName = eval.State != null ? eval.State.DisplayName : "无状态";
            string stateSuffix = isMultiColor
                ? (expanded ? $" | 共{partColorCount}部件({partColorCount * 3}值) · 双击收起" : $" | 头部红值 · 双击显示其余{Mathf.Max(0, partColorCount * 3 - 1)}值")
                : $" | 状态: {stateName}";
            var stateTxt = UIFactory.NewText("StateTxt", row2.transform, stateSuffix, 14, TextAnchor.MiddleLeft);
            var strt = stateTxt.rectTransform;
            strt.anchorMin = new Vector2(0, 0); strt.anchorMax = new Vector2(1, 1); strt.pivot = new Vector2(0, 0.5f);
            strt.offsetMin = new Vector2(isMultiColor ? 92 : 90, 0); strt.offsetMax = new Vector2(0, 0);
            // ★ 修复（防Bug回归）：提交到创建这一行的实体，直接刷新求值后的状态，保留滚动位置和其他编辑控件。
            inputField.onEndEdit.AddListener(input =>
            {
                if(controller==null||!WorldAuthority.CanSandboxEdit||inputField.wasCanceled)return;
                var current=controller.Genome.Find(eval.Gene.InstanceId);
                if(current==null)return;
                const NumberStyles style=NumberStyles.Float;
                if((float.TryParse(input,style,CultureInfo.CurrentCulture,out float value)||
                    float.TryParse(input,style,CultureInfo.InvariantCulture,out value))&&float.IsFinite(value))
                {
                    value=Mathf.Clamp(value,0f,100f);
                    if(value!=current.Value&&LanEditActions.SetGene(controller.GetComponent<DarwinEntity>(),current.InstanceId,value))
                    {
                        RefreshDisplayedInfo();
                        return;
                    }
                }
                inputField.SetTextWithoutNotify(current.Value.ToString("F1"));
            });
            // ★ 修复（防Bug回归）：就地更新显示节点，避免周期重建抢走输入焦点或重置滚动位置。
            _rowRefresh.Add(()=>{
                if(geneBlock==null || controller==null)return;
                // ★ 适配：表达索引随重算刷新，避免每个可见基因行重新扫描。
                var live=controller.GetEvaluation(eval.Gene);
                if(live==null){var gene=controller.Genome.Find(eval.Gene.InstanceId);if(gene!=null)live=GeneFailureReasons.InspectGene(gene,null);}
                if(live==null)return;
                nameTxt.text=$"<b>{live.Definition.DisplayName}</b> "+(live.IsActive?"<color=#4EE5B5>生效中</color>":"<color=#FF6B6B>失效 · "+GeneFailureReasons.Summary(live)+"</color>");
                if (isMultiColor)
                {
                    int liveCount = live.Gene.PartColorValues != null ? live.Gene.PartColorValues.Count : 0;
                    stateTxt.text = expanded
                        ? $" | 共{liveCount}部件({liveCount * 3}值) · 双击收起"
                        : $" | 头部红值 · 双击显示其余{Mathf.Max(0, liveCount * 3 - 1)}值";
                    if (!inputField.isFocused)
                        inputField.SetTextWithoutNotify(SkinColorGene.GetHeadRedValue(live.Gene).ToString("F1"));
                }
                else
                {
                    stateTxt.text=" | 状态: "+(live.State?.DisplayName??"无状态");
                    if(!inputField.isFocused)inputField.SetTextWithoutNotify(live.Gene.Value.ToString("F1"));
                }
                geneIcon.color=live.IsActive?UIVisualTheme.Accent:UIVisualTheme.Muted;
            });

            if (expanded && partColorCount > 0)
            {
                BodyDefinition bodyDef = controller != null ? MorphologyRegistry.Body(controller.Genome.BodyPlanId) : null;
                float startY = -(baseHeight - 4f);
                for (int i = 0; i < partColorCount; i++)
                {
                    var cv = eval.Gene.PartColorValues[i];
                    string slotId = cv.slotId;
                    var slotInfo = bodyDef?.slots?.Find(s => s.id == slotId);
                    string slotLabel = slotInfo != null && !string.IsNullOrEmpty(slotInfo.displayName)
                        ? slotInfo.displayName
                        : slotId;
                    var partRow = UIFactory.NewRect("PartColorRow_" + slotId, geneBlock.transform);
                    var prt = partRow.GetComponent<RectTransform>();
                    prt.anchorMin = new Vector2(0, 1); prt.anchorMax = new Vector2(1, 1); prt.pivot = new Vector2(0, 1);
                    prt.anchoredPosition = new Vector2(8, startY - i * 24f);
                    prt.sizeDelta = new Vector2(-16, 22);

                    var partLbl = UIFactory.NewText("PartName", partRow.transform, slotLabel, 12, TextAnchor.MiddleLeft);
                    var plrt = partLbl.rectTransform;
                    plrt.anchorMin = new Vector2(0, 0); plrt.anchorMax = new Vector2(0, 1); plrt.pivot = new Vector2(0, 0.5f);
                    plrt.anchoredPosition = Vector2.zero; plrt.sizeDelta = new Vector2(68, 0);

                    string[] chLabels = { "R", "G", "B" };
                    float[] chVals = { cv.r, cv.g, cv.b };
                    for (int ch = 0; ch < 3; ch++)
                    {
                        int channelIndex = ch;
                        float xOffset = 70f + ch * 64f;
                        var chLbl = UIFactory.NewText("Lbl_" + chLabels[ch], partRow.transform, chLabels[ch], 12, TextAnchor.MiddleLeft);
                        var clrt = chLbl.rectTransform;
                        clrt.anchorMin = new Vector2(0, 0); clrt.anchorMax = new Vector2(0, 1); clrt.pivot = new Vector2(0, 0.5f);
                        clrt.anchoredPosition = new Vector2(xOffset, 0); clrt.sizeDelta = new Vector2(14, 0);

                        var chInputGO = UIFactory.NewRect("In_" + chLabels[ch], partRow.transform, typeof(Image), typeof(InputField));
                        var cirt = chInputGO.GetComponent<RectTransform>();
                        cirt.anchorMin = new Vector2(0, 0.5f); cirt.anchorMax = new Vector2(0, 0.5f); cirt.pivot = new Vector2(0, 0.5f);
                        cirt.anchoredPosition = new Vector2(xOffset + 15f, 0); cirt.sizeDelta = new Vector2(44, 18);
                        UIVisualTheme.Paint(chInputGO.GetComponent<Image>(), "field");

                        var chText = UIFactory.NewText("Text", chInputGO.transform, chVals[ch].ToString("F0"), 12, TextAnchor.MiddleCenter);
                        UIFactory.Stretch(chText.rectTransform, 1, 1);
                        var chField = chInputGO.GetComponent<InputField>();
                        chField.textComponent = chText;
                        chField.text = chVals[ch].ToString("F0");
                        chField.contentType = InputField.ContentType.DecimalNumber;
                        chField.readOnly = controller == null || !WorldAuthority.CanSandboxEdit;
                        chField.interactable = controller != null && WorldAuthority.CanSandboxEdit;
                        chField.onEndEdit.AddListener(input =>
                        {
                            if (controller == null || !WorldAuthority.CanSandboxEdit || chField.wasCanceled) return;
                            var current = controller.Genome.Find(eval.Gene.InstanceId);
                            if (current == null) return;
                            const NumberStyles style = NumberStyles.Float;
                            if ((float.TryParse(input, style, CultureInfo.CurrentCulture, out float val) ||
                                 float.TryParse(input, style, CultureInfo.InvariantCulture, out val)) && float.IsFinite(val))
                            {
                                val = Mathf.Clamp(val, 0f, 100f);
                                if (LanEditActions.SetGeneChannel(controller.GetComponent<DarwinEntity>(), current.InstanceId, slotId, channelIndex, val))
                                {
                                    RefreshDisplayedInfo();
                                    return;
                                }
                            }
                            if (SkinColorGene.TryGetPartColor(current, slotId, out _))
                            {
                                var found = current.PartColorValues.Find(p => p.slotId == slotId);
                                float fallback = channelIndex == 0 ? found.r : channelIndex == 1 ? found.g : found.b;
                                chField.SetTextWithoutNotify(fallback.ToString("F0"));
                            }
                        });
                    }
                }
            }
        }
    }
}
