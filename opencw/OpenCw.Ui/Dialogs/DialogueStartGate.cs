namespace OpenCommonwealth.Services.Ui.Dialogs
{
using global::System;

public enum DialogueStartPlan
{
    Start,
    AbortStaleThenStart,
    RefuseBusy,
    RefuseTarget,
}

public static class DialogueStartGate
{
    public static DialogueStartPlan Plan(bool sessionOpen, bool ownerCanOpen, bool targetCanOpen)
    {
        if (sessionOpen && ownerCanOpen) return DialogueStartPlan.RefuseBusy;
        if (!targetCanOpen) return DialogueStartPlan.RefuseTarget;
        return sessionOpen ? DialogueStartPlan.AbortStaleThenStart : DialogueStartPlan.Start;
    }

    public static bool OpenCamera(Func<Action, Action, bool> startDialogue, Action enterCamera, Action exitCamera)
    {
        ArgumentNullException.ThrowIfNull(startDialogue);
        ArgumentNullException.ThrowIfNull(enterCamera);
        ArgumentNullException.ThrowIfNull(exitCamera);
        var entered = false;
        var finished = false;
        var queued = startDialogue(
            () =>
            {
                if (finished || entered) return;
                entered = true;
                enterCamera();
            },
            () =>
            {
                if (finished) return;
                finished = true;
                if (entered) exitCamera();
            });
        if (!queued && !finished)
        {
            finished = true;
            if (entered) exitCamera();
        }
        return queued;
    }
}
}
