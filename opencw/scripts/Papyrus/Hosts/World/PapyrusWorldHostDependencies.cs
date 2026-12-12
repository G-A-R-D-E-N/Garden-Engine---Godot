using System;
using System.Collections.Generic;
using Godot;
using OpenCommonwealth.Services.Interaction;
using OpenCommonwealth.Services.Papyrus.LiveState;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Session;
using OpenCommonwealth.Services.Papyrus.Vm;

namespace OpenCommonwealth;

internal sealed record PapyrusWorldHostDependencies(
    Node HostNode,
    Func<GameSession?> GetSession,
    PapyrusReferenceHost References,
    Func<string, bool> IsPlayerReference,
    ScriptedDoorLocks DoorLocks,
    KeywordOverlay Keywords,
    LocationRefTypeOverlay LocRefOverlay,
    Action<string, IReadOnlyList<PapyrusValue>> QueueStoryEvent,
    ActorValueOverlay ActorValueOverlay,
    Func<LooksMenuNativeAdapters?> GetLooks,
    CarryState CarriedForms,
    LoopingRefs RefLoops);
