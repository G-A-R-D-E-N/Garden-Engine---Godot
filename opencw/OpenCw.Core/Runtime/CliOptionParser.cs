using System;
using System.Collections.Generic;
using System.Globalization;

namespace OpenCommonwealth.Core;

public sealed class CliOptionSet<TState>
{
    private delegate (int NextIndex, string? Error) ExactHandler(TState state, string[] raw, int index);
    private delegate void EqualsHandler(TState state, string rawToken, string value, Action<string>? warn);

    private readonly Dictionary<string, ExactHandler> _exact = new(StringComparer.Ordinal);
    private readonly Dictionary<string, EqualsHandler> _equals = new(StringComparer.Ordinal);

    public static bool HasValue(string[] raw, int index) =>
        index + 1 < raw.Length && !raw[index + 1].StartsWith("--", StringComparison.Ordinal);

    public static bool TryParseIntPair(string? text, out int x, out int y)
    {
        x = 0;
        y = 0;
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }
        var parts = text.Split(',');
        return parts.Length == 2
            && int.TryParse(parts[0].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out x)
            && int.TryParse(parts[1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out y);
    }

    public CliOptionSet<TState> Flag(string name, Action<TState> apply)
    {
        ArgumentNullException.ThrowIfNull(apply);
        _exact.Add(name, (state, _, index) =>
        {
            apply(state);
            return (index, null);
        });
        return this;
    }

    public CliOptionSet<TState> Value(string name, Func<TState, string, string?> apply, string? missingError = null)
    {
        ArgumentNullException.ThrowIfNull(apply);
        _exact.Add(name, (state, raw, index) =>
        {
            if (!HasValue(raw, index))
            {
                return (index, missingError ?? $"{name} is missing its value.");
            }
            return (index + 1, apply(state, raw[index + 1]));
        });
        return this;
    }

    public CliOptionSet<TState> String(string name, Action<TState, string> apply, string? missingError = null)
    {
        ArgumentNullException.ThrowIfNull(apply);
        return Value(name, (state, value) =>
        {
            apply(state, value);
            return null;
        }, missingError);
    }

    public CliOptionSet<TState> NonEmptyString(string name, Action<TState, string> apply, string error)
    {
        ArgumentNullException.ThrowIfNull(apply);
        return Value(name, (state, value) =>
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return error;
            }
            apply(state, value);
            return null;
        }, error);
    }

    public CliOptionSet<TState> Int(string name, Action<TState, int> apply, string error, int? min = null, int? max = null)
    {
        ArgumentNullException.ThrowIfNull(apply);
        return Value(name, (state, text) =>
        {
            if (!TryParseInt(text, min, max, clamp: false, validate: null, out var value))
            {
                return error;
            }
            apply(state, value);
            return null;
        }, error);
    }

    public CliOptionSet<TState> Double(
        string name,
        Action<TState, double> apply,
        string error,
        bool requireFinite = true,
        double? min = null,
        bool minExclusive = false)
    {
        ArgumentNullException.ThrowIfNull(apply);
        return Value(name, (state, text) =>
        {
            if (!TryParseDouble(text, requireFinite, min, minExclusive, out var value))
            {
                return error;
            }
            apply(state, value);
            return null;
        }, error);
    }

    public CliOptionSet<TState> Float(
        string name,
        Action<TState, float> apply,
        string error,
        bool requireFinite = true,
        float? min = null)
    {
        ArgumentNullException.ThrowIfNull(apply);
        return Value(name, (state, text) =>
        {
            if (!float.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                || (requireFinite && !float.IsFinite(value))
                || (min is not null && value < min.Value))
            {
                return error;
            }
            apply(state, value);
            return null;
        }, error);
    }

    public CliOptionSet<TState> IntPair(string name, Action<TState, int, int> apply, string error)
    {
        ArgumentNullException.ThrowIfNull(apply);
        return Value(name, (state, text) =>
        {
            if (!TryParseIntPair(text, out var x, out var y))
            {
                return error;
            }
            apply(state, x, y);
            return null;
        }, error);
    }

    public CliOptionSet<TState> OptionalInt(
        string name,
        Action<TState> onSeen,
        Action<TState, int> applyValue,
        string invalidError,
        int? min = null,
        int? max = null)
    {
        ArgumentNullException.ThrowIfNull(onSeen);
        ArgumentNullException.ThrowIfNull(applyValue);
        _exact.Add(name, (state, raw, index) =>
        {
            onSeen(state);
            if (!HasValue(raw, index))
            {
                return (index, null);
            }
            if (!TryParseInt(raw[index + 1], min, max, clamp: false, validate: null, out var value))
            {
                return (index + 1, invalidError);
            }
            applyValue(state, value);
            return (index + 1, null);
        });
        return this;
    }

    public CliOptionSet<TState> EqualsString(string prefix, Action<TState, string> apply)
    {
        ArgumentNullException.ThrowIfNull(apply);
        ValidateEqualsPrefix(prefix);
        _equals.Add(prefix, (state, _, value, _) => apply(state, value));
        return this;
    }

    public CliOptionSet<TState> EqualsInt(
        string prefix,
        Action<TState, int> apply,
        string expectedMessage,
        int? min = null,
        int? max = null,
        bool clamp = false,
        Func<int, bool>? validate = null)
    {
        ArgumentNullException.ThrowIfNull(apply);
        return AddEqualsValidated(prefix, expectedMessage, (string value, out int parsed) =>
            TryParseInt(value, min, max, clamp, validate, out parsed), apply);
    }

    public CliOptionSet<TState> EqualsDouble(
        string prefix,
        Action<TState, double> apply,
        string expectedMessage,
        bool requireFinite = false,
        double? min = null,
        bool minExclusive = false)
    {
        ArgumentNullException.ThrowIfNull(apply);
        return AddEqualsValidated(prefix, expectedMessage, (string value, out double parsed) =>
            TryParseDouble(value, requireFinite, min, minExclusive, out parsed), apply);
    }

    public CliOptionSet<TState> EqualsEnum<TEnum>(
        string prefix,
        Action<TState, TEnum> apply,
        string expectedMessage)
        where TEnum : struct, Enum
    {
        ArgumentNullException.ThrowIfNull(apply);
        return AddEqualsValidated(prefix, expectedMessage, (string value, out TEnum parsed) =>
            Enum.TryParse(value, ignoreCase: true, out parsed) && Enum.IsDefined(parsed), apply);
    }

    public string? Parse(
        string[] raw,
        TState state,
        Action<string>? warn = null,
        Action<string>? onUnknown = null)
    {
        ArgumentNullException.ThrowIfNull(raw);
        ArgumentNullException.ThrowIfNull(state);

        string? firstError = null;
        for (int i = 0; i < raw.Length; i++)
        {
            var token = raw[i];
            if (_exact.TryGetValue(token, out var exactHandler))
            {
                var (nextIndex, error) = exactHandler(state, raw, i);
                i = nextIndex;
                firstError ??= error;
                continue;
            }

            var eqIndex = token.IndexOf('=');
            if (eqIndex > 0 && _equals.TryGetValue(token[..(eqIndex + 1)], out var equalsHandler))
            {
                equalsHandler(state, token, token[(eqIndex + 1)..], warn);
                continue;
            }

            onUnknown?.Invoke(token);
        }

        return firstError;
    }

    private delegate bool TryParseValue<TValue>(string text, out TValue value);

    private CliOptionSet<TState> AddEqualsValidated<TValue>(
        string prefix,
        string expectedMessage,
        TryParseValue<TValue> tryParse,
        Action<TState, TValue> apply)
    {
        ValidateEqualsPrefix(prefix);
        _equals.Add(prefix, (state, rawToken, value, warn) =>
        {
            if (tryParse(value, out var parsed))
            {
                apply(state, parsed);
            }
            else
            {
                warn?.Invoke($"Ignoring {rawToken}: {expectedMessage}");
            }
        });
        return this;
    }

    private static void ValidateEqualsPrefix(string prefix)
    {
        if (string.IsNullOrEmpty(prefix) || !prefix.EndsWith('='))
        {
            throw new ArgumentException("Equals option prefix must end with '='.", nameof(prefix));
        }
    }

    private static bool TryParseInt(
        string text,
        int? min,
        int? max,
        bool clamp,
        Func<int, bool>? validate,
        out int value)
    {
        if (!int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value))
        {
            return false;
        }
        if (clamp)
        {
            if (min is not null && value < min.Value)
            {
                value = min.Value;
            }
            if (max is not null && value > max.Value)
            {
                value = max.Value;
            }
            return validate is null || validate(value);
        }
        return (min is null || value >= min.Value)
            && (max is null || value <= max.Value)
            && (validate is null || validate(value));
    }

    private static bool TryParseDouble(
        string text,
        bool requireFinite,
        double? min,
        bool minExclusive,
        out double value)
    {
        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
        {
            return false;
        }
        if (requireFinite && !double.IsFinite(value))
        {
            return false;
        }
        if (min is not null)
        {
            return minExclusive ? value > min.Value : value >= min.Value;
        }
        return true;
    }
}
