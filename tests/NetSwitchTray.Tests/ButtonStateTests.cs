using NetSwitchTray.Models;
using Xunit;

namespace NetSwitchTray.Tests;

public sealed class ButtonStateTests
{
    private static AdapterState Make(string name, bool enabled) =>
        new(name, Exists: true, IsEnabled: enabled, IsLinkReady: enabled, HasValidIp: enabled, HasDefaultRoute: enabled);

    [Fact]
    public void OnlyMobileEnabled_DisablesSwitchToMobile_EnablesOthers()
    {
        var snap = new NetworkSnapshot(Make("电信", false), Make("移动", true), DateTime.Now);
        var state = ButtonStates.Compute(snap, isBusy: false, isPaused: false);

        Assert.False(state.CanSwitchToMobile);
        Assert.True(state.CanSwitchToTelecom);
        Assert.True(state.CanEnableBoth);
    }

    [Fact]
    public void OnlyTelecomEnabled_DisablesSwitchToTelecom_EnablesOthers()
    {
        var snap = new NetworkSnapshot(Make("电信", true), Make("移动", false), DateTime.Now);
        var state = ButtonStates.Compute(snap, isBusy: false, isPaused: false);

        Assert.True(state.CanSwitchToMobile);
        Assert.False(state.CanSwitchToTelecom);
        Assert.True(state.CanEnableBoth);
    }

    [Fact]
    public void BothEnabled_DisablesEnableBoth_EnablesBothSingleSwitches()
    {
        var snap = new NetworkSnapshot(Make("电信", true), Make("移动", true), DateTime.Now);
        var state = ButtonStates.Compute(snap, isBusy: false, isPaused: false);

        Assert.True(state.CanSwitchToMobile);
        Assert.True(state.CanSwitchToTelecom);
        Assert.False(state.CanEnableBoth);
    }

    [Fact]
    public void NoneEnabled_EnablesAllThreeButtons()
    {
        var snap = new NetworkSnapshot(Make("电信", false), Make("移动", false), DateTime.Now);
        var state = ButtonStates.Compute(snap, isBusy: false, isPaused: false);

        Assert.True(state.CanSwitchToMobile);
        Assert.True(state.CanSwitchToTelecom);
        Assert.True(state.CanEnableBoth);
    }

    [Fact]
    public void BusyOrPaused_DisablesAllButtons()
    {
        var snap = new NetworkSnapshot(Make("电信", true), Make("移动", true), DateTime.Now);

        var busy = ButtonStates.Compute(snap, isBusy: true, isPaused: false);
        Assert.False(busy.CanSwitchToMobile);
        Assert.False(busy.CanSwitchToTelecom);
        Assert.False(busy.CanEnableBoth);

        var paused = ButtonStates.Compute(snap, isBusy: false, isPaused: true);
        Assert.False(paused.CanSwitchToMobile);
        Assert.False(paused.CanSwitchToTelecom);
        Assert.False(paused.CanEnableBoth);
    }
}
