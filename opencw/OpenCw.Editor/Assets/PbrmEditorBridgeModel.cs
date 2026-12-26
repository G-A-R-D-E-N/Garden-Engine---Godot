using System;
using System.Collections.Generic;
using System.IO;

namespace OpenCommonwealth.Editor.Assets;

public sealed record PbrmEditorLaunchPlan(
    bool IsAvailable,
    string? ExecutablePath,
    IReadOnlyList<string> Arguments,
    string StatusMessage);

/// <summary>
/// Pure C# bridge for locating Bungo's standalone PBRM Material Editor
/// (<c>opencw/addons/garden_engine_tools/tools/pbrm_editor</c>) and building
/// safe launch arguments for GUI editing or headless material conversion.
/// </summary>
public static class PbrmEditorBridgeModel
{
    private static readonly string[] CandidateRelativePaths =
    [
        "opencw/addons/garden_engine_tools/tools/pbrm_editor/build/Release/pbrm_editor.exe",
        "opencw/addons/garden_engine_tools/tools/pbrm_editor/build/pbrm_editor.exe",
        "opencw/addons/garden_engine_tools/tools/pbrm_editor/build/Release/FO4-PBR-Material-Editor.exe",
        "opencw/addons/garden_engine_tools/tools/pbrm_editor/build/FO4-PBR-Material-Editor.exe",
        "opencw/addons/garden_engine_tools/tools/pbrm_editor/build/pbrm_editor",
        "opencw/addons/garden_engine_tools/tools/pbrm_editor/build/FO4-PBR-Material-Editor",
    ];

    public static string? LocateExecutable(string? repoOrProjectRoot, string? overrideExecutablePath = null)
    {
        if (!string.IsNullOrWhiteSpace(overrideExecutablePath))
        {
            var trimmed = overrideExecutablePath.Trim();
            if (File.Exists(trimmed))
            {
                return Path.GetFullPath(trimmed);
            }
        }

        if (string.IsNullOrWhiteSpace(repoOrProjectRoot))
        {
            return null;
        }

        var normalizedRoot = Path.GetFullPath(repoOrProjectRoot.Trim());
        for (int i = 0; i < CandidateRelativePaths.Length; i++)
        {
            var candidate = Path.Combine(
                normalizedRoot,
                CandidateRelativePaths[i].Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        // Also check parent directory when repoOrProjectRoot points to opencw/
        var parent = Directory.GetParent(normalizedRoot);
        if (parent is not null)
        {
            for (int i = 0; i < CandidateRelativePaths.Length; i++)
            {
                var candidate = Path.Combine(
                    parent.FullName,
                    CandidateRelativePaths[i].Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    public static PbrmEditorLaunchPlan BuildGuiLaunchPlan(
        string? repoOrProjectRoot,
        string? materialPath,
        string? overrideExecutablePath = null)
    {
        var exe = LocateExecutable(repoOrProjectRoot, overrideExecutablePath);
        var args = new List<string>();
        if (!string.IsNullOrWhiteSpace(materialPath))
        {
            args.Add(materialPath.Trim());
        }

        if (exe is null)
        {
            return new PbrmEditorLaunchPlan(
                IsAvailable: false,
                ExecutablePath: null,
                Arguments: args,
                StatusMessage: "PBRM Material Editor binary not found yet. Build opencw/addons/garden_engine_tools/tools/pbrm_editor with CMake to enable one-click launch.");
        }

        var label = args.Count > 0 ? Path.GetFileName(args[0]) : "new material";
        return new PbrmEditorLaunchPlan(
            IsAvailable: true,
            ExecutablePath: exe,
            Arguments: args,
            StatusMessage: $"Ready to open '{label}' in PBRM Material Editor.");
    }
}
