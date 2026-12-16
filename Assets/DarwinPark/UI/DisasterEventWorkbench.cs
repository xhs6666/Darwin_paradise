using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using DarwinPark.Core;
using DarwinPark.Entities.Ecology;
using DarwinPark.Genetics;
using DarwinPark.Planet;
using UnityEngine;

namespace DarwinPark.UI
{
    /// <summary>
    /// ★ 新增：灾害事件系统配置工作台。
    /// 支持配置：特殊年份灾害、每N年随机灾害、基因出现触发、基因占比触发、实体数量达到/降低至阈值触发。
    /// 自由模式可增删改与测试触发，生存模式只读查看当前世界生效规则与历史触发日志。
    /// </summary>
    public sealed class DisasterEventWorkbench : MonoBehaviour
    {
        public static DisasterEventWorkbench Instance { get; private set; }
        public bool Visible { get; private set; }
        public Vector2 windowSize = new Vector2(1120f, 700f);

        private bool _running, _blocked, _cursorVisible;
        private CursorLockMode _cursorLock;
        private GameObject _inputBlocker;
        private Vector2 _ruleScroll, _logScroll, _geneScroll, _formScroll;
        private string _editingRuleId;

        // 表单字段
        private string _formName = "";
        private DisasterEventTriggerKind _formTrigger = DisasterEventTriggerKind.SpecificYear;
        private DisasterEventKind _formDisaster = DisasterEventKind.Meteor;
        private string _formYear = "3";
        private string _formInterval = "3";
        private string _formGeneId = "";
        private string _formGeneSearch = "";
        private bool _formCompareAtMost;
        private string _formThreshold = "50";
        private bool _formRepeatable;
        private string _formCooldown = "1";
        private string _formDuration = "7";
        private string _formArea = "0.75";
        private string _formTempDelta = "28";
        private bool _formGlobalTemp = true;
        private string _feedback = "";

        private List<GeneDefinition> _cachedGenes = new();
        private string _cachedCatalogSig;
        private static GUIStyle _titleNoWrap, _labelNoWrap;

        private static readonly DisasterEventTriggerKind[] TriggerKinds =
        {
            DisasterEventTriggerKind.SpecificYear,
            DisasterEventTriggerKind.PeriodicRandom,
            DisasterEventTriggerKind.GeneEmergence,
            DisasterEventTriggerKind.GeneRatio,
            DisasterEventTriggerKind.EntityCount
        };

        private static readonly DisasterEventKind[] DisasterKinds =
        {
            DisasterEventKind.Random,
            DisasterEventKind.Rain,
            DisasterEventKind.Snow,
            DisasterEventKind.Meteor,
            DisasterEventKind.Volcano,
            DisasterEventKind.Heatwave,
            DisasterEventKind.ColdSnap
        };

        public static DisasterEventWorkbench Ensure()
        {
            if (Instance == null)
                ServiceLocator.Get<UIRoot>().gameObject.AddComponent<DisasterEventWorkbench>();
            return Instance;
        }

        private void Awake() => Instance = this;

        private void OnDestroy()
        {
            if (Instance == this) Instance = null;
            DestroyBlocker();
        }

        public void Open()
        {
            if (!WorldRuntimeGate.Ready || WorldRuntimeGate.Loading || (GameInputGate.Blocked && !Visible)) return;
            if (!Visible)
            {
                _blocked = GameInputGate.Blocked;
                var clock = ServiceLocator.Get<SimulationClock>();
                _running = clock.IsRunning;
                if (!WorldAuthority.Online) clock.Pause();
                GameInputGate.Blocked = true;
                _cursorLock = Cursor.lockState;
                _cursorVisible = Cursor.visible;
                Cursor.lockState = CursorLockMode.None;
                Cursor.visible = true;

                _inputBlocker = UIFactory.NewRect("DisasterEventInputBlocker", ServiceLocator.Get<UIRoot>().MainCanvas.transform, typeof(UnityEngine.UI.Image));
                UIFactory.Stretch(_inputBlocker.GetComponent<RectTransform>());
                _inputBlocker.GetComponent<UnityEngine.UI.Image>().color = Color.clear;
                _inputBlocker.transform.SetAsLastSibling();

                FindFirstObjectByType<EntityPossessionInput>()?.Suspend();
                EntityPlacementTool.Instance?.CancelPlacement();
                Visible = true;
                _feedback = "";
                RefreshGeneCatalog();
            }
        }

        public void Close()
        {
            if (!Visible) return;
            Visible = false;
            DestroyBlocker();
            GameInputGate.Blocked = WorldRuntimeGate.Ready ? _blocked : true;
            Cursor.lockState = _cursorLock;
            Cursor.visible = _cursorVisible;
            if (_running && !WorldAuthority.Online && WorldRuntimeGate.Ready && !WorldRuntimeGate.Loading)
                ServiceLocator.Get<SimulationClock>().Play();
        }

        private void DestroyBlocker()
        {
            if (_inputBlocker == null) return;
            _inputBlocker.SetActive(false);
            Destroy(_inputBlocker);
            _inputBlocker = null;
        }

        private void RefreshGeneCatalog()
        {
            string sig = GeneCatalogSnapshot.Signature;
            if (_cachedCatalogSig == sig && _cachedGenes.Count > 0) return;
            _cachedCatalogSig = sig;
            _cachedGenes = GeneCatalogSnapshot.Read().OrderBy(g => g.Tier).ThenBy(g => g.DisplayName).ToList();
            if (string.IsNullOrEmpty(_formGeneId) && _cachedGenes.Count > 0)
                _formGeneId = _cachedGenes[0].Id;
        }

        private void Update()
        {
            if (!Visible) return;
            if (!WorldRuntimeGate.Ready || WorldRuntimeGate.Loading) { Close(); return; }
            if (Input.GetKeyDown(KeyCode.Escape))
            {
                GameInputGate.ConsumeEscape();
                Close();
            }
        }

        private static void EnsureStyles()
        {
            _titleNoWrap ??= new GUIStyle(RuntimeMenuTheme.Title) { wordWrap = false };
            _labelNoWrap ??= new GUIStyle(GUI.skin.label) { wordWrap = false };
        }

        private void OnGUI()
        {
            if (!Visible) return;
            GUI.depth = -950;
            RuntimeMenuTheme.Apply();
            EnsureStyles();
            RefreshGeneCatalog();

            bool editable = WorldAuthority.CanSandboxEdit && !WorldAuthority.Online;

            float w = Mathf.Min(windowSize.x, Screen.width - 24f);
            float h = Mathf.Min(windowSize.y, Screen.height - 24f);
            var rect = new Rect((Screen.width - w) * 0.5f, (Screen.height - h) * 0.5f, w, h);
            GUI.Box(rect, GUIContent.none);

            GUILayout.BeginArea(new Rect(rect.x + 16f, rect.y + 12f, rect.width - 32f, rect.height - 24f));

            // 顶栏
            GUILayout.BeginHorizontal();
            GUILayout.Label("灾害事件系统", _titleNoWrap, GUILayout.ExpandWidth(false));
            GUILayout.Space(12f);
            GUI.enabled = editable;
            bool nextEnabled = GUILayout.Toggle(DisasterEventSystem.Enabled, DisasterEventSystem.Enabled ? "事件系统：已开启" : "事件系统：已暂停", GUILayout.Width(135f));
            if (nextEnabled != DisasterEventSystem.Enabled) DisasterEventSystem.Enabled = nextEnabled;
            GUILayout.Space(8f);
            bool nextGrace = GUILayout.Toggle(
                DisasterEventSystem.InitialGracePeriodEnabled,
                DisasterEventSystem.InitialGracePeriodEnabled
                    ? $"开局{Mathf.RoundToInt(DisasterEventSystem.InitialGracePeriodDays)}天保护：开"
                    : $"开局{Mathf.RoundToInt(DisasterEventSystem.InitialGracePeriodDays)}天保护：关",
                GUILayout.Width(148f));
            if (nextGrace != DisasterEventSystem.InitialGracePeriodEnabled)
                DisasterEventSystem.InitialGracePeriodEnabled = nextGrace;
            GUI.enabled = true;

            if (editable)
            {
                GUILayout.Space(8f);
                if (GUILayout.Button("+ 每3年随机灾害", GUILayout.Width(122f), GUILayout.Height(26f)))
                {
                    DisasterEventSystem.AddRule(new DisasterEventRule
                    {
                        name = "每3年随机灾害",
                        triggerKind = DisasterEventTriggerKind.PeriodicRandom,
                        disasterKind = DisasterEventKind.Random,
                        intervalYears = 3,
                        repeatable = true,
                        durationDays = 7f,
                        areaPercent = 0.75f
                    });
                    _feedback = "已添加快捷规则：每 3 年随机灾害";
                }
                if (GUILayout.Button("+ 第5年陨石", GUILayout.Width(96f), GUILayout.Height(26f)))
                {
                    DisasterEventSystem.AddRule(new DisasterEventRule
                    {
                        name = "第5年陨石撞击",
                        triggerKind = DisasterEventTriggerKind.SpecificYear,
                        disasterKind = DisasterEventKind.Meteor,
                        targetYear = 5,
                        repeatable = false,
                        durationDays = 10f,
                        areaPercent = 0.75f
                    });
                    _feedback = "已添加快捷规则：第 5 年陨石撞击";
                }
                if (GUILayout.Button("+ 实体≥150热浪", GUILayout.Width(116f), GUILayout.Height(26f)))
                {
                    DisasterEventSystem.AddRule(new DisasterEventRule
                    {
                        name = "实体过载热浪",
                        triggerKind = DisasterEventTriggerKind.EntityCount,
                        disasterKind = DisasterEventKind.Heatwave,
                        compareAtMost = false,
                        threshold = 150f,
                        repeatable = true,
                        cooldownYears = 2f,
                        durationDays = 10f,
                        temperatureDelta = 28f,
                        globalTemperature = true
                    });
                    _feedback = "已添加快捷规则：实体数量 ≥ 150 触发气温骤升";
                }
            }
            GUILayout.FlexibleSpace();
            if (GUILayout.Button("关闭", GUILayout.Width(68f), GUILayout.Height(28f))) Close();
            GUILayout.EndHorizontal();

            if (!editable)
            {
                GUILayout.Label("当前为只读模式（生存模式或联机副本），仅可查看已配置的灾害事件规则与触发记录。", RuntimeMenuTheme.Muted);
            }

            GUILayout.Space(6f);

            GUILayout.BeginHorizontal();
            // 左栏：规则列表 + 历史触发日志
            GUILayout.BeginVertical(GUILayout.Width(530f));
            DrawRulesList(editable);
            GUILayout.Space(8f);
            DrawEventLogs();
            GUILayout.EndVertical();

            GUILayout.Space(10f);

            // 右栏：新建 / 编辑规则表单
            GUILayout.BeginVertical(GUI.skin.box, GUILayout.ExpandWidth(true), GUILayout.Height(585f));
            DrawRuleForm(editable);
            GUILayout.EndVertical();
            GUILayout.EndHorizontal();

            GUILayout.FlexibleSpace();
            int currentYear = ServiceLocator.TryGet<SimulationClock>(out var clk)
                ? Mathf.FloorToInt(clk.GameTime / DisasterEventSystem.GameSecondsPerYear)
                : 0;
            GUILayout.Label(string.IsNullOrEmpty(_feedback)
                ? $"当前模拟年份：第 {currentYear} 年 · 活跃天气 {WeatherDisasters.Current.Count}/{WeatherDisasters.Capacity} · 活跃灾变 {CatastrophicDisasters.Current.Count}/{CatastrophicDisasters.Capacity}"
                : _feedback, RuntimeMenuTheme.Muted);
            GUILayout.EndArea();
        }

        private void DrawRulesList(bool editable)
        {
            GUILayout.BeginVertical(GUI.skin.box, GUILayout.Height(395f));
            var rules = DisasterEventSystem.Rules;
            GUILayout.Label($"已配置灾害事件规则（共 {rules.Count} 条）", _titleNoWrap);
            _ruleScroll = GUILayout.BeginScrollView(_ruleScroll);
            if (rules.Count == 0)
            {
                GUILayout.Label("暂无规则。可在右侧表单自定义添加，或点击上方快捷预设。", RuntimeMenuTheme.Muted);
            }
            else
            {
                for (int i = 0; i < rules.Count; i++)
                {
                    var r = rules[i];
                    GUILayout.BeginVertical(GUI.skin.box);
                    GUILayout.BeginHorizontal();
                    GUI.enabled = editable;
                    r.enabled = GUILayout.Toggle(r.enabled, "", GUILayout.Width(20f));
                    GUI.enabled = true;
                    string title = string.IsNullOrWhiteSpace(r.name) ? r.Summary() : r.name;
                    GUILayout.Label(title, new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold });
                    GUILayout.FlexibleSpace();
                    GUILayout.Label($"已触发 {r.fireCount} 次", RuntimeMenuTheme.Muted, GUILayout.Width(76f));
                    GUILayout.EndHorizontal();

                    GUILayout.Label($"{r.Summary()} · 持续 {r.durationDays:0.#} 天{(r.repeatable || r.triggerKind == DisasterEventTriggerKind.PeriodicRandom ? $" · 冷却 {r.cooldownYears:0.#} 年" : " · 单次")}", RuntimeMenuTheme.Muted);

                    if (editable)
                    {
                        GUILayout.BeginHorizontal();
                        if (GUILayout.Button("编辑", GUILayout.Width(58f), GUILayout.Height(22f))) LoadRuleIntoForm(r);
                        if (GUILayout.Button("测试触发", GUILayout.Width(76f), GUILayout.Height(22f)))
                        {
                            bool ok = DisasterEventSystem.TriggerRuleNow(r);
                            _feedback = ok ? $"已立即触发：{r.Summary()}" : "触发失败：当前同类灾害已达上限。";
                        }
                        if (GUILayout.Button("重置状态", GUILayout.Width(76f), GUILayout.Height(22f)))
                        {
                            r.hasFired = false;
                            r.lastTriggeredGameTime = -9999f;
                            r.lastTriggeredYear = -1;
                            _feedback = "已重置该规则的触发冷却状态。";
                        }
                        GUILayout.FlexibleSpace();
                        if (GUILayout.Button("删除", GUILayout.Width(54f), GUILayout.Height(22f)))
                        {
                            if (_editingRuleId == r.id) ResetForm();
                            DisasterEventSystem.RemoveRule(r.id);
                            _feedback = "已删除规则。";
                            GUILayout.EndHorizontal();
                            GUILayout.EndVertical();
                            break;
                        }
                        GUILayout.EndHorizontal();
                    }
                    GUILayout.EndVertical();
                }
            }
            GUILayout.EndScrollView();
            GUILayout.EndVertical();
        }

        private void DrawEventLogs()
        {
            GUILayout.BeginVertical(GUI.skin.box, GUILayout.Height(182f));
            var logs = DisasterEventSystem.Logs;
            GUILayout.Label($"最近触发记录（{logs.Count}）", _titleNoWrap);
            _logScroll = GUILayout.BeginScrollView(_logScroll);
            if (logs.Count == 0)
            {
                GUILayout.Label("尚无触发记录。", RuntimeMenuTheme.Muted);
            }
            else
            {
                for (int i = 0; i < logs.Count; i++)
                {
                    var log = logs[i];
                    int totalDays = Mathf.FloorToInt(log.gameTime / WeatherDisasters.GameSecondsPerDay);
                    int yr = totalDays / 365;
                    int mo = (totalDays % 365) / 30 + 1;
                    int dy = (totalDays % 365) % 30 + 1;
                    GUILayout.Label($"• 第{yr}年{mo}月{dy}日  [{log.disasterLabel}]  {log.ruleSummary}", RuntimeMenuTheme.Muted);
                }
            }
            GUILayout.EndScrollView();
            GUILayout.EndVertical();
        }

        private void DrawRuleForm(bool editable)
        {
            GUILayout.Label(string.IsNullOrEmpty(_editingRuleId) ? "新建灾害事件规则" : "编辑灾害事件规则", _titleNoWrap);
            _formScroll = GUILayout.BeginScrollView(_formScroll);
            GUI.enabled = editable;

            GUILayout.BeginHorizontal();
            GUILayout.Label("规则名称：", _labelNoWrap, GUILayout.Width(76f));
            _formName = GUILayout.TextField(_formName, GUILayout.ExpandWidth(true));
            GUILayout.EndHorizontal();

            GUILayout.Space(6f);
            GUILayout.Label("1. 触发条件类型", RuntimeMenuTheme.Muted);
            GUILayout.BeginHorizontal();
            for (int i = 0; i < TriggerKinds.Length; i++)
            {
                var tk = TriggerKinds[i];
                if (GUILayout.Button(DisasterEventSystem.TriggerKindLabel(tk), _formTrigger == tk ? RuntimeMenuTheme.Selected : GUI.skin.button, GUILayout.Height(26f)))
                {
                    _formTrigger = tk;
                    if (tk == DisasterEventTriggerKind.PeriodicRandom) _formRepeatable = true;
                    else if (tk == DisasterEventTriggerKind.SpecificYear) _formRepeatable = false;
                }
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(6f);
            DrawTriggerConditionInputs();

            GUILayout.Space(8f);
            GUILayout.Label("2. 触发灾害类型", RuntimeMenuTheme.Muted);
            GUILayout.BeginHorizontal();
            for (int i = 0; i < 4; i++)
            {
                var dk = DisasterKinds[i];
                if (GUILayout.Button(CatastrophicDisasters.EventKindLabel(dk), _formDisaster == dk ? RuntimeMenuTheme.Selected : GUI.skin.button, GUILayout.Height(26f)))
                    _formDisaster = dk;
            }
            GUILayout.EndHorizontal();
            GUILayout.BeginHorizontal();
            for (int i = 4; i < DisasterKinds.Length; i++)
            {
                var dk = DisasterKinds[i];
                if (GUILayout.Button(CatastrophicDisasters.EventKindLabel(dk), _formDisaster == dk ? RuntimeMenuTheme.Selected : GUI.skin.button, GUILayout.Height(26f)))
                    _formDisaster = dk;
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(8f);
            GUILayout.Label("3. 灾害强度与持续时间", RuntimeMenuTheme.Muted);
            GUILayout.BeginHorizontal();
            GUILayout.Label("持续天数：", _labelNoWrap, GUILayout.Width(76f));
            _formDuration = GUILayout.TextField(_formDuration, GUILayout.Width(80f));
            GUILayout.Space(12f);
            GUILayout.Label("影响面积(%)：", _labelNoWrap, GUILayout.Width(92f));
            _formArea = GUILayout.TextField(_formArea, GUILayout.Width(80f));
            GUILayout.FlexibleSpace();
            GUILayout.EndHorizontal();

            if (_formDisaster == DisasterEventKind.Heatwave || _formDisaster == DisasterEventKind.ColdSnap || _formDisaster == DisasterEventKind.Random)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label("温差幅度(°C)：", _labelNoWrap, GUILayout.Width(96f));
                _formTempDelta = GUILayout.TextField(_formTempDelta, GUILayout.Width(70f));
                GUILayout.Space(12f);
                _formGlobalTemp = GUILayout.Toggle(_formGlobalTemp, "气温变化全球生效", GUILayout.Width(140f));
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
            }

            if (_formTrigger != DisasterEventTriggerKind.SpecificYear && _formTrigger != DisasterEventTriggerKind.PeriodicRandom)
            {
                GUILayout.BeginHorizontal();
                _formRepeatable = GUILayout.Toggle(_formRepeatable, "允许重复触发", GUILayout.Width(118f));
                if (_formRepeatable)
                {
                    GUILayout.Label("冷却年数：", _labelNoWrap, GUILayout.Width(76f));
                    _formCooldown = GUILayout.TextField(_formCooldown, GUILayout.Width(64f));
                }
                GUILayout.FlexibleSpace();
                GUILayout.EndHorizontal();
            }

            GUI.enabled = true;
            GUILayout.EndScrollView();

            GUILayout.Space(8f);
            GUILayout.BeginHorizontal();
            GUI.enabled = editable;
            if (GUILayout.Button(string.IsNullOrEmpty(_editingRuleId) ? "添加灾害事件规则" : "保存规则修改", RuntimeMenuTheme.Primary, GUILayout.Height(32f)))
                SaveForm();
            if (GUILayout.Button("清空表单", GUILayout.Width(88f), GUILayout.Height(32f)))
                ResetForm();
            GUI.enabled = true;
            GUILayout.EndHorizontal();
        }

        private void DrawTriggerConditionInputs()
        {
            switch (_formTrigger)
            {
                case DisasterEventTriggerKind.SpecificYear:
                    GUILayout.BeginHorizontal();
                    GUILayout.Label("触发年份（第 N 年）：", _labelNoWrap, GUILayout.Width(136f));
                    _formYear = GUILayout.TextField(_formYear, GUILayout.Width(80f));
                    GUILayout.FlexibleSpace();
                    GUILayout.EndHorizontal();
                    break;

                case DisasterEventTriggerKind.PeriodicRandom:
                    GUILayout.BeginHorizontal();
                    GUILayout.Label("每隔 N 年触发一次：", _labelNoWrap, GUILayout.Width(136f));
                    _formInterval = GUILayout.TextField(_formInterval, GUILayout.Width(80f));
                    GUILayout.FlexibleSpace();
                    GUILayout.EndHorizontal();
                    break;

                case DisasterEventTriggerKind.GeneEmergence:
                    DrawGenePicker();
                    break;

                case DisasterEventTriggerKind.GeneRatio:
                    DrawGenePicker();
                    GUILayout.BeginHorizontal();
                    GUILayout.Label("比较方式：", _labelNoWrap, GUILayout.Width(76f));
                    if (GUILayout.Button("≥ 达到占比", !_formCompareAtMost ? RuntimeMenuTheme.Selected : GUI.skin.button, GUILayout.Width(96f))) _formCompareAtMost = false;
                    if (GUILayout.Button("≤ 降至占比", _formCompareAtMost ? RuntimeMenuTheme.Selected : GUI.skin.button, GUILayout.Width(96f))) _formCompareAtMost = true;
                    GUILayout.Space(8f);
                    GUILayout.Label("阈值(%)：", _labelNoWrap, GUILayout.Width(66f));
                    _formThreshold = GUILayout.TextField(_formThreshold, GUILayout.Width(66f));
                    GUILayout.FlexibleSpace();
                    GUILayout.EndHorizontal();
                    break;

                case DisasterEventTriggerKind.EntityCount:
                    GUILayout.BeginHorizontal();
                    GUILayout.Label("比较方式：", _labelNoWrap, GUILayout.Width(76f));
                    if (GUILayout.Button("≥ 达到数量", !_formCompareAtMost ? RuntimeMenuTheme.Selected : GUI.skin.button, GUILayout.Width(96f))) _formCompareAtMost = false;
                    if (GUILayout.Button("≤ 降低至", _formCompareAtMost ? RuntimeMenuTheme.Selected : GUI.skin.button, GUILayout.Width(86f))) _formCompareAtMost = true;
                    GUILayout.Space(8f);
                    GUILayout.Label("实体数量：", _labelNoWrap, GUILayout.Width(72f));
                    _formThreshold = GUILayout.TextField(_formThreshold, GUILayout.Width(76f));
                    GUILayout.FlexibleSpace();
                    GUILayout.EndHorizontal();
                    break;
            }
        }

        private void DrawGenePicker()
        {
            var chosen = _cachedGenes.Find(g => g.Id == _formGeneId);
            GUILayout.BeginHorizontal();
            GUILayout.Label("目标基因：", _labelNoWrap, GUILayout.Width(76f));
            GUILayout.Label(chosen != null ? $"{chosen.DisplayName} (T{chosen.Tier})" : "未选择", new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold });
            GUILayout.FlexibleSpace();
            GUILayout.Label("筛选：", _labelNoWrap, GUILayout.Width(44f));
            _formGeneSearch = GUILayout.TextField(_formGeneSearch, GUILayout.Width(110f));
            GUILayout.EndHorizontal();

            _geneScroll = GUILayout.BeginScrollView(_geneScroll, GUI.skin.box, GUILayout.Height(110f));
            int col = 0;
            GUILayout.BeginHorizontal();
            for (int i = 0; i < _cachedGenes.Count; i++)
            {
                var g = _cachedGenes[i];
                if (!string.IsNullOrWhiteSpace(_formGeneSearch) &&
                    g.DisplayName.IndexOf(_formGeneSearch, StringComparison.OrdinalIgnoreCase) < 0 &&
                    g.Id.IndexOf(_formGeneSearch, StringComparison.OrdinalIgnoreCase) < 0)
                    continue;
                if (GUILayout.Button(g.DisplayName, g.Id == _formGeneId ? RuntimeMenuTheme.Selected : GUI.skin.button, GUILayout.Width(155f), GUILayout.Height(24f)))
                    _formGeneId = g.Id;
                col++;
                if (col % 3 == 0)
                {
                    GUILayout.EndHorizontal();
                    GUILayout.BeginHorizontal();
                }
            }
            GUILayout.EndHorizontal();
            GUILayout.EndScrollView();
        }

        private void LoadRuleIntoForm(DisasterEventRule r)
        {
            _editingRuleId = r.id;
            _formName = r.name ?? "";
            _formTrigger = r.triggerKind;
            _formDisaster = r.disasterKind;
            _formYear = r.targetYear.ToString(CultureInfo.InvariantCulture);
            _formInterval = r.intervalYears.ToString(CultureInfo.InvariantCulture);
            _formGeneId = r.targetGeneId ?? "";
            _formCompareAtMost = r.compareAtMost;
            _formThreshold = r.threshold.ToString("0.#", CultureInfo.InvariantCulture);
            _formRepeatable = r.repeatable;
            _formCooldown = r.cooldownYears.ToString("0.#", CultureInfo.InvariantCulture);
            _formDuration = r.durationDays.ToString("0.#", CultureInfo.InvariantCulture);
            _formArea = r.areaPercent.ToString("0.##", CultureInfo.InvariantCulture);
            _formTempDelta = r.temperatureDelta.ToString("0.#", CultureInfo.InvariantCulture);
            _formGlobalTemp = r.globalTemperature;
        }

        private void ResetForm()
        {
            _editingRuleId = null;
            _formName = "";
            _formYear = "3";
            _formInterval = "3";
            _formThreshold = "50";
            _formCooldown = "1";
            _formDuration = "7";
            _formArea = "0.75";
            _formTempDelta = "28";
            _formGlobalTemp = true;
        }

        private void SaveForm()
        {
            if (!int.TryParse(_formYear, NumberStyles.Integer, CultureInfo.InvariantCulture, out int yr)) yr = 1;
            if (!int.TryParse(_formInterval, NumberStyles.Integer, CultureInfo.InvariantCulture, out int interval)) interval = 3;
            if (!float.TryParse(_formThreshold, NumberStyles.Float, CultureInfo.InvariantCulture, out float threshold)) threshold = 50f;
            if (!float.TryParse(_formCooldown, NumberStyles.Float, CultureInfo.InvariantCulture, out float cooldown)) cooldown = 1f;
            if (!float.TryParse(_formDuration, NumberStyles.Float, CultureInfo.InvariantCulture, out float duration)) duration = 7f;
            if (!float.TryParse(_formArea, NumberStyles.Float, CultureInfo.InvariantCulture, out float area)) area = 0.75f;
            if (!float.TryParse(_formTempDelta, NumberStyles.Float, CultureInfo.InvariantCulture, out float tempDelta)) tempDelta = 28f;

            if ((_formTrigger == DisasterEventTriggerKind.GeneEmergence || _formTrigger == DisasterEventTriggerKind.GeneRatio) &&
                string.IsNullOrEmpty(_formGeneId))
            {
                _feedback = "请先选择一个目标基因。";
                return;
            }

            DisasterEventRule target = null;
            if (!string.IsNullOrEmpty(_editingRuleId))
            {
                for (int i = 0; i < DisasterEventSystem.Rules.Count; i++)
                    if (DisasterEventSystem.Rules[i].id == _editingRuleId) { target = DisasterEventSystem.Rules[i]; break; }
            }

            bool isNew = target == null;
            if (isNew) target = new DisasterEventRule();

            target.name = _formName.Trim();
            target.triggerKind = _formTrigger;
            target.disasterKind = _formDisaster;
            target.targetYear = Mathf.Max(0, yr);
            target.intervalYears = Mathf.Max(1, interval);
            target.targetGeneId = _formGeneId;
            target.compareAtMost = _formCompareAtMost;
            target.threshold = _formTrigger == DisasterEventTriggerKind.GeneRatio
                ? Mathf.Clamp(threshold, 0f, 100f)
                : Mathf.Max(0f, threshold);
            target.repeatable = _formTrigger == DisasterEventTriggerKind.PeriodicRandom || _formRepeatable;
            target.cooldownYears = Mathf.Clamp(cooldown, 0.1f, 100f);
            target.durationDays = Mathf.Clamp(duration, 0.5f, 365f);
            target.areaPercent = Mathf.Clamp(area, 0.03f, 5f);
            target.temperatureDelta = Mathf.Clamp(tempDelta, 5f, 60f);
            target.globalTemperature = _formGlobalTemp;

            if (isNew) DisasterEventSystem.AddRule(target);
            _feedback = isNew ? $"已添加规则：{target.Summary()}" : $"已更新规则：{target.Summary()}";
            ResetForm();
        }
    }
}
