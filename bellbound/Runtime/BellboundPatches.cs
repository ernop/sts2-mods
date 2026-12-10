using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Bellbound.Cards;
using Bellbound.Core;
using Bellbound.Models;
using Bellbound.Potions;
using Bellbound.Powers;
using Bellbound.Relics;
using Bellbound.UI;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Achievements;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Models.Relics;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Potions;
using MegaCrit.Sts2.Core.Nodes.Relics;
using MegaCrit.Sts2.Core.Nodes.RestSite;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.CardLibrary;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.sts2.Core.Nodes.TopBar;

namespace Bellbound.Runtime;

internal static class BellboundPatches
{
    private static readonly FieldInfo CardLibraryDefectFilter = Reflect.Field(typeof(NCardLibrary), "_defectFilter");
    private static readonly FieldInfo CardLibraryCharFilters = Reflect.Field(typeof(NCardLibrary), "_cardPoolFilters");
    private static readonly FieldInfo CardLibraryPoolFilters = Reflect.Field(typeof(NCardLibrary), "_poolFilters");
    private static readonly MethodInfo CardLibraryUpdateFilter = Reflect.Method(typeof(NCardLibrary), "UpdateCardPoolFilter");

    private static readonly FieldInfo SelectScreenBgContainer = Reflect.Field(typeof(NCharacterSelectScreen), "_bgContainer");
    private static readonly FieldInfo SelectButtonCharacter = Reflect.Field(typeof(NCharacterSelectButton), "_character");
    private static readonly FieldInfo SelectButtonIcon = Reflect.Field(typeof(NCharacterSelectButton), "_icon");

    private static readonly FieldInfo CombatUiEnergyCounter = Reflect.Field(typeof(NCombatUi), "_energyCounter");
    private static readonly FieldInfo EnergyCounterPlayer = Reflect.Field(typeof(NEnergyCounter), "_player");
    private static readonly FieldInfo EnergyCounterLayers = Reflect.Field(typeof(NEnergyCounter), "_layers");

    private static readonly FieldInfo NRelicModelField = Reflect.Field(typeof(NRelic), "_model");
    private static readonly FieldInfo NPotionModelField = Reflect.Field(typeof(NPotion), "_model");
    private static readonly FieldInfo NPowerModelField = Reflect.Field(typeof(NPower), "_model");
    private static readonly FieldInfo NPowerIcon = Reflect.Field(typeof(NPower), "_icon");
    private static readonly FieldInfo NPowerFlash = Reflect.Field(typeof(NPower), "_powerFlash");

    private static readonly FieldInfo HealthBarCreatureField = Reflect.Field(typeof(NHealthBar), "_creature");
    private static readonly FieldInfo HealthBarFgContainerField = Reflect.Field(typeof(NHealthBar), "_hpForegroundContainer");
    private static readonly MethodInfo HealthBarMaxFgWidthGetter = Reflect.PropertyGetter(typeof(NHealthBar), "MaxFgWidth");
    private static readonly MethodInfo HealthBarGetFgWidthMethod = Reflect.Method(typeof(NHealthBar), "GetFgWidth", new[] { typeof(int), typeof(float) });
    private static readonly FieldInfo CreatureStateDisplayField = Reflect.Field(typeof(NCreature), "_stateDisplay");
    private static readonly FieldInfo StateDisplayHealthBarField = Reflect.Field(typeof(NCreatureStateDisplay), "_healthBar");

    private static readonly Color VerdigrisTint = new("2BD4BE");
    private static readonly Color BrassTint = new("6EE6D4");
    private static readonly Color EnemyPressureBarColor = new(0.14f, 0.88f, 0.81f, 0.88f);
    private static readonly Color EnemyLethalBarColor = new(0.55f, 0.98f, 1.0f, 0.94f);
    private static readonly Color PlayerPressureBarColor = new(0.91f, 0.39f, 0.35f, 0.88f);

    [HarmonyPatch(typeof(ModelDb), "AllCharacters", MethodType.Getter)]
    private static class ModelDbAllCharactersPatch
    {
        static void Postfix(ref IEnumerable<CharacterModel> __result)
        {
            if (!ModRuntime.Enabled) return;
            var bellbound = ModelDb.Character<Models.Bellbound>();
            if (__result.Contains(bellbound)) return;
            var list = __result as List<CharacterModel> ?? __result.ToList();
            list.Add(bellbound);
            __result = list;
        }
    }

    [HarmonyPatch(typeof(LocManager), "LoadTablesFromPath")]
    private static class LocManagerLoadTablesPatch
    {
        static void Postfix(
            string language,
            ref (Dictionary<string, LocTable> tables, bool overridesActive, List<LocValidationError> validationErrors) __result)
        {
            if (!ModRuntime.Enabled || !string.Equals(language, "eng", StringComparison.Ordinal))
                return;

            foreach (KeyValuePair<string, Dictionary<string, string>> kvp in Localization.BellboundLocalization.Tables)
            {
                if (__result.tables.TryGetValue(kvp.Key, out LocTable? table))
                {
                    table.MergeWith(kvp.Value);
                }
                else
                {
                    __result.tables[kvp.Key] = new LocTable(kvp.Key, new Dictionary<string, string>(kvp.Value));
                }
            }
        }
    }

    [HarmonyPatch(typeof(TouchOfOrobas), "RefinementUpgrades", MethodType.Getter)]
    private static class TouchOfOrobasPatch
    {
        static void Postfix(ref Dictionary<ModelId, RelicModel> __result)
        {
            if (!ModRuntime.Enabled) return;
            __result[ModelDb.Relic<BrassBell>().Id] = ModelDb.Relic<AbyssalBell>();
        }
    }

    [HarmonyPatch(typeof(ArchaicTooth), "TranscendenceUpgrades", MethodType.Getter)]
    private static class ArchaicToothPatch
    {
        static void Postfix(ref Dictionary<ModelId, CardModel> __result)
        {
            if (!ModRuntime.Enabled) return;
            __result[ModelDb.Card<Plunge>().Id] = ModelDb.Card<MarianaPlunge>();
        }
    }

    [HarmonyPatch(typeof(CombatManager), "SetUpCombat")]
    private static class CombatManagerSetUpPatch
    {
        static void Prefix(CombatState state)
        {
            if (!ModRuntime.Enabled || state == null) return;
            foreach (Player player in state.Players)
                BellboundCombatState.ResetForCombat(player);
        }
    }

    // ---- CharacterModel path redirection & safe achievement ----

    [HarmonyPatch(typeof(CharacterModel), "RunWonAchievement", MethodType.Getter)]
    private static class CharacterRunWonAchievementPatch
    {
        static bool Prefix(CharacterModel __instance, ref Achievement __result)
        {
            if (__instance is Models.Bellbound)
            {
                __result = default;
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(CharacterModel), "VisualsPath", MethodType.Getter)]
    private static class CharVisualsPathPatch
    {
        static bool Prefix(CharacterModel __instance, ref string __result)
        {
            if (__instance is Models.Bellbound) { __result = SceneHelper.GetScenePath("creature_visuals/defect"); return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(CharacterModel), "IconTexturePath", MethodType.Getter)]
    private static class CharIconTexturePathPatch
    {
        static bool Prefix(CharacterModel __instance, ref string __result)
        {
            if (__instance is Models.Bellbound) { __result = ImageHelper.GetImagePath("ui/top_panel/character_icon_defect.png"); return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(CharacterModel), "IconOutlineTexturePath", MethodType.Getter)]
    private static class CharIconOutlineTexturePathPatch
    {
        static bool Prefix(CharacterModel __instance, ref string __result)
        {
            if (__instance is Models.Bellbound) { __result = ImageHelper.GetImagePath("ui/top_panel/character_icon_defect_outline.png"); return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(CharacterModel), "IconTexture", MethodType.Getter)]
    private static class CharIconTexturePatch
    {
        static bool Prefix(CharacterModel __instance, ref Texture2D __result)
        {
            if (__instance is Models.Bellbound)
            {
                var tex = BellboundAssets.GetTexture("top_bar_icon.png");
                if (tex != null) { __result = tex; return false; }
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(CharacterModel), "IconOutlineTexture", MethodType.Getter)]
    private static class CharIconOutlineTexturePatch
    {
        static bool Prefix(CharacterModel __instance, ref Texture2D __result)
        {
            if (__instance is Models.Bellbound)
            {
                var tex = BellboundAssets.GetTexture("top_bar_icon.png");
                if (tex != null) { __result = tex; return false; }
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(CharacterModel), "IconPath", MethodType.Getter)]
    private static class CharIconPathPatch
    {
        static bool Prefix(CharacterModel __instance, ref string __result)
        {
            if (__instance is Models.Bellbound) { __result = SceneHelper.GetScenePath("ui/character_icons/defect_icon"); return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(CharacterModel), "EnergyCounterPath", MethodType.Getter)]
    private static class CharEnergyCounterPathPatch
    {
        static bool Prefix(CharacterModel __instance, ref string __result)
        {
            if (__instance is Models.Bellbound) { __result = SceneHelper.GetScenePath("combat/energy_counters/defect_energy_counter"); return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(CharacterModel), "RestSiteAnimPath", MethodType.Getter)]
    private static class CharRestSiteAnimPathPatch
    {
        static bool Prefix(CharacterModel __instance, ref string __result)
        {
            if (__instance is Models.Bellbound) { __result = SceneHelper.GetScenePath("rest_site/characters/defect_rest_site"); return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(CharacterModel), "MerchantAnimPath", MethodType.Getter)]
    private static class CharMerchantAnimPathPatch
    {
        static bool Prefix(CharacterModel __instance, ref string __result)
        {
            if (__instance is Models.Bellbound) { __result = SceneHelper.GetScenePath("merchant/characters/defect_merchant"); return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(CharacterModel), "CharacterSelectBg", MethodType.Getter)]
    private static class CharSelectBgPatch
    {
        static bool Prefix(CharacterModel __instance, ref string __result)
        {
            if (__instance is Models.Bellbound) { __result = SceneHelper.GetScenePath("screens/char_select/char_select_bg_defect"); return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(CharacterModel), "CharacterSelectIconPath", MethodType.Getter)]
    private static class CharSelectIconPathPatch
    {
        static bool Prefix(CharacterModel __instance, ref string __result)
        {
            if (__instance is Models.Bellbound) { __result = ImageHelper.GetImagePath("packed/character_select/char_select_defect.png"); return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(CharacterModel), "CharacterSelectLockedIconPath", MethodType.Getter)]
    private static class CharSelectLockedIconPathPatch
    {
        static bool Prefix(CharacterModel __instance, ref string __result)
        {
            if (__instance is Models.Bellbound) { __result = ImageHelper.GetImagePath("packed/character_select/char_select_defect_locked.png"); return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(CharacterModel), "CharacterSelectTransitionPath", MethodType.Getter)]
    private static class CharSelectTransitionPathPatch
    {
        static bool Prefix(CharacterModel __instance, ref string __result)
        {
            if (__instance is Models.Bellbound) { __result = "res://materials/transitions/defect_transition_mat.tres"; return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(CharacterModel), "MapMarkerPath", MethodType.Getter)]
    private static class CharMapMarkerPathPatch
    {
        static bool Prefix(CharacterModel __instance, ref string __result)
        {
            if (__instance is Models.Bellbound) { __result = ImageHelper.GetImagePath("packed/map/icons/map_marker_defect.png"); return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(CharacterModel), "TrailPath", MethodType.Getter)]
    private static class CharTrailPathPatch
    {
        static bool Prefix(CharacterModel __instance, ref string __result)
        {
            if (__instance is Models.Bellbound) { __result = SceneHelper.GetScenePath("vfx/card_trail_defect"); return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(CharacterModel), "ArmPointingTexturePath", MethodType.Getter)]
    private static class CharArmPointPatch
    {
        static bool Prefix(CharacterModel __instance, ref string __result)
        {
            if (__instance is Models.Bellbound) { __result = ImageHelper.GetImagePath("ui/hands/multiplayer_hand_defect_point.png"); return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(CharacterModel), "ArmRockTexturePath", MethodType.Getter)]
    private static class CharArmRockPatch
    {
        static bool Prefix(CharacterModel __instance, ref string __result)
        {
            if (__instance is Models.Bellbound) { __result = ImageHelper.GetImagePath("ui/hands/multiplayer_hand_defect_rock.png"); return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(CharacterModel), "ArmPaperTexturePath", MethodType.Getter)]
    private static class CharArmPaperPatch
    {
        static bool Prefix(CharacterModel __instance, ref string __result)
        {
            if (__instance is Models.Bellbound) { __result = ImageHelper.GetImagePath("ui/hands/multiplayer_hand_defect_paper.png"); return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(CharacterModel), "ArmScissorsTexturePath", MethodType.Getter)]
    private static class CharArmScissorsPatch
    {
        static bool Prefix(CharacterModel __instance, ref string __result)
        {
            if (__instance is Models.Bellbound) { __result = ImageHelper.GetImagePath("ui/hands/multiplayer_hand_defect_scissors.png"); return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(CharacterModel), "AttackSfx", MethodType.Getter)]
    private static class CharAttackSfxPatch
    {
        static bool Prefix(CharacterModel __instance, ref string __result)
        {
            if (__instance is Models.Bellbound) { __result = "event:/sfx/characters/defect/defect_attack"; return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(CharacterModel), "CastSfx", MethodType.Getter)]
    private static class CharCastSfxPatch
    {
        static bool Prefix(CharacterModel __instance, ref string __result)
        {
            if (__instance is Models.Bellbound) { __result = "event:/sfx/characters/defect/defect_cast"; return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(CharacterModel), "PowerUpSfx", MethodType.Getter)]
    private static class CharPowerUpSfxPatch
    {
        static bool Prefix(CharacterModel __instance, ref string __result)
        {
            if (__instance is Models.Bellbound) { __result = "event:/sfx/characters/defect/defect_cast"; return false; }
            return true;
        }
    }

    // ---- Custom Card, Relic, Potion, Power textures & safe preload paths ----

    [HarmonyPatch(typeof(CardPoolModel), "FrameMaterial", MethodType.Getter)]
    private static class CardPoolFrameMaterialPatch
    {
        static void Postfix(CardPoolModel __instance, ref Material __result)
        {
            if (!ModRuntime.Enabled || __instance is not BellboundCardPool) return;
            Material? custom = BellboundAssets.GetCardFrameMaterial();
            if (custom != null) __result = custom;
        }
    }

    [HarmonyPatch(typeof(CardModel), "Portrait", MethodType.Getter)]
    private static class CardPortraitPatch
    {
        static bool Prefix(CardModel __instance, ref Texture2D __result)
        {
            if (ModRuntime.Enabled && __instance is BellboundCard)
            {
                __result = BellboundAssets.GetCardPortrait(__instance.Id.Entry.ToLowerInvariant());
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(CardModel), "BigPortrait", MethodType.Getter)]
    private static class CardBigPortraitPatch
    {
        static bool Prefix(CardModel __instance, ref Texture2D __result)
        {
            if (ModRuntime.Enabled && __instance is BellboundCard)
            {
                __result = BellboundAssets.GetCardPortrait(__instance.Id.Entry.ToLowerInvariant());
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(RelicModel), "PackedIconPath", MethodType.Getter)]
    private static class RelicPackedIconPathPatch
    {
        static bool Prefix(RelicModel __instance, ref string __result)
        {
            if (__instance is BellboundRelic) { __result = ImageHelper.GetImagePath("atlases/relic_atlas.sprites/anchor.tres"); return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(RelicModel), "PackedIconOutlinePath", MethodType.Getter)]
    private static class RelicPackedIconOutlinePathPatch
    {
        static bool Prefix(RelicModel __instance, ref string __result)
        {
            if (__instance is BellboundRelic) { __result = ImageHelper.GetImagePath("atlases/relic_outline_atlas.sprites/anchor.tres"); return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(RelicModel), "BigIconPath", MethodType.Getter)]
    private static class RelicBigIconPathPatch
    {
        static bool Prefix(RelicModel __instance, ref string __result)
        {
            if (__instance is BellboundRelic) { __result = ImageHelper.GetImagePath("relics/anchor.png"); return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(RelicModel), "Icon", MethodType.Getter)]
    private static class RelicIconPatch
    {
        static bool Prefix(RelicModel __instance, ref Texture2D __result)
        {
            if (ModRuntime.Enabled && __instance is BellboundRelic)
            {
                __result = BellboundAssets.GetRelicIcon(__instance.Id.Entry.ToLowerInvariant(), outline: false);
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(RelicModel), "IconOutline", MethodType.Getter)]
    private static class RelicIconOutlinePatch
    {
        static bool Prefix(RelicModel __instance, ref Texture2D __result)
        {
            if (ModRuntime.Enabled && __instance is BellboundRelic)
            {
                __result = BellboundAssets.GetRelicIcon(__instance.Id.Entry.ToLowerInvariant(), outline: true);
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(RelicModel), "BigIcon", MethodType.Getter)]
    private static class RelicBigIconPatch
    {
        static bool Prefix(RelicModel __instance, ref Texture2D __result)
        {
            if (ModRuntime.Enabled && __instance is BellboundRelic)
            {
                __result = BellboundAssets.GetRelicIcon(__instance.Id.Entry.ToLowerInvariant(), outline: false);
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(PotionModel), "ImagePath", MethodType.Getter)]
    private static class PotionImagePathPatch
    {
        static bool Prefix(PotionModel __instance, ref string __result)
        {
            if (__instance is BellboundPotion) { __result = ImageHelper.GetImagePath("atlases/potion_atlas.sprites/focus_potion.tres"); return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(PotionModel), "OutlinePath", MethodType.Getter)]
    private static class PotionOutlinePathPatch
    {
        static bool Prefix(PotionModel __instance, ref string __result)
        {
            if (__instance is BellboundPotion) { __result = ImageHelper.GetImagePath("atlases/potion_outline_atlas.sprites/focus_potion.tres"); return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(PotionModel), "LargeImagePath", MethodType.Getter)]
    private static class PotionLargeImagePathPatch
    {
        static bool Prefix(PotionModel __instance, ref string __result)
        {
            if (__instance is BellboundPotion) { __result = ImageHelper.GetImagePath("potions/large/focus_potion.png"); return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(PotionModel), "Image", MethodType.Getter)]
    private static class PotionImagePatch
    {
        static bool Prefix(PotionModel __instance, ref Texture2D __result)
        {
            if (ModRuntime.Enabled && __instance is BellboundPotion)
            {
                __result = BellboundAssets.GetPotionIcon(__instance.Id.Entry.ToLowerInvariant(), outline: false);
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(PotionModel), "Outline", MethodType.Getter)]
    private static class PotionOutlinePatch
    {
        static bool Prefix(PotionModel __instance, ref Texture2D? __result)
        {
            if (ModRuntime.Enabled && __instance is BellboundPotion)
            {
                __result = BellboundAssets.GetPotionIcon(__instance.Id.Entry.ToLowerInvariant(), outline: true);
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(PotionModel), "LargeImage", MethodType.Getter)]
    private static class PotionLargeImagePatch
    {
        static bool Prefix(PotionModel __instance, ref Texture2D __result)
        {
            if (ModRuntime.Enabled && __instance is BellboundPotion)
            {
                __result = BellboundAssets.GetPotionIcon(__instance.Id.Entry.ToLowerInvariant(), outline: false);
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(PowerModel), "PackedIconPath", MethodType.Getter)]
    private static class PowerPackedIconPathPatch
    {
        static bool Prefix(PowerModel __instance, ref string __result)
        {
            if (__instance is BellboundPower) { __result = ImageHelper.GetImagePath("atlases/power_atlas.sprites/strength_power.tres"); return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(PowerModel), "ResolvedBigIconPath", MethodType.Getter)]
    private static class PowerBigIconPathPatch
    {
        static bool Prefix(PowerModel __instance, ref string __result)
        {
            if (__instance is BellboundPower) { __result = ImageHelper.GetImagePath("powers/missing_power.png"); return false; }
            return true;
        }
    }

    [HarmonyPatch(typeof(PowerModel), "Icon", MethodType.Getter)]
    private static class PowerIconPatch
    {
        static bool Prefix(PowerModel __instance, ref Texture2D __result)
        {
            if (ModRuntime.Enabled && __instance is BellboundPower)
            {
                __result = BellboundAssets.GetPowerIcon(__instance.Id.Entry.ToLowerInvariant());
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(PowerModel), "BigIcon", MethodType.Getter)]
    private static class PowerBigIconPatch
    {
        static bool Prefix(PowerModel __instance, ref Texture2D __result)
        {
            if (ModRuntime.Enabled && __instance is BellboundPower)
            {
                __result = BellboundAssets.GetPowerIcon(__instance.Id.Entry.ToLowerInvariant());
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(NRelic), "Reload")]
    private static class NRelicReloadPatch
    {
        static void Postfix(NRelic __instance)
        {
            if (!ModRuntime.Enabled || __instance == null)
                return;
            if (NRelicModelField.GetValue(__instance) is not BellboundRelic relic)
                return;

            string id = relic.Id.Entry.ToLowerInvariant();
            if (__instance.Icon != null)
                __instance.Icon.Texture = BellboundAssets.GetRelicIcon(id, outline: false);
            if (__instance.Outline != null)
                __instance.Outline.Texture = BellboundAssets.GetRelicIcon(id, outline: true);
        }
    }

    [HarmonyPatch(typeof(NPotion), "Reload")]
    private static class NPotionReloadPatch
    {
        static void Postfix(NPotion __instance)
        {
            if (!ModRuntime.Enabled || __instance == null)
                return;
            if (NPotionModelField.GetValue(__instance) is not BellboundPotion potion)
                return;

            string id = potion.Id.Entry.ToLowerInvariant();
            if (__instance.Image != null)
                __instance.Image.Texture = BellboundAssets.GetPotionIcon(id, outline: false);
            if (__instance.Outline != null)
                __instance.Outline.Texture = BellboundAssets.GetPotionIcon(id, outline: true);
        }
    }

    [HarmonyPatch(typeof(NPower), "Reload")]
    private static class NPowerReloadPatch
    {
        static void Postfix(NPower __instance)
        {
            if (!ModRuntime.Enabled || __instance == null)
                return;
            if (NPowerModelField.GetValue(__instance) is not BellboundPower power)
                return;

            Texture2D tex = BellboundAssets.GetPowerIcon(power.Id.Entry.ToLowerInvariant());
            if (NPowerIcon.GetValue(__instance) is TextureRect icon)
                icon.Texture = tex;
            if (NPowerFlash.GetValue(__instance) is CpuParticles2D flash)
                flash.Texture = tex;
        }
    }

    // ---- Custom Character Visuals, Character Select, Map Marker, Top Bar, Energy, Card Library, Combat Dial ----

    [HarmonyPatch(typeof(CharacterModel), "CreateVisuals")]
    private static class CharacterCreateVisualsPatch
    {
        static void Postfix(CharacterModel __instance, ref NCreatureVisuals __result)
        {
            if (!ModRuntime.Enabled || __instance is not Models.Bellbound || __result == null)
                return;

            Node2D? spineBody = __result.GetNodeOrNull<Node2D>("%Visuals");
            if (spineBody != null)
                spineBody.Visible = false;

            var tex = BellboundAssets.GetTexture("hero_bellbound.png");
            if (tex == null)
                return;

            var sprite = new Sprite2D
            {
                Name = "BellboundHeroSprite",
                Texture = tex,
                Offset = new Vector2(0f, -188f),
                Scale = new Vector2(0.85f, 0.85f),
            };
            sprite.Connect(Node.SignalName.TreeEntered, Callable.From(() =>
            {
                if (!GodotObject.IsInstanceValid(sprite)) return;
                var bob = sprite.CreateTween().SetLoops();
                bob.TweenProperty(sprite, "position:y", -7f, 1.35f).SetEase(Tween.EaseType.InOut).SetTrans(Tween.TransitionType.Sine);
                bob.TweenProperty(sprite, "position:y", 0f, 1.35f).SetEase(Tween.EaseType.InOut).SetTrans(Tween.TransitionType.Sine);
            }));
            __result.AddChild(sprite);
        }
    }

    [HarmonyPatch(typeof(NCreature), "SetAnimationTrigger")]
    private static class NCreatureSetAnimTriggerPatch
    {
        static void Postfix(NCreature __instance, string trigger)
        {
            if (!ModRuntime.Enabled || __instance?.Visuals == null) return;
            var sprite = __instance.Visuals.GetNodeOrNull<Sprite2D>("BellboundHeroSprite");
            if (sprite == null || !sprite.IsInsideTree()) return;

            var tween = sprite.CreateTween();
            switch (trigger)
            {
                case "Attack":
                    tween.TweenProperty(sprite, "position:x", 55f, 0.08f).SetEase(Tween.EaseType.Out);
                    tween.TweenProperty(sprite, "position:x", 0f, 0.18f).SetEase(Tween.EaseType.InOut);
                    break;
                case "Cast":
                case "PowerUp":
                    tween.TweenProperty(sprite, "modulate", new Color("A8FFFF"), 0.12f);
                    tween.TweenProperty(sprite, "modulate", Colors.White, 0.25f);
                    break;
                case "Hit":
                    tween.TweenProperty(sprite, "modulate", new Color("FF7070"), 0.08f);
                    tween.Parallel().TweenProperty(sprite, "position:x", -16f, 0.08f);
                    tween.TweenProperty(sprite, "modulate", Colors.White, 0.2f);
                    tween.Parallel().TweenProperty(sprite, "position:x", 0f, 0.2f);
                    break;
                case "Dead":
                    tween.TweenProperty(sprite, "rotation_degrees", -82f, 0.35f).SetEase(Tween.EaseType.In);
                    tween.Parallel().TweenProperty(sprite, "modulate", new Color(0.5f, 0.6f, 0.6f, 0.7f), 0.35f);
                    break;
            }
        }
    }

    private static void SwapCharacterSelectButtonIcon(NCharacterSelectButton button)
    {
        if (!ModRuntime.Enabled) return;
        if (SelectButtonCharacter.GetValue(button) is not Models.Bellbound) return;
        if (SelectButtonIcon.GetValue(button) is not TextureRect iconRect) return;
        var tex = BellboundAssets.GetTexture("char_select_icon.png");
        if (tex == null) return;
        iconRect.Texture = tex;
        iconRect.ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize;
        iconRect.StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered;
    }

    [HarmonyPatch(typeof(NCharacterSelectButton), "Init")]
    private static class CharSelectButtonInitPatch
    {
        static void Postfix(NCharacterSelectButton __instance) => SwapCharacterSelectButtonIcon(__instance);
    }

    [HarmonyPatch(typeof(NCharacterSelectButton), "RefreshState")]
    private static class CharSelectButtonRefreshPatch
    {
        static void Postfix(NCharacterSelectButton __instance) => SwapCharacterSelectButtonIcon(__instance);
    }

    [HarmonyPatch(typeof(NCharacterSelectButton), "UnlockIfPossible")]
    private static class CharSelectButtonUnlockPatch
    {
        static void Postfix(NCharacterSelectButton __instance) => SwapCharacterSelectButtonIcon(__instance);
    }

    [HarmonyPatch(typeof(NCharacterSelectButton), "DebugUnlock")]
    private static class CharSelectButtonDebugUnlockPatch
    {
        static void Postfix(NCharacterSelectButton __instance) => SwapCharacterSelectButtonIcon(__instance);
    }

    [HarmonyPatch(typeof(NCharacterSelectScreen), "SelectCharacter")]
    private static class CharSelectScreenBgPatch
    {
        static void Postfix(NCharacterSelectScreen __instance, NCharacterSelectButton charSelectButton)
        {
            if (!ModRuntime.Enabled || charSelectButton == null) return;
            if (charSelectButton.Character is not Models.Bellbound) return;
            if (SelectScreenBgContainer.GetValue(__instance) is not Control bgContainer) return;

            var bgTex = BellboundAssets.GetTexture("char_select_bg.png");
            if (bgTex == null) return;

            foreach (Node child in bgContainer.GetChildren())
            {
                bgContainer.RemoveChildSafely(child);
                child.QueueFreeSafely();
            }

            var bgRect = new TextureRect
            {
                Name = "Bellbound_bg",
                Texture = bgTex,
                ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
                StretchMode = TextureRect.StretchModeEnum.KeepAspectCovered,
                MouseFilter = Control.MouseFilterEnum.Ignore,
            };
            bgRect.SetAnchorsPreset(Control.LayoutPreset.FullRect);
            bgContainer.AddChildSafely(bgRect);
        }
    }

    [HarmonyPatch(typeof(NEnergyCounter), "Create")]
    private static class NEnergyCounterCreatePatch
    {
        static void Postfix(Player player, ref NEnergyCounter? __result)
        {
            if (!ModRuntime.Enabled || __result == null || player?.Character is not Models.Bellbound) return;
            if (EnergyCounterLayers.GetValue(__result) is Control layers)
                layers.Modulate = VerdigrisTint;
        }
    }

    [HarmonyPatch(typeof(NRestSiteCharacter), "Create")]
    private static class NRestSiteCharacterCreatePatch
    {
        static void Postfix(Player player, ref NRestSiteCharacter __result)
        {
            if (!ModRuntime.Enabled || __result == null || player?.Character is not Models.Bellbound) return;
            __result.Modulate = BrassTint;
        }
    }

    [HarmonyPatch(typeof(NMerchantCharacter), "_Ready")]
    private static class NMerchantCharacterReadyPatch
    {
        static void Postfix(NMerchantCharacter __instance)
        {
            if (!ModRuntime.Enabled || __instance == null) return;
            var runState = MegaCrit.Sts2.Core.Runs.RunManager.Instance?.DebugOnlyGetState();
            if (runState == null) return;
            if (LocalContext.GetMe(runState)?.Character is Models.Bellbound)
                __instance.Modulate = BrassTint;
        }
    }

    [HarmonyPatch(typeof(NMapMarker), "Initialize")]
    private static class NMapMarkerInitializePatch
    {
        static void Postfix(NMapMarker __instance, Player player)
        {
            if (!ModRuntime.Enabled || __instance == null || player?.Character is not Models.Bellbound) return;
            var tex = BellboundAssets.GetTexture("map_marker.png");
            if (tex != null)
            {
                __instance.Texture = tex;
                __instance.ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize;
                __instance.StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered;
            }
        }
    }

    [HarmonyPatch(typeof(NTopBarPortrait), "Initialize")]
    private static class NTopBarPortraitInitializePatch
    {
        static void Postfix(NTopBarPortrait __instance, Player player)
        {
            if (!ModRuntime.Enabled || __instance == null || player?.Character is not Models.Bellbound) return;
            var tex = BellboundAssets.GetTexture("top_bar_icon.png");
            if (tex == null) return;

            foreach (Node child in __instance.GetChildren())
            {
                if (child is Control c)
                    c.Modulate = VerdigrisTint;
                if (child is TextureRect tr)
                {
                    tr.Texture = tex;
                    tr.Modulate = Colors.White;
                    tr.ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize;
                    tr.StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered;
                }
            }
        }
    }

    [HarmonyPatch(typeof(NCardLibrary), "_Ready")]
    private static class NCardLibraryReadyPatch
    {
        static void Postfix(NCardLibrary __instance)
        {
            if (!ModRuntime.Enabled || __instance == null) return;
            if (CardLibraryDefectFilter.GetValue(__instance) is not NCardPoolFilter defectFilter) return;
            if (CardLibraryCharFilters.GetValue(__instance) is not Dictionary<CharacterModel, NCardPoolFilter> charFilters) return;
            if (CardLibraryPoolFilters.GetValue(__instance) is not Dictionary<NCardPoolFilter, Func<CardModel, bool>> poolFilters) return;

            var bellbound = ModelDb.Character<Models.Bellbound>();
            if (charFilters.ContainsKey(bellbound)) return;

            Node? parent = defectFilter.GetParent();
            if (parent == null) return;

            var bbFilter = defectFilter.Duplicate() as NCardPoolFilter;
            if (bbFilter == null) return;
            bbFilter.Name = "BellboundPool";

            parent.AddChild(bbFilter);
            parent.MoveChild(bbFilter, defectFilter.GetIndex() + 1);

            var img = bbFilter.GetNodeOrNull<Control>("Image");
            if (img != null)
            {
                if (img.Material is ShaderMaterial sm)
                {
                    var dupMat = sm.Duplicate() as ShaderMaterial;
                    if (dupMat != null)
                        img.Material = dupMat;
                }
                if (img is TextureRect tr)
                {
                    var tex = BellboundAssets.GetTexture("top_bar_icon.png");
                    if (tex != null)
                    {
                        tr.Texture = tex;
                        tr.ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize;
                        tr.StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered;
                    }
                }
                img.Modulate = new Color("4CE0CA");
            }

            bbFilter.Loc = new LocString("card_library", "POOL_BELLBOUND_TIP");
            bbFilter.Visible = true;
            bbFilter.Connect(NCardPoolFilter.SignalName.Toggled, Callable.From<NCardPoolFilter>(f =>
            {
                CardLibraryUpdateFilter.Invoke(__instance, new object[] { f });
            }));

            charFilters[bellbound] = bbFilter;
            poolFilters[bbFilter] = c => c.Pool is BellboundCardPool;
        }
    }

    [HarmonyPatch(typeof(NCombatUi), "Activate")]
    private static class NCombatUiActivatePatch
    {
        static void Postfix(NCombatUi __instance, CombatState state)
        {
            if (!ModRuntime.Enabled || __instance == null || state == null) return;
            Player? me = LocalContext.GetMe(state);
            if (me == null) return;

            var existingAmbient = __instance.GetNodeOrNull<NDepthAmbientOverlay>("BellboundDepthAmbient");
            if (existingAmbient != null)
            {
                existingAmbient.SetPlayer(me);
            }
            else
            {
                var ambient = new NDepthAmbientOverlay(me);
                __instance.AddChildSafely(ambient);
                __instance.MoveChild(ambient, 0);
            }

            var existing = __instance.GetNodeOrNull<NDepthDial>("BellboundDepthDial");
            if (existing != null)
            {
                existing.SetPlayer(me);
            }
            else
            {
                var dial = new NDepthDial(me);
                Vector2 pos = new Vector2(102f, 676f);
                if (CombatUiEnergyCounter.GetValue(__instance) is Control energyCounter && energyCounter.GetParent() is Control container)
                {
                    pos = container.Position + new Vector2(2f, -142f);
                }
                dial.Position = pos;
                __instance.AddChildSafely(dial);
            }

            if (__instance.EndTurnButton is Control endTurnBtn && GodotObject.IsInstanceValid(endTurnBtn))
            {
                var existingWarn = endTurnBtn.GetNodeOrNull<NEndTurnPressureWarning>("BellboundEndTurnWarning");
                if (existingWarn != null)
                {
                    existingWarn.SetPlayer(me);
                }
                else
                {
                    var warn = new NEndTurnPressureWarning(me);
                    endTurnBtn.AddChildSafely(warn);
                }
            }

            RefreshAllCombatHealthBars();
        }
    }

    [HarmonyPatch(typeof(NCombatUi), "Deactivate")]
    private static class NCombatUiDeactivatePatch
    {
        static void Postfix(NCombatUi __instance)
        {
            if (!ModRuntime.Enabled || __instance == null) return;
            var existing = __instance.GetNodeOrNull<NDepthDial>("BellboundDepthDial");
            if (existing != null)
                existing.Visible = false;
            var ambient = __instance.GetNodeOrNull<NDepthAmbientOverlay>("BellboundDepthAmbient");
            if (ambient != null)
                ambient.Visible = false;
            if (__instance.EndTurnButton is Control endTurnBtn && GodotObject.IsInstanceValid(endTurnBtn))
            {
                var warn = endTurnBtn.GetNodeOrNull<NEndTurnPressureWarning>("BellboundEndTurnWarning");
                if (warn != null)
                    warn.Visible = false;
            }
        }
    }

    [HarmonyPatch(typeof(NEndTurnButton), "RefreshEnabled")]
    private static class NEndTurnButtonRefreshEnabledPatch
    {
        static void Postfix(NEndTurnButton __instance)
        {
            if (!ModRuntime.Enabled || __instance == null || !GodotObject.IsInstanceValid(__instance))
                return;
            __instance.GetNodeOrNull<NEndTurnPressureWarning>("BellboundEndTurnWarning")?.RefreshState();
        }
    }

    // ---- Health Bar Pressure Forecast, Badges & Combat Dial / Ambient Helpers ----

    [HarmonyPatch(typeof(NHealthBar), "RefreshForeground")]
    private static class NHealthBarRefreshForegroundPatch
    {
        static void Postfix(NHealthBar __instance) => UpdatePressureBar(__instance);
    }

    [HarmonyPatch(typeof(NHealthBar), "RefreshBlockUi")]
    private static class NHealthBarRefreshBlockUiPatch
    {
        static void Postfix(NHealthBar __instance) => UpdatePressureBar(__instance);
    }

    [HarmonyPatch(typeof(NHealthBar), "SetHpBarContainerSizeWithOffsetsImmediately")]
    private static class NHealthBarSetHpBarSizePatch
    {
        static void Postfix(NHealthBar __instance) => UpdatePressureBar(__instance);
    }

    internal static void RefreshAllCombatHealthBars()
    {
        if (!ModRuntime.Enabled) return;
        NCombatRoom? room = NCombatRoom.Instance;
        CombatState? cs = CombatManager.Instance?.DebugOnlyGetState();
        if (room == null || !GodotObject.IsInstanceValid(room) || cs == null)
            return;

        foreach (Creature c in cs.Creatures)
        {
            if (!c.IsAlive) continue;
            NCreature? node = room.GetCreatureNode(c);
            if (node == null || !GodotObject.IsInstanceValid(node)) continue;
            if (CreatureStateDisplayField.GetValue(node) is not NCreatureStateDisplay display || !GodotObject.IsInstanceValid(display)) continue;
            if (StateDisplayHealthBarField.GetValue(display) is NHealthBar hb && GodotObject.IsInstanceValid(hb))
                UpdatePressureBar(hb);
        }

        if (room.Ui?.EndTurnButton is Control endTurnBtn && GodotObject.IsInstanceValid(endTurnBtn))
            endTurnBtn.GetNodeOrNull<NEndTurnPressureWarning>("BellboundEndTurnWarning")?.RefreshState();
        room.Ui?.GetNodeOrNull<NDepthAmbientOverlay>("BellboundDepthAmbient")?.RefreshState();
    }

    internal static void PulseCombatDial()
    {
        NCombatRoom.Instance?.Ui?.GetNodeOrNull<NDepthDial>("BellboundDepthDial")?.PulseTrigger();
    }

    internal static void TriggerSurfaceShimmer()
    {
        NCombatRoom.Instance?.Ui?.GetNodeOrNull<NDepthAmbientOverlay>("BellboundDepthAmbient")?.TriggerSurfaceShimmer();
    }

    private static void UpdatePressureBar(NHealthBar hb)
    {
        if (!ModRuntime.Enabled || hb == null || !GodotObject.IsInstanceValid(hb))
            return;

        if (HealthBarCreatureField.GetValue(hb) is not Creature creature)
            return;
        if (HealthBarFgContainerField.GetValue(hb) is not Control fgContainer || !GodotObject.IsInstanceValid(fgContainer))
            return;

        ICombatState? cs = creature.CombatState;
        int totalPressure = 0;
        if (cs != null && creature.IsAlive && creature.CurrentHp > 0)
        {
            if (creature.IsPlayer && creature.Player != null)
            {
                totalPressure = BellboundCmd.ComputeIncomingPlayerPressure(creature.Player);
            }
            else if (!creature.IsPlayer)
            {
                foreach (Player p in cs.Players)
                {
                    if (!p.Creature.IsAlive) continue;
                    int perTrigger = BellboundCmd.ComputeEnemyPressure(p, creature);
                    if (perTrigger <= 0) continue;
                    int hits = p.Creature.HasPower<AbyssalFormPower>() ? 2 : 1;
                    totalPressure += perTrigger * hits;
                }
            }
        }

        int poisonNextTurn = creature.GetPower<PoisonPower>()?.CalculateTotalDamageNextTurn() ?? 0;
        int hpAfterPoison = Math.Max(0, creature.CurrentHp - poisonNextTurn);
        int unblocked = Math.Max(0, totalPressure - creature.Block);
        bool isPlayer = creature.IsPlayer;
        bool isLethal = !isPlayer && totalPressure > 0 && hpAfterPoison > 0 && unblocked >= hpAfterPoison;

        ColorRect? bar = fgContainer.GetNodeOrNull<ColorRect>("BellboundPressureBar");
        if (unblocked > 0 && hpAfterPoison > 0 && creature.MaxHp > 0)
        {
            if (bar == null)
            {
                bar = new ColorRect
                {
                    Name = "BellboundPressureBar",
                    MouseFilter = Control.MouseFilterEnum.Ignore,
                    ZIndex = 0,
                    AnchorLeft = 0f,
                    AnchorRight = 0f,
                    AnchorTop = 0f,
                    AnchorBottom = 1f,
                    OffsetTop = 1f,
                    OffsetBottom = -1f,
                };
                fgContainer.AddChildSafely(bar);
            }

            float maxW = (float)HealthBarMaxFgWidthGetter.Invoke(hb, null)!;
            int hpLeftAfter = Math.Max(0, hpAfterPoison - unblocked);
            float left = (float)HealthBarGetFgWidthMethod.Invoke(hb, new object[] { hpLeftAfter, maxW })!;
            float right = (float)HealthBarGetFgWidthMethod.Invoke(hb, new object[] { hpAfterPoison, maxW })!;
            if (right <= left)
                right = Math.Min(maxW, left + 4f);

            bar.Color = isPlayer
                ? PlayerPressureBarColor
                : (isLethal ? EnemyLethalBarColor : EnemyPressureBarColor);
            bar.OffsetLeft = left;
            bar.OffsetRight = right;
            bar.Visible = true;
        }
        else if (bar != null)
        {
            bar.Visible = false;
        }

        NPressureBadge? badge = hb.GetNodeOrNull<NPressureBadge>("BellboundPressureBadge");
        int badgeAmount = isPlayer ? unblocked : totalPressure;
        if (badgeAmount > 0)
        {
            if (badge == null)
            {
                badge = new NPressureBadge();
                hb.AddChildSafely(badge);
            }
            Vector2 fgInHb = fgContainer.Position;
            for (Node? cur = fgContainer.GetParent(); cur is Control c && cur != hb; cur = cur.GetParent())
                fgInHb += c.Position;
            float maxW = (float)HealthBarMaxFgWidthGetter.Invoke(hb, null)!;
            float fgH = fgContainer.Size.Y > 4f ? fgContainer.Size.Y : 16f;
            float fgY = fgInHb.Y + (fgH - 19f) * 0.5f;
            badge.Position = new Vector2(fgInHb.X + maxW + 6f, fgY);
            badge.UpdateState(badgeAmount, isPlayerWarning: isPlayer, isLethal: isLethal);
        }
        else
        {
            badge?.UpdateState(0, isPlayerWarning: false, isLethal: false);
        }

        if (isPlayer && cs != null && creature.Player == LocalContext.GetMe(cs))
        {
            NCombatUi? ui = NCombatRoom.Instance?.Ui;
            if (ui != null && GodotObject.IsInstanceValid(ui))
            {
                ui.GetNodeOrNull<NDepthDial>("BellboundDepthDial")?.SetPlayer(creature.Player);
                ui.GetNodeOrNull<NDepthAmbientOverlay>("BellboundDepthAmbient")?.RefreshState();
                if (ui.EndTurnButton is Control endTurn && GodotObject.IsInstanceValid(endTurn))
                    endTurn.GetNodeOrNull<NEndTurnPressureWarning>("BellboundEndTurnWarning")?.RefreshState();
            }
        }
    }
}
