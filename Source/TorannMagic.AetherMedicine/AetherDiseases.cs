using System;
using System.Collections.Generic;
using RimWorld;
using TorannMagic;
using TorannMagic.AetherFlow;
using UnityEngine;
using Verse;
using Verse.AI;

namespace TorannMagic.AetherMedicine
{
    public static class AetherDiseaseDefs
    {
        public const string Parasites = "TM_AM_AetherParasites";
        public const string ParasitesImmunity = "TM_AM_AetherParasitesImmunity";
        public const string WildInfection = "TM_AM_WildAetherInfection";
        public const string NecroticBlight = "TM_AM_NecroticBlight";
        public const string VoidSickness = "TM_AM_VoidSickness";
        public const string ArcaneCrystallosis = "TM_AM_ArcaneCrystallosis";
        public const string Prophylaxis = "TM_AM_AetherProphylaxis";

        public const string VoidVermifuge = "TM_AM_VoidVermifuge";
        public const string AmberStabilizer = "TM_AM_AmberStabilizer";
        public const string LightleafInfusion = "TM_AM_LightleafInfusion";
        public const string AetherTideTonic = "TM_AM_AetherTideTonic";
        public const string CrystalSolvent = "TM_AM_CrystalSolvent";

        public static readonly string[] AllDiseases =
        {
            Parasites, WildInfection, NecroticBlight, VoidSickness, ArcaneCrystallosis
        };

        public static readonly (string Disease, string Remedy)[] DiseaseRemedyPairs =
        {
            (Parasites, VoidVermifuge),
            (WildInfection, AmberStabilizer),
            (NecroticBlight, LightleafInfusion),
            (VoidSickness, AetherTideTonic),
            (ArcaneCrystallosis, CrystalSolvent)
        };

        public const int TicksPerHour = 2500;
        public const int ParasitesImmunityTicks = 15 * 60000; // 15 in-game days
        public const int ParasitesCleanHealTicks = 60000;    // 24 in-game hours in 0-40% aether
        public const int VoidSicknessCleanHealTicks = 60000; // 24 in-game hours in 40-110% aether

        public static float GetProphylaxisFactor(Pawn pawn)
        {
            if (pawn?.health?.hediffSet == null) return 1f;
            HediffDef def = DefDatabase<HediffDef>.GetNamedSilentFail(Prophylaxis);
            if (def == null) return 1f;
            if (pawn.health.hediffSet.GetFirstHediffOfDef(def) is Hediff_AetherProphylaxis p)
                return Mathf.Clamp(1f - p.resistance, 0.1f, 1f);
            return 1f;
        }

        public static bool HasParasiteImmunity(Pawn pawn)
        {
            if (pawn?.health?.hediffSet == null) return false;
            HediffDef imm = DefDatabase<HediffDef>.GetNamedSilentFail(ParasitesImmunity);
            return imm != null && pawn.health.hediffSet.HasHediff(imm);
        }

        public static void GrantParasiteImmunity(Pawn pawn)
        {
            if (pawn?.health == null) return;
            HediffDef immDef = DefDatabase<HediffDef>.GetNamedSilentFail(ParasitesImmunity);
            if (immDef == null) return;
            Hediff existing = pawn.health.hediffSet.GetFirstHediffOfDef(immDef);
            if (existing == null)
            {
                existing = HediffMaker.MakeHediff(immDef, pawn);
                pawn.health.AddHediff(existing);
            }
            if (existing is HediffWithComps hwc)
            {
                var disp = hwc.TryGetComp<HediffComp_Disappears>();
                if (disp != null) disp.ticksToDisappear = ParasitesImmunityTicks;
            }
        }

        public static bool TrySampleCell(Map map, IntVec3 pos, out LocalAetherCellSample sample)
        {
            sample = default;
            if (map == null) return false;
            var flow = MapComponent_AetherFlow.For(map);
            if (flow?.Solver == null || !flow.Solver.InBounds(pos.x, pos.z)) return false;
            sample = flow.SampleCell(pos);
            return true;
        }
    }

    public sealed class ExposureRecord : IExposable
    {
        public int parasitesTicks;
        public int wildTicks;
        public int necroticTicks;
        public int voidTicks;
        public int crystalTicks;

        public void ExposeData()
        {
            Scribe_Values.Look(ref parasitesTicks, "parasites", 0);
            Scribe_Values.Look(ref wildTicks, "wild", 0);
            Scribe_Values.Look(ref necroticTicks, "necrotic", 0);
            Scribe_Values.Look(ref voidTicks, "void", 0);
            Scribe_Values.Look(ref crystalTicks, "crystal", 0);
        }

        public bool IsEmpty => parasitesTicks <= 0 && wildTicks <= 0 && necroticTicks <= 0 && voidTicks <= 0 && crystalTicks <= 0;
    }

    /// <summary>
    /// Low-overhead exposure tracker (ticks once every 600 game ticks per map).
    /// Zero allocations on normal ticks; cleans expired entries during save/load.
    /// </summary>
    public sealed class MapComponent_AetherDiseaseTracker : MapComponent
    {
        private const int CheckInterval = 600; // 10 seconds at 1x speed
        private const int ParasitesTrigger = 6 * AetherDiseaseDefs.TicksPerHour;
        private const int WildTrigger = 6 * AetherDiseaseDefs.TicksPerHour;
        private const int NecroticTrigger = 8 * AetherDiseaseDefs.TicksPerHour;
        private const int VoidHazeTrigger = 6 * AetherDiseaseDefs.TicksPerHour;
        private const int VoidVacuumTrigger = 12 * AetherDiseaseDefs.TicksPerHour;
        private const int CrystalTrigger = 12 * AetherDiseaseDefs.TicksPerHour;

        private Dictionary<int, ExposureRecord> exposures = new Dictionary<int, ExposureRecord>();
        private List<int> scribeKeys;
        private List<ExposureRecord> scribeVals;

        public MapComponent_AetherDiseaseTracker(Map map) : base(map) { }

        public override void ExposeData()
        {
            base.ExposeData();
            if (Scribe.mode == LoadSaveMode.Saving)
            {
                PruneEmpty();
            }
            Scribe_Collections.Look(ref exposures, "exposures", LookMode.Value, LookMode.Deep, ref scribeKeys, ref scribeVals);
            if (exposures == null)
                exposures = new Dictionary<int, ExposureRecord>();
        }

        private void PruneEmpty()
        {
            if (exposures.Count == 0) return;
            var remove = new List<int>();
            foreach (var kv in exposures)
            {
                if (kv.Value == null || kv.Value.IsEmpty)
                    remove.Add(kv.Key);
            }
            for (int i = 0; i < remove.Count; i++)
                exposures.Remove(remove[i]);
        }

        public override void MapComponentTick()
        {
            if ((Find.TickManager.TicksGame + map.uniqueID) % CheckInterval != 0)
                return;

            var flow = MapComponent_AetherFlow.For(map);
            var solver = flow?.Solver;
            if (solver == null) return;

            var pawns = map.mapPawns.FreeColonistsAndPrisonersSpawned;
            if (pawns == null || pawns.Count == 0) return;

            for (int i = 0; i < pawns.Count; i++)
            {
                Pawn p = pawns[i];
                if (p == null || p.Dead || !p.Spawned || p.health?.hediffSet == null) continue;
                if (!solver.InBounds(p.Position.x, p.Position.z)) continue;

                LocalAetherCellSample s = flow.SampleCell(p.Position);
                UpdatePawnExposure(p, s, CheckInterval);
            }
        }

        public void AddBurstExposure(Pawn p, int voidTicks, int crystalTicks)
        {
            if (p == null || p.Dead || p.health?.hediffSet == null) return;
            float profFactor = AetherDiseaseDefs.GetProphylaxisFactor(p);
            int scaledVoid = voidTicks > 0 ? Mathf.Max(1, Mathf.RoundToInt(voidTicks * profFactor)) : 0;
            int scaledCrystal = crystalTicks > 0 ? Mathf.Max(1, Mathf.RoundToInt(crystalTicks * profFactor)) : 0;
            if (scaledVoid <= 0 && scaledCrystal <= 0) return;

            if (!exposures.TryGetValue(p.thingIDNumber, out ExposureRecord rec))
            {
                rec = new ExposureRecord();
                exposures[p.thingIDNumber] = rec;
            }
            if (scaledVoid > 0 && !HasHediff(p, AetherDiseaseDefs.VoidSickness))
            {
                rec.voidTicks += scaledVoid;
                if (rec.voidTicks >= VoidVacuumTrigger)
                {
                    rec.voidTicks = 0;
                    TryInfect(p, AetherDiseaseDefs.VoidSickness, "TM_AM_Letter_VoidSickness");
                }
            }
            if (scaledCrystal > 0 && !HasHediff(p, AetherDiseaseDefs.ArcaneCrystallosis))
            {
                rec.crystalTicks += scaledCrystal;
                if (rec.crystalTicks >= CrystalTrigger)
                {
                    rec.crystalTicks = 0;
                    TryInfect(p, AetherDiseaseDefs.ArcaneCrystallosis, "TM_AM_Letter_Crystallosis");
                }
            }
            if (rec.IsEmpty)
                exposures.Remove(p.thingIDNumber);
        }

        internal int GetVoidExposureTicks(Pawn p) =>
            p != null && exposures.TryGetValue(p.thingIDNumber, out ExposureRecord rec) ? rec.voidTicks : 0;

        internal int GetCrystalExposureTicks(Pawn p) =>
            p != null && exposures.TryGetValue(p.thingIDNumber, out ExposureRecord rec) ? rec.crystalTicks : 0;

        internal void UpdatePawnExposure(Pawn p, LocalAetherCellSample s, int dt)
        {
            float profFactor = AetherDiseaseDefs.GetProphylaxisFactor(p);
            int scaledDt = Mathf.Max(1, Mathf.RoundToInt(dt * profFactor));
            bool hasExposure = exposures.TryGetValue(p.thingIDNumber, out ExposureRecord rec);

            // 1. Aether Parasites: Density > 180% for > 6 hours
            bool parasiteDanger = s.Density > 1.80f
                && !AetherDiseaseDefs.HasParasiteImmunity(p)
                && !HasHediff(p, AetherDiseaseDefs.Parasites);
            // 2. Wild Aether Infection: WildSurge >= 50% for > 6 hours
            bool wildDanger = s.Impurity1 >= 0.50f && !HasHediff(p, AetherDiseaseDefs.WildInfection);
            // 3. Necrotic Blight: Necrotic >= 45% for > 8 hours
            bool necroticDanger = s.Impurity0 >= 0.45f && !HasHediff(p, AetherDiseaseDefs.NecroticBlight);
            // 4. Void Sickness: VoidHaze >= 50% (6h) or Density < 15% (12h)
            bool voidHazeDanger = s.Impurity3 >= 0.50f && !HasHediff(p, AetherDiseaseDefs.VoidSickness);
            bool vacuumDanger = s.Density < 0.15f && !HasHediff(p, AetherDiseaseDefs.VoidSickness);
            // 5. Arcane Crystallosis: Density > 220% (12h) or heavy Overload
            bool overloadHigh = GetSeverity(p, "TM_AetherOverloadHD") >= 0.70f;
            bool crystalDanger = (s.Density > 2.20f || overloadHigh) && !HasHediff(p, AetherDiseaseDefs.ArcaneCrystallosis);

            if (!hasExposure && !(parasiteDanger || wildDanger || necroticDanger || voidHazeDanger || vacuumDanger || crystalDanger))
                return;

            if (!hasExposure)
            {
                rec = new ExposureRecord();
                exposures[p.thingIDNumber] = rec;
            }

            StepCounter(ref rec.parasitesTicks, parasiteDanger, scaledDt, dt / 2);
            if (rec.parasitesTicks >= ParasitesTrigger)
            {
                rec.parasitesTicks = 0;
                TryInfect(p, AetherDiseaseDefs.Parasites, "TM_AM_Letter_Parasites");
            }

            StepCounter(ref rec.wildTicks, wildDanger, scaledDt, dt / 2);
            if (rec.wildTicks >= WildTrigger)
            {
                rec.wildTicks = 0;
                TryInfect(p, AetherDiseaseDefs.WildInfection, "TM_AM_Letter_WildInfection");
            }

            StepCounter(ref rec.necroticTicks, necroticDanger, scaledDt, dt / 2);
            if (rec.necroticTicks >= NecroticTrigger)
            {
                rec.necroticTicks = 0;
                TryInfect(p, AetherDiseaseDefs.NecroticBlight, "TM_AM_Letter_NecroticBlight");
            }

            int voidGain = voidHazeDanger ? scaledDt * 2 : (vacuumDanger ? scaledDt : 0);
            StepCounter(ref rec.voidTicks, voidGain > 0, voidGain, dt / 2);
            if (rec.voidTicks >= VoidVacuumTrigger)
            {
                rec.voidTicks = 0;
                TryInfect(p, AetherDiseaseDefs.VoidSickness, "TM_AM_Letter_VoidSickness");
            }

            StepCounter(ref rec.crystalTicks, crystalDanger, overloadHigh ? scaledDt * 2 : scaledDt, dt / 2);
            if (rec.crystalTicks >= CrystalTrigger)
            {
                rec.crystalTicks = 0;
                TryInfect(p, AetherDiseaseDefs.ArcaneCrystallosis, "TM_AM_Letter_Crystallosis");
            }

            if (rec.IsEmpty)
                exposures.Remove(p.thingIDNumber);
        }

        private static void StepCounter(ref int counter, bool gaining, int gain, int decay)
        {
            if (gaining) counter += gain;
            else if (counter > 0) counter = Math.Max(0, counter - decay);
        }

        private static bool HasHediff(Pawn p, string defName)
        {
            HediffDef d = DefDatabase<HediffDef>.GetNamedSilentFail(defName);
            return d != null && p.health.hediffSet.HasHediff(d);
        }

        private static float GetSeverity(Pawn p, string defName)
        {
            HediffDef d = DefDatabase<HediffDef>.GetNamedSilentFail(defName);
            if (d == null) return 0f;
            return p.health.hediffSet.GetFirstHediffOfDef(d)?.Severity ?? 0f;
        }

        internal static void TryInfect(Pawn p, string defName, string letterKey)
        {
            HediffDef d = DefDatabase<HediffDef>.GetNamedSilentFail(defName);
            if (d == null || p.health.hediffSet.HasHediff(d)) return;
            Hediff h = HediffMaker.MakeHediff(d, p);
            p.health.AddHediff(h);
            if (PawnUtility.ShouldSendNotificationAbout(p))
            {
                string title = d.LabelCap;
                string body = letterKey.CanTranslate()
                    ? letterKey.Translate(p.LabelShortCap)
                    : $"{p.LabelShortCap} has contracted {d.label}.";
                Find.LetterStack?.ReceiveLetter(title, body, LetterDefOf.NegativeEvent, p);
            }
        }
    }

    /// <summary>
    /// Aether Parasites: drains mana, scales pain by +25% density steps above 50%,
    /// heals naturally after 24h in 0-40% aether, and grants 15 days immunity on cure.
    /// </summary>
    public sealed class Hediff_AetherParasites : HediffWithComps
    {
        private const int StepTicks = 250;
        private int cleanAirTicks;
        private float cachedPainOffset;

        public override float PainOffset => cachedPainOffset;

        public override string TipStringExtra
        {
            get
            {
                int pct = Mathf.RoundToInt(Mathf.Clamp01(cleanAirTicks / (float)AetherDiseaseDefs.ParasitesCleanHealTicks) * 100f);
                return "TM_AM_CleanAirRecovery".CanTranslate()
                    ? "TM_AM_CleanAirRecovery".Translate(pct)
                    : $"Clean-air recovery (0-40%): {pct}%";
            }
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref cleanAirTicks, "cleanAirTicks", 0);
            Scribe_Values.Look(ref cachedPainOffset, "cachedPainOffset", 0f);
        }

        public override void Tick()
        {
            base.Tick();
            if (pawn == null || pawn.Dead || !pawn.Spawned) return;
            if ((Find.TickManager.TicksGame + pawn.thingIDNumber) % StepTicks != 0) return;

            if (!AetherDiseaseDefs.TrySampleCell(pawn.Map, pawn.Position, out LocalAetherCellSample s))
                return;

            ApplyEnvironment(s.Density, StepTicks);
        }

        internal void ApplyEnvironment(float density, int dt)
        {
            // Pain increases in 25% steps above 50% aether concentration
            if (density > 0.50f)
            {
                int steps = Mathf.FloorToInt((density - 0.50f) / 0.25f) + 1;
                cachedPainOffset = Mathf.Min(0.85f, steps * 0.08f);
                cleanAirTicks = Math.Max(0, cleanAirTicks - dt / 2);
                Severity = Mathf.Min(1.0f, Severity + 0.00012f * steps * (dt / (float)StepTicks));
            }
            else if (density <= 0.40f)
            {
                cachedPainOffset = 0f;
                cleanAirTicks += dt;
                if (cleanAirTicks >= AetherDiseaseDefs.ParasitesCleanHealTicks)
                {
                    AetherDiseaseDefs.GrantParasiteImmunity(pawn);
                    pawn.health.RemoveHediff(this);
                    return;
                }
            }
            else
            {
                cachedPainOffset = 0f;
            }

            // Drain mana from mages (or mild fatigue from non-mages)
            CompAbilityUserMagic magic = pawn.GetCompAbilityUserMagic();
            if (magic?.Mana != null && magic.Mana.CurLevel > 0f)
            {
                magic.Mana.CurLevel = Mathf.Max(0f, magic.Mana.CurLevel - 0.006f * (dt / (float)StepTicks));
            }
            else if (pawn.needs?.rest != null)
            {
                pawn.needs.rest.CurLevel = Mathf.Max(0f, pawn.needs.rest.CurLevel - 0.002f * (dt / (float)StepTicks));
            }
        }
    }

    /// <summary>
    /// Wild Aether Infection: erratic mana surges and sparks while active.
    /// </summary>
    public sealed class Hediff_WildAetherInfection : HediffWithComps
    {
        private const int SurgeInterval = 2000;

        public override void Tick()
        {
            base.Tick();
            if (pawn == null || pawn.Dead || !pawn.Spawned) return;
            if ((Find.TickManager.TicksGame + pawn.thingIDNumber) % SurgeInterval != 0) return;

            if (AetherDiseaseDefs.TrySampleCell(pawn.Map, pawn.Position, out LocalAetherCellSample s) && s.Impurity1 < 0.15f)
            {
                var rec = pawn.health?.immunity?.GetImmunityRecord(def);
                if (rec != null) rec.immunity = Mathf.Min(1f, rec.immunity + 0.01f);
            }

            CompAbilityUserMagic magic = pawn.GetCompAbilityUserMagic();
            if (magic?.Mana != null && magic.Mana.CurLevel > 0.1f && Rand.Chance(0.35f))
            {
                magic.Mana.CurLevel = Mathf.Max(0f, magic.Mana.CurLevel - 0.08f);
                FleckMaker.ThrowMicroSparks(pawn.DrawPos, pawn.Map);
            }
        }
    }

    /// <summary>
    /// Void Sickness: recovers naturally after 24h in balanced 40-110% aether.
    /// </summary>
    public sealed class Hediff_VoidSickness : HediffWithComps
    {
        private const int StepTicks = 400;
        private int recoverTicks;

        public override string TipStringExtra
        {
            get
            {
                int pct = Mathf.RoundToInt(Mathf.Clamp01(recoverTicks / (float)AetherDiseaseDefs.VoidSicknessCleanHealTicks) * 100f);
                return "TM_AM_BalancedAetherRecovery".CanTranslate()
                    ? "TM_AM_BalancedAetherRecovery".Translate(pct)
                    : $"Balanced-aether recovery (40-110%): {pct}%";
            }
        }

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref recoverTicks, "recoverTicks", 0);
        }

        public override void Tick()
        {
            base.Tick();
            if (pawn == null || pawn.Dead || !pawn.Spawned) return;
            if ((Find.TickManager.TicksGame + pawn.thingIDNumber) % StepTicks != 0) return;
            if (!AetherDiseaseDefs.TrySampleCell(pawn.Map, pawn.Position, out LocalAetherCellSample s)) return;

            if (s.Density >= 0.40f && s.Density <= 1.10f && s.Impurity3 < 0.15f)
            {
                recoverTicks += StepTicks;
                if (recoverTicks >= AetherDiseaseDefs.VoidSicknessCleanHealTicks)
                    pawn.health.RemoveHediff(this);
            }
            else if (s.Density < 0.15f || s.Impurity3 >= 0.50f)
            {
                recoverTicks = Math.Max(0, recoverTicks - StepTicks / 2);
                Severity = Mathf.Min(1f, Severity + 0.004f);
            }
        }
    }

    /// <summary>
    /// Arcane Crystallosis: worsens in high density or overload, recedes slowly below 100%.
    /// </summary>
    public sealed class Hediff_ArcaneCrystallosis : HediffWithComps
    {
        private const int StepTicks = 500;

        public override void Tick()
        {
            base.Tick();
            if (pawn == null || pawn.Dead || !pawn.Spawned) return;
            if ((Find.TickManager.TicksGame + pawn.thingIDNumber) % StepTicks != 0) return;
            if (!AetherDiseaseDefs.TrySampleCell(pawn.Map, pawn.Position, out LocalAetherCellSample s)) return;

            if (s.Density < 1.00f)
                Severity -= 0.003f;
            else if (s.Density > 1.80f)
                Severity = Mathf.Min(1f, Severity + 0.004f);

            if (Severity <= 0.01f)
                pawn.health.RemoveHediff(this);
        }
    }

    /// <summary>
    /// Short-term prophylaxis granted by Aether teas, herbal smokes, tinctures, and VBrewE drinks.
    /// Reduces exposure buildup to all 5 Aether diseases without stacking infinitely.
    /// </summary>
    public sealed class Hediff_AetherProphylaxis : HediffWithComps
    {
        public float resistance = 0.5f;

        public override string LabelInBrackets => $"{Mathf.RoundToInt(resistance * 100f)}%";

        public override void ExposeData()
        {
            base.ExposeData();
            Scribe_Values.Look(ref resistance, "resistance", 0.5f);
        }
    }

    /// <summary>
    /// Malaria-like random colony incident for Aether Parasites.
    /// Respects the 15-day immunity and prophylaxis protection.
    /// </summary>
    public sealed class IncidentWorker_AetherParasites : IncidentWorker
    {
        protected override bool CanFireNowSub(IncidentParms parms)
        {
            if (!(parms.target is Map map)) return false;
            return FindCandidates(map).Count > 0;
        }

        protected override bool TryExecuteWorker(IncidentParms parms)
        {
            if (!(parms.target is Map map)) return false;
            var candidates = FindCandidates(map);
            if (candidates.Count == 0) return false;

            int count = Mathf.Clamp(Mathf.RoundToInt(candidates.Count * 0.25f), 1, 3);
            var infected = new List<Pawn>();
            for (int i = 0; i < count && candidates.Count > 0; i++)
            {
                Pawn pick = candidates.RandomElement();
                candidates.Remove(pick);
                if (!Rand.Chance(AetherDiseaseDefs.GetProphylaxisFactor(pick)))
                    continue;
                HediffDef d = DefDatabase<HediffDef>.GetNamedSilentFail(AetherDiseaseDefs.Parasites);
                if (d == null) break;
                pick.health.AddHediff(HediffMaker.MakeHediff(d, pick));
                infected.Add(pick);
            }

            if (infected.Count == 0) return false;
            SendStandardLetter(parms, infected);
            return true;
        }

        private static List<Pawn> FindCandidates(Map map)
        {
            var res = new List<Pawn>();
            HediffDef d = DefDatabase<HediffDef>.GetNamedSilentFail(AetherDiseaseDefs.Parasites);
            if (d == null) return res;
            var colonists = map.mapPawns.FreeColonistsSpawned;
            for (int i = 0; i < colonists.Count; i++)
            {
                Pawn p = colonists[i];
                if (p == null || p.Dead || p.health?.hediffSet == null) continue;
                if (p.health.hediffSet.HasHediff(d)) continue;
                if (AetherDiseaseDefs.HasParasiteImmunity(p)) continue;
                res.Add(p);
            }
            return res;
        }
    }

    public sealed class IngestionOutcomeDoer_AetherMedicine : IngestionOutcomeDoer
    {
        public string curesHediff;
        public float cureAmount = 1.0f;
        public bool grantsParasiteImmunity;
        public float prophylaxisResistance;
        public float prophylaxisHours;
        public float manaRestore;

        protected override void DoIngestionOutcomeSpecial(Pawn pawn, Thing ingested, int ingestedCount)
        {
            if (pawn?.health?.hediffSet == null) return;

            if (!string.IsNullOrEmpty(curesHediff))
            {
                HediffDef targetDef = DefDatabase<HediffDef>.GetNamedSilentFail(curesHediff);
                if (targetDef != null)
                {
                    Hediff h = pawn.health.hediffSet.GetFirstHediffOfDef(targetDef);
                    if (h != null)
                    {
                        h.Severity -= cureAmount;
                        if (h.Severity <= 0.01f)
                        {
                            pawn.health.RemoveHediff(h);
                            if (grantsParasiteImmunity)
                                AetherDiseaseDefs.GrantParasiteImmunity(pawn);
                        }
                    }
                }
            }

            if (prophylaxisHours > 0f && prophylaxisResistance > 0f)
            {
                HediffDef pDef = DefDatabase<HediffDef>.GetNamedSilentFail(AetherDiseaseDefs.Prophylaxis);
                if (pDef != null)
                {
                    if (!(pawn.health.hediffSet.GetFirstHediffOfDef(pDef) is Hediff_AetherProphylaxis p))
                    {
                        p = (Hediff_AetherProphylaxis)HediffMaker.MakeHediff(pDef, pawn);
                        pawn.health.AddHediff(p);
                    }
                    p.resistance = Mathf.Max(p.resistance, Mathf.Clamp(prophylaxisResistance, 0.1f, 0.85f));
                    var disp = p.TryGetComp<HediffComp_Disappears>();
                    int targetTicks = Mathf.RoundToInt(prophylaxisHours * AetherDiseaseDefs.TicksPerHour);
                    if (disp != null)
                        disp.ticksToDisappear = Math.Max(disp.ticksToDisappear, targetTicks);
                }
            }

            if (manaRestore > 0f)
            {
                CompAbilityUserMagic magic = pawn.GetCompAbilityUserMagic();
                if (magic?.Mana != null)
                    magic.Mana.CurLevel = Mathf.Min(magic.Mana.MaxLevel, magic.Mana.CurLevel + manaRestore);
            }
        }
    }

    /// <summary>
    /// Lets colonists automatically drink the matching remedy from storage when afflicted.
    /// Zero allocation and instant exit for healthy pawns.
    /// </summary>
    public sealed class JobGiver_SelfTreatAetherDisease : ThinkNode_JobGiver
    {
        protected override Job TryGiveJob(Pawn pawn)
        {
            if (pawn == null || pawn.Dead || pawn.Downed || pawn.Drafted || pawn.InMentalState)
                return null;
            if (!pawn.Spawned || pawn.Map == null || pawn.health?.hediffSet == null)
                return null;

            for (int i = 0; i < AetherDiseaseDefs.DiseaseRemedyPairs.Length; i++)
            {
                var pair = AetherDiseaseDefs.DiseaseRemedyPairs[i];
                HediffDef hd = DefDatabase<HediffDef>.GetNamedSilentFail(pair.Disease);
                if (hd == null || !pawn.health.hediffSet.HasHediff(hd)) continue;

                ThingDef remedyDef = DefDatabase<ThingDef>.GetNamedSilentFail(pair.Remedy);
                if (remedyDef == null) continue;

                Thing item = GenClosest.ClosestThingReachable(
                    pawn.Position,
                    pawn.Map,
                    ThingRequest.ForDef(remedyDef),
                    PathEndMode.ClosestTouch,
                    TraverseParms.For(pawn),
                    9999f,
                    t => !t.IsForbidden(pawn) && pawn.CanReserve(t));
                if (item != null)
                {
                    Job job = JobMaker.MakeJob(JobDefOf.Ingest, item);
                    job.count = 1;
                    return job;
                }
            }

            return null;
        }
    }
}
