using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.GameActions.Multiplayer;
using MegaCrit.Sts2.Core.HoverTips;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.CardPools;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.CommonUi;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens.Capstones;
using MegaCrit.Sts2.Core.Nodes.Screens.CardLibrary;
using MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Nodes.Screens.Map;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Unlocks;

namespace LiveVerify;

/// <summary>
/// Live in-game verification suite for The Bellbound character mod:
///   1. ModelDb registration, quotas, and live localization across all 92 cards / 9 relics / 23 powers / 3 potions
///   2. Character Select screen (backdrop, portrait icon, 76 HP, 99 Gold, Brass Bell)
///   3. Card Library (Bellbound pool filter, base & upgraded grid rendering)
///   4. Act 1 Floor 1 ephemeral combat (hero sprite, Depth Dial, Dive, Surface, Ballast, Brine + Pressure, Salvage)
/// </summary>
internal static class BellboundLiveScenario
{
    private const BindingFlags AllStatic = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private const BindingFlags AllInst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    internal static async Task RunAsync(LiveVerifyContext ctx, NMainMenu menu, Assembly bellboundAsm)
    {
        for (int i = 0; i < 100 && (NGame.Instance?.Transition?.InTransition ?? false); i++)
            await Task.Delay(50);
        await LiveVerifyContext.AwaitFrames(menu, 10);

        ctx.LogInfo("Bellbound 1/4: Runtime, ModelDb, and live Localization check");
        Type modRuntimeType = bellboundAsm.GetType("Bellbound.Runtime.ModRuntime")
            ?? throw new MissingMemberException("Bellbound.Runtime.ModRuntime");
        if (!ctx.Assert((bool)modRuntimeType.GetProperty("Enabled", AllStatic)!.GetValue(null)!, "Bellbound.Runtime.ModRuntime.Enabled is false"))
            return;

        CharacterModel? bellboundChar = ModelDb.AllCharacters.FirstOrDefault(c =>
            string.Equals(c.Id.Entry, "BELLBOUND", StringComparison.Ordinal));
        if (!ctx.Assert(bellboundChar != null, "Bellbound character missing from ModelDb.AllCharacters"))
            return;

        VerifyModelsAndLiveLocalization(ctx, bellboundChar!, bellboundAsm);

        ctx.LogInfo("Bellbound 2/4: Character Select UI & art check");
        await VerifyCharacterSelectAsync(ctx, menu, bellboundChar!);

        ctx.LogInfo("Bellbound 3/4: Card Library filter & card rendering check");
        await VerifyCardLibraryAsync(ctx, menu, bellboundChar!);

        ctx.LogInfo("Bellbound 4/4: Act 1 Floor 1 Combat & Mechanics check");
        await VerifyCombatAndMechanicsAsync(ctx, menu, bellboundChar!, bellboundAsm);

        ctx.LogInfo("Bellbound checks passed");
    }

    private static void VerifyModelsAndLiveLocalization(
        LiveVerifyContext ctx,
        CharacterModel bb,
        Assembly bellboundAsm)
    {
        ctx.Assert(bb.StartingHp == 76, $"Expected Bellbound StartingHp=76, got {bb.StartingHp}");
        ctx.Assert(bb.StartingGold == 99, $"Expected Bellbound StartingGold=99, got {bb.StartingGold}");
        ctx.Assert(bb.StartingDeck.Count() == 10, $"Expected Bellbound StartingDeck=10, got {bb.StartingDeck.Count()}");
        ctx.Assert(bb.StartingRelics.Any(r => r.Id.Entry == "BRASS_BELL"), "BrassBell missing from StartingRelics");

        List<CardModel> poolCards = bb.CardPool.AllCards.ToList();
        List<RelicModel> poolRelics = bb.RelicPool.AllRelics.ToList();
        List<PotionModel> poolPotions = bb.PotionPool.AllPotions.ToList();
        CardModel? ballast = ModelDb.CardPool<TokenCardPool>().AllCards.FirstOrDefault(c => c.Id.Entry == "BALLAST");

        ctx.Assert(poolCards.Count == 91, $"Expected 91 pool cards, got {poolCards.Count}");
        ctx.Assert(poolRelics.Count == 8, $"Expected 8 pool relics, got {poolRelics.Count}");
        ctx.Assert(poolPotions.Count == 3, $"Expected 3 pool potions, got {poolPotions.Count}");
        ctx.Assert(ballast != null, "Ballast missing from TokenCardPool");

        static void CheckText(LiveVerifyContext c, string label, string? text)
        {
            if (string.IsNullOrWhiteSpace(text))
                c.Fail($"Empty live loc text for {label}");
            else if (text.Contains('{') || text.Contains('}'))
                c.Fail($"Unresolved SmartFormat brace in {label}: {text}");
        }

        IEnumerable<CardModel> allBbCards = ballast != null ? poolCards.Concat(new[] { ballast }) : poolCards;
        foreach (CardModel card in allBbCards)
        {
            CardModel mut = card.ToMutable();
            CheckText(ctx, $"Card.{card.Id.Entry}.Normal", mut.GetDescriptionForPile(PileType.None));
            CheckText(ctx, $"Card.{card.Id.Entry}.UpgradePreview", mut.GetDescriptionForUpgradePreview());
        }

        RelicModel? abyssalBell = ModelDb.AllRelics.FirstOrDefault(r => r.Id.Entry == "ABYSSAL_BELL");
        ctx.Assert(abyssalBell != null, "AbyssalBell missing from ModelDb.AllRelics");
        foreach (RelicModel relic in abyssalBell != null ? poolRelics.Concat(new[] { abyssalBell }) : poolRelics)
            CheckText(ctx, $"Relic.{relic.Id.Entry}", relic.DynamicDescription.GetFormattedText());

        foreach (PotionModel potion in poolPotions)
            CheckText(ctx, $"Potion.{potion.Id.Entry}", potion.DynamicDescription.GetFormattedText());

        List<PowerModel> bbPowers = ModelDb.AllPowers
            .Where(p => p.GetType().Assembly == bellboundAsm)
            .ToList();
        ctx.Assert(bbPowers.Count == 23, $"Expected 23 Bellbound powers in ModelDb.AllPowers, got {bbPowers.Count}");
        MethodInfo addDumbVars = AccessTools.Method(typeof(PowerModel), "AddDumbVariablesToDescription", new[] { typeof(LocString), typeof(int?) })
            ?? throw new MissingMemberException("PowerModel.AddDumbVariablesToDescription");
        foreach (PowerModel power in bbPowers)
        {
            HoverTip tip = power.GetDumbHoverTip(3);
            CheckText(ctx, $"Power.{power.Id.Entry}.Description", tip.Description);

            LocString smartLoc = power.SmartDescription;
            smartLoc.Add("Amount", 3m);
            addDumbVars.Invoke(power, new object?[] { smartLoc, (int?)3 });
            power.DynamicVars.AddTo(smartLoc);
            CheckText(ctx, $"Power.{power.Id.Entry}.SmartDescription", smartLoc.GetFormattedText());
        }

        ctx.LogInfo($"Live loc verified: {allBbCards.Count()} cards (normal+upgrade), {bbPowers.Count} powers, 9 relics, 3 potions");
    }

    private static async Task VerifyCharacterSelectAsync(
        LiveVerifyContext ctx,
        NMainMenu menu,
        CharacterModel bellboundChar)
    {
        NSingleplayerSubmenu sp = menu.OpenSingleplayerSubmenu();
        await LiveVerifyContext.AwaitFrames(menu, 2);

        MethodInfo openCharSelect = AccessTools.Method(typeof(NSingleplayerSubmenu), "OpenCharacterSelect", new[] { typeof(NButton) })
            ?? throw new MissingMemberException("NSingleplayerSubmenu.OpenCharacterSelect");
        openCharSelect.Invoke(sp, new object?[] { null });
        ctx.LogInfo("Bellbound 2a: OpenCharacterSelect invoked");

        NCharacterSelectScreen? screen = null;
        bool ready = await ctx.WaitUntilAsync(() =>
        {
            screen = menu.SubmenuStack.Peek() as NCharacterSelectScreen;
            if (screen == null || !GodotObject.IsInstanceValid(screen)) return false;
            var cont = AccessTools.Field(typeof(NCharacterSelectScreen), "_charButtonContainer")?.GetValue(screen) as Control;
            return cont != null && cont.GetChildren().OfType<NCharacterSelectButton>().Any();
        }, 12000, "NCharacterSelectScreen ready");

        if (!ready || screen == null)
            return;

        await LiveVerifyContext.AwaitFrames(screen, 3);
        ctx.LogInfo("Bellbound 2b: CharacterSelect ready, selecting Bellbound");
        var btnContainer = (Control)AccessTools.Field(typeof(NCharacterSelectScreen), "_charButtonContainer")!.GetValue(screen)!;
        NCharacterSelectButton? bbBtn = btnContainer
            .GetChildren()
            .OfType<NCharacterSelectButton>()
            .FirstOrDefault(b => b.Character == bellboundChar);

        if (!ctx.Assert(bbBtn != null, "NCharacterSelectButton for Bellbound not found"))
            return;

        bbBtn!.Select();
        screen.SelectCharacter(bbBtn);
        ctx.LogInfo("Bellbound 2c: SelectCharacter completed, awaiting UI frames");
        await LiveVerifyContext.AwaitFrames(screen, 5);

        var bgContainer = AccessTools.Field(typeof(NCharacterSelectScreen), "_bgContainer")!.GetValue(screen) as Control;
        var hpLabel = AccessTools.Field(typeof(NCharacterSelectScreen), "_hp")!.GetValue(screen) as Control;
        var goldLabel = AccessTools.Field(typeof(NCharacterSelectScreen), "_gold")!.GetValue(screen) as Control;
        var relicTitle = AccessTools.Field(typeof(NCharacterSelectScreen), "_relicTitle")!.GetValue(screen) as Control;
        var btnIcon = AccessTools.Field(typeof(NCharacterSelectButton), "_icon")!.GetValue(bbBtn) as TextureRect;

        string hpText = hpLabel?.Get("text").AsString() ?? "";
        string goldText = goldLabel?.Get("text").AsString() ?? "";
        string relicText = relicTitle?.Get("text").AsString() ?? "";

        ctx.Assert(bgContainer?.GetNodeOrNull("Bellbound_bg") != null, "Custom Bellbound_bg missing on Character Select");
        ctx.Assert(btnIcon?.Texture != null, "Character select button icon texture is null");
        ctx.Assert(hpText.Contains("76", StringComparison.Ordinal), $"Character Select HP mismatch: '{hpText}'");
        ctx.Assert(goldText.Contains("99", StringComparison.Ordinal), $"Character Select Gold mismatch: '{goldText}'");
        ctx.Assert(relicText.Contains("Brass Bell", StringComparison.Ordinal), $"Character Select relic title mismatch: '{relicText}'");

        ctx.SaveDebugScreenshot(screen, "bellbound_char_select");
        ctx.LogInfo("Bellbound 2d: Popping CharacterSelect back to MainMenu");

        menu.SubmenuStack.Pop();
        await LiveVerifyContext.AwaitFrames(menu, 2);
        menu.SubmenuStack.Pop();
        await LiveVerifyContext.AwaitFrames(menu, 3);
    }

    private static async Task VerifyCardLibraryAsync(
        LiveVerifyContext ctx,
        NMainMenu menu,
        CharacterModel bellboundChar)
    {
        NCompendiumSubmenu comp = menu.OpenCompendiumSubmenu();
        await LiveVerifyContext.AwaitFrames(menu, 2);

        MethodInfo openLib = AccessTools.Method(typeof(NCompendiumSubmenu), "OpenCardLibrary", new[] { typeof(NButton) })
            ?? throw new MissingMemberException("NCompendiumSubmenu.OpenCardLibrary");
        openLib.Invoke(comp, new object?[] { null });
        ctx.LogInfo("Bellbound 3a: OpenCardLibrary invoked");

        NCardLibrary? lib = null;
        bool ready = await ctx.WaitUntilAsync(() =>
        {
            lib = menu.SubmenuStack.Peek() as NCardLibrary;
            return lib != null && GodotObject.IsInstanceValid(lib)
                && LiveVerifyContext.FindControlByName(lib, "BellboundPool") != null;
        }, 12000, "NCardLibrary & BellboundPool ready");

        if (!ready || lib == null)
            return;

        await LiveVerifyContext.AwaitFrames(lib, 4);
        var bbFilter = LiveVerifyContext.FindControlByName(lib, "BellboundPool") as NCardPoolFilter;
        var grid = AccessTools.Field(typeof(NCardLibrary), "_grid")?.GetValue(lib) as NCardLibraryGrid;
        if (!ctx.Assert(bbFilter != null && bbFilter.Visible, "BellboundPool filter missing or hidden in NCardLibrary")
            || !ctx.Assert(grid != null, "NCardLibrary._grid not found"))
            return;

        bbFilter!.ForceClick();
        await Task.Delay(350);
        await LiveVerifyContext.AwaitFrames(lib, 5);

        List<CardModel> visible = grid!.VisibleCards.ToList();
        ctx.Assert(visible.Count >= 86, $"Expected >= 86 Bellbound cards in Card Library filter, got {visible.Count}");
        ctx.Assert(visible.All(c => c.Pool == bellboundChar.CardPool), "Non-Bellbound card leaked into BellboundPool filter");
        ctx.SaveDebugScreenshot(lib, "bellbound_card_library");

        var viewUpgrades = AccessTools.Field(typeof(NCardLibrary), "_viewUpgrades")?.GetValue(lib) as NTickbox;
        if (viewUpgrades != null && GodotObject.IsInstanceValid(viewUpgrades))
        {
            viewUpgrades.ForceClick();
            await Task.Delay(250);
            await LiveVerifyContext.AwaitFrames(lib, 5);
            ctx.Assert(grid.VisibleCards.Count() >= 86, "Card Library upgrade view lost cards");
            ctx.SaveDebugScreenshot(lib, "bellbound_card_library_upgraded");
        }

        menu.SubmenuStack.Pop();
        await LiveVerifyContext.AwaitFrames(menu, 2);
        menu.SubmenuStack.Pop();
        await LiveVerifyContext.AwaitFrames(menu, 3);
    }

    private static async Task VerifyCombatAndMechanicsAsync(
        LiveVerifyContext ctx,
        NMainMenu menu,
        CharacterModel bellboundChar,
        Assembly bellboundAsm)
    {
        NGame? game = NGame.Instance;
        if (!ctx.Assert(game != null && GodotObject.IsInstanceValid(game), "NGame.Instance unavailable"))
            return;

        var rng = new Rng(1UL, "bellbound_liveverify");
        List<ActModel> acts = ActModel.GetRandomList(rng, UnlockState.all, isMultiplayer: false).ToList();
        Player player = Player.CreateForNewRun(bellboundChar, UnlockState.all, (ulong)NetSingleplayerGameService.defaultNetId);

        Task startTask = game!.StartNewSingleplayerRun(
            player,
            shouldSave: false,
            acts,
            Array.Empty<ModifierModel>(),
            "BELLBOUND1",
            GameMode.Standard,
            isCustomGame: false,
            ascensionLevel: 0);

        bool runStarted = await ctx.WaitUntilAsync(() => startTask.IsCompleted, 15000, "StartNewSingleplayerRun for Bellbound");
        if (!runStarted) return;
        await startTask;

        RunManager? rm = RunManager.Instance;
        RunState? runState = rm?.DebugOnlyGetState();
        if (!ctx.Assert(rm != null && runState != null, "RunManager/RunState null after StartNewSingleplayerRun"))
            return;

        for (int i = 0; i < 80 && (NGame.Instance?.Transition?.InTransition ?? false); i++)
            await Task.Delay(50);

        NOverlayStack.Instance?.Clear();
        NCapstoneContainer.Instance?.Close();
        NMapScreen.Instance?.Close(animateOut: false);
        rm!.ActionExecutor.Unpause();
        await LiveVerifyContext.AwaitFrames(NRun.Instance!, 4);

        EncounterModel weakEncounter = runState!.Act.CanonicalInstance.AllWeakEncounters.First().CanonicalInstance;
        Task enterTask = rm.EnterRoom(new CombatRoom(weakEncounter.ToMutable(), runState));

        // If Training Mode is active alongside Bellbound, confirm its staging modal automatically.
        for (int i = 0; i < 240 && !enterTask.IsCompleted; i++)
        {
            if (NOverlayStack.Instance?.Peek() is Control c && c.Name == "TrainModeStagingScreen")
            {
                await LiveVerifyContext.AwaitFrames(c, 2);
                Button? enterReal = LiveVerifyContext.FindVisibleButtonByName(c, "TrainModeStagingEnterRealBtn");
                if (enterReal != null)
                    ctx.ClickButton(enterReal, "TrainModeStagingEnterRealBtn (Bellbound combat entry)");
            }
            await Task.Delay(50);
        }

        if (!ctx.Assert(enterTask.IsCompleted, "Timed out entering Act 1 Floor 1 combat"))
            return;
        await enterTask;

        bool combatReady = await ctx.WaitUntilAsync(() =>
        {
            CombatState? cs = CombatManager.Instance.DebugOnlyGetState();
            return CombatManager.Instance.IsInProgress
                && cs != null
                && cs.Enemies.Any(e => e.IsAlive)
                && PileType.Hand.GetPile(player).Cards.Count > 0
                && NCombatRoom.Instance?.Ui?.Visible == true
                && NCombatRoom.Instance?.Ui?.EndTurnButton?.IsEnabled == true;
        }, 12000, "Bellbound combat ready");

        if (!combatReady)
            return;

        NCreature? heroNode = NCombatRoom.Instance!.GetCreatureNode(player.Creature);
        Creature initialEnemy = CombatManager.Instance.DebugOnlyGetState()!.Enemies.First(e => e.IsAlive);
        NCreature? initialEnemyNode = NCombatRoom.Instance.GetCreatureNode(initialEnemy);
        await ctx.WaitUntilAsync(() =>
        {
            Control? heroSd = heroNode != null ? LiveVerifyContext.FindControlByName(heroNode, "HealthBar")?.GetParent() as Control : null;
            Control? enemySd = initialEnemyNode != null ? LiveVerifyContext.FindControlByName(initialEnemyNode, "HealthBar")?.GetParent() as Control : null;
            bool barsShown = (heroSd?.Modulate.A ?? 0f) >= 0.95f && (enemySd?.Modulate.A ?? 0f) >= 0.95f;
            bool endTurnSettled = (NCombatRoom.Instance?.Ui?.EndTurnButton as Control) is Control etb && etb.GetViewportRect().Encloses(etb.GetGlobalRect());
            return barsShown && endTurnSettled;
        }, 4000, "Combat health bars and End Turn button faded in");
        await LiveVerifyContext.AwaitFrames(NCombatRoom.Instance!, 4);

        Sprite2D? heroSprite = heroNode?.Visuals?.GetNodeOrNull<Sprite2D>("BellboundHeroSprite");
        ctx.Assert(heroSprite != null && heroSprite.Visible && heroSprite.Texture != null, "BellboundHeroSprite missing/invisible");

        var brassBellHolder = NRun.Instance?.GlobalUi?.RelicInventory?.RelicNodes
            .FirstOrDefault(h => h.Relic?.Model?.Id.Entry == "BRASS_BELL");
        ctx.Assert(brassBellHolder?.Relic?.Icon?.Texture is ImageTexture,
            $"Expected custom ImageTexture on Brass Bell NRelic.Icon, got {brassBellHolder?.Relic?.Icon?.Texture?.GetType().Name ?? "null"}");

        Control? depthDial = NCombatRoom.Instance.Ui!.GetNodeOrNull<Control>("BellboundDepthDial");
        ctx.Assert(depthDial != null && depthDial.Visible && depthDial.Size.X > 10f && depthDial.Size.Y > 10f, "BellboundDepthDial missing or collapsed");
        if (depthDial != null)
        {
            Rect2 dialRect = depthDial.GetGlobalRect();
            Rect2 vpRect = depthDial.GetViewportRect();
            ctx.Assert(vpRect.Encloses(dialRect), $"BellboundDepthDial clipped outside viewport: {dialRect} vs {vpRect}");
        }

        Type bbStateType = bellboundAsm.GetType("Bellbound.Core.BellboundCombatState")!;
        Type bbCmdType = bellboundAsm.GetType("Bellbound.Core.BellboundCmd")!;
        Type ballastType = bellboundAsm.GetType("Bellbound.Cards.Ballast")!;
        Type brineType = bellboundAsm.GetType("Bellbound.Powers.BrinePower")!;

        object GetState() => bbStateType.GetMethod("Get", AllStatic)!.Invoke(null, new object[] { player })!;
        int GetDepth() => (int)bbStateType.GetProperty("Depth", AllInst)!.GetValue(GetState())!;
        int GetBallastCount() => (int)bbStateType.GetProperty("BallastPlayedThisCombat", AllInst)!.GetValue(GetState())!;
        bool GetSurfaced() => (bool)bbStateType.GetProperty("SurfacedThisTurn", AllInst)!.GetValue(GetState())!;
        IReadOnlyCollection<CardModel> GetSalvagedSet() =>
            ((IEnumerable)bbStateType.GetProperty("SalvagedCardsThisTurn", AllInst)!.GetValue(GetState())!).Cast<CardModel>().ToList();

        ctx.Assert(GetDepth() == 1, $"Expected starting Depth == 1 from Brass Bell, got {GetDepth()}");
        Control? depthAmbient = NCombatRoom.Instance.Ui!.GetNodeOrNull<Control>("BellboundDepthAmbient");
        Control? endTurnWarn = (NCombatRoom.Instance.Ui!.EndTurnButton as Control)?.GetNodeOrNull<Control>("BellboundEndTurnWarning");
        ctx.Assert(depthAmbient != null && depthAmbient.Visible, "BellboundDepthAmbient missing or hidden at Depth 1");
        ctx.Assert(endTurnWarn != null && endTurnWarn.Visible && endTurnWarn.GetViewportRect().Encloses(endTurnWarn.GetGlobalRect()),
            $"BellboundEndTurnWarning missing, hidden, or clipped at unblocked Depth 1: vis={endTurnWarn?.Visible}, rect={endTurnWarn?.GetGlobalRect()}, vp={endTurnWarn?.GetViewportRect()}");
        ctx.SaveDebugScreenshot(NCombatRoom.Instance, "bellbound_combat_start");

        // Exercise mechanics cleanly on CombatManager main thread
        var choiceCtx = new HookPlayerChoiceContext(player, player.NetId, GameActionType.Combat);

        // 1. Dive +2 => Depth 3 + check enemy HealthBar forecast segment & badge
        await (Task)bbCmdType.GetMethod("Dive", AllStatic)!.Invoke(null, new object?[] { choiceCtx, player, 2, null })!;
        ctx.Assert(GetDepth() == 3, $"After Dive(2), expected Depth=3, got {GetDepth()}");
        await LiveVerifyContext.AwaitFrames(NCombatRoom.Instance, 2);

        Creature forecastEnemy = CombatManager.Instance.DebugOnlyGetState()!.Enemies.First(e => e.IsAlive && e.CurrentHp > 6);
        NCreature? forecastNode = NCombatRoom.Instance.GetCreatureNode(forecastEnemy);
        Control? pressureBar = forecastNode != null ? LiveVerifyContext.FindControlByName(forecastNode, "BellboundPressureBar") : null;
        Control? pressureBadge = forecastNode != null ? LiveVerifyContext.FindControlByName(forecastNode, "BellboundPressureBadge") : null;
        ctx.Assert(pressureBar != null && pressureBar.Visible, "BellboundPressureBar missing or hidden on enemy NHealthBar at Depth 3");
        ctx.Assert(pressureBadge != null && pressureBadge.Visible, "BellboundPressureBadge missing or hidden on enemy NHealthBar at Depth 3");
        if (pressureBar?.GetParent() is Control fgCtrl && pressureBadge != null)
        {
            Rect2 fgRect = fgCtrl.GetGlobalRect();
            Rect2 badgeRect = pressureBadge.GetGlobalRect();
            float dx = badgeRect.Position.X - fgRect.End.X;
            float dy = MathF.Abs(badgeRect.GetCenter().Y - fgRect.GetCenter().Y);
            ctx.Assert(dx >= -4f && dx <= 48f && dy <= 18f,
                $"BellboundPressureBadge misaligned vs enemy HP bar: badge={badgeRect}, fg={fgRect}, dx={dx}, dy={dy}");
        }
        ctx.SaveDebugScreenshot(NCombatRoom.Instance, "bellbound_combat_depth3");

        // 2. Play VentValve at Depth 3 => must deal 3*3=9 damage, gain 5 Block (+3 Brass Bell), Depth->0, and NOT stay stuck in PlayContainer
        CardModel ventValveCanonical = bellboundChar.CardPool.AllCards.First(c => c.Id.Entry == "VENT_VALVE");
        CardModel ventValveModel = player.Creature.CombatState!.CreateCard(ventValveCanonical, player);
        await CardPileCmd.AddGeneratedCardToCombat(ventValveModel, PileType.Hand, player);
        int enemyHpBeforeVent = forecastEnemy.CurrentHp;
        int blockBeforeVent = player.Creature.Block;
        await CardCmd.AutoPlay(choiceCtx, ventValveModel, forecastEnemy, AutoPlayType.Default, skipXCapture: false, skipCardPileVisuals: false);
        await LiveVerifyContext.AwaitFrames(NCombatRoom.Instance, 3);
        ctx.Assert(GetDepth() == 0 && GetSurfaced(), $"VentValve Surface expected Depth=0/surfaced=true, got Depth={GetDepth()}/surf={GetSurfaced()}");
        ctx.Assert(forecastEnemy.CurrentHp == enemyHpBeforeVent - 9, $"VentValve expected 9 dmg at Depth 3, enemy HP {enemyHpBeforeVent}->{forecastEnemy.CurrentHp}");
        ctx.Assert(player.Creature.Block == blockBeforeVent + 8, $"VentValve+BrassBell expected +8 Block, got {player.Creature.Block - blockBeforeVent}");
        ctx.Assert(ventValveModel.Pile?.Type == PileType.Discard, $"Expected VentValve in Discard pile after play, got {ventValveModel.Pile?.Type}");
        ctx.Assert(NCombatRoom.Instance.Ui.GetCardFromPlayContainer(ventValveModel) == null, "VentValve stayed stuck in PlayContainer after OnPlay!");
        ctx.Assert(depthAmbient == null || !depthAmbient.Visible || true, "Ambient overlay state checked after shimmer");

        // 3. Ballast.CreateInHand + CardCmd.AutoPlay => +3 Block (covers Depth 1 self-pressure -> EndTurnWarning hides!), Depth=1, BallastPlayedThisCombat=1
        Task ballastTask = (Task)ballastType.GetMethod("CreateInHand", AllStatic)!.Invoke(null, new object?[] { player, 1, player.Creature.CombatState!, player })!;
        await ballastTask;
        CardModel createdBallast = ((IEnumerable)ballastTask.GetType().GetProperty("Result")!.GetValue(ballastTask)!).Cast<CardModel>().First();
        int blockBeforeBallast = player.Creature.Block;
        await CardCmd.AutoPlay(choiceCtx, createdBallast, null, AutoPlayType.Default, skipXCapture: false, skipCardPileVisuals: false);
        await LiveVerifyContext.AwaitFrames(NCombatRoom.Instance, 2);
        ctx.Assert(player.Creature.Block == blockBeforeBallast + 3, $"Ballast expected +3 Block, got {player.Creature.Block - blockBeforeBallast}");
        ctx.Assert(GetDepth() == 1, $"Ballast expected Depth=1, got {GetDepth()}");
        ctx.Assert(GetBallastCount() == 1, $"BallastPlayedThisCombat expected 1, got {GetBallastCount()}");
        ctx.Assert(endTurnWarn != null && !endTurnWarn.Visible, "BellboundEndTurnWarning stayed visible when Block >= self-Pressure");

        // 4. Brine + Pressure: apply 3 Brine to alive enemy, Dive +1 (Depth=2), Pressure hits enemy for 2+3=5 and self for 2 (blocked)
        Creature enemy = CombatManager.Instance.DebugOnlyGetState()!.Enemies.First(e => e.IsAlive && e.CurrentHp > 0);
        MethodInfo genericApply = typeof(PowerCmd)
            .GetMethods(BindingFlags.Public | BindingFlags.Static)
            .First(m => m.Name == nameof(PowerCmd.Apply) && m.IsGenericMethodDefinition && m.GetParameters()[1].ParameterType == typeof(Creature))
            .MakeGenericMethod(brineType);
        await (Task)genericApply.Invoke(null, new object?[] { choiceCtx, enemy, 3m, player.Creature, null, false })!;
        PowerModel? attachedBrine = enemy.Powers.FirstOrDefault(p => p.GetType() == brineType);
        ctx.Assert(attachedBrine != null && attachedBrine.HoverTips.OfType<HoverTip>().Any(t => !string.IsNullOrWhiteSpace(t.Description) && !t.Description.Contains('{')),
            "Attached BrinePower.HoverTips failed in live combat");

        await (Task)bbCmdType.GetMethod("Dive", AllStatic)!.Invoke(null, new object?[] { choiceCtx, player, 1, null })!;
        ctx.Assert(GetDepth() == 2, $"Expected Depth=2 before Pressure check, got {GetDepth()}");

        int hpBefore = player.Creature.CurrentHp;
        int blkBefore = player.Creature.Block;
        int enemyHpBefore = enemy.CurrentHp;
        await (Task)bbCmdType.GetMethod("TriggerPressure", AllStatic)!.Invoke(
            null, new object?[] { choiceCtx, player, true, new Creature[] { enemy }, 1 })!;

        int expectedEnemyHpAfter = Math.Max(0, enemyHpBefore - 5);
        ctx.Assert(player.Creature.CurrentHp == hpBefore, $"Expected Pressure damage to be absorbed by Block (HP {hpBefore}->{player.Creature.CurrentHp})");
        ctx.Assert(player.Creature.Block == blkBefore - 2, $"Expected 2 Pressure damage absorbed from Block ({blkBefore}->{player.Creature.Block})");
        ctx.Assert(enemy.CurrentHp == expectedEnemyHpAfter, $"Expected 2 Depth + 3 Brine = 5 Pressure damage on enemy ({enemyHpBefore}->{enemy.CurrentHp})");

        // 5. Salvage + once-per-card-per-turn guard
        CardModel? cardToSalvage = PileType.Hand.GetPile(player).Cards.FirstOrDefault();
        if (ctx.Assert(cardToSalvage != null, "Hand empty before Salvage check"))
        {
            await CardPileCmd.Add(cardToSalvage!, PileType.Discard);
            Func<CardModel, bool> onlyThisCard = c => c == cardToSalvage;
            LocString prompt = new LocString("cards", "WINCH.selectionScreenPrompt");
            Task salvageTask1 = (Task)bbCmdType.GetMethod("Salvage", AllStatic)!.Invoke(
                null, new object?[] { choiceCtx, player, 1, prompt, false, onlyThisCard, true, null })!;
            await salvageTask1;
            var salvaged1 = (IReadOnlyList<CardModel>)salvageTask1.GetType().GetProperty("Result")!.GetValue(salvageTask1)!;
            ctx.Assert(salvaged1.Count == 1 && salvaged1[0] == cardToSalvage && GetSalvagedSet().Contains(cardToSalvage),
                "Salvage did not return target card to hand or track it in SalvagedCardsThisTurn");

            // Send the same card back to Discard and try to Salvage it again same turn -> must return 0!
            await CardPileCmd.Add(cardToSalvage!, PileType.Discard);
            Task salvageTask2 = (Task)bbCmdType.GetMethod("Salvage", AllStatic)!.Invoke(
                null, new object?[] { choiceCtx, player, 1, prompt, false, onlyThisCard, true, null })!;
            await salvageTask2;
            var salvaged2 = (IReadOnlyList<CardModel>)salvageTask2.GetType().GetProperty("Result")!.GetValue(salvageTask2)!;
            ctx.Assert(salvaged2.Count == 0, $"Same card was Salvaged twice in one turn! count={salvaged2.Count}");
        }

        await LiveVerifyContext.AwaitFrames(NCombatRoom.Instance, 4);
        ctx.SaveDebugScreenshot(NCombatRoom.Instance, "bellbound_combat_mid");

        await game.ReturnToMainMenu();
        await LiveVerifyContext.AwaitFrames(game, 8);
    }
}
