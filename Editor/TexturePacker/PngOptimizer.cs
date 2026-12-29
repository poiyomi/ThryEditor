using System;
using System.Diagnostics;
using System.IO;
using Thry.ThryEditor.Helpers;
using UnityEditor;
using UnityEngine;

namespace Thry.ThryEditor.TexturePacker
{
    internal static class PngOptimizer
    {
        const string ToolGuid = "2890881ff43963543aeec93698887a19";

        static string ToolPath
        {
            get
            {
                string path = AssetDatabase.GUIDToAssetPath(ToolGuid);
                return string.IsNullOrEmpty(path) ? null : Path.GetFullPath(FileUtil.GetPhysicalPath(path));
            }
        }

        internal static bool IsAvailable => Application.platform == RuntimePlatform.WindowsEditor && File.Exists(ToolPath);

        // Cancelling or failing keeps the PNG as it was
        internal static byte[] Shrink(byte[] png)
        {
            if (!IsAvailable) return png;
            string file = Path.GetFullPath(FileUtil.GetUniqueTempPathInProject() + ".png");
            try
            {
                File.WriteAllBytes(file, png);
                var start = new ProcessStartInfo(ToolPath, $"-q -o 2 --strip safe \"{file}\"") { UseShellExecute = false, CreateNoWindow = true };
                using (var process = Process.Start(start))
                {
                    var watch = Stopwatch.StartNew();
                    while (!process.WaitForExit(50))
                    {
                        float progress = 1 - Mathf.Exp(-(float)watch.Elapsed.TotalSeconds / 4);
                        if (!EditorUtility.DisplayCancelableProgressBar("Texture Studio", "Making the PNG smaller. Cancel to save it as it is.", progress)) continue;
                        process.Kill();
                        process.WaitForExit();
                        return png;
                    }
                    if (process.ExitCode != 0) throw new IOException("oxipng exited with code " + process.ExitCode + ".");
                }
                byte[] smaller = File.ReadAllBytes(file);
                return smaller.Length > 0 && smaller.Length < png.Length ? smaller : png;
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException
                || exception is InvalidOperationException || exception is System.ComponentModel.Win32Exception)
            {
                ThryLogger.LogWarn("Texture Studio", "The PNG was saved without making it smaller. " + exception.Message);
                return png;
            }
            finally
            {
                EditorUtility.ClearProgressBar();
                if (File.Exists(file)) File.Delete(file);
            }
        }
    }
}
