using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace OpenCommonwealth.Services.Ui.Mcm;

/// <summary>
/// Parses Fallout 4 Mod Configuration Menu (v1/v2) <c>config.json</c> files and
/// UTF-16/UTF-8 tab-separated translation files into <see cref="McmModEntry"/> models.
/// </summary>
public static class McmConfigParser
{
    private static readonly JsonDocumentOptions JsonOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    /// <summary>
    /// Parses a Fallout 4 / MCM tab-separated translation string (<c>$Key\tValue</c> per line).
    /// </summary>
    public static IReadOnlyDictionary<string, string> ParseTranslations(string content)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrEmpty(content)) return map;

        using var reader = new StringReader(content);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var trimmed = line.TrimStart('\uFEFF', ' ', '\t');
            if (trimmed.Length == 0 || trimmed[0] == ';' || trimmed[0] == '#') continue;

            var tab = trimmed.IndexOf('\t');
            if (tab <= 0) continue;

            var key = trimmed[..tab].Trim();
            var val = trimmed[(tab + 1)..].TrimEnd('\r', '\n');
            if (key.Length > 0)
            {
                map[key] = val;
            }
        }

        return map;
    }

    /// <summary>
    /// Reads and parses a UTF-16 (LE/BE) or UTF-8 translation text file.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ParseTranslationsFile(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var bytes = File.ReadAllBytes(filePath);
        if (bytes.Length == 0) return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        Encoding encoding;
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            encoding = Encoding.Unicode;
        }
        else if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            encoding = Encoding.BigEndianUnicode;
        }
        else if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            encoding = Encoding.UTF8;
        }
        else
        {
            // Heuristic: if many zero bytes on odd indices, it's BOM-less UTF-16LE.
            var nullOdd = 0;
            var sampleLen = Math.Min(bytes.Length, 256);
            for (var i = 1; i < sampleLen; i += 2)
            {
                if (bytes[i] == 0) nullOdd++;
            }
            encoding = (sampleLen >= 4 && nullOdd > sampleLen / 4) ? Encoding.Unicode : Encoding.UTF8;
        }

        var text = encoding.GetString(bytes);
        if (text.Length > 0 && text[0] == '\uFEFF')
        {
            text = text[1..];
        }
        return ParseTranslations(text);
    }

    /// <summary>
    /// Parses a <c>reg2k/f4mcm</c> <c>keybinds.json</c> file from disk.
    /// </summary>
    public static McmKeybindsConfig ParseKeybindsFile(
        string jsonPath,
        IReadOnlyDictionary<string, string>? translations = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jsonPath);
        var json = File.ReadAllText(jsonPath, Encoding.UTF8);
        return ParseKeybinds(json, translations);
    }

    /// <summary>
    /// Parses a <c>reg2k/f4mcm</c> <c>keybinds.json</c> payload into a <see cref="McmKeybindsConfig"/>.
    /// </summary>
    public static McmKeybindsConfig ParseKeybinds(
        string json,
        IReadOnlyDictionary<string, string>? translations = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        using var doc = JsonDocument.Parse(json, JsonOptions);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("MCM keybinds root must be a JSON object.");
        }

        var modName = GetString(root, "modName") ?? string.Empty;
        var list = new List<McmKeybindDef>();

        if (TryGetPropertyIgnoreCase(root, "keybinds", out var kbArr) && kbArr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in kbArr.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                var id = GetString(item, "id");
                if (string.IsNullOrWhiteSpace(id)) continue;
                var rawDesc = GetString(item, "desc") ?? GetString(item, "description") ?? GetString(item, "text") ?? id;
                var desc = Translate(rawDesc, translations);
                var action = TryGetPropertyIgnoreCase(item, "action", out var actionElem) && actionElem.ValueKind == JsonValueKind.Object
                    ? ParseAction(actionElem)
                    : new McmActionDef { Type = McmActionType.None };
                list.Add(new McmKeybindDef(id, desc, action));
            }
        }

        return new McmKeybindsConfig(modName, list);
    }

    /// <summary>
    /// Parses an MCM v1/v2 <c>config.json</c> file from disk.
    /// </summary>
    public static McmModEntry ParseFile(
        string jsonPath,
        IReadOnlyDictionary<string, string>? translations = null,
        string? pluginFileName = null,
        int loadOrderIndex = -1,
        McmPluginKind pluginKind = McmPluginKind.Unknown,
        bool isBaseMaster = false,
        IReadOnlyList<string>? masters = null,
        int recordCount = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jsonPath);
        var json = File.ReadAllText(jsonPath, Encoding.UTF8);
        return Parse(json, translations, pluginFileName, loadOrderIndex, pluginKind, isBaseMaster, masters, recordCount);
    }

    /// <summary>
    /// Parses an MCM v1/v2 <c>config.json</c> payload into an <see cref="McmModEntry"/>.
    /// </summary>
    public static McmModEntry Parse(
        string json,
        IReadOnlyDictionary<string, string>? translations = null,
        string? pluginFileName = null,
        int loadOrderIndex = -1,
        McmPluginKind pluginKind = McmPluginKind.Unknown,
        bool isBaseMaster = false,
        IReadOnlyList<string>? masters = null,
        int recordCount = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        using var doc = JsonDocument.Parse(json, JsonOptions);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("MCM config root must be a JSON object.");
        }

        var modName = GetString(root, "modName") ?? string.Empty;
        var rawDisplay = GetString(root, "displayName");
        var displayName = Translate(string.IsNullOrWhiteSpace(rawDisplay) ? modName : rawDisplay, translations);
        var minMcmVersion = GetInt(root, "minMcmVersion", 0);
        var pluginRequirements = ReadStringArray(root, "pluginRequirements");

        var resolvedPlugin = !string.IsNullOrWhiteSpace(pluginFileName)
            ? pluginFileName
            : (pluginRequirements.Count > 0 ? pluginRequirements[0] : string.Empty);

        var pages = new List<McmPage>();

        // Root-level "content" (v1 single-page or v2 root page)
        if (TryGetPropertyIgnoreCase(root, "content", out var rootContent) && rootContent.ValueKind == JsonValueKind.Array)
        {
            var controls = ParseControls(rootContent, translations);
            pages.Add(new McmPage
            {
                Id = "main",
                Title = displayName,
                Controls = controls,
            });
        }

        // Multi-page "pages" array (v2)
        if (TryGetPropertyIgnoreCase(root, "pages", out var pagesElem) && pagesElem.ValueKind == JsonValueKind.Array)
        {
            var pageIndex = 0;
            foreach (var pageObj in pagesElem.EnumerateArray())
            {
                if (pageObj.ValueKind != JsonValueKind.Object) continue;
                pageIndex++;
                var rawTitle = GetString(pageObj, "pageDisplayName")
                    ?? GetString(pageObj, "displayName")
                    ?? GetString(pageObj, "title")
                    ?? GetString(pageObj, "text")
                    ?? $"Page {pageIndex}";
                var title = Translate(rawTitle, translations);
                var pageId = GetString(pageObj, "id") ?? $"page_{pageIndex}";
                var controls = TryGetPropertyIgnoreCase(pageObj, "content", out var contentArr) && contentArr.ValueKind == JsonValueKind.Array
                    ? ParseControls(contentArr, translations)
                    : Array.Empty<McmControl>();

                pages.Add(new McmPage
                {
                    Id = pageId,
                    Title = title,
                    Controls = controls,
                });
            }
        }

        var summaryText = Translate(GetString(root, "summary") ?? GetString(root, "description") ?? string.Empty, translations);

        return new McmModEntry
        {
            ModId = modName,
            DisplayName = displayName,
            PluginFileName = resolvedPlugin,
            LoadOrderIndex = loadOrderIndex,
            PluginKind = pluginKind,
            HasMcmJson = true,
            IsBaseMaster = isBaseMaster,
            MinMcmVersion = minMcmVersion,
            PluginRequirements = pluginRequirements,
            Masters = masters ?? Array.Empty<string>(),
            RecordCount = recordCount,
            Pages = pages,
            SummaryText = summaryText,
        };
    }

    private static IReadOnlyList<McmControl> ParseControls(
        JsonElement array,
        IReadOnlyDictionary<string, string>? translations)
    {
        var list = new List<McmControl>();
        var autoIndex = 0;
        foreach (var item in array.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            autoIndex++;
            list.Add(ParseControl(item, autoIndex, translations));
        }
        return list;
    }

    private static McmControl ParseControl(
        JsonElement obj,
        int index,
        IReadOnlyDictionary<string, string>? translations)
    {
        var rawType = GetString(obj, "type") ?? "text";
        var kind = ParseControlKind(rawType);
        var id = GetString(obj, "id") ?? $"{rawType}_{index}";
        var text = Translate(GetString(obj, "text") ?? string.Empty, translations);
        var helpText = Translate(GetString(obj, "help") ?? GetString(obj, "helpText") ?? string.Empty, translations);
        var (groupControl, groupControlKey) = ReadGroupControl(obj);
        var (groupCondition, groupConditions) = ReadGroupConditions(obj);

        McmActionDef? actionDef = null;
        if (TryGetPropertyIgnoreCase(obj, "action", out var actionElem) && actionElem.ValueKind == JsonValueKind.Object)
        {
            actionDef = ParseAction(actionElem);
        }

        var sourceKind = McmValueSourceKind.None;
        string? sourceForm = null;
        string? propertyName = null;
        double min = 0.0;
        double max = 1.0;
        double step = 1.0;
        string? valueFormat = null;
        IReadOnlyList<string> options = Array.Empty<string>();
        string? optionsFormList = null;
        object? defaultValue = null;

        if (TryGetPropertyIgnoreCase(obj, "valueOptions", out var vo) && vo.ValueKind == JsonValueKind.Object)
        {
            var rawSource = GetString(vo, "sourceType");
            sourceKind = ParseSourceKind(rawSource, kind, actionDef);
            sourceForm = GetString(vo, "sourceForm");
            propertyName = GetString(vo, "propertyName");
            optionsFormList = GetString(vo, "formList") ?? GetString(vo, "optionsFormList");
            min = GetDouble(vo, "min", 0.0);
            max = GetDouble(vo, "max", kind == McmControlKind.Slider ? 100.0 : 1.0);
            step = GetDouble(vo, "step", 1.0);
            valueFormat = GetString(vo, "formatString") ?? GetString(vo, "valueFormat");

            if (TryGetPropertyIgnoreCase(vo, "options", out var optElem) && optElem.ValueKind == JsonValueKind.Array)
            {
                var translated = new List<string>();
                foreach (var entry in optElem.EnumerateArray())
                {
                    var s = entry.ValueKind == JsonValueKind.String ? entry.GetString() ?? string.Empty : entry.ToString();
                    translated.Add(Translate(s, translations));
                }
                options = translated;
            }

            if (TryGetPropertyIgnoreCase(vo, "defaultValue", out var defElem))
            {
                defaultValue = ExtractPrimitive(defElem);
            }
        }
        else
        {
            sourceKind = ParseSourceKind(null, kind, actionDef);
        }

        // Also allow top-level options / defaultValue / min / max / step if present (some v1 configs put them at root).
        if (options.Count == 0 && TryGetPropertyIgnoreCase(obj, "options", out var topOpt) && topOpt.ValueKind == JsonValueKind.Array)
        {
            var translated = new List<string>();
            foreach (var entry in topOpt.EnumerateArray())
            {
                var s = entry.ValueKind == JsonValueKind.String ? entry.GetString() ?? string.Empty : entry.ToString();
                translated.Add(Translate(s, translations));
            }
            options = translated;
        }

        optionsFormList ??= GetString(obj, "formList") ?? GetString(obj, "optionsFormList");

        if (defaultValue is null && TryGetPropertyIgnoreCase(obj, "defaultValue", out var topDef))
        {
            defaultValue = ExtractPrimitive(topDef);
        }

        defaultValue ??= InferDefaultValue(kind, sourceKind, min);

        return new McmControl
        {
            Id = id,
            Text = text,
            HelpText = helpText,
            Kind = kind,
            SourceKind = sourceKind,
            SourceForm = sourceForm,
            PropertyName = propertyName,
            Min = min,
            Max = max,
            Step = step <= 0 ? 1.0 : step,
            ValueFormat = valueFormat,
            Options = options,
            OptionsFormList = optionsFormList,
            GroupControl = groupControl,
            GroupCondition = groupCondition,
            GroupControlKey = groupControlKey,
            GroupConditions = groupConditions,
            ActionDef = actionDef,
            DefaultValue = defaultValue,
            CurrentValue = defaultValue,
            IsModified = false,
        };
    }

    private static McmActionDef ParseAction(JsonElement elem)
    {
        var rawType = GetString(elem, "type") ?? string.Empty;
        var type = rawType.ToLowerInvariant() switch
        {
            "callfunction" => McmActionType.CallFunction,
            "callglobalfunction" => McmActionType.CallGlobalFunction,
            "sendevent" => McmActionType.SendEvent,
            "runconsolecommand" or "consolecommand" => McmActionType.RunConsoleCommand,
            _ => McmActionType.None,
        };

        var parameters = new List<object?>();
        if (TryGetPropertyIgnoreCase(elem, "params", out var paramsElem) && paramsElem.ValueKind == JsonValueKind.Array)
        {
            foreach (var p in paramsElem.EnumerateArray())
            {
                parameters.Add(ExtractPrimitive(p));
            }
        }

        return new McmActionDef
        {
            Type = type,
            Form = GetString(elem, "form"),
            Script = GetString(elem, "script"),
            Function = GetString(elem, "function"),
            EventName = GetString(elem, "eventName") ?? GetString(elem, "event"),
            Command = GetString(elem, "command"),
            Params = parameters,
        };
    }

    private static McmControlKind ParseControlKind(string raw) => raw.Trim().ToLowerInvariant() switch
    {
        "switcher" or "toggle" or "checkbox" => McmControlKind.Switcher,
        "slider" => McmControlKind.Slider,
        "stepper" => McmControlKind.Stepper,
        "dropdown" or "menu" => McmControlKind.Dropdown,
        "button" => McmControlKind.Button,
        "hotkey" or "keybind" => McmControlKind.Hotkey,
        "section" or "header" => McmControlKind.Header,
        "empty" or "spacer" => McmControlKind.Spacer,
        _ => McmControlKind.Text,
    };

    private static McmValueSourceKind ParseSourceKind(string? raw, McmControlKind kind, McmActionDef? action)
    {
        if (!string.IsNullOrWhiteSpace(raw))
        {
            return raw.Trim().ToLowerInvariant() switch
            {
                "modsettingbool" => McmValueSourceKind.ModSettingBool,
                "modsettingint" => McmValueSourceKind.ModSettingInt,
                "modsettingfloat" => McmValueSourceKind.ModSettingFloat,
                "modsettingstring" => McmValueSourceKind.ModSettingString,
                "globalvalue" => McmValueSourceKind.GlobalValue,
                "gamesetting" => McmValueSourceKind.GameSetting,
                "propertyvaluebool" => McmValueSourceKind.PropertyValueBool,
                "propertyvalueint" => McmValueSourceKind.PropertyValueInt,
                "propertyvaluefloat" => McmValueSourceKind.PropertyValueFloat,
                "propertyvaluestring" => McmValueSourceKind.PropertyValueString,
                "modini" => McmValueSourceKind.ModIni,
                "hotkey" or "keybind" => McmValueSourceKind.Hotkey,
                "action" => McmValueSourceKind.Action,
                _ => McmValueSourceKind.None,
            };
        }

        return kind switch
        {
            McmControlKind.Switcher => McmValueSourceKind.ModSettingBool,
            McmControlKind.Slider => McmValueSourceKind.ModSettingFloat,
            McmControlKind.Stepper or McmControlKind.Dropdown => McmValueSourceKind.ModSettingInt,
            McmControlKind.Hotkey => McmValueSourceKind.Hotkey,
            McmControlKind.Button => action is not null ? McmValueSourceKind.Action : McmValueSourceKind.None,
            _ => McmValueSourceKind.None,
        };
    }

    private static object? InferDefaultValue(McmControlKind kind, McmValueSourceKind sourceKind, double min) => kind switch
    {
        McmControlKind.Switcher => false,
        McmControlKind.Slider => sourceKind is McmValueSourceKind.ModSettingInt or McmValueSourceKind.PropertyValueInt
            ? (object)(int)Math.Round(min)
            : min,
        McmControlKind.Stepper or McmControlKind.Dropdown => 0,
        McmControlKind.Hotkey => 0,
        _ => null,
    };

    private static string Translate(string value, IReadOnlyDictionary<string, string>? translations)
    {
        if (string.IsNullOrEmpty(value) || translations is null || translations.Count == 0)
        {
            return value;
        }
        if (value[0] == '$' && translations.TryGetValue(value, out var resolved))
        {
            return resolved;
        }
        return value;
    }

    private static object? ExtractPrimitive(JsonElement elem) => elem.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.String => elem.GetString() ?? string.Empty,
        JsonValueKind.Number => elem.TryGetInt32(out var i) ? (object)i : elem.GetDouble(),
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        _ => elem.GetRawText(),
    };

    private static IReadOnlyList<string> ReadStringArray(JsonElement obj, string name)
    {
        if (!TryGetPropertyIgnoreCase(obj, name, out var arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return Array.Empty<string>();
        }
        var list = new List<string>();
        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind == JsonValueKind.String)
            {
                var s = item.GetString();
                if (!string.IsNullOrWhiteSpace(s)) list.Add(s);
            }
        }
        return list;
    }

    private static string? GetString(JsonElement obj, string name)
    {
        if (!TryGetPropertyIgnoreCase(obj, name, out var prop)) return null;
        return prop.ValueKind switch
        {
            JsonValueKind.String => prop.GetString(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => prop.ToString(),
            _ => null,
        };
    }

    private static (int NumericId, string? Key) ReadGroupControl(JsonElement obj)
    {
        if (!TryGetPropertyIgnoreCase(obj, "groupControl", out var prop))
            return (0, null);

        if (prop.ValueKind is JsonValueKind.Number)
        {
            if (prop.TryGetInt32(out var i))
                return (i, i != 0 ? i.ToString(CultureInfo.InvariantCulture) : null);
            if (prop.TryGetDouble(out var d))
            {
                var n = (int)Math.Truncate(d);
                return (n, n != 0 ? n.ToString(CultureInfo.InvariantCulture) : null);
            }
            return (0, null);
        }
        else if (prop.ValueKind is JsonValueKind.String)
        {
            var s = prop.GetString()?.Trim();
            if (string.IsNullOrEmpty(s)) return (0, null);
            if (int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                return (parsed, parsed != 0 ? parsed.ToString(CultureInfo.InvariantCulture) : null);
            return (0, s);
        }
        else if (prop.ValueKind is JsonValueKind.True)
        {
            return (1, "1");
        }
        else
        {
            return (0, null);
        }
    }

    private static (int NumericCondition, IReadOnlyList<string> Conditions) ReadGroupConditions(JsonElement obj)
    {
        if (!TryGetPropertyIgnoreCase(obj, "groupCondition", out var prop))
            return (0, Array.Empty<string>());

        var conditions = new List<string>();
        var firstNumeric = 0;

        void AddSingle(JsonElement elem)
        {
            if (elem.ValueKind is JsonValueKind.Number)
            {
                var num = elem.TryGetInt32(out var i)
                    ? i
                    : elem.TryGetDouble(out var d) ? (int)Math.Truncate(d) : 0;
                if (num != 0)
                {
                    if (firstNumeric == 0) firstNumeric = num;
                    conditions.Add(num.ToString(CultureInfo.InvariantCulture));
                }
            }
            else if (elem.ValueKind is JsonValueKind.String)
            {
                var text = elem.GetString()?.Trim();
                if (!string.IsNullOrEmpty(text) && text != "0")
                {
                    if (int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
                    {
                        if (parsed != 0)
                        {
                            if (firstNumeric == 0) firstNumeric = parsed;
                            conditions.Add(parsed.ToString(CultureInfo.InvariantCulture));
                        }
                    }
                    else
                    {
                        conditions.Add(text);
                    }
                }
            }
            else if (elem.ValueKind is JsonValueKind.True)
            {
                conditions.Add("true");
            }
            else if (elem.ValueKind is JsonValueKind.False)
            {
                conditions.Add("false");
            }
        }

        if (prop.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in prop.EnumerateArray())
                AddSingle(item);
        }
        else
        {
            AddSingle(prop);
        }

        return (firstNumeric, conditions);
    }

    private static int GetInt(JsonElement obj, string name, int fallback)
    {
        if (!TryGetPropertyIgnoreCase(obj, name, out var prop)) return fallback;
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var i)) return i;
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out var d)) return (int)Math.Truncate(d);
        if (prop.ValueKind == JsonValueKind.String &&
            int.TryParse(prop.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }
        return fallback;
    }

    private static double GetDouble(JsonElement obj, string name, double fallback)
    {
        if (!TryGetPropertyIgnoreCase(obj, name, out var prop)) return fallback;
        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out var d)) return d;
        if (prop.ValueKind == JsonValueKind.String &&
            double.TryParse(prop.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        {
            return parsed;
        }
        return fallback;
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        if (obj.TryGetProperty(name, out value)) return true;
        foreach (var prop in obj.EnumerateObject())
        {
            if (prop.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }
        value = default;
        return false;
    }
}
