using System;
using System.ComponentModel;
using System.IO;
using System.IO.Pipes;
using System.Threading;
using System.Threading.Tasks;
using GdUnit4;
using Pal.Game.Tests.E2E;
using Pal.Tests.Fixtures;
using static GdUnit4.Assertions;

namespace Pal.Game.Tests;

[TestSuite, RequireGodotRuntime]
[TestCategory("Process")]
public class ExternalPolicyBridgeTests
{
    [TestCase]
    public async Task PreCanceledDecisionDoesNotStartThePolicy()
    {
        await new ExternalPolicyBridge("pre-canceled", $"missing-policy-{Guid.NewGuid():N}").RunAndDisposeAsync(async policy =>
        {
            var token = new CancellationToken(canceled: true);
            bool canceledBeforeStart = false;
            try { await policy.DecideNextAsync(new PlaytestObservation(), token); }
            catch (OperationCanceledException error) { canceledBeforeStart = error.CancellationToken == token; }
            catch (Win32Exception) { /* Starting the missing executable would violate pre-cancellation. */ }
            AssertThat(canceledBeforeStart).OverrideFailureMessage("Expected caller cancellation before process startup.").IsTrue();
        });
    }

    [TestCase(Timeout = 20000)]
    public async Task ConcurrentDecisionsKeepTheirOwnRepliesAndDisposeAfterInputEof()
    {
        await PalBuildProcessFixture.CreateDemoPolicy().RunAndDisposeAsync(async policy =>
        {
            var first = policy.DecideNextAsync(new PlaytestObservation { StepIndex = 0, SubGoal = new string('A', 262144) });
            var second = policy.DecideNextAsync(new PlaytestObservation { StepIndex = 1, SubGoal = new string('B', 262144) });
            var actions = await Task.WhenAll(first, second);
            AssertThat(actions[0]!.Kind).IsEqual("key_hold");
            AssertThat(actions[1]!.Kind).IsEqual("capture");
            await policy.DisposeAsync();
            AssertThat(await FailureAsync(policy.DecideNextAsync(new PlaytestObservation())) is ObjectDisposedException).IsTrue();
        });
    }

    [TestCase("PolicyBlank", Timeout = 12000)]
    [TestCase("PolicyStop", Timeout = 12000)]
    [TestCase("PolicyNull", Timeout = 12000)]
    public async Task TerminalReplyDiscardsBufferedActionBeforeQueuedDecision(string mode)
    {
        string pipeName = $"pal-{Guid.NewGuid():N}";
        using var pipe = new NamedPipeServerStream(pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await PalBuildProcessFixture.CreateDemoPolicy().RunAndDisposeAsync(async policy =>
        {
            policy.StartInfo.ArgumentList[1] = "process-fixture";
            policy.StartInfo.ArgumentList.Add("--mode");
            policy.StartInfo.ArgumentList.Add(mode);
            policy.StartInfo.Environment["PAL_PROCESS_FIXTURE_PIPE"] = pipeName;
            // Record natural exit before any termination attempt. The controller only receives E on stdin EOF.
            bool exitedNaturally = false;
            policy.BeforeTerminationAsync = exit => { exitedNaturally = exit.IsCompletedSuccessfully; return Task.CompletedTask; };
            var first = policy.DecideNextAsync(new PlaytestObservation { Probe = null! });
            await pipe.WaitForConnectionAsync().WaitAsync(TimeSpan.FromSeconds(3));
            UseDemoOnRestart(policy);
            var queued = policy.DecideNextAsync(new PlaytestObservation { StepIndex = 1, Probe = null! });
            using var cancel = new CancellationTokenSource();
            var canceled = FailureAsync(policy.DecideNextAsync(new PlaytestObservation(), cancel.Token));
            cancel.Cancel();
            AssertThat(await canceled is OperationCanceledException error && error.CancellationToken == cancel.Token).IsTrue();
            var marker = new byte[1];
            var eof = pipe.ReadExactlyAsync(marker).AsTask();
            await pipe.WriteAsync("E"u8.ToArray());
            var replies = await Task.WhenAll(first, queued);
            AssertThat(replies[0]).IsNull();
            await eof.WaitAsync(TimeSpan.FromSeconds(1));
            AssertThat(marker[0] == 'E' && exitedNaturally).IsTrue();
            AssertThat(replies[1]?.Kind == "key_tap")
                .OverrideFailureMessage("Queued decision consumed the old session's buffered action.").IsFalse();
            AssertThat(replies[1]!.Kind).IsEqual("capture");
        });
    }

    [TestCase(Timeout = 10000)]
    public async Task LargeStderrIsDrainedWithoutBecomingAnActionBeforeEof()
    {
        await using var control = new ProcessFixtureControl();
        await Fixture("Silent", control, 3000).RunAndDisposeAsync(async policy =>
        {
            var reply = policy.DecideNextAsync(new PlaytestObservation());
            await control.WaitForReadyAsync();
            control.Release();
            AssertThat(await reply).IsNull();
            await control.ConfirmAsync();
        });
    }

    [TestCase(Timeout = 10000)]
    public async Task BlockedWriteUsesTheStepDeadlineAndStopsTheStderrWriter()
    {
        string lease = Path.Combine(Path.GetTempPath(), $"policy-{Guid.NewGuid():N}.lock");
        try
        {
            await using var control = new ProcessFixtureControl(lease);
            await Fixture("Silent", control, 2500).RunAndDisposeAsync(async policy =>
            {
                var observation = new PlaytestObservation { SubGoal = "private-probe" + new string('X', 1048576) };
                var error = await FailureAsync(policy.DecideNextAsync(observation)).WaitAsync(TimeSpan.FromSeconds(5.5));
                AssertThat(error is TimeoutException).IsTrue();
                AssertThat(error!.Message.Contains("private-probe", StringComparison.Ordinal)).IsFalse();
                // Silent writes one byte after 256 KiB of stderr; normal completion would append a second byte.
                using var released = File.Open(lease, FileMode.Open, FileAccess.Read, FileShare.None);
                AssertThat(released.Length).IsEqual(1L);
                await control.ConfirmAsync();
            });
        }
        finally { File.Delete(lease); }
    }

    [TestCase(false, Timeout = 12000)]
    [TestCase(true, Timeout = 12000)]
    public async Task CancellationOrDisposalInterruptsTheCurrentSession(bool dispose)
    {
        string lease = Path.Combine(Path.GetTempPath(), $"policy-{Guid.NewGuid():N}.lock");
        try
        {
            await using var control = ProcessFixtureControl.WithLeaseReady(lease, expectInterruption: true);
            await Fixture("Silent", control).RunAndDisposeAsync(async policy =>
            {
                using var cancel = new CancellationTokenSource();
                var pending = FailureAsync(policy.DecideNextAsync(new PlaytestObservation(), cancel.Token));
                await control.WaitForReadyAsync();
                if (dispose) await Task.WhenAll(policy.DisposeAsync().AsTask(), policy.DisposeAsync().AsTask());
                else cancel.Cancel();
                var error = await pending.WaitAsync(TimeSpan.FromSeconds(3));
                await control.ConfirmAsync();
                // Silent writes one byte after 256 KiB of stderr; normal completion would append a second byte.
                using (var released = File.Open(lease, FileMode.Open, FileAccess.Read, FileShare.None))
                    AssertThat(released.Length).IsEqual(1L);
                if (dispose) AssertThat(error is ObjectDisposedException).IsTrue();
                else
                {
                    AssertThat(error is OperationCanceledException canceled && canceled.CancellationToken == cancel.Token).IsTrue();
                    // Only a fresh session can answer this request; the previous one withheld its reply.
                    UseDemoOnRestart(policy);
                    var next = await policy.DecideNextAsync(new PlaytestObservation { StepIndex = 1 });
                    AssertThat(next!.Kind).IsEqual("capture");
                }
            });
        }
        finally { File.Delete(lease); }
    }

    [TestCase(false, Timeout = 12000)]
    [TestCase(true, Timeout = 12000)]
    public async Task StoppingDuringExitedSessionCleanupPreventsRestart(bool dispose)
    {
        await using var control = new ProcessFixtureControl();
        await Fixture("PolicyAction", control).RunAndDisposeAsync(async policy =>
        {
            var first = await policy.DecideNextAsync(new PlaytestObservation());
            AssertThat(first!.Kind).IsEqual("wait");
            control.Release();
            await control.ConfirmAsync();
            await policy.SessionExit!.WaitAsync(TimeSpan.FromSeconds(3));
            policy.StartInfo.FileName = $"missing-policy-{Guid.NewGuid():N}";
            using var cancel = new CancellationTokenSource();
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            policy.BeforeTerminationAsync = _ => { entered.TrySetResult(); return resume.Task; };
            var next = FailureAsync(policy.DecideNextAsync(new PlaytestObservation(), cancel.Token));
            Task disposal = Task.CompletedTask;
            try
            {
                await entered.Task.WaitAsync(TimeSpan.FromSeconds(3));
                if (dispose) disposal = policy.DisposeAsync().AsTask();
                else cancel.Cancel();
            }
            finally { resume.TrySetResult(); }
            var error = await next;
            await disposal;
            if (dispose) AssertThat(error is ObjectDisposedException).IsTrue();
            else AssertThat(error is OperationCanceledException canceled && canceled.CancellationToken == cancel.Token).IsTrue();
        });
    }

    [TestCase("dispose", Timeout = 12000)]
    [TestCase("driver", Timeout = 12000)]
    [TestCase("malformed", Timeout = 12000)]
    [TestCase("cancel", Timeout = 12000)]
    public async Task DeferredTerminationRetainsTheHandleAndPreservesDecisionFailures(string scenario)
    {
        string lease = Path.Combine(Path.GetTempPath(), $"policy-{Guid.NewGuid():N}.lock");
        try
        {
            await using var control = new ProcessFixtureControl(lease);
            using var cancel = new CancellationTokenSource();
            var policy = Fixture(scenario == "malformed" ? "Live" : "PolicyAction", control);
            var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var terminating = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
            var driverFailure = new IOException("driver failed after decision");
            CancellationToken deadline = default, grace = default;
            int deadlines = 0, graces = 0;
            policy.TimeoutStarted = (duration, token) =>
            {
                if (duration == TimeSpan.FromSeconds(2)) { deadline = token; deadlines++; }
                if (duration == TimeSpan.FromSeconds(1)) { grace = token; graces++; }
            };
            bool graceInsideDeadline = false;
            policy.BeforeTerminationAsync = exit =>
            {
                graceInsideDeadline = deadline.CanBeCanceled && !deadline.IsCancellationRequested && grace.IsCancellationRequested;
                terminating.TrySetResult(exit);
                return resume.Task;
            };
            async Task DriveAsync(ExternalPolicyBridge policy)
            {
                var observation = new PlaytestObservation { Probe = null! };
                var action = await policy.DecideNextAsync(observation);
                AssertThat(action!.Kind).IsEqual("wait");
                if (scenario == "cancel")
                {
                    // The second non-terminal action must come from this very session.
                    policy.StartInfo.FileName = $"missing-policy-{Guid.NewGuid():N}";
                    AssertThat((await policy.DecideNextAsync(observation))!.Kind).IsEqual("key_tap");
                    var decision = policy.DecideNextAsync(observation, cancel.Token);
                    cancel.Cancel();
                    await decision;
                }
                if (scenario == "driver") throw driverFailure;
                if (scenario == "dispose")
                {
                    cancel.Cancel();
                    var caught = await FailureAsync(policy.DecideNextAsync(observation, cancel.Token));
                    AssertThat(caught is OperationCanceledException canceled && canceled.CancellationToken == cancel.Token).IsTrue();
                }
            }

            Exception? error;
            Task exit;
            try
            {
                var run = FailureAsync(policy.RunAndDisposeAsync(DriveAsync)).WaitAsync(TimeSpan.FromSeconds(7));
                // During cancellation the decision still owns the semaphore. Disposal must use its
                // deadline rather than starting a second timer while waiting for the semaphore.
                Task<Exception?>? concurrentDisposal = null;
                if (scenario == "cancel")
                {
                    await terminating.Task.WaitAsync(TimeSpan.FromSeconds(3));
                    concurrentDisposal = FailureAsync(policy.DisposeAsync().AsTask());
                }
                error = await run;
                if (concurrentDisposal is not null) AssertThat(await concurrentDisposal is InvalidOperationException).IsTrue();
                exit = await terminating.Task.WaitAsync(TimeSpan.FromSeconds(1));
                AssertThat(exit.IsCompleted).IsFalse();
                AssertThat(policy.LastCleanup!.IsCompleted).IsFalse();
                AssertThat(deadlines == 1 && deadline.IsCancellationRequested).IsTrue();
                if (scenario is "dispose" or "driver") AssertThat(graces == 1 && graceInsideDeadline).IsTrue();
                else AssertThat(graces).IsEqual(0);
            }
            finally { resume.TrySetResult(); }
            await exit.WaitAsync(TimeSpan.FromSeconds(3));
            await policy.LastCleanup!.WaitAsync(TimeSpan.FromSeconds(3));
            await control.ConfirmAsync();
            using var released = File.Open(lease, FileMode.Open, FileAccess.Read, FileShare.None);
            AssertThat(released.Length).IsEqual(0L);
            if (scenario == "dispose")
            {
                AssertThat(error is InvalidOperationException).IsTrue();
                AssertThat(error!.Message).IsEqual("External policy process exit was not confirmed during cleanup.");
            }
            else if (scenario == "driver")
            {
                AssertThat(ReferenceEquals(error, driverFailure)).IsTrue();
                AssertThat(error!.StackTrace!.Contains(nameof(DriveAsync), StringComparison.Ordinal)).IsTrue();
            }
            else if (scenario == "malformed")
            {
                AssertThat(error is InvalidDataException).IsTrue();
                AssertThat(error!.ToString().Contains("live stdout", StringComparison.Ordinal)).IsFalse();
            }
            else AssertThat(error is OperationCanceledException canceled && canceled.CancellationToken == cancel.Token).IsTrue();
            if (scenario != "dispose")
                AssertThat(error!.Data["ExternalPolicyCleanup"] as string).IsEqual("External policy process exit was not confirmed during cleanup.");
        }
        finally { File.Delete(lease); }
    }

    [TestCase(Timeout = 10000)]
    public async Task MalformedActionKeepsTheProtocolFailureAndReleasesTheLiveProcess()
    {
        string lease = Path.Combine(Path.GetTempPath(), $"policy-{Guid.NewGuid():N}.lock");
        try
        {
            await using var control = new ProcessFixtureControl(lease);
            await Fixture("Live", control, 3000).RunAndDisposeAsync(async policy =>
            {
                var error = await FailureAsync(policy.DecideNextAsync(new PlaytestObservation()));
                AssertThat(error is InvalidDataException).IsTrue();
                AssertThat(error!.ToString().Contains("live stdout", StringComparison.Ordinal)).IsFalse();
                using var released = File.Open(lease, FileMode.Open, FileAccess.Read, FileShare.None);
                AssertThat(released.Length).IsEqual(0L);
                await control.ConfirmAsync();
            });
        }
        finally { File.Delete(lease); }
    }

    [TestCase]
    public void ProcessFixtureRequiresTheSelectedAssemblyEvenWhenStaleDebugExists()
    {
        var root = Directory.CreateTempSubdirectory("pal-policy-");
        try
        {
            string Assembly(string config) => Path.Combine(root.FullName, "bin", config, "net10.0", "Pal.Build.dll");
            foreach (string config in new[] { "Debug", "Release" })
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Assembly(config))!);
                File.WriteAllText(Assembly(config), config);
            }
            AssertThat(PalBuildProcessFixture.ResolveAssembly(Assembly("Release")) == Assembly("Release")).IsTrue();
            foreach (string? missing in new[] { null, Assembly("Missing") })
            {
                AssertThrown(() => PalBuildProcessFixture.ResolveAssembly(missing)).IsInstanceOf<InvalidOperationException>();
            }
        }
        finally { root.Delete(recursive: true); }
    }

    private static void UseDemoOnRestart(ExternalPolicyBridge policy)
    {
        string assembly = policy.StartInfo.ArgumentList[0];
        policy.StartInfo.ArgumentList.Clear();
        policy.StartInfo.ArgumentList.Add(assembly);
        policy.StartInfo.ArgumentList.Add("c1-demo-policy");
    }

    private static ExternalPolicyBridge Fixture(string mode, ProcessFixtureControl control, int timeoutMs = 15000)
    {
        var policy = new ExternalPolicyBridge("fixture", PalBuildProcessFixture.Dotnet,
            [PalBuildProcessFixture.AssemblyPath, "process-fixture", "--mode", mode], timeoutMs);
        foreach (var pair in control.EnvironmentOverrides) policy.StartInfo.Environment[pair.Key] = pair.Value;
        return policy;
    }

    private static async Task<Exception?> FailureAsync(Task decision)
    {
        try { await decision; return null; }
        catch (Exception error) { return error; }
    }
}
