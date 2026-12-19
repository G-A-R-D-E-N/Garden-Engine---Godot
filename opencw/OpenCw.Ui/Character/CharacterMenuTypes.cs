using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Menus;

namespace OpenCommonwealth.Services.Ui.Character;

public enum ValueRowKind { Stepper, Slider, Command }

public sealed record StatDef(string Id, string Label, int Min, int Max, int PointCost = 1, string Description = "");

public sealed record StatPreset(string Name, IReadOnlyDictionary<string, int> Values);
