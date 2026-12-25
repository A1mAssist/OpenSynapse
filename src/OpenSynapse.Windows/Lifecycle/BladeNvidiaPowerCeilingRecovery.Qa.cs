using OpenSynapse.Core.Devices;

namespace OpenSynapse.Windows.Lifecycle;

/// <summary>
/// Direct checks for the Blade HyperBoost power-ceiling recovery. Run the app with
/// --qa-blade-nvidia-recovery: it prints PASS/FAIL lines and exits 0 when all pass.
/// </summary>
internal static class BladeNvidiaPowerCeilingRecoveryQa
{
    public static int Run()
    {
        var affected = new[] { Blade(0x029F) };
        var other = new[] { Blade(0x0282) };
        var failures = 0;

        void Check(string name, bool passed)
        {
            Console.WriteLine($"{(passed ? "PASS" : "FAIL")} {name}");
            if (!passed) failures++;
        }

        var request = new OpenSynapseServiceRequest(
            OpenSynapseServiceProtocol.Version,
            OpenSynapseServiceProtocol.RestartNvidiaPlatformControllerOperation,
            Enabled: null);
        Check("parse restart-nvidia-platform-controller",
            OpenSynapseServiceRequestParser.Parse(request) ==
                OpenSynapseServiceAction.RestartNvidiaPlatformController);

        Check("restart-nvidia-platform-controller is a pnpWrite",
            OpenSynapseServiceProtocol.IsPnpWriteOperation(
                OpenSynapseServiceProtocol.RestartNvidiaPlatformControllerOperation));
        Check("status is not a pnpWrite",
            !OpenSynapseServiceProtocol.IsPnpWriteOperation(OpenSynapseServiceProtocol.StatusOperation));

        Check("029F is affected", BladeNvidiaPowerCeilingRecovery.IsAffectedBlade(affected));
        Check("other Blade is not affected", !BladeNvidiaPowerCeilingRecovery.IsAffectedBlade(other));
        Check("entering Hyperboost on 029F recovers",
            BladeNvidiaPowerCeilingRecovery.ShouldRecoverAfterHyperboost(
                affected, BladePerformanceMode.Hyperboost, BladePerformanceMode.Custom));
        Check("non-Hyperboost does not recover",
            !BladeNvidiaPowerCeilingRecovery.ShouldRecoverAfterHyperboost(
                affected, BladePerformanceMode.Balanced, BladePerformanceMode.Custom));
        Check("re-applying Hyperboost does not recover again",
            !BladeNvidiaPowerCeilingRecovery.ShouldRecoverAfterHyperboost(
                affected, BladePerformanceMode.Hyperboost, BladePerformanceMode.Hyperboost));
        Check("an unknown previous mode does not prove Hyperboost entry",
            !BladeNvidiaPowerCeilingRecovery.ShouldRecoverAfterHyperboost(
                affected, BladePerformanceMode.Hyperboost, previous: null));

        var elevatedCalled = false;
        var cancelled = BladeNvidiaPowerCeilingRecovery.TryRecoverAfterHyperboostAsync(
            affected,
            () => throw new OperationCanceledException(),
            () =>
            {
                elevatedCalled = true;
                return Task.FromResult(true);
            }).GetAwaiter().GetResult();
        Check("service timeout/cancel is swallowed and does not fall back to UAC",
            !cancelled && !elevatedCalled);

        elevatedCalled = false;
        var uncertain = BladeNvidiaPowerCeilingRecovery.TryRecoverAfterHyperboostAsync(
            affected,
            () => throw new DedicatedGpuOperationUncertainException("response lost"),
            () =>
            {
                elevatedCalled = true;
                return Task.FromResult(true);
            }).GetAwaiter().GetResult();
        Check("lost service response is not retried or elevated", !uncertain && !elevatedCalled);

        var helperTimeout = BladeNvidiaPowerCeilingRecovery.TryRecoverAfterHyperboostAsync(
            affected,
            () => Task.FromResult<bool?>(null),
            () => throw new OperationCanceledException()).GetAwaiter().GetResult();
        Check("elevated helper timeout is swallowed", !helperTimeout);

        var recovered = BladeNvidiaPowerCeilingRecovery.TryRecoverAfterHyperboostAsync(
            affected,
            () => Task.FromResult<bool?>(true),
            () => Task.FromResult(false)).GetAwaiter().GetResult();
        Check("service success is reported", recovered);

        Console.WriteLine(failures == 0
            ? "blade-nvidia-recovery QA: PASS"
            : $"blade-nvidia-recovery QA: {failures} failure(s)");
        return failures == 0 ? 0 : 1;
    }

    private static DeviceDescriptor Blade(ushort productId) =>
        new("qa-blade", "Blade QA", 0x1532, productId,
            DeviceAccessState.Available, DeviceCapabilityState.PendingValidation,
            0, 0, 0, "blade");
}
