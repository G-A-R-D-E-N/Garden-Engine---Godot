using System;
using System.Collections.Generic;
using System.Linq;
using OpenCommonwealth.Services.Conditions;
using OpenCommonwealth.Services.Papyrus;
using ConditionRule = Radicle.Interop.ConditionRule;
using ConditionInput = Radicle.Interop.ConditionInput;
using RuleVerdict = Radicle.Interop.RuleVerdict;

namespace OpenCommonwealth.Services.Ui.Dialogs;

public sealed class MessageBoxModel
{
    private readonly List<(string Text, int ButtonIndex)> _choices = new();
    private int _selectedIndex;

    public string Body { get; private set; } = string.Empty;
    public bool IsHelp { get; private set; }
    public bool IsOpen { get; private set; }
    public IReadOnlyList<(string Text, int ButtonIndex)> Choices => _choices;
    public int SelectedIndex => _selectedIndex;
    public (string Text, int ButtonIndex)? Selected => _choices.Count == 0 ? null : _choices[_selectedIndex];

    public static MessageBoxModel FromMesg(string? body, IReadOnlyList<string?>? buttons,
        IReadOnlyList<CtdaRule>? conditions, IReadOnlyList<CtdaInput>? inputsByRule)
    {
        var model = new MessageBoxModel();
        model.SetBody(body);
        var labels = buttons ?? Array.Empty<string?>();
        if (!Passes(conditions, inputsByRule)) return model;
        for (var i = 0; i < labels.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(labels[i])) continue;
            model._choices.Add((labels[i]!, i));
        }
        if (model._choices.Count == 0) model._choices.Add(("OK", 0));
        return model;
    }

    public static MessageBoxModel FromText(string? body, IReadOnlyList<string?>? buttons)
    {
        var model = new MessageBoxModel();
        model.SetBody(body);
        var labels = buttons ?? Array.Empty<string?>();
        for (var i = 0; i < labels.Count; i++)
        {
            if (!string.IsNullOrWhiteSpace(labels[i])) model._choices.Add((labels[i]!, i));
        }
        if (model._choices.Count == 0) model._choices.Add(("OK", 0));
        return model;
    }

    public static bool Passes(IReadOnlyList<CtdaRule>? rules, IReadOnlyList<CtdaInput>? inputs)
    {
        if (rules is null || rules.Count == 0) return true;
        if (inputs is null || inputs.Count < rules.Count) return false;
        var flat = rules.ToArray();
        var verdict = RadicleCtdaAdapter.Evaluate(flat.Select(r => new ConditionRule(r.FlagsByte, r.ComparisonRaw, r.Function, r.RunOn, r.Reference)).ToArray(),
            flat.Select((_, k) => inputs[k]).Select(v => new ConditionInput(v.Known, v.Value, v.GlobalKnown, v.GlobalValue, v.ResolvedRunOn, v.ResolvedReference)).ToArray());
        return verdict.Verdict != RuleVerdict.False;
    }

    public void ShowAsHelp(string? body)
    {
        SetBody(body);
        _choices.Clear();
        _selectedIndex = 0;
        IsHelp = true;
        IsOpen = true;
        EnsureOk();
    }

    public int Choose(int visibleIndex)
    {
        if (_choices.Count == 0) return -1;
        _selectedIndex = Math.Clamp(visibleIndex, 0, _choices.Count - 1);
        var answer = _choices[_selectedIndex].ButtonIndex;
        Close();
        return answer;
    }

    public int ChooseSelected() => Choose(_selectedIndex);

    public int Dismiss()
    {
        if (_choices.Count > 0) return Choose(0);
        Close();
        return -1;
    }

    public bool Move(int delta)
    {
        if (_choices.Count == 0) return false;
        var next = Math.Clamp(_selectedIndex + delta, 0, _choices.Count - 1);
        if (next == _selectedIndex) return false;
        _selectedIndex = next;
        return true;
    }

    public void Close()
    {
        IsOpen = false;
        IsHelp = false;
    }

    private void SetBody(string? body) => Body = body ?? string.Empty;

    private void EnsureOk()
    {
        if (_choices.Count == 0) _choices.Add(("OK", 0));
    }
}
