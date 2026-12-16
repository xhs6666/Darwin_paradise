using System;
using System.Globalization;
using System.Linq;
using DarwinPark.Core;
using DarwinPark.Entities.Ecology;
using UnityEngine;
using UnityEngine.UI;

namespace DarwinPark.UI
{
    // ★ 新增：世界资源（无主尸体/掉落果实）240 软上限作为独立规则页，支持开关与阈值配置。
    public sealed class ResourceSoftCapRulePage
    {
        private readonly RectTransform _card;
        private readonly InputField _fraction, _period;
        private readonly Button _toggle;
        private readonly Text _hint;
        private bool _enabled, _dirty;
        private string _capText = "240";

        public bool Selected { get; set; }

        public ResourceSoftCapRulePage(RectTransform card, InputField fraction, InputField period, Button toggle, Text hint)
        {
            _card = card;
            _fraction = fraction;
            _period = period;
            _toggle = toggle;
            _hint = hint;
        }

        public void Sync(GameplayTuning tuning)
        {
            _enabled = tuning.resourceSoftCapEnabled;
            _capText = tuning.resourceSoftCap.ToString(CultureInfo.InvariantCulture);
            _dirty = false;
        }

        public void Stash()
        {
            if (Selected) _capText = _fraction.text;
        }

        public void InputChanged()
        {
            if (Selected) _dirty = true;
        }

        public void Toggle()
        {
            Stash();
            _enabled = !_enabled;
            _dirty = true;
            Render();
        }

        public string Edit(string text)
        {
            if (!_dirty) return text;
            if (!int.TryParse(_capText?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int cap) || cap < 1 || cap > 100000)
                throw new FormatException("资源软上限须为 1 到 100000 的整数");
            return ResourceSoftCapRuleEdits.Edit(text, _enabled, cap);
        }

        public string Status => _enabled
            ? $"当前资源 {ColonyResource.All.Count()}/{GameplayTuning.Current.resourceSoftCap} · 已腐解 {CorpseDecaySystem.DecayedCount}"
            : $"软上限已关闭 · 当前资源 {ColonyResource.All.Count()} · 自然腐解 {CorpseDecaySystem.DecayedCount}";

        public void Render()
        {
            var rect = (RectTransform)_toggle.transform;
            rect.anchoredPosition = new Vector2(10, -25);
            rect.sizeDelta = new Vector2(240, 23);
            _toggle.GetComponentInChildren<Text>().text = "资源软上限：" + (_enabled ? "开（默认）" : "关");
            Text("FractionLabel", "软上限");
            _fraction.gameObject.SetActive(true);
            _fraction.SetTextWithoutNotify(_capText);
            Text("FractionUnit", "个资源");
            Text("PeriodLabel", "机制");
            _period.gameObject.SetActive(false);
            _card.Find("PeriodUnit").gameObject.SetActive(false);
            _hint.gameObject.SetActive(true);
            _hint.text = _enabled ? "超额后按比例加速无主尸体与果实腐解" : "仅按基础速率自然腐败，不设软上限";
        }

        public void SetEditable(bool editable)
        {
            if (Selected) _fraction.interactable = editable && _enabled;
        }

        private void Text(string name, string value) => _card.Find(name).GetComponent<Text>().text = value;
    }
}
