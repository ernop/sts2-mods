using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Audio;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Map;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.HoverTips;
using MegaCrit.Sts2.Core.Nodes.Pooling;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;
using MegaCrit.Sts2.Core.Nodes.Vfx;
using MegaCrit.Sts2.Core.Nodes.Vfx.Cards;
using MegaCrit.Sts2.Core.Runs;

namespace TrainMode.Sandbox;

/// <summary>
/// Temporarily swaps RunManager.Instance, CombatManager.Instance, ActiveScreenContext.Instance,
/// LocalContext.NetId, and NGame.Instance.RootSceneContainer between the real run and a
/// detached sandbox NRun using STS2's own SetUpSavedSingleplayer / CleanUp lifecycle APIs.
/// </summary>
internal static class RunContextSwapper
{
    private static readonly BindingFlags InstAll = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private static readonly FieldInfo SceneContainerCurrentField =
        Reflect.Field(typeof(NSceneContainer), "_currentScene");

    private static readonly FieldInfo ActiveScreenUpdatedField =
        Reflect.Field(typeof(ActiveScreenContext), "Updated");

    private static readonly FieldInfo CurrentAmbience =
        Reflect.Field(typeof(NRunMusicController), "_currentAmbience");

    private static readonly FieldInfo ExhaustVfxCardField =
        Reflect.Field(typeof(NCardExhaustVfx), "_cardNode");

    private static readonly FieldInfo QuickExhaustCardField =
        Reflect.Field(typeof(NCardExhaustQuickVfx), "_cardNode");

    private static readonly FieldInfo QuickExhaustFinishingField =
        Reflect.Field(typeof(NCardExhaustQuickVfx), "_isFinishing");

    private static readonly FieldInfo PowerFlyCardField =
        Reflect.Field(typeof(NCardFlyPowerVfx), "<CardNode>k__BackingField");

    private static readonly FieldInfo[] RunManagerInstanceFields =
        typeof(RunManager).GetFields(InstAll);

    private static readonly FieldInfo[] CombatManagerInstanceFields =
        typeof(CombatManager).GetFields(InstAll);

    private static readonly MethodInfo SetShouldSave =
        Reflect.PropertySetter(typeof(RunManager), "ShouldSave");

    // Only the non-saving LiveVerify harness can inject a failure into this invocation.
    internal static Func<string, bool>? VerificationCheckpoint { get; set; }

    internal sealed class VerificationFault : OperationCanceledException
    {
        internal VerificationFault(string phase) : base("Injected LiveVerify failure: " + phase) { }
    }

    internal sealed class SavedContext
    {
        internal readonly Control HostScene;
        internal readonly Control? ShakeTarget = NGame.Instance?.ScreenshakeTarget;
        internal readonly ActModel? HostAct = RunManager.Instance.DebugOnlyGetState()?.Act;
        internal bool AssetsChanged;
        internal bool AudioSuspended;
        internal readonly NSceneContainer Container = NGame.Instance?.RootSceneContainer
            ?? throw new InvalidOperationException("No scene container.");
        internal readonly SandboxProfile Profile = new();
        internal readonly Dictionary<FieldInfo, object?> RunManagerFields = new();
        internal readonly Dictionary<FieldInfo, object?> CombatManagerFields = new();
        internal readonly object? SavedActiveScreenUpdated = ActiveScreenUpdatedField.GetValue(ActiveScreenContext.Instance);
        internal readonly ulong? SavedLocalNetId = LocalContext.NetId;
        private readonly Func<string, bool>? _inject = RunManager.Instance.ShouldSave ? null : VerificationCheckpoint;
        internal readonly Node.ProcessModeEnum RealProcessMode;
        internal readonly bool RealVisible;
        internal NRun? SandboxNRun;
        internal bool ManagersTouched;
        internal bool Restoring;
        internal bool Restored;

        internal void MountProfile()
        {
            // Visibility callbacks read the host's history and map synchronizers.
            // Hide while both still belong to the host, and show after restoring both.
            HostScene.Visible = false;
            Profile.Mount();
        }

        internal void Checkpoint(string phase)
        {
            if (_inject?.Invoke(phase) == true) throw new VerificationFault(phase);
        }

        internal SavedContext()
        {
            HostScene = Container.CurrentScene ?? throw new InvalidOperationException("No active scene.");
            RealVisible = HostScene.Visible;
            RealProcessMode = HostScene.ProcessMode;
            foreach (FieldInfo field in RunManagerInstanceFields)
                RunManagerFields.Add(field, field.GetValue(RunManager.Instance));
            foreach (FieldInfo field in CombatManagerInstanceFields)
                CombatManagerFields.Add(field, field.GetValue(CombatManager.Instance));
        }
    }

    internal static async Task EnterSandboxAsync(SavedContext saved, SandboxPreparedState prep)
    {
        RunManager rm = RunManager.Instance;
        CombatManager cm = CombatManager.Instance;
        var rmTemplate = (RunManager)Activator.CreateInstance(typeof(RunManager), nonPublic: true)!;
        var cmTemplate = (CombatManager)Activator.CreateInstance(typeof(CombatManager), nonPublic: true)!;

        // The caller already owns every field needed for rollback, even if the first write fails.
        saved.ManagersTouched = true;
        foreach (FieldInfo field in RunManagerInstanceFields)
            field.SetValue(rm, field.GetValue(rmTemplate));
        saved.Checkpoint("run-manager");
        foreach (FieldInfo field in CombatManagerInstanceFields)
            field.SetValue(cm, field.FieldType == typeof(CombatStateTracker)
                ? new CombatStateTracker(cm) : field.GetValue(cmTemplate));

        ActiveScreenUpdatedField.SetValue(ActiveScreenContext.Instance, null);
        saved.HostScene.ProcessMode = Node.ProcessModeEnum.Disabled;
        NHoverTipSet.Clear();
        saved.Checkpoint("suspended");

        await rm.SetUpSavedSingleplayer(prep.SandboxState, prep.ClonedSave);
        if (saved.Restoring || saved.Restored) return;
        // Vanilla sets this true even when loading a non-saving run.
        SetShouldSave.Invoke(rm, new object[] { false });
        if (rm.ShouldSave) throw new InvalidOperationException("Practice saving is still enabled.");
        rm.CombatReplayWriter.IsEnabled = false;
        LocalContext.NetId = prep.SandboxPlayer.NetId;
        saved.Checkpoint("initialized");

        saved.AudioSuspended = true;
        if (saved.HostScene is NRun host)
        {
            host.RunMusicController.StopMusic();
            // StopMusic stops the ambience event but leaves the cached name in place.
            // UpdateMusic will only restart it if the name changed.
            CurrentAmbience.SetValue(host.RunMusicController, null);
        }
        else if (saved.HostScene is NMainMenu)
            NAudioManager.Instance!.StopMusic();
        if (saved.HostAct?.Id != prep.SandboxState.Act.Id)
        {
            saved.AssetsChanged = true;
            await PreloadManager.LoadRunAssets(new[] { prep.SandboxPlayer.Character });
            if (saved.Restoring || saved.Restored) return;
            await PreloadManager.LoadActAssets(prep.SandboxState.Act);
            if (saved.Restoring || saved.Restored) return;
        }

        NRun sandbox = NRun.Create(prep.SandboxState);
        saved.SandboxNRun = sandbox;
        SceneContainerCurrentField.SetValue(saved.Container, sandbox);
        saved.Container.AddChildSafely(sandbox);
        if (saved.Restoring || saved.Restored) return;
        saved.Checkpoint("mounted");

        RunState state = prep.SandboxState;
        if (state.Map != null && state.Map is not NullActMap && sandbox.GlobalUi?.MapScreen != null)
        {
            sandbox.GlobalUi.MapScreen.SetMap(state.Map, state.Rng.Seed, clearDrawings: true);
            MapCoord? markerCoord = state.CurrentMapCoord ?? state.Map.StartingMapPoint?.coord;
            if (markerCoord.HasValue)
                sandbox.GlobalUi.MapScreen.InitMarker(markerCoord.Value);
            sandbox.GlobalUi.MapScreen.SetTravelEnabled(enabled: false);
        }
        ActiveScreenContext.Instance.Update();
        saved.Checkpoint("ready");
    }

    internal static async Task RestoreAssetsAsync(SavedContext saved)
    {
        if (!saved.AssetsChanged || saved.Restoring || saved.Restored) return;
        if (saved.SandboxNRun is { } sandbox)
            sandbox.ProcessMode = Node.ProcessModeEnum.Disabled;
        if (saved.HostAct != null)
            await PreloadManager.LoadActAssets(saved.HostAct);
        else
            await PreloadManager.LoadCommonAndMainMenuAssets();
    }

    internal static void Restore(SavedContext saved)
    {
        if (saved.Restoring || saved.Restored) return;
        saved.Restoring = true;
        var errors = new List<Exception>();
        void RestorePart(Action action)
        {
            try { action(); }
            catch (Exception ex) { errors.Add(ex); }
        }

        RestorePart(SandboxSession.CancelVfxWaits);
        RestorePart(Guides.CombatMonsterHoverHost.HideAll);
        if (saved.ManagersTouched)
        {
            RunManager rm = RunManager.Instance;
            CombatManager cm = CombatManager.Instance;
            NRun? sandbox = saved.SandboxNRun;
            if (sandbox != null && GodotObject.IsInstanceValid(sandbox))
            {
                // CleanUp clears the current scene's overlay stack. Never call it against the
                // original scene on a setup failure before the practice scene was attached.
                RestorePart(() =>
                {
                    if (saved.Container.CurrentScene == sandbox && sandbox.IsInsideTree())
                        rm.CleanUp(graceful: true);
                });
                RestorePart(() => DetachAndRescuePoolables(sandbox));
                RestorePart(() => sandbox.GetParent()?.RemoveChildSafely(sandbox));
                // NRunTimer queues DeferredInit in _Ready. If setup failed this same frame,
                // QueueFree alone lets it bind to the restored map and start a detached timer.
                RestorePart(() =>
                {
                    if (sandbox.GlobalUi?.TopBar?.Timer is { } timer && GodotObject.IsInstanceValid(timer))
                        timer.Free();
                });
                // The map unsubscribes from the current run's synchronizers on predelete.
                // Deferred deletion would use the host's managers (none in Run History).
                RestorePart(() => sandbox.Free());
            }
            foreach (var (field, value) in saved.CombatManagerFields)
                RestorePart(() => field.SetValue(cm, value));
            foreach (var (field, value) in saved.RunManagerFields)
                RestorePart(() => field.SetValue(rm, value));

            bool valid = GodotObject.IsInstanceValid(saved.HostScene);
            RestorePart(() => ActiveScreenUpdatedField.SetValue(ActiveScreenContext.Instance,
                valid ? saved.SavedActiveScreenUpdated : null));
            RestorePart(() => LocalContext.NetId = saved.SavedLocalNetId);
            RestorePart(() => SceneContainerCurrentField.SetValue(saved.Container, saved.HostScene));
            RestorePart(() => saved.HostScene.ProcessMode = saved.RealProcessMode);
            if (!valid || saved.Container.CurrentScene != saved.HostScene)
                errors.Add(new InvalidOperationException("The original scene was lost."));
        }

        // If any critical restore step fails, keep the private profile and save guards installed.
        if (errors.Count != 0)
            throw new AggregateException("Practice rollback failed. Restart before playing.", errors);
        saved.Profile.Restore();
        saved.HostScene.Visible = saved.RealVisible;
        saved.Restored = true;
        saved.Restoring = false;
    }

    internal static void RefreshRestoredUi(SavedContext saved)
    {
        if (!saved.ManagersTouched) return;
        if (saved.ShakeTarget is { } target && GodotObject.IsInstanceValid(target))
            NGame.Instance!.SetScreenShakeTarget(target);
        else
            NGame.Instance!.ClearScreenShakeTarget();
        ActiveScreenContext.Instance.Update();
        if (!saved.AudioSuspended) return;
        if (saved.HostScene is NRun run)
        {
            run.RunMusicController.UpdateMusic();
            if (RunManager.Instance.DebugOnlyGetState()?.CurrentRoom != null)
                run.RunMusicController.UpdateTrack();
        }
        else if (saved.HostScene is NMainMenu)
        {
            NAudioManager.Instance!.PlayMusic("event:/music/menu_update");
        }
    }

    internal static int DetachAndRescuePoolables(Node root)
    {
        NeutralizeCardVfxBeforeRescue(root);

        var found = new List<Node>();
        CollectPoolablesPostOrder(root, found);
        int rescued = 0;
        foreach (Node node in found)
        {
            if (!GodotObject.IsInstanceValid(node))
                continue;
            try
            {
                node.GetParent()?.RemoveChild(node);
                node.QueueFreeSafely();
                rescued++;
            }
            catch (Exception ex)
            {
                Log.Error($"[TrainingMode] Failed to rescue pooled node {node.GetType().Name}: {ex}");
            }
        }
        return rescued;
    }

    private static void NeutralizeCardVfxBeforeRescue(Node root)
    {
        var vfxToDetachAndFree = new List<Node>();
        void Walk(Node current)
        {
            if (!GodotObject.IsInstanceValid(current))
                return;

            switch (current)
            {
                case NCardExhaustVfx exhaustVfx:
                    ExhaustVfxCardField.SetValue(exhaustVfx, null);
                    break;
                case NCardExhaustQuickVfx quickVfx:
                    // NCardExhaustQuickVfx lives under cardNode.CardVfxContainer and calls
                    // _cardNode.QueueFreeSafely() in _ExitTree() whenever !_isFinishing.
                    QuickExhaustFinishingField.SetValue(quickVfx, true);
                    QuickExhaustCardField.SetValue(quickVfx, null);
                    vfxToDetachAndFree.Add(quickVfx);
                    break;
                case NCardFlyPowerVfx powerVfx:
                    PowerFlyCardField.SetValue(powerVfx, null);
                    break;
                case NCardTransformShineVfx shineVfx:
                    vfxToDetachAndFree.Add(shineVfx);
                    break;
            }

            int count = current.GetChildCount();
            for (int i = 0; i < count; i++)
                Walk(current.GetChild(i));
        }

        Walk(root);
        foreach (Node vfx in vfxToDetachAndFree)
        {
            if (!GodotObject.IsInstanceValid(vfx))
                continue;
            vfx.GetParent()?.RemoveChild(vfx);
            vfx.QueueFree();
        }
    }

    private static void CollectPoolablesPostOrder(Node current, List<Node> results)
    {
        if (!GodotObject.IsInstanceValid(current))
            return;
        int count = current.GetChildCount();
        for (int i = 0; i < count; i++)
            CollectPoolablesPostOrder(current.GetChild(i), results);
        if (current is IPoolable)
            results.Add(current);
    }
}
