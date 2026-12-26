namespace OpenCommonwealth.Services.Ui.Dialogs
{
using global::Radicle.Interop;

public sealed record VoiceRef(FormKey Info, int ResponseNumber, FormKey? VoiceType, bool PlayerLine = false, FormKey? SharedInfo = null,
    FormKey? SpeakerIdle = null, FormKey? ListenerIdle = null);
}
