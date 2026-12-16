using System;
using System.IO;
using UnityEngine;

namespace DarwinPark.UI
{
    /// <summary>
    /// ★ 新增：设置面板中的“长时压测”子页面，允许玩家在游戏内一键启动/停止 15/30/60/90 分钟性能与生态演替检测。
    /// </summary>
    public sealed class SoakTestSettingsPage
    {
        private static readonly int[] DurationPresets = { 15, 30, 60, 90, 120 };
        private int _selectedMinutes = 120;
        private bool _seedTo1000 = true;

        public void Draw(WorldSessionManager session, Action onStartCloseMenu)
        {
            var runner = RuntimeSoakTestRunner.Instance;
            GUILayout.Label("长时性能与生态基因压测", RuntimeMenuTheme.Muted);
            GUILayout.Label("每 3 分钟自动记录 FPS、1% Low、GC、托管堆、生态位、基因多样性、个体体型/世代与资源腐解，结束后自动生成 Markdown 报告。",
                new GUIStyle(RuntimeMenuTheme.Muted) { wordWrap = true });

            GUILayout.Space(8);
            GUILayout.Label("测试时长");
            GUILayout.BeginHorizontal();
            for (int i = 0; i < DurationPresets.Length; i++)
            {
                int mins = DurationPresets[i];
                bool selected = _selectedMinutes == mins;
                if (GUILayout.Button($"{mins} 分钟", selected ? RuntimeMenuTheme.Primary : GUI.skin.button, GUILayout.Height(32)))
                    _selectedMinutes = mins;
            }
            GUILayout.EndHorizontal();

            GUILayout.Space(6);
            GUILayout.BeginHorizontal();
            GUILayout.Label("自动补足 1000 初始生态实体");
            GUILayout.FlexibleSpace();
            if (GUILayout.Button(_seedTo1000 ? "●  开" : "○  关", _seedTo1000 ? RuntimeMenuTheme.Primary : GUI.skin.button, GUILayout.Width(80), GUILayout.Height(28)))
                _seedTo1000 = !_seedTo1000;
            GUILayout.EndHorizontal();
            GUILayout.Label("开启后按 80% 生产者（含树木）/ 16% 消费者（含卵生/免疫）/ 2% 分解者 / 2% 微生物补足；关闭则直接监测当前世界。",
                new GUIStyle(RuntimeMenuTheme.Muted) { wordWrap = true });

            GUILayout.Space(10);
            bool running = runner != null && runner.IsRunning;
            if (!running)
            {
                if (RuntimeMenuTheme.Button($"开始 {_selectedMinutes} 分钟长时压测", null, true, 38))
                {
                    if (runner != null)
                        runner.StartTest(session, _selectedMinutes, 3, _seedTo1000, onStartCloseMenu);
                }
            }
            else
            {
                if (RuntimeMenuTheme.Button("停止当前压测并保存报告", null, false, 38))
                    runner.StopTest();
            }

            GUILayout.Space(10);
            GUILayout.Label("当前状态", RuntimeMenuTheme.Muted);
            GUILayout.Label(runner != null ? runner.LastStatus : "压测模块未初始化",
                new GUIStyle(GUI.skin.label) { wordWrap = true });

            if (runner != null && !string.IsNullOrEmpty(runner.LastReportDir))
            {
                GUILayout.Space(4);
                GUILayout.Label("报告目录：" + runner.LastReportDir, new GUIStyle(RuntimeMenuTheme.Muted) { wordWrap = true });
                if (Directory.Exists(runner.LastReportDir) && RuntimeMenuTheme.Button("打开报告目录", null, false, 30))
                    Application.OpenURL("file:///" + runner.LastReportDir.Replace('\\', '/'));
            }
        }
    }
}
