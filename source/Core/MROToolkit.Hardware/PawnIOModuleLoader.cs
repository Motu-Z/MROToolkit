using System;
using System.IO;
using MROToolkit;

namespace MROToolkit.Hardware;

/// <summary>
/// PawnIO 模块从安装目录 PawnIO\ 读取，不再内嵌进 MROToolkit.Core.dll。
/// 这样 Core 不再包含“托管程序集里藏驱动模块”的形态。
/// </summary>
internal static class PawnIOModuleLoader
{
    internal static Stream? Open(string fileName)
    {
        try
        {
            string baseDir = AppContext.BaseDirectory;
            string[] directories =
            {
                Path.Combine(baseDir, "PawnIO"),
                baseDir,
                Path.Combine(baseDir, "Modules"),
                Path.Combine(baseDir, "..", "PawnIO")
            };
            // 仅替换 DLL 升级时，安装目录可能仍使用旧模块名。
            const string prefix = "MROToolkit.";
            string[] names = fileName.StartsWith(prefix, StringComparison.Ordinal)
                ? new[] { fileName, "LMechrevo." + fileName[prefix.Length..] }
                : new[] { fileName };
            foreach (string name in names)
            {
                foreach (string directory in directories)
                {
                    string path = Path.Combine(directory, name);
                    if (File.Exists(path))
                    {
                        return File.OpenRead(path);
                    }
                }
            }
            Logger.WriteLine("[pawnio] 模块文件未找到：" + fileName + "（已找：" + string.Join(" | ", directories) + "）");
        }
        catch (Exception ex)
        {
            Logger.WriteLine("[pawnio] 读取外部模块失败：" + fileName + " · " + ex.Message);
        }
        return null;
    }
}
