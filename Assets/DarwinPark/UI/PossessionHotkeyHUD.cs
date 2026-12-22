using System.Collections.Generic;
using DarwinPark.Core;
using DarwinPark.Entities;
using DarwinPark.Entities.Ecology;
using UnityEngine;

namespace DarwinPark.UI
{
    /// <summary>
    /// ★ 新增：控制模式（第一人称实体操控）下屏幕右下角精简快捷键提示列。
    /// 圆形外框内显示实时快捷键，右侧紧跟文字说明；自动避让底部控制栏。
    /// </summary>
    public sealed class PossessionHotkeyHUD : MonoBehaviour
    {
        private struct HotkeyEntry
        {
            public string KeyText;
            public string ActionText;
            public bool Highlighted;
            public bool Available;
        }

        private const float RightMargin = 14f;
        private const float BottomGapAboveBar = 12f;
        private const float BottomMarginNoBar = 14f;
        private const float RowWidth = 104f;
        private const float RowHeight = 26f;
        private const float RowGap = 4f;
        private const float CircleSize = 26f;

        private readonly List<HotkeyEntry> _entries = new(8);

        private Texture2D _circleNormalTex;
        private Texture2D _circleActiveTex;
        private Texture2D _circleDimTex;

        private GUIStyle _labelStyle;
        private GUIStyle _labelDimStyle;
        private GUIStyle _labelShadowStyle;
        private GUIStyle _keyStyle;
        private GUIStyle _keySmallStyle;
        private GUIStyle _keyActiveStyle;
        private GUIStyle _keySmallActiveStyle;

        private SimulationControlPanel _bottomBar;
        private SimulationClock _clock;
        private EntityPossessionInput _possessionInput;

        private void Awake()
        {
            _possessionInput = GetComponent<EntityPossessionInput>();
        }

        private void OnDestroy()
        {
            DestroyTex(ref _circleNormalTex);
            DestroyTex(ref _circleActiveTex);
            DestroyTex(ref _circleDimTex);
        }

        private static void DestroyTex(ref Texture2D tex)
        {
            if (tex != null) { Destroy(tex); tex = null; }
        }

        private void EnsureStyles()
        {
            if (_circleNormalTex != null) return;

            _circleNormalTex = BuildCircleTexture(
                new Color(0.045f, 0.125f, 0.165f, 0.86f),
                new Color(0.28f, 0.68f, 0.72f, 0.90f));
            _circleActiveTex = BuildCircleTexture(
                new Color(0.08f, 0.28f, 0.26f, 0.94f),
                new Color(0.306f, 0.898f, 0.710f, 1f));
            _circleDimTex = BuildCircleTexture(
                new Color(0.045f, 0.10f, 0.13f, 0.58f),
                new Color(0.24f, 0.40f, 0.45f, 0.48f));

            _labelStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                alignment = TextAnchor.MiddleLeft,
                padding = new RectOffset(0, 0, 0, 0),
                clipping = TextClipping.Clip
            };
            _labelStyle.normal.textColor = new Color(0.90f, 0.97f, 0.98f, 0.96f);

            _labelDimStyle = new GUIStyle(_labelStyle);
            _labelDimStyle.normal.textColor = new Color(0.60f, 0.70f, 0.74f, 0.58f);

            _labelShadowStyle = new GUIStyle(_labelStyle);
            _labelShadowStyle.normal.textColor = new Color(0f, 0f, 0f, 0.72f);

            _keyStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 10,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter,
                padding = new RectOffset(0, 0, 0, 0),
                clipping = TextClipping.Clip
            };
            _keyStyle.normal.textColor = new Color(0.84f, 0.97f, 0.95f, 0.98f);

            _keySmallStyle = new GUIStyle(_keyStyle) { fontSize = 8 };

            _keyActiveStyle = new GUIStyle(_keyStyle);
            _keyActiveStyle.normal.textColor = new Color(0.306f, 0.898f, 0.710f, 1f);

            _keySmallActiveStyle = new GUIStyle(_keyActiveStyle) { fontSize = 8 };
        }

        private static Texture2D BuildCircleTexture(Color fill, Color border)
        {
            const int size = 64;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            var pixels = new Color32[size * size];
            float half = (size - 1) * 0.5f;
            float outerR = size * 0.47f;
            float borderThickness = 3.2f;
            float innerR = outerR - borderThickness;

            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = x - half;
                    float dy = y - half;
                    float r = Mathf.Sqrt(dx * dx + dy * dy);
                    float outerAlpha = Mathf.Clamp01(outerR - r + 1.0f);
                    if (outerAlpha <= 0.001f)
                    {
                        pixels[y * size + x] = new Color32(0, 0, 0, 0);
                        continue;
                    }
                    float borderBlend = Mathf.Clamp01(r - innerR + 0.5f);
                    Color c = Color.Lerp(fill, border, borderBlend);
                    c.a *= outerAlpha;
                    pixels[y * size + x] = c;
                }
            }
            tex.SetPixels32(pixels);
            tex.Apply(false, true);
            return tex;
        }

        private static string ShortKey(ControlAction action)
        {
            string raw = ControlBindings.Display(action);
            return raw switch
            {
                "鼠标左键" => "左键",
                "鼠标右键" => "右键",
                "鼠标中键" => "中键",
                "LeftAlt" or "RightAlt" => "Alt",
                "LeftShift" or "RightShift" => "Shift",
                "LeftControl" or "RightControl" => "Ctrl",
                _ => raw
            };
        }

        private static string BuildMoveKeyText()
        {
            string f = ShortKey(ControlAction.Forward);
            string l = ShortKey(ControlAction.Left);
            string b = ShortKey(ControlAction.Back);
            string r = ShortKey(ControlAction.Right);
            if (f.Length == 1 && l.Length == 1 && b.Length == 1 && r.Length == 1)
                return f + l + b + r;
            return $"{f}/{b}";
        }

        private void RebuildEntries(DarwinEntity target)
        {
            _entries.Clear();
            var manual = target.GetComponent<EntityManualControl>();
            bool canMove = manual != null && manual.CanMove;
            bool hasEnergyBlock = target.GetComponent<EnergyBlockMetabolism>() != null;
            bool running = _clock == null || _clock.IsRunning;

            bool moveHeld = ControlBindings.Held(ControlAction.Forward)
                || ControlBindings.Held(ControlAction.Back)
                || ControlBindings.Held(ControlAction.Left)
                || ControlBindings.Held(ControlAction.Right);
            bool jumpHeld = ControlBindings.Held(ControlAction.Jump);
            bool attackHeld = ControlBindings.Held(ControlAction.Attack);
            bool reproHeld = Input.GetKey(KeyCode.F);
            bool energyHeld = ControlBindings.Held(ControlAction.ReleaseEnergy);
            bool cursorHeld = ControlBindings.Held(ControlAction.ReleaseCursor)
                || (_possessionInput != null && _possessionInput.CursorReleased);

            _entries.Add(new HotkeyEntry { KeyText = BuildMoveKeyText(), ActionText = "移动", Highlighted = moveHeld && canMove, Available = canMove });
            _entries.Add(new HotkeyEntry { KeyText = ShortKey(ControlAction.Jump), ActionText = "跳跃", Highlighted = jumpHeld && canMove, Available = canMove });
            _entries.Add(new HotkeyEntry { KeyText = ShortKey(ControlAction.Attack), ActionText = "攻击", Highlighted = attackHeld && canMove, Available = canMove });
            _entries.Add(new HotkeyEntry { KeyText = "F", ActionText = "繁殖", Highlighted = reproHeld, Available = true });
            _entries.Add(new HotkeyEntry { KeyText = "C", ActionText = "休整蓄力", Highlighted = PlayerIdleActions.IsResting(target), Available = true });
            _entries.Add(new HotkeyEntry { KeyText = "X", ActionText = "生态感知", Highlighted = Input.GetKey(KeyCode.X), Available = true });
            _entries.Add(new HotkeyEntry { KeyText = "V", ActionText = "族群呼唤", Highlighted = Input.GetKey(KeyCode.V), Available = true });
            _entries.Add(new HotkeyEntry { KeyText = "E", ActionText = "实体状态", Highlighted = Input.GetKey(KeyCode.E), Available = true });
            _entries.Add(new HotkeyEntry { KeyText = ShortKey(ControlAction.ReleaseEnergy), ActionText = "吐出能量", Highlighted = energyHeld && hasEnergyBlock, Available = hasEnergyBlock });
            _entries.Add(new HotkeyEntry { KeyText = ShortKey(ControlAction.ReleaseCursor), ActionText = "按住显鼠", Highlighted = cursorHeld, Available = true });
            _entries.Add(new HotkeyEntry { KeyText = ShortKey(ControlAction.Pause), ActionText = running ? "暂停时间" : "继续时间", Highlighted = !running, Available = WorldAuthority.CanEdit });
            _entries.Add(new HotkeyEntry { KeyText = ShortKey(ControlAction.ExitView), ActionText = "退出控制", Highlighted = false, Available = true });
        }

        private float ResolveBottomEdgeGuiY()
        {
            if (_bottomBar == null) _bottomBar = FindFirstObjectByType<SimulationControlPanel>();
            if (_bottomBar != null && _bottomBar.TryGetScreenRect(out var barRect) && barRect.height > 4f)
            {
                float barTopGuiY = Screen.height - barRect.yMax;
                return Mathf.Clamp(barTopGuiY - BottomGapAboveBar, 80f, Screen.height - BottomMarginNoBar);
            }
            return Screen.height - BottomMarginNoBar;
        }

        private void OnGUI()
        {
            var view = EntityViewController.Instance;
            if (view == null || view.Target == null) return;
            if (GameInputGate.Blocked || !WorldRuntimeGate.Ready || WorldRuntimeGate.Loading) return;

            if (_clock == null) ServiceLocator.TryGet(out _clock);
            EnsureStyles();
            RebuildEntries(view.Target);

            int count = _entries.Count;
            if (count == 0) return;

            float totalHeight = count * RowHeight + (count - 1) * RowGap;
            float bottomY = ResolveBottomEdgeGuiY();
            float startY = Mathf.Max(12f, bottomY - totalHeight);
            float startX = Screen.width - RightMargin - RowWidth;

            Color prevColor = GUI.color;
            for (int i = 0; i < count; i++)
            {
                var entry = _entries[i];
                float y = startY + i * (RowHeight + RowGap);

                // 左侧圆形快捷键外框
                var circleRect = new Rect(startX, y + (RowHeight - CircleSize) * 0.5f, CircleSize, CircleSize);
                Texture2D circleTex = entry.Highlighted ? _circleActiveTex : (entry.Available ? _circleNormalTex : _circleDimTex);
                GUI.DrawTexture(circleRect, circleTex, ScaleMode.ScaleToFit, true);

                bool smallKey = entry.KeyText.Length >= 3;
                GUIStyle keyStyle = entry.Highlighted
                    ? (smallKey ? _keySmallActiveStyle : _keyActiveStyle)
                    : (smallKey ? _keySmallStyle : _keyStyle);
                GUI.color = entry.Available ? Color.white : new Color(1f, 1f, 1f, 0.55f);
                GUI.Label(circleRect, entry.KeyText, keyStyle);
                GUI.color = prevColor;

                // 右侧文字说明（带轻微阴影确保亮色背景可读）
                var textRect = new Rect(circleRect.xMax + 7f, y, RowWidth - CircleSize - 7f, RowHeight);
                GUI.Label(new Rect(textRect.x + 1f, textRect.y + 1f, textRect.width, textRect.height), entry.ActionText, _labelShadowStyle);
                GUI.Label(textRect, entry.ActionText, entry.Available ? _labelStyle : _labelDimStyle);
            }
            GUI.color = prevColor;
        }
    }
}
