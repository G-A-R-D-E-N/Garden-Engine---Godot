using System;
using System.Collections.Generic;
using OpenCommonwealth.Services.Papyrus.Natives;
using OpenCommonwealth.Services.Papyrus.Vm;
using Xunit;

namespace OpenCw.Papyrus.Tests;

public sealed class Wave8ChargenNativesTests : HostFixture
{
    private static EvidenceGate Gate() =>
        TestHosts.Gate((ChargenNativeAdapters.SystemKey, "ENGINE_POLICY"), (LooksMenuNativeAdapters.SystemKey, "ENGINE_POLICY"), (NativeWait.Key, "ENGINE_POLICY"));

    [Fact]
    public void ShowSpecialMenu_forwards_hideName_and_bonusPoints_via_pending_request()
    {
        var gate = Gate();
        var host = Track(TestHosts.Create(HostKind.Radicle, gate));
        var adapter = new ChargenNativeAdapters(host, gate, (_, _, _) => false, _ => { });
        bool? capturedHide = null;
        int? capturedPoints = null;
        adapter.OpenSpecialMenu = (_, completed) =>
        {
            capturedHide = adapter.PendingSpecialMenu.HideName;
            capturedPoints = adapter.PendingSpecialMenu.BonusPoints;
            completed(new SpecialAllocationResult(new Dictionary<string, int>(), "Nate", true));
            return true;
        };

        var token = adapter.TryBeginSpecialMenuWait(hideName: true, bonusPoints: 1);
        Assert.Null(token);
        Assert.True(capturedHide);
        Assert.Equal(1, capturedPoints);
        Assert.Equal(default, adapter.PendingSpecialMenu);
    }

    [Fact]
    public void ShowRaceMenu_forwards_target_and_vendor_to_looks_host()
    {
        var gate = Gate();
        var host = Track(TestHosts.Create(HostKind.Radicle, gate));
        var registrations = new EventRegistrations();
        var looksHost = new SpyLooksHost();
        var adapter = new LooksMenuNativeAdapters(host, gate, registrations, looksHost);

        adapter.OpenRaceMenu(mode: 1, femaleSpouse: "spouseF", maleSpouse: "spouseM", menuTarget: "chairRef", vendor: "vendorRef");

        Assert.Equal(1, looksHost.Mode);
        Assert.Equal("chairRef", looksHost.MenuTarget);
        Assert.Equal("vendorRef", looksHost.Vendor);
        Assert.Equal("spouseF", looksHost.FemaleSpouse);
        Assert.Equal("spouseM", looksHost.MaleSpouse);
    }

    private sealed class SpyLooksHost : ILooksMenuNativeHost
    {
        public int Mode { get; private set; }
        public string? FemaleSpouse { get; private set; }
        public string? MaleSpouse { get; private set; }
        public string? MenuTarget { get; private set; }
        public string? Vendor { get; private set; }

        public void SetMenuSpouses(string? femaleRefKey, string? maleRefKey)
        {
            FemaleSpouse = femaleRefKey;
            MaleSpouse = maleRefKey;
        }

        public void SetMenuVendor(string? menuTarget, string? vendor)
        {
            MenuTarget = menuTarget;
            Vendor = vendor;
        }

        public bool Open(int mode, Action closed)
        {
            Mode = mode;
            closed();
            return true;
        }
    }
}
