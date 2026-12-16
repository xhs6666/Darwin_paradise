using DarwinPark.Core;
using DarwinPark.Entities;
using DarwinPark.Entities.Vitals;
using UnityEngine;

namespace DarwinPark.UI
{
    /// <summary>
    /// ★ 新增：水中体力条 HUD。
    /// 当玩家附身操控或当前选中的实体处于水中或水中体力未满时，在屏幕下方居中淡入显示水中体力条；
    /// 体力低于 25% 闪烁红色警示，归零切换“力竭 · 无法游泳（溺水中）”。
    /// </summary>
    public sealed class WaterStaminaBarHUD : MonoBehaviour
    {
        private GeneInspectorUI _inspector;
        private float _nextLookup;
        private GUIStyle _labelStyle;

        private DarwinEntity ResolveTarget()
        {
            var controlled = EntityViewController.Instance != null ? EntityViewController.Instance.Target : null;
            if (controlled != null) return controlled;

            if (_inspector == null && Time.unscaledTime >= _nextLookup)
            {
                _nextLookup = Time.unscaledTime + 2f;
                _inspector = FindFirstObjectByType<GeneInspectorUI>();
            }
            return _inspector != null ? _inspector.CurrentEntity : null;
        }

        private void OnGUI()
        {
            if (!WorldRuntimeGate.Ready || WorldRuntimeGate.Loading) return;
            var target = ResolveTarget();
            if (target == null) return;

            var stamina = OptionalComponent.Read<EntityWaterStamina>(target);
            if (stamina == null || !stamina.ShouldShowBar) return;

            if (_labelStyle == null)
            {
                _labelStyle = new GUIStyle(GUI.skin.label)
                {
                    alignment = TextAnchor.MiddleCenter,
                    fontSize = 12,
                    fontStyle = FontStyle.Bold
                };
            }

            float w = 260f, h = 24f;
            float x = (Screen.width - w) * 0.5f;
            float y = Screen.height - 96f;

            var bgRect = new Rect(x, y, w, h);
            var prev = GUI.color;
            GUI.color = new Color(0.06f, 0.10f, 0.16f, 0.84f);
            GUI.DrawTexture(bgRect, Texture2D.whiteTexture);

            float ratio = stamina.Ratio;
            Color fillColor;
            string text;
            if (stamina.IsExhausted)
            {
                float pulse = 0.65f + 0.35f * Mathf.Sin(Time.unscaledTime * 8f);
                fillColor = new Color(0.92f, 0.22f, 0.22f, pulse);
                text = "力竭 · 无法游泳（溺水中）";
            }
            else if (ratio < 0.25f)
            {
                float pulse = 0.65f + 0.35f * Mathf.Sin(Time.unscaledTime * 6f);
                fillColor = new Color(0.95f, 0.42f, 0.20f, pulse);
                text = $"水中体力危急 {Mathf.RoundToInt(ratio * 100f)}%";
            }
            else
            {
                fillColor = new Color(0.18f, 0.78f, 0.94f, 0.92f);
                text = $"水中体力 {Mathf.RoundToInt(ratio * 100f)}% ({stamina.Stamina:F0}/{stamina.MaxStamina:F0}s)";
            }

            GUI.color = fillColor;
            float fillW = stamina.IsExhausted ? w - 4f : Mathf.Max(0f, (w - 4f) * ratio);
            GUI.DrawTexture(new Rect(x + 2f, y + 2f, fillW, h - 4f), Texture2D.whiteTexture);

            GUI.color = Color.white;
            GUI.Label(bgRect, text, _labelStyle);
            GUI.color = prev;
        }
    }
}
