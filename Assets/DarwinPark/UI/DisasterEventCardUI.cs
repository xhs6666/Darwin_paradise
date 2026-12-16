using DarwinPark.Core;
using DarwinPark.Entities.Ecology;
using UnityEngine;
using UnityEngine.UI;

namespace DarwinPark.UI
{
    // ★ 新增：灾害页独立「灾害事件系统」卡片（270×164），展示规则状态并打开灾害事件配置工作台。
    [DefaultExecutionOrder(110)]
    public sealed class DisasterEventCardUI : MonoBehaviour
    {
        public float cardWidth = 270f, cardHeight = 164f, leftOffset = 560f, refreshInterval = 0.5f;

        private RectTransform _card;
        private Text _status, _detail, _lastLog;
        private Button _openBtn, _toggleBtn, _launch;
        private float _nextRefresh;

        private void Start()
        {
            UIFactory.Stretch((RectTransform)transform);
            var card = UIFactory.NewRect("Card", transform, typeof(Image));
            _card = (RectTransform)card.transform;
            UIVisualTheme.Paint(card.GetComponent<Image>());

            Label("Heading", "灾害事件系统", 10, 4, 250, 17, 13).color = UIVisualTheme.Muted;
            _status = Label("Status", "已开启 · 0 条规则", 10, 23, 250, 24, 17);
            _status.color = UIVisualTheme.Accent;
            _detail = Label("Detail", "年份 / 周期随机 / 基因 / 实体数量触发", 10, 50, 250, 18, 11);
            _detail.color = UIVisualTheme.Muted;
            _lastLog = Label("LastLog", "尚无事件触发记录", 10, 71, 250, 20, 11);

            _openBtn = Button("OpenEventWorkbench", "配置灾害事件", () => DisasterEventWorkbench.Ensure().Open(), 10, 98, 250, 27);
            _toggleBtn = Button("ToggleEventSystem", "暂停事件系统", ToggleEnabled, 10, 130, 250, 24);

            _launch = UIFactory.NewButton("OpenDisasterEvents", transform, "灾害事件", () => DisasterEventWorkbench.Ensure().Open(), new Vector2(82, 26)).GetComponent<Button>();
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

        private void ToggleEnabled()
        {
            if (!WorldAuthority.CanSandboxEdit || WorldAuthority.Online) return;
            DisasterEventSystem.Enabled = !DisasterEventSystem.Enabled;
            RefreshNow();
        }

        private void LateUpdate()
        {
            if (_card == null || _launch == null) return;
            var parent = (RectTransform)transform.parent;
            bool wide = parent.rect.width >= leftOffset + cardWidth + 12f;
            _card.gameObject.SetActive(wide);
            _launch.gameObject.SetActive(!wide);
            if (wide)
            {
                Place(_card, leftOffset, 0f, cardWidth, cardHeight);
            }
            else
            {
                var launchRect = (RectTransform)_launch.transform;
                launchRect.anchorMin = launchRect.anchorMax = launchRect.pivot = new Vector2(1, 1);
                launchRect.anchoredPosition = new Vector2(-10f, 31f);
            }

            if (_toggleBtn != null)
                _toggleBtn.interactable = WorldRuntimeGate.Ready && !WorldRuntimeGate.Loading && WorldAuthority.CanSandboxEdit && !WorldAuthority.Online;

            if (Time.unscaledTime >= _nextRefresh) RefreshNow();
        }

        private void RefreshNow()
        {
            _nextRefresh = Time.unscaledTime + Mathf.Max(0.2f, refreshInterval);
            if (_status == null) return;

            int enabledRules = 0;
            var rules = DisasterEventSystem.Rules;
            for (int i = 0; i < rules.Count; i++)
                if (rules[i].enabled) enabledRules++;

            _status.text = DisasterEventSystem.Enabled
                ? $"已开启 · {enabledRules}/{rules.Count} 条规则"
                : $"已暂停 · {rules.Count} 条规则";
            _status.color = DisasterEventSystem.Enabled ? UIVisualTheme.Accent : UIVisualTheme.Muted;

            if (_toggleBtn != null)
                _toggleBtn.GetComponentInChildren<Text>().text = DisasterEventSystem.Enabled ? "暂停灾害事件系统" : "启用灾害事件系统";

            var logs = DisasterEventSystem.Logs;
            if (logs.Count > 0)
            {
                var latest = logs[0];
                int yr = Mathf.FloorToInt(latest.gameTime / DisasterEventSystem.GameSecondsPerYear);
                _lastLog.text = $"最近：第{yr}年 {latest.disasterLabel}";
            }
            else
            {
                _lastLog.text = rules.Count == 0 ? "点击下方按钮添加自动灾害规则" : "等待条件满足触发灾害…";
            }
        }
    }
}
