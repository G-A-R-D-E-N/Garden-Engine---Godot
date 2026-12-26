using System.Globalization;

namespace OpenCommonwealth.Core.Mods.Patchers;

public static class DataPatcherParser
{
    private static readonly char[] RobCoClauseDelimiters = [';', ':'];

    public static PatcherFormat? DetectFormat(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
            return null;

        var normalized = filePath.Replace('\\', '/');
        var fileName = Path.GetFileName(normalized);
        if (fileName.EndsWith("_DISTR.ini", StringComparison.OrdinalIgnoreCase))
            return PatcherFormat.Spid;
        if (fileName.EndsWith("_KID.ini", StringComparison.OrdinalIgnoreCase))
            return PatcherFormat.Kid;
        if (fileName.EndsWith("_SWAP.ini", StringComparison.OrdinalIgnoreCase))
            return PatcherFormat.BaseObjectSwapper;
        if (normalized.Contains("/RobCo_Patcher/", StringComparison.OrdinalIgnoreCase) &&
            fileName.EndsWith(".ini", StringComparison.OrdinalIgnoreCase))
        {
            return PatcherFormat.RobCoPatcher;
        }

        if (normalized.StartsWith("F4SE/Plugins/RobCo_Patcher/", StringComparison.OrdinalIgnoreCase) &&
            fileName.EndsWith(".ini", StringComparison.OrdinalIgnoreCase))
        {
            return PatcherFormat.RobCoPatcher;
        }

        return null;
    }

    public static DataPatchParseResult ParseFile(string filePath, PatcherFormat? formatOverride = null)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            var fmt = formatOverride ?? PatcherFormat.Spid;
            return new DataPatchParseResult(
                Array.Empty<DataPatchRule>(),
                new[]
                {
                    new DataPatchDiagnostic(fmt, filePath ?? string.Empty, 0, "Patcher file does not exist.", string.Empty),
                });
        }

        var format = formatOverride ?? DetectFormat(filePath);
        if (format is null)
        {
            return new DataPatchParseResult(
                Array.Empty<DataPatchRule>(),
                new[]
                {
                    new DataPatchDiagnostic(PatcherFormat.Spid, filePath, 0, "Unrecognized declarative patcher file name.", filePath),
                });
        }

        try
        {
            var text = File.ReadAllText(filePath);
            return ParseText(text, filePath, format.Value);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new DataPatchParseResult(
                Array.Empty<DataPatchRule>(),
                new[]
                {
                    new DataPatchDiagnostic(format.Value, filePath, 0, $"Failed to read patcher file: {ex.Message}", string.Empty),
                });
        }
    }

    public static DataPatchParseResult ParseText(string content, string sourceFile, PatcherFormat format)
    {
        var rules = new List<DataPatchRule>();
        var diagnostics = new List<DataPatchDiagnostic>();
        if (string.IsNullOrEmpty(content))
            return new DataPatchParseResult(rules, diagnostics);

        var lines = content.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var bosSection = "Forms";
        string? bosSectionModFilter = null;
        for (var i = 0; i < lines.Length; i++)
        {
            var lineNumber = i + 1;
            var rawLine = lines[i];
            var trimmed = rawLine.Trim().Trim('\uFEFF', '\u200B');
            if (trimmed.Length == 0 || trimmed[0] == ';' || trimmed[0] == '#' || trimmed.StartsWith("//", StringComparison.Ordinal))
                continue;
            if (format == PatcherFormat.RobCoPatcher && IsDecorativeDivider(trimmed))
                continue;

            if (format == PatcherFormat.RobCoPatcher)
            {
                ParseRobCoLine(trimmed, rawLine, sourceFile, lineNumber, rules, diagnostics);
                continue;
            }

            var lineNoComment = StripInlineComment(trimmed);
            if (lineNoComment.Length == 0)
                continue;

            if (format == PatcherFormat.BaseObjectSwapper)
            {
                if (lineNoComment.StartsWith('[') && lineNoComment.EndsWith(']'))
                {
                    ParseBosSectionHeader(lineNoComment, out bosSection, out bosSectionModFilter);
                    continue;
                }

                ParseBosLine(lineNoComment, rawLine, sourceFile, lineNumber, bosSection, bosSectionModFilter, rules, diagnostics);
                continue;
            }

            if (format == PatcherFormat.Spid)
                ParseSpidLine(lineNoComment, rawLine, sourceFile, lineNumber, rules, diagnostics);
            else if (format == PatcherFormat.Kid)
                ParseKidLine(lineNoComment, rawLine, sourceFile, lineNumber, rules, diagnostics);
        }

        return new DataPatchParseResult(rules, diagnostics);
    }

    private static void ParseSpidLine(
        string line,
        string rawLine,
        string sourceFile,
        int lineNumber,
        List<DataPatchRule> rules,
        List<DataPatchDiagnostic> diagnostics)
    {
        var eqIdx = line.IndexOf('=');
        if (eqIdx <= 0)
        {
            diagnostics.Add(new DataPatchDiagnostic(
                PatcherFormat.Spid, sourceFile, lineNumber, "Expected 'Key = Value' syntax.", rawLine));
            return;
        }

        var key = line[..eqIdx].Trim();
        var value = line[(eqIdx + 1)..].Trim();
        var action = key.ToUpperInvariant() switch
        {
            "SPELL" => PatchAction.AddSpell,
            "PERK" => PatchAction.AddPerk,
            "ITEM" => PatchAction.AddItem,
            "KEYWORD" => PatchAction.AddKeyword,
            "FACTION" => PatchAction.AddFaction,
            _ => (PatchAction?)null,
        };

        if (action is null)
        {
            diagnostics.Add(new DataPatchDiagnostic(
                PatcherFormat.Spid, sourceFile, lineNumber, $"Unsupported SPID key '{key}'.", rawLine));
            return;
        }

        var sections = value.Split('|');
        if (sections.Length == 0 || !PatchFormRef.TryParse(sections[0], out var formRef))
        {
            diagnostics.Add(new DataPatchDiagnostic(
                PatcherFormat.Spid, sourceFile, lineNumber, "Invalid or missing SPID form reference.", rawLine));
            return;
        }

        var stringFilters = sections.Length > 1 ? ParseStringFilters(sections[1]) : Array.Empty<string>();
        var formFilters = sections.Length > 2
            ? ParseFormFilters(sections[2], PatcherFormat.Spid, sourceFile, lineNumber, rawLine, diagnostics)
            : Array.Empty<PatchFormRef>();

        var count = 1;
        if (sections.Length > 5)
            count = ParseCount(sections[5], PatcherFormat.Spid, sourceFile, lineNumber, rawLine, diagnostics);

        var chance = 100;
        if (sections.Length > 6)
            chance = ParseChance(sections[6], PatcherFormat.Spid, sourceFile, lineNumber, rawLine, diagnostics);

        rules.Add(new DataPatchRule(
            Format: PatcherFormat.Spid,
            SourceFile: sourceFile,
            LineNumber: lineNumber,
            Action: action.Value,
            FormRef: formRef,
            RecordTypeFilter: "NPC_",
            StringFilters: stringFilters,
            FormFilters: formFilters,
            ChancePercent: chance,
            Count: count));
    }

    private static void ParseKidLine(
        string line,
        string rawLine,
        string sourceFile,
        int lineNumber,
        List<DataPatchRule> rules,
        List<DataPatchDiagnostic> diagnostics)
    {
        var eqIdx = line.IndexOf('=');
        if (eqIdx <= 0)
        {
            diagnostics.Add(new DataPatchDiagnostic(
                PatcherFormat.Kid, sourceFile, lineNumber, "Expected 'Keyword = <form>|<recordType>|...' syntax.", rawLine));
            return;
        }

        var key = line[..eqIdx].Trim();
        var value = line[(eqIdx + 1)..].Trim();
        if (!key.Equals("Keyword", StringComparison.OrdinalIgnoreCase))
        {
            diagnostics.Add(new DataPatchDiagnostic(
                PatcherFormat.Kid, sourceFile, lineNumber, $"Unsupported KID key '{key}'.", rawLine));
            return;
        }

        var sections = value.Split('|');
        if (sections.Length == 0 || !PatchFormRef.TryParse(sections[0], out var formRef))
        {
            diagnostics.Add(new DataPatchDiagnostic(
                PatcherFormat.Kid, sourceFile, lineNumber, "Invalid or missing KID keyword form reference.", rawLine));
            return;
        }

        string? recordType = null;
        if (sections.Length > 1)
        {
            var rawType = sections[1].Trim();
            if (rawType.Length > 0 && !rawType.Equals("NONE", StringComparison.OrdinalIgnoreCase))
                recordType = rawType;
        }

        var stringFilters = sections.Length > 2 ? ParseStringFilters(sections[2]) : Array.Empty<string>();
        var formFilters = sections.Length > 3
            ? ParseFormFilters(sections[3], PatcherFormat.Kid, sourceFile, lineNumber, rawLine, diagnostics)
            : Array.Empty<PatchFormRef>();

        var chance = 100;
        if (sections.Length > 5)
            chance = ParseChance(sections[5], PatcherFormat.Kid, sourceFile, lineNumber, rawLine, diagnostics);

        rules.Add(new DataPatchRule(
            Format: PatcherFormat.Kid,
            SourceFile: sourceFile,
            LineNumber: lineNumber,
            Action: PatchAction.AddKeyword,
            FormRef: formRef,
            RecordTypeFilter: recordType,
            StringFilters: stringFilters,
            FormFilters: formFilters,
            ChancePercent: chance,
            Count: 1));
    }

    private static void ParseRobCoLine(
        string line,
        string rawLine,
        string sourceFile,
        int lineNumber,
        List<DataPatchRule> rules,
        List<DataPatchDiagnostic> diagnostics)
    {
        var clauses = line.Split(RobCoClauseDelimiters, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (clauses.Length == 0)
            return;

        string? recordType = null;
        var stringFilters = new List<string>();
        var formFilters = new List<PatchFormRef>();
        var modNameFilters = new List<string>();
        var actions = new List<(PatchAction Action, PatchFormRef FormRef, int? CountOverride, string? PropertyName, string? PropertyValue)>();
        var chance = 100;
        var count = 1;
        var sawAnyKeyValue = false;
        var sawRecognizedActionKey = false;
        var hasInvalidFilter = false;

        foreach (var clause in clauses)
        {
            var eqIdx = clause.IndexOf('=');
            if (eqIdx <= 0)
            {
                diagnostics.Add(new DataPatchDiagnostic(
                    PatcherFormat.RobCoPatcher, sourceFile, lineNumber, $"Malformed RobCo clause '{clause}'.", rawLine));
                continue;
            }

            sawAnyKeyValue = true;
            var key = clause[..eqIdx].Trim();
            var value = clause[(eqIdx + 1)..].Trim();
            var keyLower = key.ToLowerInvariant();

            if (keyLower.StartsWith("filterby", StringComparison.Ordinal))
            {
                var filterSuffix = key["filterBy".Length..];
                var suffixLower = filterSuffix.ToLowerInvariant();
                if (suffixLower is "modnames" or "modname")
                {
                    modNameFilters.AddRange(ParseStringFilters(value));
                }
                else if (suffixLower is "editoridcontains" or "namecontains" or "namecontainsor" or "namecontainsand")
                {
                    stringFilters.AddRange(ParseStringFilters(value));
                }
                else if (suffixLower is "namecontainsexclude")
                {
                    foreach (var term in ParseStringFilters(value))
                        stringFilters.Add(term.StartsWith('-') ? term : "-" + term);
                }
                else if (suffixLower is "keywords" or "keyword" or "keywordsor" or "keywordsand" or "forms" or "form" or "hasammofromweaponlist")
                {
                    var diagBefore = diagnostics.Count;
                    foreach (var item in ParseRobCoValues(value, sourceFile, lineNumber, rawLine, diagnostics))
                        formFilters.Add(item.FormRef);
                    if (diagnostics.Count > diagBefore)
                        hasInvalidFilter = true;
                }
                else
                {
                    recordType ??= InferRobCoRecordType(filterSuffix);
                    var diagBefore = diagnostics.Count;
                    foreach (var item in ParseRobCoValues(value, sourceFile, lineNumber, rawLine, diagnostics))
                        formFilters.Add(item.FormRef);
                    if (diagnostics.Count > diagBefore)
                        hasInvalidFilter = true;
                }
            }
            else if (keyLower is "nofilterll")
            {
                recordType ??= "LeveledList";
            }
            else if (keyLower is "keywordstoadd")
            {
                sawRecognizedActionKey = true;
                foreach (var item in ParseRobCoValues(value, sourceFile, lineNumber, rawLine, diagnostics))
                    actions.Add((PatchAction.AddKeyword, item.FormRef, item.Count, null, null));
            }
            else if (keyLower is "attachparentslotkeywordstoadd")
            {
                sawRecognizedActionKey = true;
                foreach (var item in ParseRobCoValues(value, sourceFile, lineNumber, rawLine, diagnostics))
                    actions.Add((PatchAction.AddKeyword, item.FormRef, item.Count, key, null));
            }
            else if (keyLower is "keywordstoremove" or "categorykeywordstoremove" or "attachparentslotkeywordstoremove")
            {
                sawRecognizedActionKey = true;
                foreach (var item in ParseRobCoValues(value, sourceFile, lineNumber, rawLine, diagnostics))
                    actions.Add((PatchAction.RemoveKeyword, item.FormRef, item.Count, keyLower == "keywordstoremove" ? null : key, null));
            }
            else if (keyLower is "formstoadd")
            {
                sawRecognizedActionKey = true;
                var action = string.Equals(recordType, "FormList", StringComparison.OrdinalIgnoreCase)
                    ? PatchAction.AddToFormList
                    : PatchAction.AddToLeveledList;
                foreach (var item in ParseRobCoValues(value, sourceFile, lineNumber, rawLine, diagnostics))
                    actions.Add((action, item.FormRef, item.Count, null, null));
            }
            else if (keyLower is "addtolls")
            {
                sawRecognizedActionKey = true;
                foreach (var item in ParseRobCoValues(value, sourceFile, lineNumber, rawLine, diagnostics))
                    actions.Add((PatchAction.AddToLeveledList, item.FormRef, item.Count, null, null));
            }
            else if (keyLower is "removefromlls")
            {
                sawRecognizedActionKey = true;
                foreach (var item in ParseRobCoValues(value, sourceFile, lineNumber, rawLine, diagnostics))
                    actions.Add((PatchAction.RemoveFromLeveledList, item.FormRef, item.Count, null, null));
            }
            else if (keyLower is "addtoformlist" or "addtoformlists")
            {
                sawRecognizedActionKey = true;
                foreach (var item in ParseRobCoValues(value, sourceFile, lineNumber, rawLine, diagnostics))
                    actions.Add((PatchAction.AddToFormList, item.FormRef, item.Count, null, null));
            }
            else if (keyLower is "addtocontainers")
            {
                sawRecognizedActionKey = true;
                foreach (var item in ParseRobCoValues(value, sourceFile, lineNumber, rawLine, diagnostics))
                    actions.Add((PatchAction.AddToContainer, item.FormRef, item.Count, null, null));
            }
            else if (keyLower is "removefromcontainers")
            {
                sawRecognizedActionKey = true;
                foreach (var item in ParseRobCoValues(value, sourceFile, lineNumber, rawLine, diagnostics))
                    actions.Add((PatchAction.RemoveFromContainer, item.FormRef, item.Count, null, null));
            }
            else if (keyLower is "itemstoadd" or "objectstoadd")
            {
                sawRecognizedActionKey = true;
                foreach (var item in ParseRobCoValues(value, sourceFile, lineNumber, rawLine, diagnostics))
                    actions.Add((PatchAction.AddItem, item.FormRef, item.Count, null, null));
            }
            else if (keyLower is "itemstoremove" or "objectstoremove")
            {
                sawRecognizedActionKey = true;
                foreach (var item in ParseRobCoValues(value, sourceFile, lineNumber, rawLine, diagnostics))
                    actions.Add((PatchAction.RemoveItem, item.FormRef, item.Count, null, null));
            }
            else if (keyLower is "spellstoadd")
            {
                sawRecognizedActionKey = true;
                foreach (var item in ParseRobCoValues(value, sourceFile, lineNumber, rawLine, diagnostics))
                    actions.Add((PatchAction.AddSpell, item.FormRef, item.Count, null, null));
            }
            else if (keyLower is "perkstoadd")
            {
                sawRecognizedActionKey = true;
                foreach (var item in ParseRobCoValues(value, sourceFile, lineNumber, rawLine, diagnostics))
                    actions.Add((PatchAction.AddPerk, item.FormRef, item.Count, null, null));
            }
            else if (keyLower is "mgefstoadd")
            {
                sawRecognizedActionKey = true;
                foreach (var item in ParseRobCoValues(value, sourceFile, lineNumber, rawLine, diagnostics))
                    actions.Add((PatchAction.AddMagicEffect, item.FormRef, item.Count, null, null));
            }
            else if (keyLower is "outfitdefault" or "workbenchkeyword" or "setnewammo" or "setnewammolist" or "setnewprojectile" or "overrideprojectile" or "aimmodel" or "skin" or "class")
            {
                sawRecognizedActionKey = true;
                if (IsNoOpValue(value))
                {
                    actions.Add((PatchAction.SetFormProperty, new PatchFormRef("NONE", null, null, null), null, key, "NONE"));
                }
                else
                {
                    foreach (var item in ParseRobCoValues(value, sourceFile, lineNumber, rawLine, diagnostics))
                        actions.Add((PatchAction.SetFormProperty, item.FormRef, item.Count, key, item.FormRef.Raw));
                }
            }
            else if (keyLower is "factionstoadd")
            {
                sawRecognizedActionKey = true;
                foreach (var item in ParseRobCoValues(value, sourceFile, lineNumber, rawLine, diagnostics))
                    actions.Add((PatchAction.AddFaction, item.FormRef, item.Count, null, null));
            }
            else if (keyLower is "fullname")
            {
                sawRecognizedActionKey = true;
                var nameValue = value.Trim('~');
                actions.Add((PatchAction.SetFullName, new PatchFormRef(key, null, null, key), null, key, nameValue));
            }
            else if (keyLower is "clear")
            {
                sawRecognizedActionKey = true;
                actions.Add((PatchAction.ClearEntries, new PatchFormRef(key, null, null, key), null, key, value));
            }
            else if (keyLower is "bipedslotstoremove")
            {
                sawRecognizedActionKey = true;
                if (!IsNoOpValue(value))
                {
                    foreach (var token in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        actions.Add((PatchAction.RemoveBipedSlot, new PatchFormRef(token, null, null, token), null, key, token));
                }
            }
            else if (keyLower is "ammocategory" or "attackdamage" or "bashdamage" or "outofrangedamagemult"
                     or "calcforlevelandeachitem" or "calcforlevel" or "calceachitem" or "calclevelmin" or "calclevelmax"
                     or "powerarmorstand" or "setautocalcstats" or "level" or "setpclevelmult" or "setprotected")
            {
                sawRecognizedActionKey = true;
                if (!IsNoOpValue(value))
                    actions.Add((PatchAction.SetProperty, new PatchFormRef(key, null, null, key), null, key, value));
            }
            else if (keyLower is "changeavifs")
            {
                sawRecognizedActionKey = true;
                if (!IsNoOpValue(value))
                {
                    foreach (var token in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        var innerEq = token.IndexOf('=');
                        if (innerEq > 0)
                        {
                            var avPart = token[..innerEq].Trim();
                            var valPart = token[(innerEq + 1)..].Trim();
                            var avRef = TryParseRobCoSingleFormRef(avPart) ?? new PatchFormRef(avPart, null, null, avPart);
                            actions.Add((PatchAction.ChangeActorValue, avRef, null, key, valPart));
                        }
                        else
                        {
                            actions.Add((PatchAction.ChangeActorValue, new PatchFormRef(token, null, null, token), null, key, token));
                        }
                    }
                }
            }
            else if (keyLower is "changeomodpropertiesform" or "changeomodpropertiesfloat" or "setomodproperty")
            {
                sawRecognizedActionKey = true;
                if (!IsNoOpValue(value))
                    actions.Add((PatchAction.ChangeOmodProperty, new PatchFormRef(key, null, null, key), null, key, value));
            }
            else if (keyLower is "chance")
            {
                chance = ParseChance(value, PatcherFormat.RobCoPatcher, sourceFile, lineNumber, rawLine, diagnostics);
            }
            else if (keyLower is "count")
            {
                count = ParseCount(value, PatcherFormat.RobCoPatcher, sourceFile, lineNumber, rawLine, diagnostics);
            }
            else
            {
                diagnostics.Add(new DataPatchDiagnostic(
                    PatcherFormat.RobCoPatcher, sourceFile, lineNumber, $"Unsupported RobCo key '{key}'.", rawLine));
            }
        }

        if (!sawAnyKeyValue || hasInvalidFilter)
            return;

        if (actions.Count == 0)
        {
            if (!sawRecognizedActionKey)
            {
                diagnostics.Add(new DataPatchDiagnostic(
                    PatcherFormat.RobCoPatcher, sourceFile, lineNumber, "RobCo rule defines no action keys (e.g. keywordsToAdd, formsToAdd).", rawLine));
            }
            return;
        }

        IReadOnlyList<string>? modFiltersOrNull = modNameFilters.Count == 0 ? null : modNameFilters;
        foreach (var (action, formRef, countOverride, propName, propValue) in actions)
        {
            rules.Add(new DataPatchRule(
                Format: PatcherFormat.RobCoPatcher,
                SourceFile: sourceFile,
                LineNumber: lineNumber,
                Action: action,
                FormRef: formRef,
                RecordTypeFilter: recordType,
                StringFilters: stringFilters,
                FormFilters: formFilters,
                ChancePercent: chance,
                Count: countOverride ?? count,
                PropertyName: propName,
                PropertyValue: propValue,
                ModNameFilters: modFiltersOrNull));
        }
    }

    private static bool IsNoOpValue(string value) =>
        string.IsNullOrWhiteSpace(value) ||
        value.Equals("NONE", StringComparison.OrdinalIgnoreCase) ||
        value.Equals("NULL", StringComparison.OrdinalIgnoreCase);

    private static bool IsDecorativeDivider(string line)
    {
        if (line.Length < 3)
            return false;
        foreach (var ch in line)
        {
            if (ch is not ('-' or '=' or '_' or '*'))
                return false;
        }
        return true;
    }

    private static string? InferRobCoRecordType(string filterSuffix)
    {
        if (string.IsNullOrWhiteSpace(filterSuffix))
            return null;

        return filterSuffix.ToUpperInvariant() switch
        {
            "WEAPONS" or "WEAPON" => "Weapon",
            "ARMORS" or "ARMOR" => "Armor",
            "NPCS" or "NPC" => "NPC_",
            "AMMO" or "AMMOS" => "Ammo",
            "LEVELEDLISTS" or "LEVELEDLIST" or "LLS" or "LL" => "LeveledList",
            "INGESTIBLES" or "INGESTIBLE" or "ALCHS" or "ALCH" => "Ingestible",
            "MISCITEMS" or "MISCITEM" or "MISCS" or "MISC" => "Misc",
            "CONTAINERS" or "CONTAINER" or "CONTS" or "CONT" => "Container",
            "FORMLISTS" or "FORMLIST" or "FLSTS" or "FLST" => "FormList",
            "OMOD" or "OMODS" => "ObjectModification",
            "COBJ" or "COBJS" => "ConstructibleObject",
            "RACE" or "RACES" => "Race",
            "FACTION" or "FACTIONS" => "Faction",
            "KEYWORDS" or "KEYWORD" or "FORMS" or "FORM" => null,
            _ => filterSuffix,
        };
    }

    private static PatchFormRef? TryParseRobCoSingleFormRef(string rawToken)
    {
        var token = rawToken.Trim();
        var pipeIdx = token.IndexOf('|');
        if (pipeIdx > 0)
        {
            var left = token[..pipeIdx];
            var right = token[(pipeIdx + 1)..];
            if (PatchFormRef.TryParseRobCoPair(left, right, out var robCoRef))
                return robCoRef;
        }

        if (PatchFormRef.TryParse(token, out var formRef))
            return formRef;

        return null;
    }

    private static List<(PatchFormRef FormRef, int? Count)> ParseRobCoValues(
        string value,
        string sourceFile,
        int lineNumber,
        string rawLine,
        List<DataPatchDiagnostic> diagnostics)
    {
        var results = new List<(PatchFormRef FormRef, int? Count)>();
        if (string.IsNullOrWhiteSpace(value))
            return results;

        foreach (var rawToken in value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var token = rawToken.Trim('\uFEFF', '\u200B', ' ', '\t');
            if (IsNoOpValue(token))
                continue;

            int? itemCount = null;
            var pipeIdx = token.IndexOf('|');
            if (pipeIdx > 0)
            {
                var left = token[..pipeIdx];
                var right = token[(pipeIdx + 1)..];

                // Strip optional RobCo metadata suffixes on the right side (e.g. "3BD3~1~1~0" or "92365=1").
                var eqIdx = right.IndexOf('=');
                if (eqIdx > 0)
                {
                    var countStr = right[(eqIdx + 1)..].Trim();
                    right = right[..eqIdx].Trim();
                    if (int.TryParse(countStr, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedCount) && parsedCount > 0)
                        itemCount = parsedCount;
                }

                var tildeIdx = right.IndexOf('~');
                if (tildeIdx > 0)
                {
                    var metaParts = right[(tildeIdx + 1)..].Split('~');
                    right = right[..tildeIdx].Trim();
                    if (metaParts.Length >= 2 &&
                        int.TryParse(metaParts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var llCount) &&
                        llCount > 0)
                    {
                        itemCount = llCount;
                    }
                    else if (metaParts.Length == 1 &&
                             int.TryParse(metaParts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var singleCount) &&
                             singleCount > 0)
                    {
                        itemCount = singleCount;
                    }
                }

                if (PatchFormRef.TryParseRobCoPair(left, right, out var robCoRef))
                {
                    results.Add((robCoRef, itemCount));
                    continue;
                }
            }

            var bareTildeIdx = token.IndexOf('~');
            if (bareTildeIdx > 0 && token[(bareTildeIdx + 1)..].All(c => char.IsDigit(c) || c == '~' || c == ' '))
            {
                var metaParts = token[(bareTildeIdx + 1)..].Split('~');
                token = token[..bareTildeIdx].Trim();
                if (metaParts.Length >= 2 &&
                    int.TryParse(metaParts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var llCount) &&
                    llCount > 0)
                {
                    itemCount = llCount;
                }
                else if (metaParts.Length == 1 &&
                         int.TryParse(metaParts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var singleCount) &&
                         singleCount > 0)
                {
                    itemCount = singleCount;
                }
            }

            if (PatchFormRef.TryParse(token, out var formRef))
            {
                results.Add((formRef, itemCount));
                continue;
            }

            diagnostics.Add(new DataPatchDiagnostic(
                PatcherFormat.RobCoPatcher, sourceFile, lineNumber, $"Invalid RobCo form reference '{rawToken}'.", rawLine));
        }

        return results;
    }

    private static IReadOnlyList<string> ParseStringFilters(string section)
    {
        if (string.IsNullOrWhiteSpace(section))
            return Array.Empty<string>();

        var result = new List<string>();
        foreach (var token in section.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!token.Equals("NONE", StringComparison.OrdinalIgnoreCase))
                result.Add(token);
        }

        return result.Count == 0 ? Array.Empty<string>() : result;
    }

    private static IReadOnlyList<PatchFormRef> ParseFormFilters(
        string section,
        PatcherFormat format,
        string sourceFile,
        int lineNumber,
        string rawLine,
        List<DataPatchDiagnostic> diagnostics)
    {
        if (string.IsNullOrWhiteSpace(section))
            return Array.Empty<PatchFormRef>();

        var result = new List<PatchFormRef>();
        foreach (var token in section.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (token.Equals("NONE", StringComparison.OrdinalIgnoreCase))
                continue;

            if (PatchFormRef.TryParse(token, out var formRef))
                result.Add(formRef);
            else
                diagnostics.Add(new DataPatchDiagnostic(format, sourceFile, lineNumber, $"Invalid form filter '{token}'.", rawLine));
        }

        return result.Count == 0 ? Array.Empty<PatchFormRef>() : result;
    }

    private static int ParseCount(
        string section,
        PatcherFormat format,
        string sourceFile,
        int lineNumber,
        string rawLine,
        List<DataPatchDiagnostic> diagnostics)
    {
        var trimmed = section.Trim();
        if (trimmed.Length == 0 || trimmed.Equals("NONE", StringComparison.OrdinalIgnoreCase))
            return 1;

        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var count) && count > 0)
            return count;

        diagnostics.Add(new DataPatchDiagnostic(format, sourceFile, lineNumber, $"Invalid count '{trimmed}'; defaulting to 1.", rawLine));
        return 1;
    }

    private static int ParseChance(
        string section,
        PatcherFormat format,
        string sourceFile,
        int lineNumber,
        string rawLine,
        List<DataPatchDiagnostic> diagnostics)
    {
        var trimmed = section.Trim();
        if (trimmed.Length == 0 || trimmed.Equals("NONE", StringComparison.OrdinalIgnoreCase))
            return 100;

        if (int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out var chance))
            return Math.Clamp(chance, 0, 100);

        diagnostics.Add(new DataPatchDiagnostic(format, sourceFile, lineNumber, $"Invalid chance '{trimmed}'; defaulting to 100.", rawLine));
        return 100;
    }

    private static void ParseBosSectionHeader(string header, out string sectionName, out string? modFilter)
    {
        var inner = header[1..^1].Trim();
        var pipeIdx = inner.IndexOf('|');
        if (pipeIdx > 0)
        {
            sectionName = inner[..pipeIdx].Trim();
            var mod = inner[(pipeIdx + 1)..].Trim();
            modFilter = string.IsNullOrEmpty(mod) ? null : mod;
        }
        else
        {
            sectionName = string.IsNullOrEmpty(inner) ? "Forms" : inner;
            modFilter = null;
        }
    }

    private static void ParseBosLine(
        string line,
        string rawLine,
        string sourceFile,
        int lineNumber,
        string section,
        string? sectionModFilter,
        List<DataPatchRule> rules,
        List<DataPatchDiagnostic> diagnostics)
    {
        var parts = line.Split('|', StringSplitOptions.TrimEntries);
        if (parts.Length < 2 || string.IsNullOrWhiteSpace(parts[0]) || string.IsNullOrWhiteSpace(parts[1]))
        {
            diagnostics.Add(new DataPatchDiagnostic(
                PatcherFormat.BaseObjectSwapper, sourceFile, lineNumber,
                "Expected BOS 'OriginalForm|ReplacementForm' syntax.", rawLine));
            return;
        }

        if (!PatchFormRef.TryParse(parts[0], out var sourceRef))
        {
            diagnostics.Add(new DataPatchDiagnostic(
                PatcherFormat.BaseObjectSwapper, sourceFile, lineNumber,
                $"Invalid BOS source form '{parts[0]}'.", rawLine));
            return;
        }

        IReadOnlyList<string>? modFilters = string.IsNullOrWhiteSpace(sectionModFilter)
            ? null
            : new[] { sectionModFilter };

        if (section.Equals("Transforms", StringComparison.OrdinalIgnoreCase))
        {
            rules.Add(new DataPatchRule(
                Format: PatcherFormat.BaseObjectSwapper,
                SourceFile: sourceFile,
                LineNumber: lineNumber,
                Action: PatchAction.SetObjectTransform,
                FormRef: sourceRef,
                RecordTypeFilter: null,
                StringFilters: Array.Empty<string>(),
                FormFilters: new[] { sourceRef },
                ChancePercent: 100,
                Count: 1,
                PropertyName: "Transform",
                PropertyValue: parts[1],
                ModNameFilters: modFilters));
            return;
        }

        var action = section.Equals("References", StringComparison.OrdinalIgnoreCase)
            ? PatchAction.SwapReference
            : PatchAction.SwapBaseObject;

        var candidates = new List<PatchFormRef>();
        foreach (var rawCandidate in parts[1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (PatchFormRef.TryParse(rawCandidate, out var swapRef))
            {
                candidates.Add(swapRef);
            }
            else
            {
                diagnostics.Add(new DataPatchDiagnostic(
                    PatcherFormat.BaseObjectSwapper, sourceFile, lineNumber,
                    $"Invalid BOS replacement form '{rawCandidate}'.", rawLine));
            }
        }

        if (candidates.Count == 0)
            return;

        var chance = 100;
        var stringFilters = new List<string>();
        string? transformSpec = null;

        for (var idx = 2; idx < parts.Length; idx++)
        {
            var extra = parts[idx];
            if (string.IsNullOrWhiteSpace(extra) || extra.Equals("NONE", StringComparison.OrdinalIgnoreCase))
                continue;

            if (extra.StartsWith("chance", StringComparison.OrdinalIgnoreCase))
            {
                var open = extra.IndexOf('(');
                var close = extra.LastIndexOf(')');
                if (open > 0 && close > open)
                {
                    var innerVal = extra[(open + 1)..close].Trim();
                    chance = ParseChance(innerVal, PatcherFormat.BaseObjectSwapper, sourceFile, lineNumber, rawLine, diagnostics);
                }
                continue;
            }

            if (int.TryParse(extra, NumberStyles.Integer, CultureInfo.InvariantCulture, out var bareChance))
            {
                chance = Math.Clamp(bareChance, 0, 100);
                continue;
            }

            if (extra.Contains("posR(", StringComparison.OrdinalIgnoreCase) ||
                extra.Contains("rotR(", StringComparison.OrdinalIgnoreCase) ||
                extra.Contains("scale(", StringComparison.OrdinalIgnoreCase))
            {
                transformSpec = transformSpec is null ? extra : $"{transformSpec},{extra}";
                continue;
            }

            stringFilters.AddRange(ParseStringFilters(extra));
        }

        foreach (var candidate in candidates)
        {
            rules.Add(new DataPatchRule(
                Format: PatcherFormat.BaseObjectSwapper,
                SourceFile: sourceFile,
                LineNumber: lineNumber,
                Action: action,
                FormRef: candidate,
                RecordTypeFilter: null,
                StringFilters: stringFilters,
                FormFilters: new[] { sourceRef },
                ChancePercent: chance,
                Count: 1,
                PropertyName: transformSpec is null ? null : "Transform",
                PropertyValue: transformSpec,
                ModNameFilters: modFilters));
        }
    }

    private static string StripInlineComment(string line)
    {
        var semi = line.IndexOf(';');
        if (semi >= 0)
            line = line[..semi];
        return line.Trim();
    }
}
