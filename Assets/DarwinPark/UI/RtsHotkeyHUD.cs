using System;
using System.Collections.Generic;
using DarwinPark.Core;
using DarwinPark.Entities;
using DarwinPark.Entities.Ecology;
using UnityEngine;

namespace DarwinPark.UI
{
    /// <summary>
    /// ★ 新增：生存模式 RTS 专属辅助 HUD：
    /// 1) 屏幕右下角精简圆形键帽操作提示列（与 PossessionHotkeyHUD 完全统一视觉风格，自动避让底部控制栏）；
    /// 2) 视野内本种群成员翠绿高亮光环、已选中成员青绿双圈、交战敌对种群成员暗红警戒标。
    /// </summary>
    public sealed class RtsHotkeyHUD : MonoBehaviour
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
        private const float RowWidth = 114f;
        private const float RowHeight = 26f;
        private const float RowGap = 4f;
        private const float CircleSize = 26f;

        private readonly List<HotkeyEntry> _entries = new(8);
        private readonly HashSet<DarwinEntity> _selectedSet = new();
        private readonly List<(DarwinEntity entity, bool isOwn)> _highlightScratch = new(64);

        private Texture2D _circleNormalTex;
        private Texture2D _circleActiveTex;
        private Texture2D _circleDimTex;
        private Texture2D _memberRingTex;
        private Texture2D _selectedRingTex;
        private Texture2D _enemyRingTex;

        private GUIStyle _labelStyle;
        private GUIStyle _labelDimStyle;
        private GUIStyle _labelShadowStyle;
        private GUIStyle _keyStyle;
        private GUIStyle _keySmallStyle;
        private GUIStyle _keyActiveStyle;
        private GUIStyle _keySmallActiveStyle;
        private GUIStyle _badgeStyle;

        private SimulationControlPanel _bottomBar;

        private void OnDestroy()
        {
            DestroyTex(ref _circleNormalTex);
            DestroyTex(ref _circleActiveTex);
            DestroyTex(ref _circleDimTex);
            DestroyTex(ref _memberRingTex);
            DestroyTex(ref _selectedRingTex);
            DestroyTex(ref _enemyRingTex);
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
                new Color(0.28f, 0.68f, 0.72f, 0.90f), 0.78f);
            _circleActiveTex = BuildCircleTexture(
                new Color(0.08f, 0.28f, 0.26f, 0.94f),
                new Color(0.306f, 0.898f, 0.710f, 1f), 0.78f);
            _circleDimTex = BuildCircleTexture(
                new Color(0.045f, 0.10f, 0.13f, 0.58f),
                new Color(0.24f, 0.40f, 0.45f, 0.48f), 0.78f);

            // 空心高亮光环纹理（本种群成员 / 已选中 / 交战敌对）
            _memberRingTex = BuildCircleTexture(
                new Color(0.18f, 0.84f, 0.58f, 0.14f),
                new Color(0.20f, 0.88f, 0.60f, 0.92f), 0.76f);
            _selectedRingTex = BuildCircleTexture(
                new Color(0.20f, 0.96f, 0.82f, 0.24f),
                new Color(0.32f, 1f, 0.85f, 1f), 0.70f);
            _enemyRingTex = BuildCircleTexture(
                new Color(0.92f, 0.24f, 0.22f, 0.16f),
                new Color(1f, 0.34f, 0.30f, 0.92f), 0.76f);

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

            _badgeStyle = new GUIStyle(GUI.skin.label)
            {
                fontSize = 11,
                fontStyle = FontStyle.Bold,
                alignment = TextAnchor.MiddleCenter
            };
        }

        private static Texture2D BuildCircleTexture(Color fill, Color border, float innerFactor)
        {
            const int size = 64;
            var tex = new Texture2D(size, size, TextureFormat.RGBA32, false)
            {
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp
            };
            float half = (size - 1) * 0.5f;
            float outerR = half - 1f;
            float innerR = outerR * innerFactor;
            var pixels = new Color[size * size];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float dx = x - half;
                    float dy = y - half;
                    float dist = Mathf.Sqrt(dx * dx + dy * dy);
                    if (dist > outerR + 1f)
                        pixels[y * size + x] = Color.clear;
                    else if (dist >= innerR)
                    {
                        float aa = 1f - Mathf.Clamp01(dist - outerR);
                        var c = border;
                        c.a *= aa;
                        pixels[y * size + x] = c;
                    }
                    else
                        pixels[y * size + x] = fill;
                }
            }
            tex.SetPixels(pixels);
            tex.Apply(false, true);
            return tex;
        }

        private void OnGUI()
        {
            if (!WorldAuthority.RtsMode || !WorldRuntimeGate.Ready || WorldRuntimeGate.Loading || GameInputGate.Blocked || WorldRuntimeGate.Recording)
                return;

            EnsureStyles();
            GUI.depth = -150;

            DrawPopulationHighlights();
            DrawRtsHotkeyColumn();
        }

        private void DrawPopulationHighlights()
        {
            var cam = Camera.main;
            if (cam == null) return;

            var rts = RtsSelectionInput.Instance;
            _selectedSet.Clear();
            if (rts != null)
            {
                var sel = rts.Selected;
                for (int i = 0; i < sel.Count; i++)
                    if (sel[i] != null) _selectedSet.Add(sel[i]);
            }

            string playerGroupId = PopulationDiplomacyManager.GetPlayerPopulationGroupId();
            var primary = PlayerLineageTracker.FindAliveEntity(PlayerLineageTracker.PrimaryEntityHexId);

            // 若当前为独居个体（未入种群），仅高亮主控个体并在顶栏提示
            if (string.IsNullOrEmpty(playerGroupId))
            {
                if (primary != null && EcologyQueries.Alive(primary))
                    DrawEntityRing(cam, primary, _selectedSet.Contains(primary) ? _selectedRingTex : _memberRingTex, 26f, null, Color.white);
                if (WorldAuthority.IsSurvival)
                {
                    var tipRect = new Rect((Screen.width - 380f) * 0.5f, 14f, 380f, 26f);
                    GUI.Box(tipRect, "当前为独居个体，进化并形成种群后可 RTS 指挥全种群成员");
                }
                return;
            }

            // 通过公开接口读取本种群与交战敌对种群成员（高效无全图扫描）
            PopulationDiplomacyManager.CollectHighlightMembers(playerGroupId, _highlightScratch);
            var planetCollider = EcologyQueries.Planet?.GetComponent<MeshCollider>();
            for (int i = 0; i < _highlightScratch.Count; i++)
            {
                var (entity, isOwn) = _highlightScratch[i];
                if (entity == null || !EcologyQueries.Alive(entity)) continue;

                Vector3 worldPos = entity.transform.position;
                Vector3 sp = cam.WorldToScreenPoint(worldPos);
                if (sp.z <= 0f || sp.x < -30f || sp.x > Screen.width + 30f || sp.y < -30f || sp.y > Screen.height + 30f)
                    continue;

                // 剔除星球背面遮挡的个体
                if (planetCollider != null)
                {
                    Vector3 delta = worldPos - cam.transform.position;
                    float dist = delta.magnitude;
                    if (planetCollider.Raycast(new Ray(cam.transform.position, delta / Mathf.Max(0.001f, dist)), out var hit, dist) && hit.distance < dist - 1f)
                        continue;
                }

                float radius = Mathf.Clamp(340f / Mathf.Max(6f, sp.z), 18f, 44f);
                if (isOwn)
                {
                    bool sel = _selectedSet.Contains(entity);
                    DrawScreenRing(sp, sel ? _selectedRingTex : _memberRingTex, sel ? radius * 1.18f : radius, null, Color.white);
                }
                else
                {
                    DrawScreenRing(sp, _enemyRingTex, radius, "⚔", new Color(1f, 0.36f, 0.30f, 1f));
                }
            }
        }

        private void DrawEntityRing(Camera cam, DarwinEntity entity, Texture2D tex, float radius, string badge, Color badgeColor)
        {
            Vector3 sp = cam.WorldToScreenPoint(entity.transform.position);
            if (sp.z <= 0f) return;
            DrawScreenRing(sp, tex, radius, badge, badgeColor);
        }

        private void DrawScreenRing(Vector3 screenPos, Texture2D tex, float size, string badge, Color badgeColor)
        {
            float sx = screenPos.x - size * 0.5f;
            float sy = Screen.height - screenPos.y - size * 0.5f;
            GUI.DrawTexture(new Rect(sx, sy, size, size), tex);
            if (!string.IsNullOrEmpty(badge))
            {
                Color old = GUI.color;
                GUI.color = badgeColor;
                GUI.Label(new Rect(screenPos.x - 10f, sy - 14f, 20f, 16f), badge, _badgeStyle);
                GUI.color = old;
            }
        }

        private void DrawRtsHotkeyColumn()
        {
            var rts = RtsSelectionInput.Instance;
            int selCount = rts != null ? rts.Selected.Count : 0;
            bool hasSel = selCount > 0;
            bool shiftHeld = Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift);
            string rtsKey = ControlBindings.Display(ControlAction.Rts);

            _entries.Clear();
            _entries.Add(new HotkeyEntry { KeyText = "左键", ActionText = "框选本种群", Highlighted = Input.GetMouseButton(0), Available = true });
            _entries.Add(new HotkeyEntry { KeyText = "Shift", ActionText = "加选成员", Highlighted = shiftHeld, Available = true });
            _entries.Add(new HotkeyEntry { KeyText = "右键", ActionText = "移动 / 攻击", Highlighted = hasSel && Input.GetMouseButton(1), Available = hasSel });
            _entries.Add(new HotkeyEntry { KeyText = "中键", ActionText = "旋转视角", Highlighted = Input.GetMouseButton(2), Available = true });
            _entries.Add(new HotkeyEntry { KeyText = "滚轮", ActionText = "缩放镜头", Highlighted = false, Available = true });
            _entries.Add(new HotkeyEntry { KeyText = "G", ActionText = "基因树图鉴", Highlighted = false, Available = true });
            _entries.Add(new HotkeyEntry { KeyText = rtsKey, ActionText = "返回操控", Highlighted = false, Available = true });

            if (_bottomBar == null) _bottomBar = FindFirstObjectByType<SimulationControlPanel>();
            float bottomLimit = Screen.height - BottomMarginNoBar;
            if (_bottomBar != null && _bottomBar.TryGetScreenRect(out var barRect))
                bottomLimit = Screen.height - barRect.yMax - BottomGapAboveBar;

            float totalH = _entries.Count * RowHeight + (_entries.Count - 1) * RowGap;
            float x = Screen.width - RightMargin - RowWidth;
            float y = Mathf.Max(80f, bottomLimit - totalH);

            for (int i = 0; i < _entries.Count; i++)
            {
                var e = _entries[i];
                float rowY = y + i * (RowHeight + RowGap);
                var circleRect = new Rect(x, rowY, CircleSize, CircleSize);
                var tex = !e.Available ? _circleDimTex : (e.Highlighted ? _circleActiveTex : _circleNormalTex);
                GUI.DrawTexture(circleRect, tex);

                bool small = e.KeyText.Length > 2;
                var kStyle = e.Highlighted
                    ? (small ? _keySmallActiveStyle : _keyActiveStyle)
                    : (small ? _keySmallStyle : _keyStyle);
                GUI.Label(circleRect, e.KeyText, kStyle);

                var textRect = new Rect(circleRect.xMax + 6f, rowY, RowWidth - CircleSize - 6f, RowHeight);
                GUI.Label(new Rect(textRect.x + 1f, textRect.y + 1f, textRect.width, textRect.height), e.ActionText, _labelShadowStyle);
                GUI.Label(textRect, e.ActionText, e.Available ? _labelStyle : _labelDimStyle);
            }
        }
    }
}
