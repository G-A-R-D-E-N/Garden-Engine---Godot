using System;
using System.Collections.Generic;
using OpenCommonwealth.Core;

namespace OpenCommonwealth.Net.Session;

public enum SettlementPermissionMode : byte
{
    HostOnly = 0,
    TrustedFriends = 1,
    Everyone = 2,
}

public sealed class SettlementPermissionGuard
{
    private readonly object _sync = new();
    private readonly HashSet<string> _trustedAccounts = new(StringComparer.OrdinalIgnoreCase);

    public int Mode { get; set; } = (int)SettlementPermissionMode.HostOnly;

    public IReadOnlyCollection<string> TrustedAccounts
    {
        get
        {
            lock (_sync)
            {
                return new List<string>(_trustedAccounts);
            }
        }
    }

    public bool AddTrustedAccount(string accountId)
    {
        if (string.IsNullOrWhiteSpace(accountId))
        {
            return false;
        }

        lock (_sync)
        {
            return _trustedAccounts.Add(accountId.Trim());
        }
    }

    public bool RemoveTrustedAccount(string accountId)
    {
        if (string.IsNullOrWhiteSpace(accountId))
        {
            return false;
        }

        lock (_sync)
        {
            return _trustedAccounts.Remove(accountId.Trim());
        }
    }

    public bool IsTrusted(string accountId)
    {
        if (string.IsNullOrWhiteSpace(accountId))
        {
            return false;
        }

        lock (_sync)
        {
            return _trustedAccounts.Contains(accountId.Trim());
        }
    }

    public bool CanBuildOrScrap(PlayerId actor, string accountId, bool isHost)
    {
        if (!actor.IsValid)
        {
            return false;
        }

        if (isHost)
        {
            return true;
        }

        return Mode switch
        {
            (int)SettlementPermissionMode.Everyone => true,
            (int)SettlementPermissionMode.TrustedFriends => IsTrusted(accountId),
            _ => false,
        };
    }
}

public sealed class PersonalStashLedger
{
    private readonly object _sync = new();
    private readonly Dictionary<string, Dictionary<string, int>> _stashes =
        new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, int> GetItems(string accountId)
    {
        if (string.IsNullOrWhiteSpace(accountId))
        {
            return new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        }

        lock (_sync)
        {
            if (!_stashes.TryGetValue(accountId.Trim(), out var items))
            {
                return new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            }

            return new Dictionary<string, int>(items, StringComparer.OrdinalIgnoreCase);
        }
    }

    public bool Deposit(string accountId, string formKey, int qty)
    {
        if (string.IsNullOrWhiteSpace(accountId) || string.IsNullOrWhiteSpace(formKey) || qty <= 0)
        {
            return false;
        }

        string account = accountId.Trim();
        string item = formKey.Trim();
        lock (_sync)
        {
            if (!_stashes.TryGetValue(account, out var items))
            {
                items = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                _stashes[account] = items;
            }

            items.TryGetValue(item, out int current);
            items[item] = current + qty;
            return true;
        }
    }

    public bool TryWithdraw(string accountId, string formKey, int qty)
    {
        if (string.IsNullOrWhiteSpace(accountId) || string.IsNullOrWhiteSpace(formKey) || qty <= 0)
        {
            return false;
        }

        string account = accountId.Trim();
        string item = formKey.Trim();
        lock (_sync)
        {
            if (!_stashes.TryGetValue(account, out var items) ||
                !items.TryGetValue(item, out int current) ||
                current < qty)
            {
                return false;
            }

            int remaining = current - qty;
            if (remaining <= 0)
            {
                items.Remove(item);
            }
            else
            {
                items[item] = remaining;
            }

            return true;
        }
    }

    public void Clear()
    {
        lock (_sync)
        {
            _stashes.Clear();
        }
    }
}

public sealed class PlayerModerationRegistry
{
    private readonly object _sync = new();
    private readonly HashSet<PlayerId> _globallyMuted = new();
    private readonly Dictionary<PlayerId, HashSet<PlayerId>> _viewerMutes = new();
    private readonly HashSet<string> _blockedAccounts = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<PlayerId, double> _lastActivitySeconds = new();

    public void MuteGlobal(PlayerId target)
    {
        if (!target.IsValid)
        {
            return;
        }

        lock (_sync)
        {
            _globallyMuted.Add(target);
        }
    }

    public void UnmuteGlobal(PlayerId target)
    {
        if (!target.IsValid)
        {
            return;
        }

        lock (_sync)
        {
            _globallyMuted.Remove(target);
        }
    }

    public void MuteForViewer(PlayerId viewer, PlayerId target)
    {
        if (!viewer.IsValid || !target.IsValid || viewer == target)
        {
            return;
        }

        lock (_sync)
        {
            if (!_viewerMutes.TryGetValue(viewer, out var set))
            {
                set = new HashSet<PlayerId>();
                _viewerMutes[viewer] = set;
            }

            set.Add(target);
        }
    }

    public void UnmuteForViewer(PlayerId viewer, PlayerId target)
    {
        if (!viewer.IsValid || !target.IsValid)
        {
            return;
        }

        lock (_sync)
        {
            if (_viewerMutes.TryGetValue(viewer, out var set))
            {
                set.Remove(target);
                if (set.Count == 0)
                {
                    _viewerMutes.Remove(viewer);
                }
            }
        }
    }

    public bool IsMuted(PlayerId viewer, PlayerId speaker)
    {
        if (!speaker.IsValid)
        {
            return false;
        }

        lock (_sync)
        {
            if (_globallyMuted.Contains(speaker))
            {
                return true;
            }

            return viewer.IsValid &&
                   _viewerMutes.TryGetValue(viewer, out var set) &&
                   set.Contains(speaker);
        }
    }

    public bool IsGloballyMuted(PlayerId speaker)
    {
        if (!speaker.IsValid)
        {
            return false;
        }

        lock (_sync)
        {
            return _globallyMuted.Contains(speaker);
        }
    }

    public bool BlockAccount(string accountId)
    {
        if (string.IsNullOrWhiteSpace(accountId))
        {
            return false;
        }

        lock (_sync)
        {
            return _blockedAccounts.Add(accountId.Trim());
        }
    }

    public bool UnblockAccount(string accountId)
    {
        if (string.IsNullOrWhiteSpace(accountId))
        {
            return false;
        }

        lock (_sync)
        {
            return _blockedAccounts.Remove(accountId.Trim());
        }
    }

    public bool IsAccountBlocked(string accountId)
    {
        if (string.IsNullOrWhiteSpace(accountId))
        {
            return false;
        }

        lock (_sync)
        {
            return _blockedAccounts.Contains(accountId.Trim());
        }
    }

    public void RecordActivity(PlayerId player, double nowSeconds)
    {
        if (!player.IsValid)
        {
            return;
        }

        lock (_sync)
        {
            _lastActivitySeconds[player] = nowSeconds;
        }
    }

    public List<PlayerId> GetAfkPlayers(double nowSeconds, double timeoutSeconds)
    {
        var afk = new List<PlayerId>();
        if (timeoutSeconds <= 0.0)
        {
            return afk;
        }

        lock (_sync)
        {
            foreach (var pair in _lastActivitySeconds)
            {
                if (nowSeconds - pair.Value >= timeoutSeconds)
                {
                    afk.Add(pair.Key);
                }
            }
        }

        return afk;
    }

    public void ClearPlayer(PlayerId player)
    {
        if (!player.IsValid)
        {
            return;
        }

        lock (_sync)
        {
            _globallyMuted.Remove(player);
            _viewerMutes.Remove(player);
            _lastActivitySeconds.Remove(player);
            foreach (var pair in _viewerMutes)
            {
                pair.Value.Remove(player);
            }
        }
    }
}
