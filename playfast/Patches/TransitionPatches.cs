using System;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.GameOverScreen;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Nodes.Screens.Timeline;

namespace PlayFast;

internal static class TransitionState
{
    private const ulong LeavingGameOverWindowMsec = 10_000;

    private static bool _leavingGameOver;
    private static ulong _leavingGameOverTicksMsec;
    private static ulong _lastCardPreviewFrame = ulong.MaxValue;

    internal static void MarkLeavingGameOver()
    {
        _leavingGameOver = true;
        _leavingGameOverTicksMsec = Time.GetTicksMsec();
    }

    internal static bool IsLeavingGameOver
    {
        get
        {
            if (!_leavingGameOver)
                return false;
            if (Time.GetTicksMsec() - _leavingGameOverTicksMsec > LeavingGameOverWindowMsec)
            {
                _leavingGameOver = false;
                return false;
            }
            return true;
        }
    }

    internal static bool ConsumeLeavingGameOver()
    {
        if (!IsLeavingGameOver)
            return false;
        _leavingGameOver = false;
        return true;
    }

    internal static void MarkCardPreview() => _lastCardPreviewFrame = Engine.GetProcessFrames();

    // Matches the unscaled Cmd.Wait(1f) in CardPileCmd.AddToCombatAndPreview<T> and
    // Cmd.Wait(1.25f) in CardCmd.AfflictAndPreview<T> immediately following CardCmd.PreviewInternal
    // without patching open generic methods or affecting NCardRewardSelectionScreen's 0.35s guard.
    internal static bool ConsumeCardPreviewWait(float seconds, bool ignoreCombatEnd)
    {
        if (ignoreCombatEnd)
            return false;
        if (Engine.GetProcessFrames() != _lastCardPreviewFrame)
            return false;
        if (!CombatManager.Instance.IsInProgress)
            return false;
        if (!Mathf.IsEqualApprox(seconds, 1f) && !Mathf.IsEqualApprox(seconds, 1.25f))
            return false;
        _lastCardPreviewFrame = ulong.MaxValue;
        return true;
    }
}

[HarmonyPatch(typeof(NGameOverScreen), "OnMainMenuButtonPressed")]
internal static class NGameOverScreen_OnMainMenuButtonPressed_Patch
{
    private static void Prefix()
    {
        if (ModRuntime.Enabled)
            TransitionState.MarkLeavingGameOver();
    }
}

/// <summary>
/// Skips the Mega Crit intro logo sequence (~8-9s of fades, pauses, and Spine playback that run
/// after main-menu essentials have already loaded) via the game's own skipLogo path without
/// mutating SettingsSave.SkipIntroLogo.
/// </summary>
[HarmonyPatch(typeof(NGame), "LaunchMainMenu", new[] { typeof(bool) })]
internal static class NGame_LaunchMainMenu_Patch
{
    private static void Prefix(ref bool skipLogo)
    {
        if (!ModRuntime.Enabled || !PlayFastConfig.FastRooms) return;
        try
        {
            skipLogo = true;
        }
        catch (Exception ex)
        {
            ModRuntime.Disable(nameof(NGame_LaunchMainMenu_Patch), ex);
        }
    }
}

[HarmonyPatch(typeof(NTransition), "FadeOut",
    new[] { typeof(float), typeof(string), typeof(CancellationToken?) })]
internal static class NTransition_FadeOut_Patch
{
    private static void Prefix(ref float time)
    {
        if (!ModRuntime.Enabled) return;
        try
        {
            if ((TransitionState.IsLeavingGameOver && PlayFastConfig.FastGameOver) || PlayFastConfig.FastRooms)
                time = Math.Min(time, 0.12f);
        }
        catch (Exception ex)
        {
            ModRuntime.Disable(nameof(NTransition_FadeOut_Patch), ex);
        }
    }
}

[HarmonyPatch(typeof(NTransition), "FadeIn",
    new[] { typeof(float), typeof(string), typeof(CancellationToken?) })]
internal static class NTransition_FadeIn_Patch
{
    private static void Prefix(ref float time)
    {
        if (!ModRuntime.Enabled) return;
        try
        {
            bool leavingGameOver = TransitionState.ConsumeLeavingGameOver();
            if ((leavingGameOver && PlayFastConfig.FastGameOver) || PlayFastConfig.FastRooms)
                time = Math.Min(time, 0.14f);
        }
        catch (Exception ex)
        {
            ModRuntime.Disable(nameof(NTransition_FadeIn_Patch), ex);
        }
    }
}

[HarmonyPatch(typeof(NMainMenu), "OpenTimelineFromGameOverScreen")]
internal static class NMainMenu_OpenTimelineFromGameOverScreen_Patch
{
    private static bool Prefix(NMainMenu __instance, ref Task __result)
    {
        if (!ModRuntime.Enabled || !PlayFastConfig.FastGameOver)
            return true;
        try
        {
            __instance.SubmenuStack.PushSubmenuType<NTimelineScreen>();
            __result = Task.CompletedTask;
            return false;
        }
        catch (Exception ex)
        {
            ModRuntime.Disable(nameof(NMainMenu_OpenTimelineFromGameOverScreen_Patch), ex);
            return true;
        }
    }
}

[HarmonyPatch(typeof(NTreasureRoom), "EnableSkipAfterDelay",
    new[] { typeof(float), typeof(CancellationToken) })]
internal static class NTreasureRoom_EnableSkipAfterDelay_Patch
{
    private static void Prefix(ref float delay)
    {
        if (!ModRuntime.Enabled || !PlayFastConfig.FastRooms) return;
        try { delay = Math.Min(delay, 0.25f); }
        catch (Exception ex) { ModRuntime.Disable(nameof(NTreasureRoom_EnableSkipAfterDelay_Patch), ex); }
    }
}

[HarmonyPatch(typeof(CardCmd), "PreviewInternal")]
internal static class CardCmd_PreviewInternal_Patch
{
    private static void Prefix(ref float time)
    {
        if (!ModRuntime.Enabled || !PlayFastConfig.FastCombat) return;
        try
        {
            if (CombatManager.Instance.IsInProgress)
            {
                time = Math.Min(time, 0.35f);
                TransitionState.MarkCardPreview();
            }
        }
        catch (Exception ex)
        {
            ModRuntime.Disable(nameof(CardCmd_PreviewInternal_Patch), ex);
        }
    }
}

[HarmonyPatch(typeof(Cmd), "Wait", new[] { typeof(float), typeof(bool) })]
internal static class Cmd_Wait_PreviewBridge_Patch
{
    private static void Prefix(ref float seconds, bool ignoreCombatEnd)
    {
        if (!ModRuntime.Enabled || !PlayFastConfig.FastCombat) return;
        try
        {
            if (TransitionState.ConsumeCardPreviewWait(seconds, ignoreCombatEnd))
                seconds = 0.20f;
        }
        catch (Exception ex)
        {
            ModRuntime.Disable(nameof(Cmd_Wait_PreviewBridge_Patch), ex);
        }
    }
}
