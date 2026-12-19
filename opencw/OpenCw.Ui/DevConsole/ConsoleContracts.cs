using System.Collections.Generic;

namespace OpenCommonwealth.Services.Ui.DevConsole;

public interface IConsoleHost
{
    ConsoleResult Execute(string line, ConsoleTarget? target);

    IReadOnlyList<string> Complete(string prefix);

    ConsoleTarget? Pick(double x, double y);
}
