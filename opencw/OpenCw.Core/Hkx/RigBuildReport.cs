using System;
using System.Collections.Generic;
using System.Text;

namespace OpenCommonwealth.Core.Hkx;

public sealed class RigBuildReport
{
    private const int MaxListed = 10;

    private readonly object _gate = new();
    private readonly List<string> _problems = new();
    private int _built;

    public RigBuildReport(int expected)
    {
        Expected = expected;
    }

    public int Expected { get; }

    public int Built { get { lock (_gate) return _built; } }

    public int ProblemCount { get { lock (_gate) return _problems.Count; } }

    public bool Succeeded { get { lock (_gate) return _problems.Count == 0 && _built >= Expected; } }

    public void Problem(string message)
    {
        lock (_gate) _problems.Add(message);
    }

    public void ItemBuilt()
    {
        lock (_gate) _built++;
    }

    public string Summary()
    {
        lock (_gate)
        {
            if (_problems.Count == 0 && _built >= Expected) return $"{_built}/{Expected} built successfully";
            var limit = Math.Min(_problems.Count, MaxListed);
            var sb = new StringBuilder();
            for (var i = 0; i < limit; i++)
            {
                if (i > 0) sb.Append("; ");
                sb.Append(_problems[i]);
            }
            string listed = sb.ToString();
            string more = _problems.Count > MaxListed ? $"; and {_problems.Count - MaxListed} more" : "";
            return $"{_built}/{Expected} built, {_problems.Count} problem(s): {listed}{more}";
        }
    }
}
