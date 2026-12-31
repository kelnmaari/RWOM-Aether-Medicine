using System;
using System.Collections.Generic;
using RimWorld;
using TorannMagic.AetherFlow;
using TorannMagic.Core;
using Verse;

namespace TorannMagic.AetherMedicine
{
    [StaticConstructorOnStartup]
    public static class AetherMedicineStartup
    {
        private static bool subscribed;

        static AetherMedicineStartup()
        {
            LongEventHandler.ExecuteWhenFinished(LinkCrossAddonSynergies);
            EnsureSubscribed();
        }

        public static void EnsureSubscribed()
        {
            if (subscribed) return;
            subscribed = true;
            RWoMEvents.AetherSilenceDetonated += OnSilenceDetonated;
            RWoMEvents.RelicResolved += OnRelicResolved;
        }

        private static void OnSilenceDetonated(AetherSilenceDetonatedEvent ev)
        {
            if (ev.Map?.mapPawns == null) return;
            var tracker = ev.Map.GetComponent<MapComponent_AetherDiseaseTracker>();
            if (tracker == null) return;
            float r = ev.Radius + 2f;
            float rSq = r * r;
            var pawns = ev.Map.mapPawns.FreeColonistsAndPrisonersSpawned;
            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn p = pawns[i];
                if (p == null || p.Dead || !p.Spawned) continue;
                if (p.Position.DistanceToSquared(ev.Center) <= rSq)
                    tracker.AddBurstExposure(p, voidTicks: 7500, crystalTicks: 0);
            }
        }

        private static void OnRelicResolved(RelicResolvedEvent ev)
        {
            if (!ev.Backlashed || ev.Map?.mapPawns == null) return;
            var tracker = ev.Map.GetComponent<MapComponent_AetherDiseaseTracker>();
            if (tracker == null) return;
            var pawns = ev.Map.mapPawns.FreeColonistsAndPrisonersSpawned;
            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn p = pawns[i];
                if (p == null || p.Dead || !p.Spawned) continue;
                if (p.Position.DistanceToSquared(ev.Position) <= 36)
                    tracker.AddBurstExposure(p, voidTicks: 3000, crystalTicks: 6000);
            }
        }

        private static void LinkCrossAddonSynergies()
        {
            // Optional synergy with RWoM: Aether Ecology — allow Anima Fronds in the compress recipe.
            ThingDef frond = DefDatabase<ThingDef>.GetNamedSilentFail("TM_AE_AnimaFrond");
            RecipeDef compressRecipe = DefDatabase<RecipeDef>.GetNamedSilentFail("TM_AM_MakeAnimaCompress");
            if (frond != null && compressRecipe?.fixedIngredientFilter != null)
            {
                compressRecipe.fixedIngredientFilter.SetAllow(frond, true);
                compressRecipe.defaultIngredientFilter?.SetAllow(frond, true);
                Log.Message("[RWoM: Aether Medicine] Linked Anima Frond synergy from RWoM: Aether Ecology.");
            }

            // Optional synergy with RWoM: Aether Trade — allow Anima canisters to fuel Stabilization Pods.
            ThingDef animaCanister = DefDatabase<ThingDef>.GetNamedSilentFail("TM_AT_Canister_Anima");
            ThingDef podDef = DefDatabase<ThingDef>.GetNamedSilentFail("TM_AM_StabilizationPod");
            var refuelProps = podDef?.GetCompProperties<CompProperties_Refuelable>();
            if (animaCanister != null && refuelProps?.fuelFilter != null)
            {
                refuelProps.fuelFilter.SetAllow(animaCanister, true);
                Log.Message("[RWoM: Aether Medicine] Linked Anima Canister fuel synergy from RWoM: Aether Trade.");
            }

            // Optional synergy with RWoM: Aetheric Bestiary — allow Hydra Blood / Phoenix Ash as remedy alternatives.
            AllowIngredient("TM_AM_MakeAmberStabilizer", "TM_AB_HydraBlood");
            AllowIngredient("TM_AM_MakeLightleafInfusion", "TM_AB_PhoenixAsh");
        }

        private static void AllowIngredient(string recipeDefName, string thingDefName)
        {
            ThingDef item = DefDatabase<ThingDef>.GetNamedSilentFail(thingDefName);
            RecipeDef recipe = DefDatabase<RecipeDef>.GetNamedSilentFail(recipeDefName);
            if (item == null || recipe?.fixedIngredientFilter == null) return;
            recipe.fixedIngredientFilter.SetAllow(item, true);
            recipe.defaultIngredientFilter?.SetAllow(item, true);
        }
    }

    public class Building_StabilizationPod : Building
    {
        private const float Radius = 2.9f;
        private const int PulseTicks = 500;
        private CompRefuelable refuelable;

        private static readonly string[] CleansedHediffs =
        {
            "TM_ArcaneWeakness",
            "TM_AetherOverloadHD",
            "TM_AetherNecroticChillHD",
            "TM_AetherVoidDreadHD",
            "TM_AetherMuteHD",
            AetherDiseaseDefs.Parasites,
            AetherDiseaseDefs.WildInfection,
            AetherDiseaseDefs.NecroticBlight,
            AetherDiseaseDefs.VoidSickness,
            AetherDiseaseDefs.ArcaneCrystallosis
        };

        public override void SpawnSetup(Map map, bool respawningAfterLoad)
        {
            base.SpawnSetup(map, respawningAfterLoad);
            refuelable = GetComp<CompRefuelable>();
        }

        protected override void Tick()
        {
            base.Tick();
            if (!Spawned || Map == null) return;
            if ((Find.TickManager.TicksGame + thingIDNumber) % PulseTicks != 0) return;
            if (refuelable != null && !refuelable.HasFuel) return;

            float radSq = Radius * Radius;
            bool treatedAny = false;
            var pawns = Map.mapPawns.AllPawnsSpawned;
            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn p = pawns[i];
                if (p == null || p.Dead || !p.Spawned || p.health?.hediffSet == null) continue;
                if (p.HostileTo(this)) continue;
                if (p.Position.DistanceToSquared(Position) > radSq) continue;

                for (int h = 0; h < CleansedHediffs.Length; h++)
                {
                    HediffDef hd = DefDatabase<HediffDef>.GetNamedSilentFail(CleansedHediffs[h]);
                    if (hd == null) continue;
                    Hediff existing = p.health.hediffSet.GetFirstHediffOfDef(hd);
                    if (existing != null)
                    {
                        existing.Severity -= 0.14f;
                        if (existing.Severity <= 0.01f)
                            p.health.RemoveHediff(existing);
                        treatedAny = true;
                    }
                }
            }

            if (treatedAny)
            {
                refuelable?.ConsumeFuel(0.05f);
                FleckMaker.ThrowLightningGlow(Position.ToVector3Shifted(), Map, 1.4f);
            }
        }
    }

    public class Hediff_AntimagicDamper : Hediff_Implant
    {
        private const int CheckTicks = 400;

        public override void Tick()
        {
            base.Tick();
            if (pawn == null || pawn.Dead || !pawn.Spawned || pawn.health?.hediffSet == null) return;
            if ((Find.TickManager.TicksGame + pawn.thingIDNumber) % CheckTicks != 0) return;

            Reduce("TM_AetherNecroticChillHD", 0.08f);
            Reduce("TM_AetherVoidDreadHD", 0.08f);
            Reduce("TM_AetherOverloadHD", 0.06f);
            if (AetherTacticalCombatUtility.IsNonGiftedPawn(pawn))
            {
                HediffDef clarity = DefDatabase<HediffDef>.GetNamedSilentFail("TM_AntimagicClarityHD");
                if (clarity != null && !pawn.health.hediffSet.HasHediff(clarity))
                {
                    HealthUtility.AdjustSeverity(pawn, clarity, 0.18f);
                }
            }
        }

        private void Reduce(string defName, float amount)
        {
            HediffDef def = DefDatabase<HediffDef>.GetNamedSilentFail(defName);
            if (def == null) return;
            Hediff h = pawn.health.hediffSet.GetFirstHediffOfDef(def);
            if (h != null)
            {
                h.Severity -= amount;
                if (h.Severity <= 0.01f) pawn.health.RemoveHediff(h);
            }
        }
    }

    public class IngestionOutcomeDoer_AetherRemedy : IngestionOutcomeDoer
    {
        public bool cleansesOverload;
        public bool cleansesMiasma;

        protected override void DoIngestionOutcomeSpecial(Pawn pawn, Thing ingested, int ingestedCount)
        {
            if (pawn?.health?.hediffSet == null) return;
            if (cleansesOverload)
            {
                Reduce(pawn, "TM_ArcaneWeakness", 0.45f);
                Reduce(pawn, "TM_AetherOverloadHD", 0.55f);
                HediffDef anima = DefDatabase<HediffDef>.GetNamedSilentFail("TM_AetherAnimaGraceHD");
                if (anima != null) HealthUtility.AdjustSeverity(pawn, anima, 0.25f);
            }
            if (cleansesMiasma)
            {
                Reduce(pawn, "TM_AetherNecroticChillHD", 1.0f);
                Reduce(pawn, "TM_AetherVoidDreadHD", 1.0f);
                Reduce(pawn, "TM_AetherMuteHD", 0.5f);
            }
        }

        private static void Reduce(Pawn pawn, string defName, float amount)
        {
            HediffDef def = DefDatabase<HediffDef>.GetNamedSilentFail(defName);
            if (def == null) return;
            Hediff h = pawn.health.hediffSet.GetFirstHediffOfDef(def);
            if (h != null)
            {
                h.Severity -= amount;
                if (h.Severity <= 0.01f) pawn.health.RemoveHediff(h);
            }
        }
    }
}
