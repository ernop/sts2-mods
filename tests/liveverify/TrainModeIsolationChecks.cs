using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;

namespace LiveVerify;

internal static class TrainModeIsolationChecks
{
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

    internal static async Task VerifyAsync(LiveVerifyContext ctx, Assembly mod, object scenario)
    {
        RunManager rm = RunManager.Instance;
        if (!ctx.Assert(!rm.ShouldSave, "Fault injection requires a non-saving LiveVerify run")) return;
        PropertyInfo checkpoint = mod.GetType("TrainMode.Sandbox.RunContextSwapper", true)!
            .GetProperty("VerificationCheckpoint", Static)!;
        MethodInfo run = mod.GetType("TrainMode.Sandbox.DetachedSandboxRunner", true)!.GetMethod("RunAsync", Static)!;
        Type session = mod.GetType("TrainMode.Sandbox.SandboxSession", true)!;
        bool IsBlocked() => (bool)session.GetProperty("BlockPersistence", Static)!.GetValue(null)!;
        PropertyInfo enabled = mod.GetType("TrainMode.ModRuntime", true)!.GetProperty("Enabled", Static)!;
        var realRun = NRun.Instance!;
        var screen = ActiveScreenContext.Instance.GetCurrentScreen();
        var tracker = CombatManager.Instance.StateTracker;
        var executor = rm.ActionExecutor;
        var netId = LocalContext.NetId;
        var realState = rm.DebugOnlyGetState();
        var mode = realRun.ProcessMode;
        bool visible = realRun.Visible;
        SaveManager real = SaveManager.Instance;
        string progress = SaveManager.ToJson(real.Progress.ToSerializable());
        string snapshot = LiveVerifyContext.SnapshotGameStateJson(rm);

        void AssertRestored(string phase)
        {
            TrainSpecialFightsChecks.AssertCleared(ctx, mod, phase);
            ctx.Assert(!IsBlocked(), $"{phase} left practice guards active");
            ctx.Assert(ReferenceEquals(real, SaveManager.Instance), $"{phase} failed to restore the save manager");
            ctx.Assert(SaveManager.ToJson(real.Progress.ToSerializable()) == progress, $"{phase} changed live profile progress");
            ctx.Assert(!rm.ShouldSave && ReferenceEquals(realState, rm.DebugOnlyGetState()) &&
                       ReferenceEquals(executor, rm.ActionExecutor) && ReferenceEquals(tracker, CombatManager.Instance.StateTracker),
                       $"{phase} did not restore the original managers");
            ctx.Assert(ReferenceEquals(realRun, NRun.Instance) && realRun.ProcessMode == mode && realRun.Visible == visible &&
                       LocalContext.NetId == netId && ReferenceEquals(screen, ActiveScreenContext.Instance.GetCurrentScreen()),
                       $"{phase} failed to return to the original scene and screen");
            ctx.AssertGameStateUnchanged(rm, snapshot, phase);
        }

        Task Start() => (Task)run.Invoke(null, new[] { scenario })!;
        ExecutionContext? oldContext = null;
        SaveManager? retired = null;
        try
        {
            foreach (string phase in new[] { "profile", "run-manager", "suspended", "initialized", "mounted", "ready" })
            {
                string message = "Injected LiveVerify failure: " + phase;
                checkpoint.SetValue(null, (Func<string, bool>)(step =>
                {
                    if (step != phase) return false;
                    if (step == "ready")
                    {
                        oldContext = ExecutionContext.Capture();
                        retired = SaveManager.Instance;
                    }
                    return true;
                }));
                try
                {
                    Task task = Start();
                    if (!task.IsCompleted && await ctx.WaitUntilAsync(() => task.IsCompleted ||
                        CombatManager.Instance.IsInProgress, 10000, $"practice fault at {phase}") && !task.IsCompleted)
                        session.GetMethod("NotifyCancelled", Static)!.Invoke(null, null);
                    if (!task.IsCompleted && !await ctx.WaitUntilAsync(() => task.IsCompleted, 3000, "faulted practice exit"))
                        return;
                    await task;
                    ctx.Fail($"Practice did not throw at {phase}");
                }
                catch (OperationCanceledException ex) when (ex.Message == message)
                {
                    AssertRestored(phase);
                }
            }
        }
        finally
        {
            checkpoint.SetValue(null, null);
        }

        Task normal = Start();
        if (!await ctx.WaitUntilAsync(() => normal.IsCompleted || CombatManager.Instance.IsInProgress, 12000,
            "practice isolation test combat")) return;
        if (normal.IsCompleted)
        {
            await normal;
            ctx.Fail("Practice exited before isolation check");
            return;
        }

        SaveManager current = SaveManager.Instance;
        if (ctx.Assert(!ReferenceEquals(current, real) && !ReferenceEquals(current.Progress, real.Progress),
            "Practice reused the live profile"))
        {
            current.Progress.MarkFtueAsComplete("training_mode_private_test");
            ctx.Assert(!rm.ShouldSave && IsBlocked(), "Practice did not disable saving");
            ctx.Assert(SaveManager.ToJson(real.Progress.ToSerializable()) == progress,
                "Practice discovery escaped the virtual save store");
        }

        if (ctx.Assert(oldContext != null && retired != null, "Missing retired callback test context"))
            ExecutionContext.Run(oldContext!, _ =>
            {
                ctx.Assert(ReferenceEquals(retired, SaveManager.Instance) && IsBlocked(),
                    "Old practice callback could reach a different profile");
                session.GetMethod("NotifyDefeat", Static)!.Invoke(null, null);
                ctx.Assert(!(bool)run.DeclaringType!.GetMethod("AbortForMainMenu", Static)!.Invoke(null, null)!,
                    "Retired practice was allowed to leave the current run");
            }, null);
        await LiveVerifyContext.AwaitFrames(realRun, 3);
        ctx.Assert(!normal.IsCompleted && ReferenceEquals(current, SaveManager.Instance),
            "Late defeat ended another trial");
        // Trial.DoubleDown creates the same global abandon prompt as the pause menu.
        NModalContainer modal = NModalContainer.Instance!;
        var priorModal = modal.OpenModal;
        modal.Add(NAbandonRunConfirmPopup.Create(null)!);
        var dialog = NRun.Instance!.GetNodeOrNull<ConfirmationDialog>("TrainModeExitPracticeDialog");
        if (ctx.Assert(dialog != null && ReferenceEquals(priorModal, modal.OpenModal),
            "Practice placed a real abandon prompt on the global modal stack"))
        {
            dialog!.EmitSignal(ConfirmationDialog.SignalName.Canceled);
            await LiveVerifyContext.AwaitFrames(realRun, 2);
            ctx.Assert(!normal.IsCompleted && !rm.IsAbandoned, "Dismissing a practice prompt abandoned the run");
        }
        try
        {
            enabled.SetValue(null, false);
            ctx.Assert(IsBlocked() && !rm.ShouldSave, "Disabling training features dropped the practice save guard");
            ctx.ClickButton(LiveVerifyContext.FindVisibleButtonByName(NRun.Instance, "TrainModeCancelSandboxButton"),
                "Cancel with feature disabled");
            foreach (string method in new[] { "SaveProgressFile", "DeleteCurrentRun", "SaveRunHistory" })
            {
                MethodInfo prefix = mod.GetType($"TrainMode.Sandbox.SaveManager_{method}_SandboxGuard", true)!
                    .GetMethod("Prefix", Static)!;
                ctx.Assert(!(bool)prefix.Invoke(null, null)!, $"Disabled practice allowed {method}");
            }
        }
        finally
        {
            enabled.SetValue(null, true);
        }
        if (!await ctx.WaitUntilAsync(() => normal.IsCompleted, 10000, "practice isolation test exit")) return;
        await normal;
        AssertRestored("cancel");
        ctx.LogInfo("TrainingMode private progress, late callbacks and all six rollback stages exercised");
    }
}
