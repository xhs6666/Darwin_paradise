using System;
using System.Collections;
using System.Collections.Generic;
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
    // ★ 修复（防Bug回归）：原IMGUI文本/默认勾选框与游戏Canvas混用导致焦点和输入不可靠；窗口统一用原生主题控件。
    public sealed partial class RandomSpawnWorkbench:MonoBehaviour
    {
        public static RandomSpawnWorkbench Instance {get;private set;}public bool Visible {get;private set;}
        public Vector2 windowSize=new(920,680);
        private RandomSpawnPanel _owner;private RandomSpawnRecipe _draft;private string _status="",_search="",_presetId;
        private bool _rules,_ecologyPage,_landOnly,_running,_blocked,_cursorVisible;private CursorLockMode _cursorLock;
        private string _rulesStamp="";private bool _refreshQueued;private GameObject _blocker,_body,_footer;private RectTransform _panel,_geneContent;private Text _statusText,_sourceText;
        private InputField _searchInput,_conditionName;private float _nextCounts;private readonly List<Action> _countRefresh=new();
        private List<RandomSpawnPresetStore.Preset> _presets=new();
        private Button _sourceTab,_ecologyTab,_useGenesButton;private readonly List<(Button button,string name)> _templateButtons=new();
        public static RandomSpawnWorkbench Ensure()=>Instance!=null?Instance:ServiceLocator.Get<UIRoot>().gameObject.AddComponent<RandomSpawnWorkbench>();
        private void Awake(){Instance=this;}
        public void Open(RandomSpawnPanel owner,bool rules=false)
        {
            if(!WorldAuthority.CanSandboxEdit||!WorldRuntimeGate.Ready||WorldRuntimeGate.Loading||GameInputGate.Blocked&&!Visible)return;
            if(!Visible)
            {
                RuntimeDropdownDismissal.CloseOpenPopups();_running=ServiceLocator.Get<SimulationClock>().IsRunning;_blocked=GameInputGate.Blocked;
                if(!WorldAuthority.Online)ServiceLocator.Get<SimulationClock>().Pause();GameInputGate.Blocked=true;
                _cursorVisible=Cursor.visible;_cursorLock=Cursor.lockState;Cursor.visible=true;Cursor.lockState=CursorLockMode.None;
                EntityPlacementTool.Instance?.CancelPlacement();FindFirstObjectByType<EntityPossessionInput>()?.Suspend();Visible=true;
            }
            owner.RefreshSavedCombination();
            _owner=owner;_draft=Copy(owner.Recipe);_landOnly=owner.LandOnly;_presetId=null;_status="";_rules=rules;_ecologyPage=!rules&&_draft.method==RandomSpawnMethod.Ecology;_search="";
            _combinationDraft=_draft.combination?.id?.Length>0?_draft.combination.Copy():null;_maintenanceCardDraft=null;_showLegacyRules=false;
            ReloadPresets();BuildWindow();
        }
        public void Close()
        {
            if(!Visible)return;Visible=false;if(_blocker!=null){_blocker.SetActive(false);Destroy(_blocker);_blocker=null;}_countRefresh.Clear();
            GameInputGate.Blocked=WorldRuntimeGate.Ready?_blocked:true;Cursor.visible=_cursorVisible;Cursor.lockState=_cursorLock;
            if(_running&&!WorldAuthority.Online&&WorldRuntimeGate.Ready&&!WorldRuntimeGate.Loading)ServiceLocator.Get<SimulationClock>().Play();
        }
        private void Update()
        {
            if(!Visible)return;if(!WorldRuntimeGate.Ready||WorldRuntimeGate.Loading||!WorldAuthority.CanEdit){Close();return;}
            if(Input.GetKeyDown(KeyCode.Escape)&&string.IsNullOrEmpty(Input.compositionString)){GameInputGate.ConsumeEscape();Close();return;}
            if(_panel!=null){var canvas=(RectTransform)_panel.parent;_panel.sizeDelta=new Vector2(Mathf.Min(windowSize.x,canvas.rect.width-24),Mathf.Min(windowSize.y,canvas.rect.height-24));}
            if(Time.unscaledTime>=_nextCounts){_nextCounts=Time.unscaledTime+.5f;
                // ★ 适配：客户端命令由房主异步确认，规则快照变更后刷新原生列表，不能停留在提交前的开关状态。
                if(_rules&&_rulesStamp!=RulesStamp()){RebuildBody();return;}foreach(var refresh in _countRefresh)refresh();RefreshDetectionLabels();}
        }
        private void OnDisable()=>Close();private void OnDestroy(){Close();if(Instance==this)Instance=null;}
        private static RandomSpawnRecipe Copy(RandomSpawnRecipe source)=>JsonUtility.FromJson<RandomSpawnRecipe>(JsonUtility.ToJson(source));
        private static RandomSpawnRecipe Template(EntityTemplateData template)
        {
            var genome=template==null?RandomSpawnRecipe.DefaultGenome():template.ToGenome();
            return new RandomSpawnRecipe{method=RandomSpawnMethod.Template,name=template?.templateName??"默认实体",template=genome};
        }
        public void SelectTemplate(EntityTemplateData template){_draft=Template(template);_presetId=null;}
        public void UseGeneRandom(){if(_draft.method!=RandomSpawnMethod.Genes)_draft.name="基因条件随机";_draft.method=RandomSpawnMethod.Genes;_draft.template=null;_draft.ecology=null;}
        public void SetGene(string id,bool include,bool selected)
        {
            UseGeneRandom();var chosen=include?_draft.included:_draft.excluded;var other=include?_draft.excluded:_draft.included;
            if(selected){if(!chosen.Contains(id))chosen.Add(id);other.Remove(id);}else chosen.Remove(id);
        }
        public RandomSpawnRecipe Draft=>Copy(_draft);
        public bool ApplySelection()
        {try{_owner.SetRecipe(_draft);_owner.SetLandOnly(_landOnly);Close();return true;}catch(Exception ex){Status(ex.Message);return false;}}
        // ★ 新增：命名条件保存成独立JSON，保存后即可在生成来源及维持比例列表中复用，不会自动开启比例规则。
        public bool SaveCondition(string name)
        {
            try
            {
                if(_draft.method!=RandomSpawnMethod.Genes)throw new InvalidDataException("请先选择基因条件随机方式");
                var source=Draft;source.name=(name??"").Trim();var preset=RandomSpawnPresetStore.Save(source,_presetId);_presetId=preset.id;_draft=Copy(preset.source);ReloadPresets();
                Status("基因条件已保存为 JSON："+Path.Combine(RandomSpawnPresetStore.DirectoryPath,preset.id+".json"));RebuildBody();return true;
            }
            catch(Exception ex){Status("保存失败："+ex.Message);return false;}
        }
        private void ReloadPresets(){try{_presets=RandomSpawnPresetStore.Load();}catch(Exception ex){Status("读取基因条件失败："+ex.Message);Debug.LogWarning("[生成条件] "+ex.Message);_presets=new();}}
        private void Status(string message){_status=message;if(_statusText!=null)_statusText.text=message;}
        private void Persist(){if(LanSession.Instance?.IsClient!=true){FindFirstObjectByType<WorldSessionManager>().SaveNow(_running);Status(GameplayTuning.Current.populationRatioControlEnabled?"比例已保存：只抑制超额繁殖，不自动生成":"比例已保存：比例调节未开启（第一页规则控制）");}else Status("已发送给房主，等待同步");}
        private static RectTransform Rect(string name,Transform parent,float left,float top,float right,float bottom)
        {
            var rt=UIFactory.NewRect(name,parent).GetComponent<RectTransform>();rt.anchorMin=new Vector2(left,0);rt.anchorMax=new Vector2(right,1);rt.offsetMin=new Vector2(0,bottom);rt.offsetMax=new Vector2(0,-top);return rt;
        }
        private static void RowPlace(RectTransform rt,float a,float b,float top,float height)
        {rt.anchorMin=new Vector2(a,1);rt.anchorMax=new Vector2(b,1);rt.pivot=new Vector2(.5f,1);rt.offsetMin=new Vector2(4,-top-height);rt.offsetMax=new Vector2(-4,-top);}
        private static Text Label(Transform parent,string name,string value,float a,float b,float top,float height,int size=15)
        {var text=UIFactory.NewText(name,parent,value,size);RowPlace(text.rectTransform,a,b,top,height);return text;}
        private static Button Button(Transform parent,string name,string label,float a,float b,float top,float height,Action action,bool selected=false)
        {var button=UIFactory.NewButton(name,parent,label,action,Vector2.zero);RowPlace(button.GetComponent<RectTransform>(),a,b,top,height);Paint(button,selected);button.GetComponentInChildren<Text>().fontSize=14;return button;}
        private static void Paint(Button button,bool selected)
        {UIVisualTheme.StyleButton(button);if(selected)UIVisualTheme.Paint(button.image,"selected");var states=button.spriteState;states.selectedSprite=UIVisualTheme.SurfaceSprite(selected?"selected":"button");states.highlightedSprite=UIVisualTheme.SurfaceSprite(selected?"selected":"hover");button.spriteState=states;button.image.overrideSprite=null;button.GetComponentInChildren<Text>().color=selected?UIVisualTheme.Accent:UIVisualTheme.Text;}
        private static InputField Field(Transform parent,string name,string value,string hint,float a,float b,float top,float height)
        {
            var go=UIFactory.NewRect(name,parent,typeof(Image),typeof(InputField));RowPlace(go.GetComponent<RectTransform>(),a,b,top,height);var field=go.GetComponent<InputField>();field.targetGraphic=go.GetComponent<Image>();
            var text=UIFactory.NewText("Text",go.transform,"",14);UIFactory.Stretch(text.rectTransform);text.rectTransform.offsetMin=new Vector2(12,3);text.rectTransform.offsetMax=new Vector2(-12,-3);text.horizontalOverflow=HorizontalWrapMode.Overflow;
            var placeholder=UIFactory.NewText("Placeholder",go.transform,hint,14);UIFactory.Stretch(placeholder.rectTransform);placeholder.rectTransform.offsetMin=text.rectTransform.offsetMin;placeholder.rectTransform.offsetMax=text.rectTransform.offsetMax;placeholder.color=UIVisualTheme.Muted;
            field.textComponent=text;field.placeholder=placeholder;field.lineType=InputField.LineType.SingleLine;field.characterLimit=128;field.text=value;field.caretColor=UIVisualTheme.Accent;field.customCaretColor=true;field.selectionColor=new Color(UIVisualTheme.Accent.r,UIVisualTheme.Accent.g,UIVisualTheme.Accent.b,.35f);return field;
        }
        private static RectTransform Scroll(Transform parent,string name,float a,float b,float top,float bottom)
        {
            var viewport=Rect(name,parent,a,top,b,bottom);viewport.gameObject.AddComponent<RectMask2D>();var scroll=viewport.gameObject.AddComponent<ScrollRect>();var image=viewport.gameObject.AddComponent<Image>();image.color=Color.clear;
            var content=UIFactory.NewRect("Content",viewport).GetComponent<RectTransform>();content.anchorMin=new Vector2(0,1);content.anchorMax=Vector2.one;content.pivot=new Vector2(0,1);content.anchoredPosition=Vector2.zero;content.sizeDelta=new Vector2(-18,0);
            scroll.viewport=viewport;scroll.content=content;scroll.horizontal=false;scroll.movementType=ScrollRect.MovementType.Clamped;scroll.scrollSensitivity=28;
            var barObject=DefaultControls.CreateScrollbar(new DefaultControls.Resources());barObject.name="Scrollbar";barObject.transform.SetParent(viewport,false);var bar=barObject.GetComponent<Scrollbar>();bar.direction=Scrollbar.Direction.BottomToTop;
            var barRect=barObject.GetComponent<RectTransform>();barRect.anchorMin=new Vector2(1,0);barRect.anchorMax=Vector2.one;barRect.pivot=Vector2.one;barRect.offsetMin=new Vector2(-12,0);barRect.offsetMax=Vector2.zero;
            UIVisualTheme.Paint(barObject.GetComponent<Image>(),"track");UIVisualTheme.Paint(bar.handleRect.GetComponent<Image>(),"hover");scroll.verticalScrollbar=bar;return content;
        }
        private static void Empty(GameObject go){if(go!=null){go.SetActive(false);Destroy(go);}}
        private void BuildWindow()
        {
            Empty(_blocker);var canvas=ServiceLocator.Get<UIRoot>().MainCanvas.transform;
            _blocker=UIFactory.NewRect("RandomSpawnWorkbenchBlocker",canvas,typeof(Image));UIFactory.Stretch(_blocker.GetComponent<RectTransform>());_blocker.GetComponent<Image>().color=new Color(0,0,0,.65f);_blocker.transform.SetAsLastSibling();
            _panel=UIFactory.NewRect("RandomSpawnWorkbench",_blocker.transform,typeof(Image)).GetComponent<RectTransform>();_panel.anchorMin=_panel.anchorMax=new Vector2(.5f,.5f);_panel.sizeDelta=windowSize;UIVisualTheme.Paint(_panel.GetComponent<Image>());
            Label(_panel,"Title",_rules?"生态维持比例":"随机生成 · 选择实体",.015f,.86f,12,36,24);Button(_panel,"Close","关闭",.89f,.985f,12,30,Close);
            _sourceTab=_ecologyTab=null;
            if(_rules)
                Label(_panel,"MaintenanceHelp","选择卡片和维持范围后，保存维持设置。",.015f,.985f,54,32,14);
            else
            {
                _sourceTab=Button(_panel,"SourceTab","模板与基因条件",.015f,.5f,54,32,()=>{_ecologyPage=false;RebuildBody();},!_ecologyPage);
                _ecologyTab=Button(_panel,"EcologyTab","生态生成",.5f,.985f,54,32,()=>{_ecologyPage=true;RebuildBody();},_ecologyPage);
            }
            RebuildBody();
        }
        private void RebuildBody()
        {
            if(!Visible||_panel==null)return;_rulesStamp=_rules?RulesStamp():null;
            if(!_rules){Paint(_sourceTab,!_ecologyPage);Paint(_ecologyTab,_ecologyPage);}
            _templateButtons.Clear();Empty(_body);Empty(_footer);_countRefresh.Clear();
            // ★ 适配：两处共用卡片编辑区域，窗口标题和入口调整不改变卡片尺寸。
            _body=Rect("Body",_panel,.015f,96,.985f,142).gameObject;
            if(_rules||_ecologyPage)DrawCombinationPage();else DrawSources();DrawFooter();
            // ★ 修复（防Bug回归）：同帧更换大量中文文本会扩充动态字体图集，下一帧统一更新旧文字的UV，避免按钮/页脚缺字。
            if(!_refreshQueued){_refreshQueued=true;StartCoroutine(RefreshText());}
        }
        // ★ 适配：实时检测数据只更新读数，避免刷新整个页面打断正在编辑的字段。
        private static string RulesStamp()=>JsonUtility.ToJson(PopulationMaintenance.EcologyProfile)+
            JsonUtility.ToJson(PopulationMaintenance.Combinations())+Format(PopulationMaintenance.DetectionThreshold);
        private IEnumerator RefreshText()
        {
            yield return null;_refreshQueued=false;if(!Visible||_panel==null)yield break;
            var texts=_panel.GetComponentsInChildren<Text>();float scale=ServiceLocator.Get<UIRoot>().MainCanvas.scaleFactor;
            // 在生成网格前申请本页全部字形，避免逐个控件渲染期间反复扩图集使先前控件的UV过期。
            foreach(var group in texts.GroupBy(t=>(t.font,t.fontSize,t.fontStyle)))
            {
                string characters=string.Concat(group.Select(t=>t.text));group.Key.font.RequestCharactersInTexture(characters,group.Key.fontSize,group.Key.fontStyle);
                group.Key.font.RequestCharactersInTexture(characters,Mathf.RoundToInt(group.Key.fontSize*scale),group.Key.fontStyle);
            }
            foreach(var text in texts)text.SetAllDirty();Canvas.ForceUpdateCanvases();
        }
        private void DrawSources()
        {
            var left=Rect("Templates",_body.transform,0,0,.49f,0);var right=Rect("Conditions",_body.transform,.51f,0,1,0);
            Label(left,"Heading","方式一：完全按照实体模板",0,1,0,26,14);var templates=Scroll(left,"TemplatesList",0,1,32,34);float y=0;
            void AddTemplate(EntityTemplateData template){var source=Template(template);var button=Button(templates,"Template",source.name,0,1,y,32,()=>{SelectTemplate(template);RebuildBody();},_draft.method==RandomSpawnMethod.Template&&_draft.name==source.name);_templateButtons.Add((button,source.name));y+=38;}
            AddTemplate(null);foreach(var template in EntityTemplateManager.Templates)AddTemplate(template);
            // ★ 适配：内置可繁衍生产者、移动消化者、创始王后和清道夫使用相同模板按钮与基因复制入口。
            foreach(var item in EcologyDefaults.Current.templates){var source=item.Recipe();var button=Button(templates,"EcologyTemplate_"+item.id,source.name,0,1,y,32,()=>{_draft=Copy(source);_presetId=null;RebuildBody();},_draft.method==RandomSpawnMethod.Template&&_draft.name==source.name);_templateButtons.Add((button,source.name));y+=38;}
            templates.sizeDelta=new Vector2(-18,y);
            var note=Label(left,"Hint","完整复制模板基因与数值，不添加随机基因。",0,1,0,30,13);note.rectTransform.anchorMin=new Vector2(0,0);note.rectTransform.anchorMax=new Vector2(1,0);note.rectTransform.anchoredPosition=new Vector2(0,30);note.color=UIVisualTheme.Muted;
            Label(right,"Heading","方式二：基因条件，其余随机",0,1,0,26,14);_useGenesButton=Button(right,"UseGenes",_draft.method==RandomSpawnMethod.Genes?"已选择基因条件随机":"使用基因条件随机",0,1,30,32,()=>{UseGeneRandom();RebuildBody();},_draft.method==RandomSpawnMethod.Genes);
            // ★ 修复（防Bug回归）：输入框保持原生生命周期，筛选仅重建其下方列表，不因结果行增减丢失光标或中文输入状态。
            _searchInput=Field(right,"GeneSearch",_search,"搜索基因名称或编号",0,1,68,30);_searchInput.onValueChanged.AddListener(text=>{_search=text;DrawGenes();});
            _conditionName=Field(right,"ConditionName",_draft.method==RandomSpawnMethod.Genes?_draft.name:"","基因条件名称",0,.64f,104,30);
            Button(right,"SaveCondition","保存条件 JSON",.64f,1,104,30,()=>SaveCondition(_conditionName.text));
            float next=140;
            if(_presets.Count>0)
            {
                var go=DefaultControls.CreateDropdown(new DefaultControls.Resources());go.name="SavedConditions";go.transform.SetParent(right,false);var dropdown=go.GetComponent<Dropdown>();UIVisualTheme.Paint(go.GetComponent<Image>(),"field");RuntimeDropdownSkin.Apply(dropdown);foreach(var text in go.GetComponentsInChildren<Text>(true)){text.font=UIFactory.DefaultFont;text.color=UIVisualTheme.Text;text.fontSize=14;}RowPlace(dropdown.GetComponent<RectTransform>(),0,1,next,30);dropdown.options=new List<Dropdown.OptionData>{new("选择已保存的基因条件…")};dropdown.options.AddRange(_presets.Select(p=>new Dropdown.OptionData(p.source.name)));dropdown.RefreshShownValue();var arrow=go.transform.Find("Arrow").GetComponent<Image>();arrow.sprite=UIIconRegistry.Get("ui_icon_next");arrow.color=UIVisualTheme.Accent;arrow.preserveAspect=true;arrow.rectTransform.sizeDelta=new Vector2(14,14);arrow.rectTransform.localRotation=Quaternion.Euler(0,0,-90);
                dropdown.onValueChanged.AddListener(index=>{if(index<=0)return;var preset=_presets[index-1];_draft=Copy(preset.source);_presetId=preset.id;RebuildBody();});next+=36;
            }
            Label(right,"GeneHeader","基因",0,.62f,next,25,13);Label(right,"IncludeHeader","一定有",.62f,.81f,next,25,13);Label(right,"ExcludeHeader","一定没有",.81f,1,next,25,13);
            _geneContent=Scroll(right,"Genes",0,1,next+28,0);DrawGenes();
        }
        private void DrawGenes()
        {
            if(_geneContent==null)return;foreach(Transform child in _geneContent)Empty(child.gameObject);float y=0;
            foreach(var gene in GeneDatabase.All.OrderBy(g=>g.Tier).ThenBy(g=>g.Id).Where(g=>string.IsNullOrWhiteSpace(_search)||g.DisplayName.IndexOf(_search,StringComparison.OrdinalIgnoreCase)>=0||g.Id.IndexOf(_search,StringComparison.OrdinalIgnoreCase)>=0))
            {
                Label(_geneContent,"GeneLabel",gene.DisplayName,0,.62f,y,30,14);var include=Button(_geneContent,"Include_"+gene.Id,"有",.62f,.81f,y,30,null,_draft.method==RandomSpawnMethod.Genes&&_draft.included.Contains(gene.Id));
                var exclude=Button(_geneContent,"Exclude_"+gene.Id,"无",.81f,1,y,30,null,_draft.method==RandomSpawnMethod.Genes&&_draft.excluded.Contains(gene.Id));
                void Changed(bool has){SetGene(gene.Id,has,!(has?_draft.included:_draft.excluded).Contains(gene.Id));Paint(include,_draft.included.Contains(gene.Id));Paint(exclude,_draft.excluded.Contains(gene.Id));RefreshSourceLabel();Paint(_useGenesButton,true);_useGenesButton.GetComponentInChildren<Text>().text="已选择基因条件随机";foreach(var item in _templateButtons)Paint(item.button,false);if(string.IsNullOrWhiteSpace(_conditionName.text))_conditionName.SetTextWithoutNotify(_draft.name);}
                include.onClick.AddListener(()=>Changed(true));exclude.onClick.AddListener(()=>Changed(false));y+=36;
            }
            _geneContent.sizeDelta=new Vector2(-18,y);_geneContent.anchoredPosition=Vector2.zero;
        }
        // ★ 适配：生态生成和维持使用同一套角色输入，分别应用到单批生成来源及世界繁殖规则。
        private void DrawEcology()
        {
            var profile=_rules?PopulationMaintenance.EcologyProfile:
                _draft.method==RandomSpawnMethod.Ecology?_draft.ecology:PopulationMaintenance.EcologyProfile;
            var root=Scroll(_body.transform,"EcologyFields",0,1,0,0);
            root.sizeDelta=new Vector2(-18,296);
            root.parent.GetComponent<ScrollRect>().verticalScrollbarVisibility=ScrollRect.ScrollbarVisibility.AutoHide;
            Label(root,"EcologyHint",_rules?"按实际营养能力统计活体。超额类别会延缓繁殖。":"按比例分配生成名额，选择符合生态角色与落点的实体。",.03f,.97f,2,30,15);
            Label(root,"EcologyRoleHeading","生态角色",.03f,.32f,42,28,14);
            Label(root,"EcologyRatioHeading","目标比例 (%)",.32f,.58f,42,28,14);
            if(_rules)Label(root,"EcologyCountHeading","当前比例",.58f,.97f,42,28,14);
            var fields=new InputField[3];
            for(int i=0;i<fields.Length;i++)
            {
                var role=(EcologyRole)i;
                float y=78+46*i;
                Label(root,"Role"+role,EcologyRoles.Name(role),.03f,.32f,y,34,15);
                fields[i]=Field(root,"EcologyRatio"+role,profile.Weight(role).ToString("0.#####",CultureInfo.InvariantCulture),"0–100",.32f,.56f,y,34);
                fields[i].contentType=InputField.ContentType.DecimalNumber;fields[i].characterLimit=9;
                if(_rules)
                {
                    var label=Label(root,"Actual"+role,"",.58f,.97f,y,34,14);
                    void Refresh()
                    {
                        int total=PopulationMaintenance.EcologyTotal,count=PopulationMaintenance.EcologyCount(role);
                        label.text=$"{count} / {total}  ·  {(total>0?100f*count/total:0):0.#}%";
                    }
                    _countRefresh.Add(Refresh);Refresh();
                }
            }
            if(_rules)
            {
                var excluded=Label(root,"Unclassified","",.03f,.97f,215,30,13);
                void RefreshExcluded()=>excluded.text="未分类或未孵化  "+PopulationMaintenance.EcologyCount(EcologyRole.Unclassified)+"（不计入比例）";
                _countRefresh.Add(RefreshExcluded);RefreshExcluded();
            }
            Button(root,"ApplyEcology",_rules?"保存生态维持比例":"应用生态生成比例",.03f,.56f,253,35,()=>
            {
                bool Read(int index,out float value)=>float.TryParse(fields[index].text,NumberStyles.Float,CultureInfo.InvariantCulture,out value);
                if(!Read(0,out float first)||!Read(1,out float second)||!Read(2,out float third))
                {Status("请输入三个百分比，合计 100%");return;}
                try
                {
                    var updated=EcologyRatioProfile.Create(first,second,third);
                    if(_rules)
                    {
                        if(!LanEditActions.Submit(new LanCommand{kind="ecologyRatio",ecologyRatio=updated}))
                        {Status("无法保存生态维持比例，请检查权限");return;}
                        Persist();RebuildBody();
                    }
                    else
                    {
                        _draft=new RandomSpawnRecipe{method=RandomSpawnMethod.Ecology,name="生态生成",ecology=updated};
                        ApplySelection();
                    }
                }
                catch(InvalidDataException error){Status(error.Message);}
            });
            Button(root,"ResetEcology","恢复默认比例",.58f,.97f,253,35,()=>
            {
                var defaults=EcologyRatioProfile.Default();
                for(int i=0;i<fields.Length;i++)fields[i].text=defaults.Weight((EcologyRole)i).ToString(CultureInfo.InvariantCulture);
            });
            if(_showLegacyRules)
            {
                root.sizeDelta=new Vector2(-18,338);
                Button(root,"ReturnCombinationRules","返回组合维持",.03f,.56f,297,32,()=>{_showLegacyRules=false;RebuildBody();});
            }
        }

        private void RefreshSourceLabel()
        {
            if(_sourceText==null)return;
            _sourceText.text=_draft.method switch
            {
                RandomSpawnMethod.Ecology=>"当前来源：生态生成 · "+_draft.name,
                RandomSpawnMethod.Template=>"当前来源：模板 · "+_draft.name,
                _=>"当前来源：基因随机 · 必有"+_draft.included.Count+"项 / 必无"+_draft.excluded.Count+"项"
            };
        }
        private void DrawFooter()
        {
            var rt=Rect("Footer",_panel,.015f,0,.985f,12);rt.anchorMax=new Vector2(.985f,0);rt.offsetMax=new Vector2(0,132);_footer=rt.gameObject;
            _detectionCurrentText=_detectionPreviousText=null;
            if(_rules)
            {
                Label(rt,"RuleStatus",!PopulationMaintenance.EcologyProfile.enabled?"生态维持已暂停，保存比例可恢复。":
                    GameplayTuning.Current.populationRatioControlEnabled?"世界比例调节已开启":"在第一页「规则控制」开启世界比例调节",0,1,0,27,14);
                DrawDetectionControls(rt);
            }
            else
            {
                _sourceText=Label(rt,"CurrentSource","",0,1,0,28,14);RefreshSourceLabel();
                if(!_ecologyPage)Button(rt,"ApplySelection","应用生成来源",0,.43f,32,32,()=>ApplySelection());
                Button land=null;land=Button(rt,"LandOnly",_landOnly?"仅陆地":"全部地表",.46f,.78f,32,32,()=>{_landOnly=!_landOnly;land.GetComponentInChildren<Text>().text=_landOnly?"仅陆地":"全部地表";});
            }
            _statusText=Label(rt,"Status",_status,0,1,_rules?105:72,_rules?24:52,12);_statusText.color=UIVisualTheme.Muted;
        }
    }
}
