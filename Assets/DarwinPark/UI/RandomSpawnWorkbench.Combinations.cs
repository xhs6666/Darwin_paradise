using System;
using System.Globalization;
using System.IO;
using System.Linq;
using DarwinPark.Core;
using DarwinPark.Entities;
using DarwinPark.Entities.Ecology;
using DarwinPark.Genetics;
using UnityEngine;
using UnityEngine.UI;

namespace DarwinPark.UI
{
    public sealed partial class RandomSpawnWorkbench
    {
        private EcologyCombination _combinationDraft,_maintenanceCardDraft;
        private bool _showLegacyRules;

        private void DrawCombinationPage()
        {
            var settings=PopulationMaintenance.Combinations();
            if(_rules)
            {
                if(_showLegacyRules)DrawEcology();
                else if(_maintenanceCardDraft!=null)
                {
                    Button(_body.transform,"BackToMaintenanceCards","返回维持卡片",0,.32f,0,32,()=>
                    {_maintenanceCardDraft=null;RebuildBody();});
                    DrawCombinationCard(_maintenanceCardDraft);
                }
                else DrawCombinationRules(settings);
                return;
            }
            Button(_body.transform,"CreateCombination","新建组合卡片",.71f,1,0,32,()=>
            {
                _combinationDraft=NewCombination(settings.cards.Count);
                RebuildBody();
            });
            var names=settings.cards.Select(card=>card.name).Prepend("选择已保存的组合").ToList();
            var selected=settings.cards.FindIndex(card=>card.id==_combinationDraft?.id);
            CombinationDropdown(_body.transform,"CombinationList",names,selected+1,0,.69f,0,index=>
            {
                _combinationDraft=index==0?null:settings.cards[index-1].Copy();RebuildBody();
            });
            if(_combinationDraft==null)
            {
                Button(_body.transform,"UseDefaultEcology","默认生态组合",.02f,.45f,48,34,()=>
                {
                    _combinationDraft=DefaultCombination();
                    RebuildBody();
                });
                return;
            }
            DrawCombinationCard(_combinationDraft);
        }

        private static EcologyCombination NewCombination(int count)=>new()
        {id=Guid.NewGuid().ToString("N"),name="生态组合 "+(count+1),ratio=PopulationMaintenance.EcologyProfile};

        private static EcologyCombination DefaultCombination()
        {
            var card=NewCombination(0);card.name="默认生态组合";
            foreach(var item in EcologyDefaults.Current.templates)
            {
                var recipe=item.Recipe();var role=EcologyRoles.Classify(GeneValueResolver.Resolve(recipe.template));
                if(role!=EcologyRole.Unclassified&&!card.sources.Any(s=>EcologyCombination.SameSource(s.Recipe,recipe)))
                    card.sources.Add(new EcologyCombinationSource{id=Guid.NewGuid().ToString("N"),role=role,Recipe=recipe});
            }
            return card;
        }

        // ★ 适配：生成与维持编辑同一张卡片，比例输入和来源增删走同一套控件。
        private void DrawCombinationCard(EcologyCombination draft)
        {
            var root=Scroll(_body.transform,"CombinationCard",0,1,40,0);
            var surface=root.gameObject.AddComponent<Image>();UIVisualTheme.Paint(surface,"field");surface.raycastTarget=false;
            var title=Field(root,"CombinationName",draft.name,"组合名称",0,.68f,0,34);
            title.characterLimit=64;title.onValueChanged.AddListener(value=>draft.name=value);
            var options=EcologyDefaults.Current.templates.Select(item=>item.Recipe())
                .Concat(EntityTemplateManager.Templates.Select(Template)).Concat(_presets.Select(p=>p.source)).ToList();
            Label(root,"SourcePercentHeading","来源比例为生态位内占比，留空自动分配剩余比例。",0,1,36,22,12);
            float y=62;
            for(int i=0;i<3;i++)
            {
                var role=(EcologyRole)i;
                Action refreshPercents=null;
                Label(root,"Role"+role,EcologyRoles.Name(role),0,.20f,y,32,16);
                var ratio=Field(root,"EcologyRatio"+role,Format(draft.ratio.Weight(role)),"比例 %",.20f,.37f,y,32);
                ratio.contentType=InputField.ContentType.DecimalNumber;
                ratio.onValueChanged.AddListener(value=>
                {
                    if(!float.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out float percent))percent=float.NaN;
                    switch(role){case EcologyRole.Producer:draft.ratio.producer=percent;break;case EcologyRole.Consumer:draft.ratio.consumer=percent;break;default:draft.ratio.decomposer=percent;break;}
                    refreshPercents?.Invoke();
                });
                CombinationDropdown(root,"AddSource"+role,options.Select(s=>(s.method==RandomSpawnMethod.Genes?"基因条件 · ":"")+s.name).Prepend("添加模板或基因条件").ToList(),0,.40f,1,y,index=>
                {
                    if(index==0)return;
                    var recipe=options[index-1];
                    if(draft.sources.Any(source=>EcologyCombination.SameSource(source.Recipe,recipe)))
                        Status("该来源已分配，请先从原生态位移除。");
                    else draft.sources.Add(new EcologyCombinationSource{id=Guid.NewGuid().ToString("N"),role=role,Recipe=Copy(recipe)});
                    RebuildBody();
                });
                y+=38;
                foreach(var source in draft.sources.Where(item=>item.role==role))
                {
                    Label(root,"Source"+source.id,source.Recipe.name,.05f,.51f,y,29,14);
                    var weight=Field(root,"SourcePercent"+source.id,source.customPercent?Format(source.percent):"","自动",.52f,.66f,y,29);
                    weight.contentType=InputField.ContentType.DecimalNumber;
                    var total=Label(root,"EffectiveSourcePercent"+source.id,"",.67f,.86f,y,29,12);
                    total.color=UIVisualTheme.Muted;
                    void RefreshPercent()
                    {
                        var within=draft.SourcePercent(source);
                        var effective=draft.TotalPercent(source);
                        if(weight.placeholder is Text hint)hint.text=float.IsFinite(within)?$"自动 {Format(within)}%":"自动";
                        total.text=float.IsFinite(effective)?$"组合 {Format(effective)}%":"组合 —";
                    }
                    refreshPercents+=RefreshPercent;
                    weight.onValueChanged.AddListener(value=>
                    {
                        source.customPercent=!string.IsNullOrWhiteSpace(value);
                        source.percent=!source.customPercent?0:float.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out float percent)?percent:float.NaN;
                        refreshPercents?.Invoke();
                    });
                    Button(root,"RemoveSource"+source.id,"移除",.87f,1,y,29,()=>{draft.sources.Remove(source);RebuildBody();});y+=32;
                }
                refreshPercents?.Invoke();
                y+=10;
            }
            Button(root,"SaveCombination","保存卡片",0,.32f,y,34,()=>SaveCombination(draft,false));
            if(!_rules)Button(root,"UseCombination","应用于随机生成",.34f,.69f,y,34,()=>SaveCombination(draft,true));
            root.sizeDelta=new Vector2(-18,y+40);
        }

        private void SaveCombination(EcologyCombination draft,bool generate)
        {
            try{draft.Validate(GeneDatabase.All.Select(g=>g.Id).ToHashSet());}
            catch(InvalidDataException error){Status(error.Message);return;}
            // ★ 适配：提交前取最新世界配置，编辑卡片不覆盖已经保存的维持勾选。
            var settings=PopulationMaintenance.Combinations();
            int index=settings.cards.FindIndex(card=>card.id==draft.id);
            if(index<0)settings.cards.Add(draft.Copy());else settings.cards[index]=draft.Copy();
            var target=settings.targets.Find(item=>item.combinationId==draft.id);
            if(target!=null&&!draft.sources.Any(s=>s.id==target.sourceId)){target.sourceId=null;target.sourcePercent=0;}
            if(!SaveCombinationSettings(settings,false))return;
            if(generate)
            {
                _draft=RandomSpawnPanel.CombinationRecipe(draft);
                ApplySelection();
            }
            else
            {
                if(_rules)
                {
                    if(_combinationDraft?.id==draft.id)_combinationDraft=draft.Copy();
                    _maintenanceCardDraft=null;
                }
                if(LanSession.Instance?.IsClient!=true)
                {
                    _owner.RefreshSavedCombination();
                    Status("卡片已保存，可用于生态生成和生态维持。");
                }
                RebuildBody();
            }
        }

        private bool SaveCombinationSettings(EcologyCombinationSettings settings,bool enable)
        {
            try
            {
                settings.Validate(GeneDatabase.All.Select(g=>g.Id).ToHashSet());
                if(!LanEditActions.Submit(new LanCommand{kind="ecologyCombinations",ecologyCombinations=settings,enabled=enable}))
                {Status("无法保存生态组合，请检查权限。");return false;}
                Persist();return true;
            }
            catch(InvalidDataException error){Status(error.Message);return false;}
        }

        private void DrawCombinationRules(EcologyCombinationSettings settings)
        {
            var body=_body.transform;
            Button(body,"CreateMaintenanceCombination","新建组合卡片",.36f,.72f,0,32,()=>
            {_maintenanceCardDraft=NewCombination(settings.cards.Count);RebuildBody();});
            Button(body,"LegacyEcology","旧存档默认比例",.74f,1,0,32,()=>{_showLegacyRules=true;RebuildBody();});
            if(settings.cards.Count==0)
            {
                Label(body,"NoCombination","还没有生态组合。保存卡片后，可在这里选择维持。",0,1,50,38);
                Button(body,"CreateMaintenanceDefault","创建默认组合卡片",0,.48f,98,34,()=>
                {_maintenanceCardDraft=DefaultCombination();RebuildBody();});
                return;
            }

            var readTargets=new System.Collections.Generic.List<Func<EcologyMaintenanceTarget>>();
            Button(body,"SaveCombinationMaintenance","保存所有维持选择",0,.34f,0,32,()=>
            {
                try
                {
                    var next=settings.Copy();
                    next.targets=readTargets.Select(read=>read()).Where(target=>target!=null).ToList();
                    if(SaveCombinationSettings(next,true))RebuildBody();
                }
                catch(InvalidDataException error){Status(error.Message);}
            });

            // ★ 新增：每张卡独立勾选和编辑，保存时一次提交整组选择。
            var root=Scroll(body,"CombinationRules",0,1,42,0);
            float y=0;
            foreach(var card in settings.cards)
            {
                var saved=settings.targets.Find(target=>target.combinationId==card.id);
                bool enabled=saved!=null&&!saved.disabled;
                int sourceIndex=card.sources.FindIndex(source=>source.id==saved?.sourceId)+1;
                var group=UIFactory.NewRect("MaintenanceCard"+card.id,root,typeof(Image));
                RowPlace(group.GetComponent<RectTransform>(),0,1,y,132);
                var surface=group.GetComponent<Image>();UIVisualTheme.Paint(surface,"field");surface.raycastTarget=false;
                var cardRoot=group.transform;
                Label(cardRoot,"CardTitle",card.name,.02f,.58f,5,31,16);
                Button(cardRoot,"EditMaintenanceCombination"+card.id,"编辑卡片",.59f,.75f,5,30,()=>
                {_maintenanceCardDraft=card.Copy();RebuildBody();});
                Button toggle=null;
                toggle=Button(cardRoot,"EnableCombination"+card.id,enabled?"已选中":"选择",.76f,.98f,5,30,()=>
                {
                    enabled=!enabled;
                    toggle.GetComponentInChildren<Text>().text=enabled?"已选中":"选择";
                    Paint(toggle,enabled);
                },enabled);
                var percent=Field(cardRoot,"SourceTargetPercent"+card.id,Format(saved?.sourcePercent??0),"目标比例 %",.73f,.98f,42,32);
                percent.contentType=InputField.ContentType.DecimalNumber;
                percent.gameObject.SetActive(sourceIndex>0);
                var summary=Label(cardRoot,"CardTargets",$"生产者 {Format(card.ratio.producer)}%   消费者 {Format(card.ratio.consumer)}%   分解者 {Format(card.ratio.decomposer)}%",.02f,.98f,76,23,13);
                CombinationDropdown(cardRoot,"MaintainedSource"+card.id,card.sources.Select(s=>EcologyRoles.Name(s.role)+" · "+s.Recipe.name).Prepend("维持整套组合").ToList(),
                    sourceIndex,.02f,.72f,42,index=>
                    {
                        sourceIndex=index;percent.gameObject.SetActive(index>0);summary.gameObject.SetActive(index==0);
                        if(index>0)percent.text=Format(card.TotalPercent(card.sources[index-1]));
                    });
                summary.gameObject.SetActive(sourceIndex==0);
                var count=Label(cardRoot,"CombinationCurrentCount","",.02f,.98f,101,25,13);
                void Refresh()
                {
                    if(saved==null||saved.disabled){count.text="启用并保存后显示活体统计";return;}
                    var stats=PopulationMaintenance.CombinationCounts(card.id);
                    count.text=string.IsNullOrEmpty(saved.sourceId)?
                        $"活体 {stats.total} · 生产者 {stats.producer} · 消费者 {stats.consumer} · 分解者 {stats.decomposer}":
                        $"已维持来源 {stats.source} / {stats.total} · 目标 {Format(saved.sourcePercent)}%";
                }
                _countRefresh.Add(Refresh);Refresh();
                readTargets.Add(()=>
                {
                    if(!enabled&&saved==null)return null;
                    var target=new EcologyMaintenanceTarget{combinationId=card.id,disabled=!enabled};
                    if(sourceIndex==0)return target;
                    if(!float.TryParse(percent.text,NumberStyles.Float,CultureInfo.InvariantCulture,out target.sourcePercent)||
                        !float.IsFinite(target.sourcePercent)||target.sourcePercent<0||target.sourcePercent>100)
                        throw new InvalidDataException(card.name+"的目标比例须在 0% 至 100% 之间。");
                    target.sourceId=card.sources[sourceIndex-1].id;
                    return target;
                });
                y+=142;
            }
            root.sizeDelta=new Vector2(-18,y);
        }

        private static string Format(float value)=>value.ToString("0.#####",CultureInfo.InvariantCulture);

        private Text _detectionCurrentText,_detectionPreviousText;
        // ★ 新增：阈值与两次检测的数据同屏显示，便于确认检测触发点及调节依据。
        private void DrawDetectionControls(Transform root)
        {
            Label(root,"DetectionLabel","世界活体数增减达到 (%)",0,.38f,29,32);
            var threshold=Field(root,"DetectionThreshold",Format(PopulationMaintenance.DetectionThreshold),"大于 0 至 100",.38f,.55f,29,32);
            threshold.contentType=InputField.ContentType.DecimalNumber;
            Button(root,"SaveDetectionThreshold","保存检测阈值",.56f,.85f,29,32,()=>
            {
                if(!float.TryParse(threshold.text,NumberStyles.Float,CultureInfo.InvariantCulture,out float value)||!PopulationDetection.ValidThreshold(value))
                {Status("检测阈值须大于 0 且不超过 100%。");return;}
                if(!LanEditActions.Submit(new LanCommand{kind="ecologyDetectionThreshold",value=value}))
                {Status("无法保存检测阈值，请检查权限。");return;}
                Persist();
                if(LanSession.Instance?.IsClient!=true){Status("检测阈值已保存。");_rulesStamp=RulesStamp();RefreshDetectionLabels();}
            });
            _detectionCurrentText=Label(root,"DetectionCurrent","",0,1,64,19,12);
            _detectionPreviousText=Label(root,"DetectionPrevious","",0,1,83,19,12);
            RefreshDetectionLabels();
        }

        private void RefreshDetectionLabels()
        {
            if(_detectionCurrentText==null||_detectionPreviousText==null)return;
            var result=PopulationMaintenance.DetectionSnapshot();
            static string Summary(PopulationDetectionSample sample)
            {
                var growth=sample.startPopulation==0?"—":$"{sample.growthPercent:+0.##;-0.##;0}%";
                return $"活体 {sample.population}   出生 {sample.births}   死亡 {sample.deaths}   增长 {growth}";
            }
            _detectionCurrentText.text=!result.hasBaseline?"等待建立检测基线":result.hasPrevious?
                "本次  "+Summary(result.current):$"检测基线  世界活体 {result.current.population}";
            _detectionPreviousText.text=result.hasPrevious?
                (result.previous.elapsed>0||result.previous.births>0||result.previous.deaths>0?
                    "上次  "+Summary(result.previous):$"上次基线  世界活体 {result.previous.population}"):
                "世界活体数越过设定阈值后更新";
        }

        internal static Dropdown CombinationDropdown(Transform parent,string name,System.Collections.Generic.List<string> options,int selected,float left,float right,float top,Action<int> change)
        {
            var go=DefaultControls.CreateDropdown(new DefaultControls.Resources());go.name=name;go.transform.SetParent(parent,false);
            RowPlace(go.GetComponent<RectTransform>(),left,right,top,32);
            UIVisualTheme.Paint(go.GetComponent<Image>(),"field");var dropdown=go.GetComponent<Dropdown>();RuntimeDropdownSkin.Apply(dropdown);
            foreach(var text in go.GetComponentsInChildren<Text>(true)){text.font=UIFactory.DefaultFont;text.color=UIVisualTheme.Text;text.fontSize=14;}
            dropdown.ClearOptions();dropdown.AddOptions(options);dropdown.SetValueWithoutNotify(selected);dropdown.RefreshShownValue();dropdown.onValueChanged.AddListener(index=>change(index));
            return dropdown;
        }
    }
}
