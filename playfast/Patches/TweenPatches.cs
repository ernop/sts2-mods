using System;
using System.Reflection;
using System.Threading;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.UI;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Events;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.GameOverScreen;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.Sts2.Core.Nodes.Screens.Timeline;
using MegaCrit.Sts2.Core.Nodes.Screens.TreasureRoomRelic;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Settings;

namespace PlayFast;

internal static class TweenSpeedHelper
{
    internal static readonly FieldInfo EpochTextTweenField = Reflect.Field(typeof(NEpochInspectScreen), "_textTween");
    internal static readonly FieldInfo EpochButtonTweenField = Reflect.Field(typeof(NEpochInspectScreen), "_buttonTween");

    internal static void SpeedUp(Tween? tween, float scale)
    {
        if (tween != null && GodotObject.IsInstanceValid(tween) && tween.IsValid())
            tween.SetSpeedScale(scale);
    }
}

/// <summary>
/// Central speed-scaling hook for awaited Godot tweens (including local-variable tweens such as
/// Game Over shader dissolves, score bars, banners, and room fades). Preserves all final values,
/// callbacks, and TweenOutcome semantics.
/// </summary>
[HarmonyPatch(typeof(TweenHelper), "AwaitFinished",
    new[] { typeof(Tween), typeof(Node), typeof(CancellationToken) })]
internal static class TweenHelper_AwaitFinished_Patch
{
    private static void Prefix(Tween tween, Node owner)
    {
        if (!ModRuntime.Enabled || owner == null)
            return;
        try
        {
            if (PlayFastConfig.FastCombat)
            {
                if (owner is NEnemyTurnBanner or NPlayerTurnBanner or NCombatStartBanner)
                {
                    TweenSpeedHelper.SpeedUp(tween, 10f);
                    return;
                }
            }

            if (PlayFastConfig.FastGameOver)
            {
                if (owner is NGameOverScreen or NScoreLine or NBadge or NRunSummary)
                {
                    TweenSpeedHelper.SpeedUp(tween, 14f);
                    return;
                }
                if (owner is NEpochInspectScreen epochScreen)
                {
                    TweenSpeedHelper.SpeedUp(tween, 6f);
                    TweenSpeedHelper.SpeedUp(TweenSpeedHelper.EpochTextTweenField.GetValue(epochScreen) as Tween, 6f);
                    TweenSpeedHelper.SpeedUp(TweenSpeedHelper.EpochButtonTweenField.GetValue(epochScreen) as Tween, 6f);
                    return;
                }
            }

            if (PlayFastConfig.FastRooms)
            {
                switch (owner)
                {
                    case NMapScreen:
                        TweenSpeedHelper.SpeedUp(tween, 10f);
                        return;
                    case NActBanner:
                        TweenSpeedHelper.SpeedUp(tween, 6f);
                        return;
                    case NMerchantInventory:
                        TweenSpeedHelper.SpeedUp(tween, 6f);
                        return;
                    case NEventOptionButton:
                        TweenSpeedHelper.SpeedUp(tween, 10f);
                        return;
                    case NTreasureRoomRelicCollection:
                        TweenSpeedHelper.SpeedUp(tween, 8f);
                        return;
                    case NRestSiteRoom:
                        TweenSpeedHelper.SpeedUp(tween, 5f);
                        return;
                    case NTransition:
                        TweenSpeedHelper.SpeedUp(tween, 5f);
                        return;
                    case NEarlyAccessDisclaimer:
                        TweenSpeedHelper.SpeedUp(tween, 6f);
                        return;
                }
            }
        }
        catch (Exception ex)
        {
            ModRuntime.Disable(nameof(TweenHelper_AwaitFinished_Patch), ex);
        }
    }
}

/// <summary>
/// Speeds up all card pile lerp tweens (drawing into hand, power play's hardcoded 0.25s scale
/// tween, exhaust-from-pile, and shuffle lerps) to ~0.02s/card in both Normal and Fast modes.
/// </summary>
[HarmonyPatch(typeof(CardPileCmd), "AppendPileLerpTween",
    new[] { typeof(Tween), typeof(NCard), typeof(PileType), typeof(PileType?) })]
internal static class CardPileCmd_AppendPileLerpTween_Patch
{
    private static void Postfix(Tween? tween)
    {
        if (!ModRuntime.Enabled || !PlayFastConfig.FastCombat || tween == null)
            return;
        try
        {
            FastModeType fastMode = SaveManager.Instance.PrefsSave.FastMode;
            if (fastMode == FastModeType.Instant)
                return;
            float scale = fastMode == FastModeType.Fast ? 5f : 10f;
            TweenSpeedHelper.SpeedUp(tween, scale);
        }
        catch (Exception ex)
        {
            ModRuntime.Disable(nameof(CardPileCmd_AppendPileLerpTween_Patch), ex);
        }
    }
}

[HarmonyPatch(typeof(NCreature), "PerformIntent")]
internal static class NCreature_PerformIntent_Tween_Patch
{
    private static void Postfix(Tween? ____intentFadeTween)
    {
        if (!ModRuntime.Enabled || !PlayFastConfig.FastCombat) return;
        try { TweenSpeedHelper.SpeedUp(____intentFadeTween, 6f); }
        catch (Exception ex) { ModRuntime.Disable(nameof(NCreature_PerformIntent_Tween_Patch), ex); }
    }
}

[HarmonyPatch(typeof(NCreature), "RevealIntents")]
internal static class NCreature_RevealIntents_Patch
{
    private static void Postfix(Tween? ____intentFadeTween)
    {
        if (!ModRuntime.Enabled || !PlayFastConfig.FastCombat) return;
        try { TweenSpeedHelper.SpeedUp(____intentFadeTween, 6f); }
        catch (Exception ex) { ModRuntime.Disable(nameof(NCreature_RevealIntents_Patch), ex); }
    }
}

[HarmonyPatch(typeof(NGameOverScreen), "AnimateInQuote")]
internal static class NGameOverScreen_AnimateInQuote_Tween_Patch
{
    private static void Postfix(Tween? ____quoteTween)
    {
        if (!ModRuntime.Enabled || !PlayFastConfig.FastGameOver) return;
        try { TweenSpeedHelper.SpeedUp(____quoteTween, 8f); }
        catch (Exception ex) { ModRuntime.Disable(nameof(NGameOverScreen_AnimateInQuote_Tween_Patch), ex); }
    }
}

[HarmonyPatch(typeof(NRewardsScreen), "AfterOverlayShown")]
internal static class NRewardsScreen_AfterOverlayShown_Patch
{
    private static void Postfix(Tween? ____fadeTween)
    {
        if (!ModRuntime.Enabled || !PlayFastConfig.FastRooms) return;
        try { TweenSpeedHelper.SpeedUp(____fadeTween, 6f); }
        catch (Exception ex) { ModRuntime.Disable(nameof(NRewardsScreen_AfterOverlayShown_Patch), ex); }
    }
}

[HarmonyPatch(typeof(NEventLayout), "AnimateIn")]
internal static class NEventLayout_AnimateIn_Patch
{
    private static void Postfix(Tween? ____descriptionTween)
    {
        if (!ModRuntime.Enabled || !PlayFastConfig.FastRooms) return;
        try { TweenSpeedHelper.SpeedUp(____descriptionTween, 6f); }
        catch (Exception ex) { ModRuntime.Disable(nameof(NEventLayout_AnimateIn_Patch), ex); }
    }
}

[HarmonyPatch(typeof(NAncientEventLayout), "AnimateIn")]
internal static class NAncientEventLayout_AnimateIn_Patch
{
    private static void Postfix(Tween? ____descriptionTween)
    {
        if (!ModRuntime.Enabled || !PlayFastConfig.FastRooms) return;
        try { TweenSpeedHelper.SpeedUp(____descriptionTween, 6f); }
        catch (Exception ex) { ModRuntime.Disable(nameof(NAncientEventLayout_AnimateIn_Patch), ex); }
    }
}

[HarmonyPatch(typeof(NEventOptionButton), "AnimateIn")]
internal static class NEventOptionButton_AnimateIn_Patch
{
    private static void Postfix(Tween? ____animInTween)
    {
        if (!ModRuntime.Enabled || !PlayFastConfig.FastRooms) return;
        try { TweenSpeedHelper.SpeedUp(____animInTween, 8f); }
        catch (Exception ex) { ModRuntime.Disable(nameof(NEventOptionButton_AnimateIn_Patch), ex); }
    }
}

[HarmonyPatch(typeof(NMerchantInventory), "Close")]
internal static class NMerchantInventory_Close_Patch
{
    private static void Postfix(Tween? ____inventoryTween)
    {
        if (!ModRuntime.Enabled || !PlayFastConfig.FastRooms) return;
        try { TweenSpeedHelper.SpeedUp(____inventoryTween, 6f); }
        catch (Exception ex) { ModRuntime.Disable(nameof(NMerchantInventory_Close_Patch), ex); }
    }
}

[HarmonyPatch(typeof(NPlayerHand), "AnimIn")]
internal static class NPlayerHand_AnimIn_Patch
{
    private static void Postfix(Tween? ____animInTween)
    {
        if (!ModRuntime.Enabled || !PlayFastConfig.FastCombat) return;
        try { TweenSpeedHelper.SpeedUp(____animInTween, 4f); }
        catch (Exception ex) { ModRuntime.Disable(nameof(NPlayerHand_AnimIn_Patch), ex); }
    }
}

[HarmonyPatch(typeof(NPlayerHand), "AnimOut")]
internal static class NPlayerHand_AnimOut_Patch
{
    private static void Postfix(Tween? ____animOutTween)
    {
        if (!ModRuntime.Enabled || !PlayFastConfig.FastCombat) return;
        try { TweenSpeedHelper.SpeedUp(____animOutTween, 4f); }
        catch (Exception ex) { ModRuntime.Disable(nameof(NPlayerHand_AnimOut_Patch), ex); }
    }
}

/// <summary>
/// Eliminates the 1.3–1.7s combat-start delay + 1.0s fade before enemy/player HP bars appear
/// (even in vanilla Fast Mode), plus the 1.0s fade on mid-combat summons.
/// </summary>
[HarmonyPatch(typeof(NCreatureStateDisplay), "AnimateIn", new[] { typeof(HealthBarAnimMode) })]
internal static class NCreatureStateDisplay_AnimateIn_Patch
{
    private static void Postfix(HealthBarAnimMode mode, Tween? ____showHideTween)
    {
        if (!ModRuntime.Enabled || !PlayFastConfig.FastCombat) return;
        try
        {
            if (SaveManager.Instance.PrefsSave.FastMode == FastModeType.Instant)
                return;
            float scale = mode switch
            {
                HealthBarAnimMode.SpawnedAtCombatStart => 20f,
                HealthBarAnimMode.SpawnedDuringCombat => 8f,
                _ => 0f,
            };
            if (scale > 0f)
                TweenSpeedHelper.SpeedUp(____showHideTween, scale);
        }
        catch (Exception ex)
        {
            ModRuntime.Disable(nameof(NCreatureStateDisplay_AnimateIn_Patch), ex);
        }
    }
}

/// <summary>Speeds up revived creature HP bar fade-in (0.5s delay + 0.5s fade -> ~0.13s).</summary>
[HarmonyPatch(typeof(NCreatureStateDisplay), "AnimateInSimple")]
internal static class NCreatureStateDisplay_AnimateInSimple_Patch
{
    private static void Postfix(Tween? __result)
    {
        if (!ModRuntime.Enabled || !PlayFastConfig.FastCombat) return;
        try { TweenSpeedHelper.SpeedUp(__result, 8f); }
        catch (Exception ex) { ModRuntime.Disable(nameof(NCreatureStateDisplay_AnimateInSimple_Patch), ex); }
    }
}

/// <summary>Speeds up dying creature HP bar fade-out (0.5s delay + 0.5s fade -> 0.25s).</summary>
[HarmonyPatch(typeof(NCreatureStateDisplay), "AnimateOutSimple")]
internal static class NCreatureStateDisplay_AnimateOutSimple_Patch
{
    private static void Postfix(Tween? __result)
    {
        if (!ModRuntime.Enabled || !PlayFastConfig.FastCombat) return;
        try { TweenSpeedHelper.SpeedUp(__result, 4f); }
        catch (Exception ex) { ModRuntime.Disable(nameof(NCreatureStateDisplay_AnimateOutSimple_Patch), ex); }
    }
}

[HarmonyPatch(typeof(NEnergyCounter), "AnimIn")]
internal static class NEnergyCounter_AnimIn_Patch
{
    private static void Postfix(Tween? ____animInTween)
    {
        if (!ModRuntime.Enabled || !PlayFastConfig.FastCombat) return;
        try { TweenSpeedHelper.SpeedUp(____animInTween, 4f); }
        catch (Exception ex) { ModRuntime.Disable(nameof(NEnergyCounter_AnimIn_Patch), ex); }
    }
}

[HarmonyPatch(typeof(NCombatCardPile), "AnimIn")]
internal static class NCombatCardPile_AnimIn_Patch
{
    private static void Postfix(Tween? ____positionTween)
    {
        if (!ModRuntime.Enabled || !PlayFastConfig.FastCombat) return;
        try { TweenSpeedHelper.SpeedUp(____positionTween, 4f); }
        catch (Exception ex) { ModRuntime.Disable(nameof(NCombatCardPile_AnimIn_Patch), ex); }
    }
}

[HarmonyPatch(typeof(NEndTurnButton), "AnimIn")]
internal static class NEndTurnButton_AnimIn_Patch
{
    private static void Postfix(Tween? ____positionTween)
    {
        if (!ModRuntime.Enabled || !PlayFastConfig.FastCombat) return;
        try { TweenSpeedHelper.SpeedUp(____positionTween, 4f); }
        catch (Exception ex) { ModRuntime.Disable(nameof(NEndTurnButton_AnimIn_Patch), ex); }
    }
}

[HarmonyPatch(typeof(NPower), "_Ready")]
internal static class NPower_Ready_Patch
{
    private static void Postfix(Tween? ____animInTween)
    {
        if (!ModRuntime.Enabled || !PlayFastConfig.FastCombat) return;
        try { TweenSpeedHelper.SpeedUp(____animInTween, 4f); }
        catch (Exception ex) { ModRuntime.Disable(nameof(NPower_Ready_Patch), ex); }
    }
}
