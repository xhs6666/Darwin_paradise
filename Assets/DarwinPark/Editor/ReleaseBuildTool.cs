using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace DarwinPark.EditorTools
{
    /// <summary>
    /// ★ 新增：命令行一键发布 Windows 64 位非开发版 Player 构建入口。
    /// 支持 -buildOutput &lt;exePath&gt; 参数指定输出路径。
    /// </summary>
    public static class ReleaseBuildTool
    {
        public static void BuildWindows64()
        {
            string outputExe = ReadArg("-buildOutput");
            if (string.IsNullOrWhiteSpace(outputExe))
                outputExe = Path.GetFullPath("Builds/Windows/DarwinParadise.exe");

            string outputDir = Path.GetDirectoryName(outputExe);
            if (!string.IsNullOrEmpty(outputDir))
                Directory.CreateDirectory(outputDir);

            string[] scenes = EditorBuildSettings.scenes
                .Where(s => s.enabled && !string.IsNullOrWhiteSpace(s.path) && File.Exists(s.path))
                .Select(s => s.path)
                .ToArray();

            if (scenes.Length == 0)
            {
                Debug.LogError("[ReleaseBuild] 未找到有效的已启用构建场景");
                EditorApplication.Exit(2);
                return;
            }

            Debug.Log($"[ReleaseBuild] 开始构建 Windows64 -> {outputExe}（场景数={scenes.Length}）");
            var options = new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = outputExe,
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.None
            };

            BuildReport report = BuildPipeline.BuildPlayer(options);
            Debug.Log($"[ReleaseBuild] Result={report.summary.result}, Errors={report.summary.totalErrors}, Warnings={report.summary.totalWarnings}, Size={report.summary.totalSize}, Output={outputExe}");
            EditorApplication.Exit(report.summary.result == BuildResult.Succeeded && report.summary.totalErrors == 0 ? 0 : 1);
        }

        private static string ReadArg(string name)
        {
            string[] args = System.Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
            {
                if (string.Equals(args[i], name, StringComparison.OrdinalIgnoreCase))
                    return args[i + 1];
            }
            return null;
        }
    }
}
