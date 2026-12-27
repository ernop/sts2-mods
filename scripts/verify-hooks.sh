#!/usr/bin/env bash
# Verify every game member DeckView, FlatMap, Play Fast, and Training Mode hook by *string* (Harmony patch targets +
# AccessTools reflection) AND sts2.dll consumer invariants actually hold in sts2.dll.
#
#   scripts/verify-hooks.sh
#
# Uses pwsh + ICSharpCode.Decompiler (verify-invariants.ps1) when available for a ~3s full static +
# IL invariant check, or falls back to ilspycmd for standalone hook existence checks. Exits non-zero
# if any member or invariant fails.
set -u

SCRIPT_DIR="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"

if [ -n "${STS2_DLL:-}" ]; then
    DLL="$STS2_DLL"
elif [ -f "$HOME/.local/share/Steam/steamapps/common/Slay the Spire 2/data_sts2_linuxbsd_x86_64/sts2.dll" ]; then
    DLL="$HOME/.local/share/Steam/steamapps/common/Slay the Spire 2/data_sts2_linuxbsd_x86_64/sts2.dll"
else
    DLL="C:\\Program Files (x86)\\Steam\\steamapps\\common\\Slay the Spire 2\\data_sts2_windows_x86_64\\sts2.dll"
fi

if [ -z "${ILSPY:-}" ] && command -v pwsh >/dev/null 2>&1; then
    if ls "$HOME"/.nuget/packages/icsharpcode.decompiler/*/lib/netstandard2.0/ICSharpCode.Decompiler.dll >/dev/null 2>&1; then
        exec pwsh -NoProfile -File "$SCRIPT_DIR/verify-invariants.ps1" -DllPath "$DLL"
    fi
fi

if [ -n "${ILSPY:-}" ]; then
    ILSPY="$ILSPY"
elif command -v ilspycmd >/dev/null 2>&1; then
    ILSPY="$(command -v ilspycmd)"
else
    ILSPY="/mnt/c/Users/ernes/.dotnet/tools/ilspycmd.exe"
fi

if [ ! -x "$ILSPY" ]; then
    printf 'Neither pwsh+ICSharpCode.Decompiler nor ilspycmd found (checked %s); set ILSPY or run dotnet restore.\n' "$ILSPY" >&2
    exit 2
fi
# rg is not installed in every distro; fall back to grep (same -m1/-w semantics here).
if command -v rg >/dev/null 2>&1; then
    SEARCH() { rg -m1 -w "$1" "$2" 2>/dev/null; }
    SEARCH_Q() { rg -q "$1" "$2" 2>/dev/null; }
else
    SEARCH() { grep -m1 -w -E "$1" "$2" 2>/dev/null; }
    SEARCH_Q() { grep -q -E "$1" "$2" 2>/dev/null; }
fi

TMP="$(mktemp -d)"
trap 'rm -rf "$TMP"' EXIT
fail=0

# type | member  (member checked as a whole-word token in the decompiled type source)
CHECKS="
MegaCrit.Sts2.Core.Nodes.Cards.NCardGrid|ConnectSignals
MegaCrit.Sts2.Core.Nodes.Cards.NCardGrid|InitGrid
MegaCrit.Sts2.Core.Nodes.Cards.NCardGrid|_ExitTree
MegaCrit.Sts2.Core.Nodes.Cards.NCardGrid|_Process
MegaCrit.Sts2.Core.Nodes.Cards.NCardGrid|HighlightCard
MegaCrit.Sts2.Core.Nodes.Cards.NCardGrid|UnhighlightCard
MegaCrit.Sts2.Core.Nodes.Cards.NCardGrid|SetCards
MegaCrit.Sts2.Core.Nodes.Cards.NCardGrid|CardPadding
MegaCrit.Sts2.Core.Nodes.Cards.NCardGrid|CanScroll
MegaCrit.Sts2.Core.Nodes.Cards.NCardGrid|_cardSize
MegaCrit.Sts2.Core.Nodes.Cards.NCardGrid|_needsReinit
MegaCrit.Sts2.Core.Nodes.Cards.NCardGrid|_cardRows
MegaCrit.Sts2.Core.Nodes.Cards.NCardGrid|_cardsAnimatingOutForSetCards
MegaCrit.Sts2.Core.Nodes.Cards.NCardGrid|_scrollContainer
MegaCrit.Sts2.Core.Nodes.Cards.NCardGrid|_highlightedCards
MegaCrit.Sts2.Core.Nodes.Cards.NCardHighlight|AnimShow
MegaCrit.Sts2.Core.Nodes.Cards.NCardHighlight|AnimHide
MegaCrit.Sts2.Core.Nodes.Cards.NCardHighlight|AnimHideInstantly
MegaCrit.Sts2.Core.Nodes.Cards.NCardHighlight|GetShaderParameter
MegaCrit.Sts2.Core.Nodes.Cards.NCardHighlight|SetShaderParameter
MegaCrit.Sts2.Core.Nodes.Cards.NCardHighlight|_curTween
MegaCrit.Sts2.Core.Nodes.Cards.NCardHighlight|playableColor
MegaCrit.Sts2.Core.Nodes.GodotExtensions.NClickableControl|_isHovered
MegaCrit.Sts2.Core.Nodes.GodotExtensions.NClickableControl|IsFocused
MegaCrit.Sts2.Core.Nodes.Cards.Holders.NCardHolder|_isHovered
MegaCrit.Sts2.Core.Nodes.Cards.Holders.NCardHolder|_isFocused
MegaCrit.Sts2.Core.Nodes.Cards.Holders.NCardHolder|_hoverTween
MegaCrit.Sts2.Core.Nodes.Cards.Holders.NCardHolder|RefreshFocusState
MegaCrit.Sts2.Core.Nodes.Cards.Holders.NCardHolder|DoCardHoverEffects
MegaCrit.Sts2.Core.Nodes.Cards.Holders.NCardHolder|OnFocus
MegaCrit.Sts2.Core.Nodes.Cards.Holders.NCardHolder|OnUnfocus
MegaCrit.Sts2.Core.Nodes.Cards.Holders.NCardHolder|CreateHoverTips
MegaCrit.Sts2.Core.Nodes.Cards.Holders.NCardHolder|ClearHoverTips
MegaCrit.Sts2.Core.Nodes.Cards.Holders.NCardHolder|HoverScale
MegaCrit.Sts2.Core.Nodes.Cards.Holders.NCardHolder|SmallScale
MegaCrit.Sts2.Core.Nodes.Cards.Holders.NCardHolder|Hitbox
MegaCrit.Sts2.Core.Nodes.Cards.Holders.NGridCardHolder|Create
MegaCrit.Sts2.Core.Nodes.Cards.Holders.NGridCardHolder|OnFocus
MegaCrit.Sts2.Core.Nodes.Screens.NCardsViewScreen|ConnectSignals
MegaCrit.Sts2.Core.Nodes.Screens.NCardsViewScreen|_showUpgrades
MegaCrit.Sts2.Core.Nodes.Screens.NCardsViewScreen|_grid
MegaCrit.Sts2.Core.Nodes.Screens.NCardsViewScreen|_cards
MegaCrit.Sts2.Core.Nodes.Screens.NDeckViewScreen|_Ready
MegaCrit.Sts2.Core.Nodes.Screens.NDeckViewScreen|DisplayCards
MegaCrit.Sts2.Core.Nodes.Screens.NDeckViewScreen|UpdateSorterToGridNavigation
MegaCrit.Sts2.Core.Nodes.Screens.NDeckViewScreen|OnObtainedSort
MegaCrit.Sts2.Core.Nodes.Screens.NDeckViewScreen|OnCardTypeSort
MegaCrit.Sts2.Core.Nodes.Screens.NDeckViewScreen|OnCostSort
MegaCrit.Sts2.Core.Nodes.Screens.NDeckViewScreen|OnAlphabetSort
MegaCrit.Sts2.Core.Nodes.Screens.NDeckViewScreen|_pile
MegaCrit.Sts2.Core.Nodes.Screens.NDeckViewScreen|_sortingPriority
MegaCrit.Sts2.Core.Nodes.Screens.NDeckViewScreen|_obtainedSorter
MegaCrit.Sts2.Core.Nodes.Screens.NDeckViewScreen|_typeSorter
MegaCrit.Sts2.Core.Nodes.Screens.NDeckViewScreen|_costSorter
MegaCrit.Sts2.Core.Nodes.Screens.NDeckViewScreen|_alphabetSorter
MegaCrit.Sts2.Core.Nodes.CommonUi.NCardViewSortButton|_isDescending
MegaCrit.Sts2.Core.Nodes.CommonUi.NCardViewSortButton|_label
MegaCrit.Sts2.Core.Nodes.CommonUi.NCardViewSortButton|_sortIcon
MegaCrit.Sts2.Core.Nodes.Screens.NCardPileScreen|_Ready
MegaCrit.Sts2.Core.Nodes.Screens.CardLibrary.NCardLibrary|_Ready
MegaCrit.Sts2.Core.Nodes.Screens.CardLibrary.NCardLibrary|_viewUpgrades
MegaCrit.Sts2.Core.Nodes.Screens.CardLibrary.NCardLibrary|_viewMultiplayerCards
MegaCrit.Sts2.Core.Nodes.Screens.CardSelection.NCardGridSelectionScreen|ConnectSignalsAndInitGrid
MegaCrit.Sts2.Core.Nodes.Screens.CardSelection.NCardGridSelectionScreen|_peekButton
MegaCrit.Sts2.Core.Nodes.Screens.CardSelection.NCardGridSelectionScreen|_grid
MegaCrit.Sts2.Core.Nodes.Screens.CardSelection.NCardGridSelectionScreen|_cards
MegaCrit.Sts2.Core.Nodes.Screens.CardSelection.NDeckCardSelectScreen|_selectedCards
MegaCrit.Sts2.Core.Nodes.Screens.CardSelection.NDeckCardSelectScreen|_prefs
MegaCrit.Sts2.Core.Nodes.Screens.CardSelection.NDeckCardSelectScreen|_infoLabel
MegaCrit.Sts2.Core.Nodes.Screens.CardSelection.NDeckUpgradeSelectScreen|_selectedCards
MegaCrit.Sts2.Core.Nodes.Screens.CardSelection.NDeckUpgradeSelectScreen|_prefs
MegaCrit.Sts2.Core.Nodes.Screens.CardSelection.NDeckUpgradeSelectScreen|_infoLabel
MegaCrit.Sts2.Core.Nodes.Screens.CardSelection.NDeckTransformSelectScreen|_selectedCards
MegaCrit.Sts2.Core.Nodes.Screens.CardSelection.NDeckTransformSelectScreen|_prefs
MegaCrit.Sts2.Core.Nodes.Screens.CardSelection.NDeckTransformSelectScreen|_infoLabel
MegaCrit.Sts2.Core.Nodes.Screens.CardSelection.NDeckEnchantSelectScreen|_selectedCards
MegaCrit.Sts2.Core.Nodes.Screens.CardSelection.NDeckEnchantSelectScreen|_prefs
MegaCrit.Sts2.Core.Nodes.Screens.CardSelection.NDeckEnchantSelectScreen|_infoLabel
MegaCrit.Sts2.Core.Nodes.Screens.CardSelection.NCombatPileCardSelectScreen|_selectedCards
MegaCrit.Sts2.Core.Nodes.Screens.CardSelection.NCombatPileCardSelectScreen|_prefs
MegaCrit.Sts2.Core.Nodes.Screens.CardSelection.NCombatPileCardSelectScreen|_infoLabel
MegaCrit.Sts2.Core.Nodes.Screens.CardSelection.NSimpleCardSelectScreen|_selectedCards
MegaCrit.Sts2.Core.Nodes.Screens.CardSelection.NSimpleCardSelectScreen|_prefs
MegaCrit.Sts2.Core.Nodes.Screens.CardSelection.NSimpleCardSelectScreen|_infoLabel
MegaCrit.Sts2.Core.Nodes.Screens.Settings.NSettingsScreen|_Ready
MegaCrit.Sts2.Core.Nodes.Screens.Settings.NSettingsPanel|RefreshSize
MegaCrit.Sts2.Core.Nodes.Screens.Settings.NSettingsPanel|UpdateNavigation
MegaCrit.Sts2.Core.HoverTips.HoverTip|Title
MegaCrit.Sts2.Core.HoverTips.HoverTip|Description
MegaCrit.Sts2.Core.Nodes.CommonUi.NControllerManager|IsUsingDirectionalNavigation
MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext.ActiveScreenContext|GetCurrentScreen
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|_Ready
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|SetMap
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|Open
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|Close
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|PlayStartOfActAnimation
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|InitMapPrompt
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|CanScroll
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|UpdateScrollPosition
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|_Process
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|_Input
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|RecalculateTravelability
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|RefreshAllPointVisuals
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|TravelToMapCoord
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|GetNetPositionFromScreenPosition
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|GetScreenPositionFromNetPosition
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|ProcessMouseEvent
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMouseModeMapDrawingInput|_Input
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMouseModeMapDrawingInput|ProcessMouseDrawingEvent
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMouseHeldMapDrawingInput|_Ready
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMouseHeldMapDrawingInput|_Input
MegaCrit.Sts2.Core.Nodes.Screens.Map.NControllerMapDrawingInput|_Process
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|IsOpen
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|IsTravelEnabled
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|Drawings
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|_mapContainer
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|_mapBgContainer
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|_pathsContainer
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|_points
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|_marker
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|_mapLegend
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|_drawingTools
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|_backButton
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|_backstop
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|_shareButton
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|_mapPointDictionary
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|_startingPointNode
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|_bossPointNode
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|_secondBossPointNode
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|_map
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|_runState
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|_hasPlayedAnimation
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|_targetDragPos
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen|_actAnimTween
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapBg|OnViewportChange
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapPoint|Point
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapPoint|State
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapPoint|IsTravelable
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapPoint|HoverScale
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapPoint|DownScale
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapPoint|IsInputAllowed
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapPoint|_runState
MegaCrit.Sts2.Core.Nodes.Screens.Map.NNormalMapPoint|RefreshColorInstantly
MegaCrit.Sts2.Core.Nodes.Screens.Map.NNormalMapPoint|AnimHover
MegaCrit.Sts2.Core.Nodes.Screens.Map.NNormalMapPoint|AnimUnhover
MegaCrit.Sts2.Core.Nodes.Screens.Map.NNormalMapPoint|AnimPressDown
MegaCrit.Sts2.Core.Nodes.Screens.Map.NNormalMapPoint|OnSelected
MegaCrit.Sts2.Core.Nodes.Screens.Map.NNormalMapPoint|_iconContainer
MegaCrit.Sts2.Core.Nodes.Screens.Map.NNormalMapPoint|_icon
MegaCrit.Sts2.Core.Nodes.Screens.Map.NNormalMapPoint|_outline
MegaCrit.Sts2.Core.Nodes.Screens.Map.NNormalMapPoint|_questIcon
MegaCrit.Sts2.Core.Nodes.Screens.Map.NNormalMapPoint|_tween
MegaCrit.Sts2.Core.Nodes.Screens.Map.NAncientMapPoint|_Process
MegaCrit.Sts2.Core.Nodes.Screens.Map.NAncientMapPoint|RefreshColorInstantly
MegaCrit.Sts2.Core.Nodes.Screens.Map.NAncientMapPoint|AnimHover
MegaCrit.Sts2.Core.Nodes.Screens.Map.NAncientMapPoint|AnimUnhover
MegaCrit.Sts2.Core.Nodes.Screens.Map.NAncientMapPoint|AnimPressDown
MegaCrit.Sts2.Core.Nodes.Screens.Map.NAncientMapPoint|OnSelected
MegaCrit.Sts2.Core.Nodes.Screens.Map.NAncientMapPoint|_icon
MegaCrit.Sts2.Core.Nodes.Screens.Map.NAncientMapPoint|_outline
MegaCrit.Sts2.Core.Nodes.Screens.Map.NAncientMapPoint|_tween
MegaCrit.Sts2.Core.Nodes.Screens.Map.NAncientMapPoint|_elapsedTime
MegaCrit.Sts2.Core.Nodes.Screens.Map.NBossMapPoint|RefreshColorInstantly
MegaCrit.Sts2.Core.Nodes.Screens.Map.NBossMapPoint|_usesSpine
MegaCrit.Sts2.Core.Nodes.Screens.Map.NBossMapPoint|_material
MegaCrit.Sts2.Core.Nodes.Screens.Map.NBossMapPoint|_blackLayerColor
MegaCrit.Sts2.Core.Nodes.Screens.Map.NBossMapPoint|_mapColor
MegaCrit.Sts2.Core.Nodes.Screens.Map.NBossMapPoint|_placeholderImage
MegaCrit.Sts2.Core.Nodes.Screens.Map.NBossMapPoint|_placeholderOutline
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapMarker|SetMapPoint
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapMarker|HideMapPoint
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapMarker|_isEnabled
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapMarker|_tween
MegaCrit.Sts2.Core.Nodes.Ftue.NMapSelectFtue|Create
MegaCrit.Sts2.Core.Nodes.Ftue.NMapSelectFtue|_ftuePosition
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapShareButton|OnRelease
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapShareButton|IsTakingScreenshot
MegaCrit.Sts2.Core.Map.MapPoint|coord
MegaCrit.Sts2.Core.Map.MapPoint|PointType
MegaCrit.Sts2.Core.Map.MapPoint|Children
MegaCrit.Sts2.Core.Map.MapPoint|Quests
MegaCrit.Sts2.Core.Runs.RunState|CurrentMapCoord
MegaCrit.Sts2.Core.Runs.RunState|CurrentActIndex
MegaCrit.Sts2.Core.Runs.RunState|ActFloor
MegaCrit.Sts2.Core.Runs.RunState|Act
MegaCrit.Sts2.Core.Runs.RunState|MapPointHistory
MegaCrit.Sts2.Core.Runs.RunState|VisitedMapCoords
MegaCrit.Sts2.Core.Models.ActModel|Title
MegaCrit.Sts2.Core.Models.ActModel|MapBgColor
MegaCrit.Sts2.Core.Models.ActModel|MapTraveledColor
MegaCrit.Sts2.Core.Models.ActModel|MapUntraveledColor
MegaCrit.Sts2.Core.Localization.LocString|GetFormattedText
MegaCrit.Sts2.Core.Commands.Cmd|Wait
MegaCrit.Sts2.Core.Commands.Cmd|CustomScaledWait
MegaCrit.Sts2.Core.Combat.CombatManager|StartCombatInternal
MegaCrit.Sts2.Core.Combat.CombatManager|StartTurn
MegaCrit.Sts2.Core.Combat.CombatManager|IsEnemyTurnStarted
MegaCrit.Sts2.Core.Combat.CombatManager|DoTurnEndCards
MegaCrit.Sts2.Core.Nodes.Combat.NPlayerHand|AnimIn
MegaCrit.Sts2.Core.Nodes.Combat.NPlayerHand|AnimOut
MegaCrit.Sts2.Core.Nodes.Combat.NPlayerHand|_animInTween
MegaCrit.Sts2.Core.Nodes.Combat.NPlayerHand|_animOutTween
MegaCrit.Sts2.Core.Nodes.Combat.NCreature|PerformIntent
MegaCrit.Sts2.Core.Nodes.Combat.NCreature|RevealIntents
MegaCrit.Sts2.Core.Nodes.Combat.NCreature|_intentFadeTween
MegaCrit.Sts2.Core.Nodes.Combat.NCreatureStateDisplay|AnimateIn
MegaCrit.Sts2.Core.Nodes.Combat.NCreatureStateDisplay|AnimateInSimple
MegaCrit.Sts2.Core.Nodes.Combat.NCreatureStateDisplay|AnimateOutSimple
MegaCrit.Sts2.Core.Nodes.Combat.NCreatureStateDisplay|_showHideTween
MegaCrit.Sts2.Core.Nodes.Combat.NEnergyCounter|AnimIn
MegaCrit.Sts2.Core.Nodes.Combat.NEnergyCounter|_animInTween
MegaCrit.Sts2.Core.Nodes.Combat.NCombatCardPile|AnimIn
MegaCrit.Sts2.Core.Nodes.Combat.NCombatCardPile|_positionTween
MegaCrit.Sts2.Core.Nodes.Combat.NEndTurnButton|AnimIn
MegaCrit.Sts2.Core.Nodes.Combat.NEndTurnButton|_positionTween
MegaCrit.Sts2.Core.Nodes.Combat.NPower|_Ready
MegaCrit.Sts2.Core.Nodes.Combat.NPower|_animInTween
MegaCrit.Sts2.Core.Models.MonsterModel|PerformMove
MegaCrit.Sts2.Core.Commands.CardPileCmd|Shuffle
MegaCrit.Sts2.Core.Commands.CardPileCmd|AppendPileLerpTween
MegaCrit.Sts2.Core.Commands.CardCmd|PreviewInternal
MegaCrit.Sts2.Core.Models.CardModel|OnPlayWrapper
MegaCrit.Sts2.Core.Models.CardModel|PlayPowerCardFlyVfx
MegaCrit.Sts2.Core.Models.PotionModel|OnUseWrapper
MegaCrit.Sts2.Core.Commands.CreatureCmd|Damage
MegaCrit.Sts2.Core.Commands.CreatureCmd|GainBlock
MegaCrit.Sts2.Core.Commands.CreatureCmd|Heal
MegaCrit.Sts2.Core.Commands.PowerCmd|Apply
MegaCrit.Sts2.Core.Commands.PowerCmd|ModifyAmount
MegaCrit.Sts2.Core.Commands.PowerCmd|Remove
MegaCrit.Sts2.Core.Entities.Orbs.OrbQueue|SmallWait
MegaCrit.Sts2.Core.Models.OrbModel|TriggerPassive
MegaCrit.Sts2.Core.Runs.RunManager|GuaranteeKillAllPlayers
MegaCrit.Sts2.Core.Nodes.Screens.GameOverScreen.NGameOverScreen|AnimateScoreLines
MegaCrit.Sts2.Core.Nodes.Screens.GameOverScreen.NGameOverScreen|AnimateBadges
MegaCrit.Sts2.Core.Nodes.Screens.GameOverScreen.NGameOverScreen|AnimateInQuote
MegaCrit.Sts2.Core.Nodes.Screens.GameOverScreen.NGameOverScreen|OnMainMenuButtonPressed
MegaCrit.Sts2.Core.Nodes.Screens.GameOverScreen.NGameOverScreen|_quoteTween
MegaCrit.Sts2.Core.Nodes.Screens.MainMenu.NMainMenu|OpenTimelineFromGameOverScreen
MegaCrit.Sts2.Core.Nodes.Screens.MainMenu.NMainMenu|SubmenuStack
MegaCrit.Sts2.Core.Nodes.Screens.Timeline.NEpochInspectScreen|_textTween
MegaCrit.Sts2.Core.Nodes.Screens.Timeline.NEpochInspectScreen|_buttonTween
MegaCrit.Sts2.Core.Nodes.GodotExtensions.TweenHelper|AwaitFinished
MegaCrit.Sts2.Core.Nodes.NGame|LaunchMainMenu
MegaCrit.Sts2.Core.Nodes.NTransition|FadeOut
MegaCrit.Sts2.Core.Nodes.NTransition|FadeIn
MegaCrit.Sts2.Core.Nodes.Combat.NCombatUi|ShowRewards
MegaCrit.Sts2.Core.Nodes.Combat.NCombatUi|ProceedWithoutRewards
MegaCrit.Sts2.Core.Nodes.Screens.NRewardsScreen|AfterOverlayShown
MegaCrit.Sts2.Core.Nodes.Screens.NRewardsScreen|_fadeTween
MegaCrit.Sts2.Core.Entities.RestSite.HealRestSiteOption|DoLocalPostSelectVfx
MegaCrit.Sts2.Core.Entities.RestSite.SmithRestSiteOption|DoLocalPostSelectVfx
MegaCrit.Sts2.Core.Nodes.Screens.Shops.NMerchantInventory|ShowOpenInventory
MegaCrit.Sts2.Core.Nodes.Screens.Shops.NMerchantInventory|Close
MegaCrit.Sts2.Core.Nodes.Screens.Shops.NMerchantInventory|_inventoryTween
MegaCrit.Sts2.Core.Nodes.Rooms.NEventRoom|SetupLayout
MegaCrit.Sts2.Core.Nodes.Events.NEventLayout|AnimateIn
MegaCrit.Sts2.Core.Nodes.Events.NEventLayout|_descriptionTween
MegaCrit.Sts2.Core.Nodes.Events.NAncientEventLayout|AnimateIn
MegaCrit.Sts2.Core.Nodes.Events.NEventOptionButton|AnimateIn
MegaCrit.Sts2.Core.Nodes.Events.NEventOptionButton|FlashConfirmation
MegaCrit.Sts2.Core.Nodes.Events.NEventOptionButton|_animInTween
MegaCrit.Sts2.Core.Nodes.Rooms.NTreasureRoom|EnableSkipAfterDelay
MegaCrit.Sts2.Core.Nodes.Screens.TreasureRoomRelic.NTreasureRoomRelicCollection|AnimateRelicAwards
MegaCrit.Sts2.Core.Models.MonsterModel|GenerateMoveStateMachine
MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine.MonsterMoveStateMachine|_initialState
MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine.ConditionalBranchState|States
MegaCrit.Sts2.Core.Entities.Merchant.MerchantEntry|_cost
MegaCrit.Sts2.Core.Entities.Merchant.MerchantCardEntry|CreationResult
MegaCrit.Sts2.Core.Saves.SaveManager|_mockInstance
MegaCrit.Sts2.Core.Saves.SaveManager|Instance
MegaCrit.Sts2.Core.Runs.RunManager|_startTime
MegaCrit.Sts2.Core.Runs.RelicGrabBag|_deques
MegaCrit.Sts2.Core.Models.ActModel|_rooms
MegaCrit.Sts2.Core.Models.ActModel|NumberOfWeakEncounters
MegaCrit.Sts2.Core.Nodes.NSceneContainer|_currentScene
MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext.ActiveScreenContext|Updated
MegaCrit.Sts2.Core.Runs.RunManager|WriteReplay
MegaCrit.Sts2.Core.Runs.RunManager|OnEnded
MegaCrit.Sts2.Core.Runs.RunManager|Abandon
MegaCrit.Sts2.Core.Nodes.CommonUi.NModalContainer|Add
MegaCrit.Sts2.Core.Runs.RunManager|ShouldSave
MegaCrit.Sts2.Core.Runs.RunManager|Proceed
MegaCrit.Sts2.Core.Runs.RunManager|ProceedFromTerminalRewardsScreen
MegaCrit.Sts2.Core.Runs.RunManager|ProceedFromTerminalRewardsScreenAsync
MegaCrit.Sts2.Core.Runs.RunManager|EnterRoomInternal
MegaCrit.Sts2.Core.Combat.CombatManager|LoseCombat
MegaCrit.Sts2.Core.Saves.SaveManager|SaveRun
MegaCrit.Sts2.Core.Saves.SaveManager|SaveProgressFile
MegaCrit.Sts2.Core.Saves.SaveManager|UpdateProgressAfterCombatWon
MegaCrit.Sts2.Core.Saves.SaveManager|UpdateProgressWithRunData
MegaCrit.Sts2.Core.Saves.SaveManager|DeleteCurrentRun
MegaCrit.Sts2.Core.Saves.SaveManager|SaveRunHistory
MegaCrit.Sts2.Core.Saves.SaveManager|IncrementNumReloads
MegaCrit.Sts2.Core.Achievements.AchievementsHelper|CheckForDefeatedAllEnemiesAchievement
MegaCrit.Sts2.Core.Achievements.AchievementsHelper|AfterBossDefeated
MegaCrit.Sts2.Core.Achievements.AchievementsHelper|AfterRunEnded
MegaCrit.Sts2.Core.Runs.RunHistoryUtilities|CreateRunHistoryEntry
MegaCrit.Sts2.Core.Runs.Metrics.MetricUtilities|UploadRunMetrics
MegaCrit.Sts2.Core.Platform.StatsManager|IncrementArchitectDamage
MegaCrit.Sts2.Core.Hooks.Hook|AfterCombatEnd
MegaCrit.Sts2.Core.Nodes.Combat.NCombatUi|OnCombatWon
MegaCrit.Sts2.Core.Nodes.Combat.NCreature|OnFocus
MegaCrit.Sts2.Core.Nodes.Combat.NCreature|OnUnfocus
MegaCrit.Sts2.Core.Nodes.Combat.NCreature|OnTargetingStarted
MegaCrit.Sts2.Core.Rooms.CombatRoom|OfferRoomEndRewards
MegaCrit.Sts2.Core.Nodes.NRun|ShowGameOverScreen
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapPoint|ConnectSignals
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapPoint|OnFocus
MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapPoint|OnUnfocus
MegaCrit.Sts2.Core.Nodes.Screens.CardSelection.NCardRewardSelectionScreen|_options
MegaCrit.Sts2.Core.Nodes.Screens.NRewardsScreen|_rewardsSet
MegaCrit.Sts2.Core.Nodes.Screens.RunHistoryScreen.NRunHistory|_history
MegaCrit.Sts2.Core.Nodes.Screens.RunHistoryScreen.NRunHistory|_selectedPlayerIcon
MegaCrit.Sts2.Core.Nodes.Screens.RunHistoryScreen.NRunHistory|_outOfDateVisual
MegaCrit.Sts2.Core.Nodes.Screens.RunHistoryScreen.NRunHistory|SelectPlayer
MegaCrit.Sts2.Core.Nodes.Screens.RunHistoryScreen.NRunHistory|RefreshAndSelectRun
MegaCrit.Sts2.Core.Nodes.NGame|ReturnToMainMenu
MegaCrit.Sts2.Core.Nodes.NGame|GoToTimeline
MegaCrit.Sts2.Core.Nodes.Vfx.Cards.NCardExhaustVfx|_cardNode
MegaCrit.Sts2.Core.Nodes.Vfx.Cards.NCardExhaustQuickVfx|_cardNode
MegaCrit.Sts2.Core.Nodes.Vfx.Cards.NCardExhaustQuickVfx|_isFinishing
MegaCrit.Sts2.Core.Nodes.Vfx.Cards.NCardExhaustQuickVfx|PlayAnimation
MegaCrit.Sts2.Core.Nodes.Vfx.NCardFlyPowerVfx|<CardNode>k__BackingField
MegaCrit.Sts2.Core.Models.EncounterModel|_monstersWithSlots
MegaCrit.Sts2.Core.Models.EncounterModel|ScenePath
MegaCrit.Sts2.Core.Models.EncounterModel|HasScene
MegaCrit.Sts2.Core.Models.EncounterModel|CreateScene
MegaCrit.Sts2.Core.Models.EncounterModel|GetAssetPaths
MegaCrit.Sts2.Core.Models.EncounterModel|Slots
MegaCrit.Sts2.Core.Hooks.Hook|BeforeCombatStart
MegaCrit.Sts2.Core.Combat.CombatState|CreateCreature
MegaCrit.Sts2.Core.Entities.Creatures.Creature|SetUniqueMonsterHpValue
MegaCrit.Sts2.Core.Nodes.Audio.NRunMusicController|_currentAmbience
MegaCrit.Sts2.Core.Nodes.Audio.NRunMusicController|UpdateMusicParameter
MegaCrit.Sts2.Core.Nodes.Audio.NRunMusicController|TriggerEliteSecondPhase
MegaCrit.Sts2.Core.Models.Powers.InfestedPower|RevealWrigglersAfterDeathAnim
MegaCrit.Sts2.Core.Entities.Creatures.Creature|ScaleHpForMultiplayer
MegaCrit.Sts2.Core.Nodes.Rooms.NCombatRoom|CreateEnemyNodes
MegaCrit.Sts2.Core.Nodes.Rooms.NCombatRoom|_Ready
MegaCrit.Sts2.Core.Nodes.Rooms.NCombatRoom|AdjustCreatureScaleForAspectRatio
MegaCrit.Sts2.Core.Nodes.Rooms.NCombatRoom|EncounterSlots
MegaCrit.Sts2.Core.Nodes.Rooms.NCombatRoom|_visuals
MegaCrit.Sts2.Core.Models.Powers.ReattachPower|DoFadeOutOnAllSegments
MegaCrit.Sts2.Core.Runs.RunManager|SetUpNewSingleplayer
MegaCrit.Sts2.Core.Runs.RunManager|SetUpSavedSingleplayer
MegaCrit.Sts2.Core.Runs.RunManager|CleanUp
MegaCrit.Sts2.Core.Runs.RunManager|EnterAct
MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect.NCharacterSelectScreen|_Ready
"

decompile() { # $1 = type ; caches to $TMP/<type>.cs
    local t="$1" f="$TMP/$1.cs"
    [ -s "$f" ] && return 0
    "$ILSPY" -t "$t" "$DLL" >"$f" 2>/dev/null
}

for line in $CHECKS; do
    [ -z "$line" ] && continue
    type="${line%%|*}"; member="${line##*|}"
    decompile "$type"
    f="$TMP/$type.cs"
    if [ ! -s "$f" ]; then
        printf 'FAIL  %-55s (type did not decompile)\n' "$type"
        fail=1; continue
    fi
    hit="$(SEARCH "$member" "$f" | sed 's/^[[:space:]]*//')"
    if [ -n "$hit" ]; then
        printf 'PASS  %-40s %-26s | %s\n' "${type##*.}" "$member" "$hit"
    else
        printf 'FAIL  %-40s %-26s | NOT FOUND\n' "${type##*.}" "$member"
        fail=1
    fi
done

# NGridCardHolder must NOT override SmallScale or OnUnfocus (base NCardHolder patches apply).
gf="$TMP/MegaCrit.Sts2.Core.Nodes.Cards.Holders.NGridCardHolder.cs"
decompile "MegaCrit.Sts2.Core.Nodes.Cards.Holders.NGridCardHolder"
if SEARCH_Q "override .*\\bSmallScale\\b" "$gf"; then
    printf 'FAIL  %-40s %-26s | NGridCardHolder OVERRIDES SmallScale (patch would miss it)\n' "NGridCardHolder" "!SmallScale-override"
    fail=1
else
    printf 'PASS  %-40s %-26s | not overridden (base patch applies)\n' "NGridCardHolder" "SmallScale-not-overridden"
fi
if SEARCH_Q "override .*\\bOnUnfocus\\b" "$gf"; then
    printf 'FAIL  %-40s %-26s | NGridCardHolder OVERRIDES OnUnfocus (base patch would miss it)\n' "NGridCardHolder" "!OnUnfocus-override"
    fail=1
else
    printf 'PASS  %-40s %-26s | not overridden (base patch applies)\n' "NGridCardHolder" "OnUnfocus-not-overridden"
fi

echo
if [ "$fail" -eq 0 ]; then echo "ALL HOOKS PRESENT"; else echo "SOME HOOKS MISSING — fix before shipping"; fi
exit "$fail"
