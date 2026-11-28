using NetSwitchTray.Models;
using NetSwitchTray.Services;
using Xunit;

namespace NetSwitchTray.Tests;

public sealed class SwitchCoordinatorTests
{
    private static readonly SwitchCoordinatorOptions FastOptions = new()
    {
        CommandReturnTimeout = TimeSpan.FromMilliseconds(150),
        StateConfirmTimeout = TimeSpan.FromMilliseconds(150),
        LinkReadyTimeout = TimeSpan.FromMilliseconds(150),
        ScheduledReadyTimeout = TimeSpan.FromMilliseconds(150),
        PollInterval = TimeSpan.FromMilliseconds(15),
        PostDisableStabilityDelay = TimeSpan.FromMilliseconds(20),
        RollbackVerifyTimeout = TimeSpan.FromMilliseconds(100)
    };

    private sealed class FakeBackend : INetworkAdapterBackend
    {
        public Dictionary<string, AdapterState> States { get; } = new();
        public List<string> EnableCalls { get; } = new();
        public List<string> DisableCalls { get; } = new();

        public Func<string, Task<AdapterCommandResult>>? CustomEnable { get; set; }
        public Func<string, Task<AdapterCommandResult>>? CustomDisable { get; set; }

        public FakeBackend(AdapterState telecom, AdapterState mobile)
        {
            States[NetworkSnapshot.TelecomName] = telecom;
            States[NetworkSnapshot.MobileName] = mobile;
        }

        public Task<AdapterState> GetAdapterStateAsync(string adapterName, CancellationToken cancellationToken = default)
        {
            return Task.FromResult(States.TryGetValue(adapterName, out var s) ? s : AdapterState.Missing(adapterName));
        }

        public Task<NetworkSnapshot> GetSnapshotAsync(CancellationToken cancellationToken = default)
        {
            return Task.FromResult(new NetworkSnapshot(
                States[NetworkSnapshot.TelecomName],
                States[NetworkSnapshot.MobileName],
                DateTime.Now));
        }

        public async Task<AdapterCommandResult> EnableAdapterAsync(string adapterName)
        {
            EnableCalls.Add(adapterName);
            if (CustomEnable is not null)
            {
                return await CustomEnable(adapterName);
            }

            var current = States[adapterName];
            States[adapterName] = new AdapterState(current.Name, current.Exists, true, true, true, true);
            return AdapterCommandResult.Ok;
        }

        public async Task<AdapterCommandResult> DisableAdapterAsync(string adapterName)
        {
            DisableCalls.Add(adapterName);
            if (CustomDisable is not null)
            {
                return await CustomDisable(adapterName);
            }

            var current = States[adapterName];
            States[adapterName] = new AdapterState(current.Name, current.Exists, false, false, false, false);
            return AdapterCommandResult.Ok;
        }

        public Task<AdapterCommandResult> SetInterfaceMetricAsync(uint interfaceIndex, int metric)
        {
            return Task.FromResult(AdapterCommandResult.Ok);
        }

        public Task<IList<string>> ListAllAdapterNamesAsync(CancellationToken cancellationToken = default)
        {
            IList<string> list = new List<string>(States.Keys);
            return Task.FromResult(list);
        }
    }

    private static AdapterState Up(string name, bool ip = true, bool route = true, int? metric = null, bool primary = false) =>
        new(name, exists: true, isEnabled: true, isLinkReady: true, hasValidIp: ip, hasDefaultRoute: route, defaultRouteMetric: metric, isPrimaryDefaultRoute: primary);

    private static AdapterState Down(string name) =>
        new(name, exists: true, isEnabled: false, isLinkReady: false, hasValidIp: false, hasDefaultRoute: false);

    [Fact]
    public async Task SwitchToMobile_WhenBothEnabled_OnlyReadsMobileAndDisablesTelecom()
    {
        var backend = new FakeBackend(Up("电信"), Up("移动"));
        var coordinator = new SwitchCoordinator(backend, FastOptions);

        var result = await coordinator.ExecuteSwitchAsync(SwitchAction.ToMobile, isScheduled: false);

        Assert.Equal(SwitchOutcomeKind.Succeeded, result.Kind);
        Assert.Empty(backend.EnableCalls); // 目标移动早已启用，只读取状态，不下发启用
        Assert.Equal(new[] { "电信" }, backend.DisableCalls);
        Assert.Equal(NetworkMode.MobileOnly, result.LatestSnapshot.Mode);
    }

    [Fact]
    public async Task SwitchToMobile_WhenMobileDisabled_EnablesMobileFirstThenDisablesTelecom()
    {
        var backend = new FakeBackend(Up("电信"), Down("移动"));
        var coordinator = new SwitchCoordinator(backend, FastOptions);

        var result = await coordinator.ExecuteSwitchAsync(SwitchAction.ToMobile, isScheduled: false);

        Assert.Equal(SwitchOutcomeKind.Succeeded, result.Kind);
        Assert.Equal(new[] { "移动" }, backend.EnableCalls);
        Assert.Equal(new[] { "电信" }, backend.DisableCalls);
        Assert.Equal(NetworkMode.MobileOnly, result.LatestSnapshot.Mode);
    }

    [Fact]
    public async Task ManualSwitch_AbortsBeforeDisablingSource_WhenTargetLinkNotReady()
    {
        var mobileNoLink = new AdapterState("移动", true, true, IsLinkReady: false, HasValidIp: false, HasDefaultRoute: false);
        var backend = new FakeBackend(Up("电信"), mobileNoLink);
        var coordinator = new SwitchCoordinator(backend, FastOptions);

        var result = await coordinator.ExecuteSwitchAsync(SwitchAction.ToMobile, isScheduled: false);

        Assert.Equal(SwitchOutcomeKind.FailedTargetNotReady, result.Kind);
        Assert.Empty(backend.DisableCalls); // 未停用原网卡电信
        Assert.True(backend.States["电信"].IsEnabled);
    }

    [Fact]
    public async Task ScheduledSwitch_RequiresIpAndDefaultRoute_BeforeDisablingTelecom()
    {
        // 双启用且当前默认网络为电信（跃点 25），移动链路就绪但无默认路由
        var telecomPrimary = Up("电信", ip: true, route: true, metric: 25, primary: true);
        var mobileNoRoute = Up("移动", ip: true, route: false);
        var backend = new FakeBackend(telecomPrimary, mobileNoRoute);
        var coordinator = new SwitchCoordinator(backend, FastOptions);

        var result = await coordinator.ExecuteSwitchAsync(SwitchAction.ToMobile, isScheduled: true);

        Assert.Equal(SwitchOutcomeKind.FailedTargetNotReady, result.Kind);
        Assert.Empty(backend.DisableCalls);
        Assert.True(backend.States["电信"].IsEnabled);
    }

    [Fact]
    public async Task ScheduledSwitch_SkipsWhenCurrentDefaultNetworkIsAlreadyMobile()
    {
        // 双启用，但按跃点当前默认网络是移动（25 < 35），18:30 应跳过切换
        var telecomBackup = Up("电信", ip: true, route: true, metric: 35, primary: false);
        var mobilePrimary = Up("移动", ip: true, route: true, metric: 25, primary: true);
        var backend = new FakeBackend(telecomBackup, mobilePrimary);
        var coordinator = new SwitchCoordinator(backend, FastOptions);

        var result = await coordinator.ExecuteSwitchAsync(SwitchAction.ToMobile, isScheduled: true);

        Assert.Equal(SwitchOutcomeKind.NoOpAlreadyInTargetState, result.Kind);
        Assert.Empty(backend.EnableCalls);
        Assert.Empty(backend.DisableCalls);
        Assert.Equal(NetworkMode.BothEnabled, result.LatestSnapshot.Mode);
    }

    [Fact]
    public async Task ScheduledSwitch_SwitchesFromDualToMobile_WhenTelecomIsCurrentDefault()
    {
        // 双启用且当前默认网络为电信（25 < 35），18:30 切到仅移动
        var telecomPrimary = Up("电信", ip: true, route: true, metric: 25, primary: true);
        var mobileBackup = Up("移动", ip: true, route: true, metric: 35, primary: false);
        var backend = new FakeBackend(telecomPrimary, mobileBackup);
        var coordinator = new SwitchCoordinator(backend, FastOptions);

        var result = await coordinator.ExecuteSwitchAsync(SwitchAction.ToMobile, isScheduled: true);

        Assert.Equal(SwitchOutcomeKind.Succeeded, result.Kind);
        Assert.Empty(backend.EnableCalls);
        Assert.Equal(new[] { "电信" }, backend.DisableCalls);
        Assert.Equal(NetworkMode.MobileOnly, result.LatestSnapshot.Mode);
    }

    [Fact]
    public async Task TargetDropsDuringSwitch_AutomaticallyRollsBackSourceAdapter()
    {
        var backend = new FakeBackend(Up("电信"), Up("移动"));
        backend.CustomDisable = name =>
        {
            // 停用电信后模拟移动链路意外掉线
            backend.States[name] = Down(name);
            var m = backend.States["移动"];
            backend.States["移动"] = new AdapterState(m.Name, m.Exists, m.IsEnabled, false, m.HasValidIp, m.HasDefaultRoute);
            return Task.FromResult(AdapterCommandResult.Ok);
        };

        var coordinator = new SwitchCoordinator(backend, FastOptions);
        var result = await coordinator.ExecuteSwitchAsync(SwitchAction.ToMobile, isScheduled: false);

        Assert.Equal(SwitchOutcomeKind.RolledBackAfterTargetFailure, result.Kind);
        Assert.Contains("电信", backend.EnableCalls); // 已自动尝试恢复原网卡电信
        Assert.True(backend.States["电信"].IsEnabled);
    }

    [Fact]
    public async Task HangingOsCommand_PausesSubsequentSwitchesToPreventConflict()
    {
        var hungTcs = new TaskCompletionSource<AdapterCommandResult>();
        var backend = new FakeBackend(Up("电信"), Up("移动"));
        backend.CustomDisable = _ => hungTcs.Task;

        var coordinator = new SwitchCoordinator(backend, FastOptions);
        var first = await coordinator.ExecuteSwitchAsync(SwitchAction.ToMobile, isScheduled: false);

        Assert.Equal(SwitchOutcomeKind.PausedUnconfirmedCommand, first.Kind);
        Assert.True(coordinator.IsPaused);
        Assert.True(coordinator.PauseState.HasPendingOsCall);

        // 后续切换必须被拒绝，不能发出第二条冲突指令
        var second = await coordinator.ExecuteSwitchAsync(SwitchAction.ToTelecom, isScheduled: false);
        Assert.Equal(SwitchOutcomeKind.RejectedBusyOrPaused, second.Kind);
        Assert.Single(backend.DisableCalls);

        // 挂起指令未返回前，无法解除暂停
        var resumedBefore = await coordinator.TryVerifyAndResumeAsync();
        Assert.False(resumedBefore.Resumed);

        // 模拟 Windows 延迟返回，随后可重新检测恢复
        hungTcs.SetResult(AdapterCommandResult.Ok);
        await Task.Delay(40);
        var resumedAfter = await coordinator.TryVerifyAndResumeAsync();
        Assert.True(resumedAfter.Resumed);
        Assert.False(coordinator.IsPaused);
    }

    [Fact]
    public async Task EnableBoth_OnlyEnablesDisabledAdapter()
    {
        var backend = new FakeBackend(Up("电信"), Down("移动"));
        var coordinator = new SwitchCoordinator(backend, FastOptions);

        var result = await coordinator.ExecuteSwitchAsync(SwitchAction.EnableBoth);

        Assert.Equal(SwitchOutcomeKind.Succeeded, result.Kind);
        Assert.Equal(new[] { "移动" }, backend.EnableCalls);
        Assert.Equal(NetworkMode.BothEnabled, result.LatestSnapshot.Mode);
    }
}
