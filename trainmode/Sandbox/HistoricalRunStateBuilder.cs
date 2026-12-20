using System;
using System.Linq;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.RelicPools;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Odds;
using MegaCrit.Sts2.Core.Random;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Runs;
using MegaCrit.Sts2.Core.Unlocks;
using TrainMode.Core;

namespace TrainMode.Sandbox;

internal sealed record HistoricalRun(RunState State, string SaveJson, int EndingHp, bool HasFloor);

internal static class HistoricalRunStateBuilder
{
    // RunHistory has inventory and floor stats, but no saved map, odds, RNG streams,
    // energy/orb overrides or unlock snapshot. Only the detached practice state gets those.
    internal static HistoricalRun Build(RunHistory source, RunHistoryPlayer selected)
    {
        var copy = SaveManager.FromJson<RunHistory>(SaveManager.ToJson(source));
        if (!copy.Success || copy.SaveData == null)
            throw new InvalidOperationException($"Could not clone run history: {copy.ErrorMessage}");
        var history = copy.SaveData;
        var player = history.Players.Single(p => p.Id == selected.Id);
        var character = ModelDb.GetById<CharacterModel>(player.Character);
        int actIndex = EndingStats.LastActIndex(history.MapPointHistory.Select(a => a.Count), history.Acts.Count);
        var last = history.MapPointHistory.ElementAtOrDefault(actIndex)?.LastOrDefault();
        // A run abandoned before the first floor uses the same base values as NRunHistory.
        var ending = last == null
            ? new EndingStats(player.Id, character.StartingHp, character.StartingHp, character.StartingGold)
            : EndingStats.Select(last.PlayerStats.Select(p =>
                new EndingStats(p.PlayerId, p.CurrentHp, p.MaxHp, p.CurrentGold)), player.Id);
        foreach (var floor in history.MapPointHistory.SelectMany(a => a))
        {
            var stat = floor.GetEntry(player.Id);
            stat.PlayerId = NetSingleplayerGameService.defaultNetId;
            floor.PlayerStats = new() { stat };
        }

        var unlocks = SaveManager.Instance.GenerateUnlockStateFromProgress();
        var rng = new RunRngSet(history.Seed);
        var playerRng = new PlayerRngSet(StringHelper.GetDeterministicHashCode(history.Seed));
        var sp = new SerializablePlayer
        {
            CharacterId = character.Id, NetId = NetSingleplayerGameService.defaultNetId,
            CurrentHp = ending.StartingHp, MaxHp = ending.MaxHp, Gold = ending.Gold,
            MaxEnergy = character.MaxEnergy, BaseOrbSlotCount = character.BaseOrbSlotCount,
            MaxPotionSlotCount = player.MaxPotionSlotCount,
            Deck = player.Deck.ToList(), Relics = player.Relics.ToList(), Potions = player.Potions.ToList(),
            Rng = playerRng.ToSerializable(), Odds = new PlayerOddsSet(playerRng).ToSerializable(),
            ExtraFields = new ExtraPlayerFields().ToSerializable(), UnlockState = unlocks.ToSerializable(),
            RelicGrabBag = new RelicGrabBag(false).ToSerializable(),
        };
        // CreateForNewRun marks starting relics seen on the active profile.
        var preview = Player.FromSerializable(sp);
        preview.PopulateRelicGrabBagIfNecessary(rng.UpFront);
        var shared = new RelicGrabBag(false);
        shared.Populate(ModelDb.RelicPool<SharedRelicPool>().GetUnlockedRelics(unlocks), rng.UpFront);
        foreach (var relic in preview.Relics)
        {
            preview.RelicGrabBag.Remove(relic.CanonicalInstance);
            shared.Remove(relic.CanonicalInstance);
        }
        sp.RelicGrabBag = preview.RelicGrabBag.ToSerializable();
        var acts = history.Acts.Select(id => ModelDb.GetById<ActModel>(id).ToMutable()).ToList();
        // History has no map. Synthetic rooms need a starting Ancient even on a
        // profile without the corresponding epoch. The player's unlocks stay intact.
        foreach (var act in acts)
            act.GenerateRooms(rng.UpFront, UnlockState.all, isMultiplayer: false, isBlitz: history.GameMode == GameMode.Blitz);
        var save = new SerializableRun
        {
            SchemaVersion = SaveManager.Instance.GetLatestSchemaVersion<SerializableRun>(),
            Players = new() { sp }, Acts = acts.Select(a => a.ToSave()).ToList(),
            CurrentActIndex = actIndex,
            Modifiers = history.Modifiers, MapPointHistory = history.MapPointHistory,
            Ascension = history.Ascension, GameMode = history.GameMode, IsCustomGame = history.IsCustomGame,
            StartTime = history.StartTime, RunTime = (long)history.RunTime, PlatformType = history.PlatformType,
            SerializableRng = rng.ToSerializable(), SerializableOdds = new RunOddsSet(rng.UnknownMapPoint).ToSerializable(),
            SerializableSharedRelicGrabBag = shared.ToSerializable(),
        };
        string json = SaveManager.ToJson(save);
        return new HistoricalRun(RunState.FromSerializable(save), json, ending.Hp, last != null);
    }
}
