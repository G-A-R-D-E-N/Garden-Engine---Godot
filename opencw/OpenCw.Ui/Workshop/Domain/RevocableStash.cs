using System;
using System.Collections;
using System.Collections.Generic;
using OpenCommonwealth.Services.Ui.Trade;

namespace OpenCommonwealth.Services.Ui.Workshop;

public sealed class RevocableStash(IReadOnlyList<PlayerItems> opened, Func<IReadOnlyList<PlayerItems>?> current) : IReadOnlyList<PlayerItems>
{
    public IReadOnlyList<PlayerItems>? Current() => current();

    public int Count => opened.Count;

    public PlayerItems this[int index] => opened[index];

    public IEnumerator<PlayerItems> GetEnumerator() => opened.GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
