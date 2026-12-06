#if TOOLS
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Godot;

namespace OpenCommonwealth;

public static class OcToolRegistry
{
    private static readonly List<IOcTool> Manual = new();

    public static event Action? Changed;

    public static void Register(IOcTool tool)
    {
        if (tool == null || Manual.Contains(tool)) return;
        Manual.Add(tool);
        Changed?.Invoke();
    }

    public static void Unregister(IOcTool tool)
    {
        if (tool != null && Manual.Remove(tool)) Changed?.Invoke();
    }

    public static List<IOcTool> All()
    {
        var tools = new List<IOcTool>(Discover());
        tools.AddRange(Manual);

        return tools
            .Where(SafeIsAvailable)
            .OrderBy(t => CategoryRank(tools, t.Category))
            .ThenBy(t => t.Order)
            .ThenBy(t => t.Title, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // Categories sort by their lowest Order rather than alphabetically, so a dev controls section
    // placement with the same number that orders the tool itself.
    private static int CategoryRank(List<IOcTool> tools, string category)
    {
        var lowest = int.MaxValue;
        foreach (var tool in tools)
        {
            if (tool.Category == category && tool.Order < lowest) lowest = tool.Order;
        }
        return lowest;
    }

    private static IEnumerable<IOcTool> Discover()
    {
        Type[] types;
        try
        {
            types = typeof(OcToolRegistry).Assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            types = ex.Types.Where(t => t != null).ToArray()!;
        }

        foreach (var type in types)
        {
            if (type.IsAbstract || type.IsInterface) continue;
            if (!typeof(IOcTool).IsAssignableFrom(type)) continue;
            if (type.GetConstructor(Type.EmptyTypes) == null) continue;

            IOcTool? tool = null;
            try
            {
                tool = (IOcTool?)Activator.CreateInstance(type);
            }
            catch (Exception ex)
            {
                GD.PushWarning($"OC Tools: skipped {type.Name}, it threw while being created: {ex.Message}");
            }

            if (tool != null) yield return tool;
        }
    }

    private static bool SafeIsAvailable(IOcTool tool)
    {
        try
        {
            return tool.IsAvailable;
        }
        catch (Exception ex)
        {
            GD.PushWarning($"OC Tools: {tool.Title} threw from IsAvailable, hiding it: {ex.Message}");
            return false;
        }
    }
}
#endif
