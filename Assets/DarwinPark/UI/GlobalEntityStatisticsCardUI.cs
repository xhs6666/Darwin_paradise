using DarwinPark.Core;
using DarwinPark.Entities;
using DarwinPark.Entities.Ecology;
using DarwinPark.Genetics;
using UnityEngine;
using UnityEngine.UI;

namespace DarwinPark.UI
{
    // ★ 新增：第一页独立「全局统计」入口卡片（240×164），紧接规则卡排列；窄屏自动折叠为右上角按钮。
    [DefaultExecutionOrder(70)]
    public sealed class GlobalEntityStatisticsCardUI : MonoBehaviour
    {
        public float cardWidth = 240f, cardHeight = 164f, leftOffset = 1380f, refreshInterval = 0.6f;

        private RectTransform _card;
        private Text _summary, _origins, _habitats;
        private Button _launch;
        private MapEntityStatisticsUI _statistics;
        private SimulationRulesPanel _rules;
        private float _nextRefresh;

        private void Start()
        {
            UIFactory.Stretch((RectTransform)transform);
            var card = UIFactory.NewRect("Card", transform, typeof(Image));
            _card = (RectTransform)card.transform;
            UIVisualTheme.Paint(card.GetComponent<Image>());

            Label("Heading", "全局统计", 10, 4, 220, 17, 13).color = UIVisualTheme.Muted;
            _summary = Label("Summary", "实体 0 · 基因 0", 10, 23, 220, 24, 17);
            _summary.color = UIVisualTheme.Accent;
            _origins = Label("Origins", "始祖谱系 0 · 变异株系 0", 10, 50, 220, 19, 12);
            _habitats = Label("Habitats", "陆 0  水 0  两栖 0  微 0", 10, 71, 220, 19, 11);
            _habitats.color = UIVisualTheme.Muted;

            Button("OpenOverview", "进入全局统计页面", () => GlobalEntityStatisticsWorkbench.Ensure().Open(0), 10, 98, 220, 26);
            Button("OpenGenes", "基因统计", () => GlobalEntityStatisticsWorkbench.Ensure().Open(1), 10, 130, 106, 24);
            Button("OpenOrigins", "基因来源", () => GlobalEntityStatisticsWorkbench.Ensure().Open(2), 124, 130, 106, 24);

            _launch = UIFactory.NewButton("OpenGlobalStats", transform, "全局统计", () => GlobalEntityStatisticsWorkbench.Ensure().Open(0), new Vector2(76, 26)).GetComponent<Button>();
            _launch.GetComponentInChildren<Text>().fontSize = 12;

            RefreshNow();
        }

        private static void Place(RectTransform rect, float x, float y, float width, float height)
        {
            var anchor = new Vector2(0, 1);
            if (rect.anchorMin != anchor || rect.anchorMax != anchor || rect.pivot != anchor)
                rect.anchorMin = rect.anchorMax = rect.pivot = anchor;
            var point = new Vector2(x, -y);
            var size = new Vector2(width, height);
            if (rect.anchoredPosition != point) rect.anchoredPosition = point;
            if (rect.sizeDelta != size) rect.sizeDelta = size;
        }

        private Text Label(string name, string value, float x, float y, float width, float height, int fontSize)
        {
            var label = UIFactory.NewText(name, _card, value, fontSize);
            Place(label.rectTransform, x, y, width, height);
            label.resizeTextForBestFit = true;
            label.resizeTextMinSize = 10;
            label.resizeTextMaxSize = fontSize;
            return label;
        }

        private Button Button(string name, string value, System.Action action, float x, float y, float width, float height)
        {
            var button = UIFactory.NewButton(name, _card, value, action, new Vector2(width, height)).GetComponent<Button>();
            Place((RectTransform)button.transform, x, y, width, height);
            button.GetComponentInChildren<Text>().fontSize = 12;
            return button;
        }

        private void LateUpdate()
        {
            if (_card == null || _launch == null) return;
            var parent = (RectTransform)transform.parent;
            if (_statistics == null) _statistics = parent.GetComponentInChildren<MapEntityStatisticsUI>();
            if (_rules == null) _rules = parent.GetComponentInChildren<SimulationRulesPanel>();

            float statsRight = _statistics != null ? ((RectTransform)_statistics.transform).offsetMax.x : 880f;
            bool rulesWide = _rules != null && _rules.Card != null && _rules.Card.gameObject.activeSelf && _rules.Card.anchoredPosition.y >= -1f;
            float left = rulesWide ? (_rules.Card.anchoredPosition.x + _rules.cardWidth + 10f) : (statsRight + 10f);
            if (left < 100f) left = leftOffset;

            bool wide = parent.rect.width >= left + cardWidth + 12f;
            _card.gameObject.SetActive(wide);
            _launch.gameObject.SetActive(!wide);
            if (wide)
            {
                Place(_card, left, 0f, cardWidth, cardHeight);
            }
            else
            {
                var launchRect = (RectTransform)_launch.transform;
                launchRect.anchorMin = launchRect.anchorMax = launchRect.pivot = new Vector2(1, 1);
                launchRect.anchoredPosition = new Vector2(rulesWide ? -8f : -80f, 31f);
            }

            if (Time.unscaledTime >= _nextRefresh) RefreshNow();
        }

        private void RefreshNow()
        {
            _nextRefresh = Time.unscaledTime + Mathf.Max(0.2f, refreshInterval);
            if (_summary == null || !WorldRuntimeGate.Ready) return;

            int total = 0, land = 0, water = 0, amph = 0, micro = 0;
            var distinctGenes = new System.Collections.Generic.HashSet<string>(System.StringComparer.OrdinalIgnoreCase);

            foreach (var entity in EntityRegistry.All)
            {
                if (!EcologyQueries.Alive(entity) || entity.Genes == null) continue;
                total++;
                foreach (var g in entity.Genes.Genome.Genes)
                    if (!string.IsNullOrEmpty(g.DefinitionId)) distinctGenes.Add(g.DefinitionId);

                if (entity.HasTrait("microorganism"))
                {
                    micro++;
                }
                else
                {
                    var habitat = SpawnHabitatRegistry.Resolve(entity.Genes.Evaluation);
                    if (habitat == SpawnHabitat.Water) water++;
                    else if (habitat == SpawnHabitat.Amphibious) amph++;
                    else land++;
                }
            }

            int founders = GlobalGeneOriginArchive.AllFounders.Count;
            int strains = GlobalGeneOriginArchive.AllOrigins.Count;

            _summary.text = $"实体 {total}  ·  基因 {distinctGenes.Count}";
            _origins.text = $"始祖谱系 {founders}  ·  变异株系 {strains}";
            _habitats.text = $"陆 {land}   水 {water}   两栖 {amph}   微 {micro}";
            // ★ 适配：定期采集各基因携带数与均值趋势样本，并同步在后台采集全局总览历史趋势（不依赖先打开工作台）。
            GlobalGeneTrendHistory.SampleIfDue();
            GlobalEntityStatisticsWorkbench.SampleOverviewTrendInBackground();
        }
    }
}
