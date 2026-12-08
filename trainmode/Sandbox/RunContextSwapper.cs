using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.HoverTips;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;

namespace TrainMode.Sandbox;

/// <summary>
/// Atomically swaps RunManager.Instance, CombatManager.Instance, ActiveScreenContext.Instance,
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

    private static readonly FieldInfo[] RunManagerInstanceFields =
        typeof(RunManager).GetFields(InstAll);

    private static readonly FieldInfo[] CombatManagerInstanceFields =
        typeof(CombatManager).GetFields(InstAll);

    internal sealed class SavedContext
    {
        public readonly Dictionary<FieldInfo, object?> RunManagerFields = new();
        public readonly Dictionary<FieldInfo, object?> CombatManagerFields = new();
        public Delegate? SavedActiveScreenUpdated;
        public ulong? SavedLocalNetId;
        public NRun? RealNRun;
        public Node.ProcessModeEnum RealProcessMode;
        public bool RealVisible;
        public NRun? SandboxNRun;
    }

    internal static async Task<SavedContext> EnterSandboxAsync(
        RunState sandboxState,
        SerializableRun clonedSave,
        Player sandboxPlayer)
    {
        var saved = new SavedContext();
        RunManager rm = RunManager.Instance;
        CombatManager cm = CombatManager.Instance;
        NGame? game = NGame.Instance;
        if (game == null)
            throw new InvalidOperationException("NGame.Instance is null.");

        // 1. Snapshot and cleanly reset all RunManager instance fields from a fresh template
        //    so public SetUpSavedSingleplayer initializes cleanly without touching real state/listeners.
        var rmTemplate = (RunManager)Activator.CreateInstance(typeof(RunManager), nonPublic: true)!;
        foreach (FieldInfo fi in RunManagerInstanceFields)
        {
            saved.RunManagerFields[fi] = fi.GetValue(rm);
            fi.SetValue(rm, fi.GetValue(rmTemplate));
        }

        // 2. Snapshot and cleanly reset all CombatManager instance fields from a fresh template,
        //    rebinding CombatStateTracker to the live singleton cm by type.
        var cmTemplate = (CombatManager)Activator.CreateInstance(typeof(CombatManager), nonPublic: true)!;
        foreach (FieldInfo fi in CombatManagerInstanceFields)
        {
            saved.CombatManagerFields[fi] = fi.GetValue(cm);
            object? initialVal = fi.FieldType == typeof(CombatStateTracker)
                ? new CombatStateTracker(cm)
                : fi.GetValue(cmTemplate);
            fi.SetValue(cm, initialVal);
        }

        // 3. Stash ActiveScreenContext listeners and clear them.
        saved.SavedActiveScreenUpdated = ActiveScreenUpdatedField.GetValue(ActiveScreenContext.Instance) as Delegate;
        ActiveScreenUpdatedField.SetValue(ActiveScreenContext.Instance, null);

        // 4. Stash LocalContext.NetId.
        saved.SavedLocalNetId = LocalContext.NetId;

        // 5. Suspend real NRun in place WITHOUT removing it from the tree (preserves UI/overlay stack).
        NRun? realNRun = NRun.Instance;
        saved.RealNRun = realNRun;
        if (realNRun != null)
        {
            saved.RealVisible = realNRun.Visible;
            saved.RealProcessMode = realNRun.ProcessMode;
            realNRun.Visible = false;
            realNRun.ProcessMode = Node.ProcessModeEnum.Disabled;
        }

        NHoverTipSet.Clear();

        // 6. Initialize RunManager natively for sandboxState via STS2's own SetUpSavedSingleplayer
        //    (SandboxGuards blocks IncrementNumReloads so nothing touches disk or save counts).
        await rm.SetUpSavedSingleplayer(sandboxState, clonedSave);
        rm.CombatReplayWriter.IsEnabled = false;
        LocalContext.NetId = sandboxPlayer.NetId;

        // 7. Create sandbox NRun and swap RootSceneContainer._currentScene before AddChild so
        //    NRun.Instance resolves to sandboxNRun during sandboxNRun._Ready().
        NRun sandboxNRun = NRun.Create(sandboxState);
        saved.SandboxNRun = sandboxNRun;
        NSceneContainer container = game.RootSceneContainer;
        SceneContainerCurrentField.SetValue(container, sandboxNRun);
        container.AddChildSafely(sandboxNRun);
        ActiveScreenContext.Instance.Update();

        return saved;
    }

    internal static void Restore(SavedContext saved)
    {
        RunManager rm = RunManager.Instance;
        CombatManager cm = CombatManager.Instance;
        NGame? game = NGame.Instance;

        // 1. Run STS2's own CleanUp(graceful: true) while sandboxNRun is still _currentScene so
        //    overlays, audio loops, combat, synchronizers, and lobbies tear down natively.
        try { rm.CleanUp(graceful: true); }
        catch { /* ensure real context restoration always completes */ }

        // 2. Remove and free sandbox NRun before restoring real listeners/fields.
        if (saved.SandboxNRun != null && GodotObject.IsInstanceValid(saved.SandboxNRun))
        {
            if (game != null)
                game.RootSceneContainer.RemoveChildSafely(saved.SandboxNRun);
            saved.SandboxNRun.QueueFreeSafely();
        }

        // 3. Restore CombatManager and RunManager fields verbatim.
        foreach (var (fi, val) in saved.CombatManagerFields)
            fi.SetValue(cm, val);
        foreach (var (fi, val) in saved.RunManagerFields)
            fi.SetValue(rm, val);

        // 4. Restore ActiveScreenContext listeners & LocalContext.NetId.
        ActiveScreenUpdatedField.SetValue(ActiveScreenContext.Instance, saved.SavedActiveScreenUpdated);
        LocalContext.NetId = saved.SavedLocalNetId;

        // 5. Re-expose real NRun and notify screen context/music.
        if (game != null && saved.RealNRun != null && GodotObject.IsInstanceValid(saved.RealNRun))
        {
            SceneContainerCurrentField.SetValue(game.RootSceneContainer, saved.RealNRun);
            saved.RealNRun.ProcessMode = saved.RealProcessMode;
            saved.RealNRun.Visible = saved.RealVisible;
            try
            {
                saved.RealNRun.RunMusicController?.UpdateMusic();
                if (rm.DebugOnlyGetState()?.CurrentRoom != null)
                    saved.RealNRun.RunMusicController?.UpdateTrack();
            }
            catch
            {
                // Ignore audio errors on teardown.
            }
        }

        ActiveScreenContext.Instance.Update();
    }
}
