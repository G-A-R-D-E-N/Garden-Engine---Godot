using System;
using System.Collections.Generic;

namespace OpenCommonwealth.Services.Ui.Dialogs;

public static class ConfirmationPrompt
{
    public const int Confirm = 1;
    public const int Cancel = 0;

    public static string Body(string? title, string body) =>
        string.IsNullOrWhiteSpace(title) || title == body ? body : title + "\n\n" + body;

    public static IReadOnlyList<(string Text, int ButtonIndex)> Choices(string confirmLabel, string cancelLabel) =>
        [(confirmLabel, Confirm), (cancelLabel, Cancel)];

    public static bool Confirmed(int buttonIndex) => buttonIndex == Confirm;
}

public static class MessageBoxDismissal
{
    public const int Leave = -1;

    public static bool Allowed(int? cancelButton) => cancelButton.HasValue;

    public static Action<int> Leavable(Action<int> chosen) => id =>
    {
        if (id != Leave) chosen(id);
    };
}
