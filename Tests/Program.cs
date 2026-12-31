using System;
using System.Collections.Generic;
using LivingTarkov.Core;

int count = 0;
void Check(bool ok, string name)
{
    if (!ok)
        throw new Exception("FAIL " + name);
    count++;
    Console.WriteLine("OK " + name);
}

Check(WorldBudget.Slots(false) == 3 && WorldBudget.Slots(true) == 2, "original max bot processing slots preserved");
Check(WorldBudget.SweepSlots(false) == 2 && WorldBudget.SweepSlots(true) == 1, "one mandatory world sweep in all modes");
Check(WorldBudget.Tick(false) == .25 && WorldBudget.Tick(true) == .35, "original tick intervals preserved");
Check(WorldBudget.QuietInterval(true) > WorldBudget.QuietInterval(false), "lower extra AI frequency in low-impact mode");
Check(WorldBudget.PriorityInterval(false) < WorldBudget.QuietInterval(false), "active bots revisit sooner");
Check(WorldBudget.BadFrameMs(60) > 20 && WorldBudget.BadFrameMs(60) < 21, "60 FPS target downshift threshold");
Check(WorldBudget.GoodFrameMs(60) < WorldBudget.BadFrameMs(60), "hysteresis threshold separation");
Check(WorldBudget.GoodFrameMs(60) > 1000.0 / 60, "recovery possible at capped 60 FPS");
Check(WorldBudget.StaleAfter(40) >= 90 && WorldBudget.StaleAfter(512) > 512 * .35 * 3, "cleanup TTL exceeds triple worst normal sweep");
Check(WorldBudget.IsPriority(true, false, false) && WorldBudget.IsPriority(false, true, false) && WorldBudget.IsPriority(false, false, true), "activity priority triggers");
Check(!WorldBudget.IsPriority(false, false, false), "quiet state gets no extra slot");
var q = new BoundedRoster<string>(3);
Check(q.Offer(1, "a") && q.Offer(1, "duplicate") && q.Count == 1, "unique bot ID");
Check(q.Offer(2, "b") && q.Offer(3, "c") && !q.Offer(4, "d") && q.Count == 3, "fixed upper bound");
Check(q.Take(out int id, out string item) && id == 1 && item == "a", "FIFO first");
Check(q.Offer(4, "d") && q.Count == 3, "vacated slot reusable");
Check(q.Take(out id, out item) && id == 2 && item == "b", "FIFO order despite enqueue");
q.Clear();
Check(q.Count == 0 && !q.Take(out id, out item), "raid reset clears queue");
// Model only scheduling slot allocation; all identities are simulated game roster indices.
// No player coordinate, NPC distance or visibility is an input.
foreach (bool low in new[]
{
    false,
    true
}

)
    foreach (int population in new[]
    {
        20,
        40,
        80,
        128
    }

    )
    {
        var seen = new HashSet<int>();
        int cursor = 0;
        int sweepCount = WorldBudget.SweepSlots(low), ticks = (population + sweepCount - 1) / sweepCount;
        for (int t = 0; t < ticks; t++)
            for (int s = 0; s < sweepCount; s++)
            {
                seen.Add(cursor);
                cursor = (cursor + 1) % population;
            }

        Check(seen.Count == population, $"full world sweep in worst reserved-priority case: low={low}, NPCs={population}");
    }

var calm = new HumanState();
calm.Init(317, 0);
var stressed = calm;
calm.Update(10, false, false, false, false, true, 1, 1, 3);
stressed.Update(10, true, false, false, true, false, 1, 1, 3);
Check(stressed.Stress > calm.Stress && stressed.Fatigue > calm.Fatigue, "stress and activity differentiate fictional NPCs");
Check(stressed.RestBias > calm.RestBias && stressed.ExplorePenalty > calm.ExplorePenalty, "mood selects different peaceful goal weights");
var uncertain = new HumanState();
uncertain.Init(317, 0);
uncertain.Update(10, false, true, false, false, false, -1, -1, 0);
Check(uncertain.LastEvent == HumanEvent.Uncertainty && uncertain.Stress > calm.Stress, "uncertain observation is distinct from confirmed pressure");
var trust = calm.Trust;
calm.Update(20, false, false, false, false, true, 1, 2, 2);
Check(calm.Trust < trust && calm.LastEvent == HumanEvent.LeaderChanged, "leader and roster changes affect trust without changing membership");
Check(calm.Recent(20) == "LeaderChanged" && calm.Recent(111) == "None", "recent event memory expires");
calm.Note(HumanEvent.RouteFailed, 22);
Check(calm.Recent(22) == "RouteFailed", "route failure stored without target coordinates");
Check(calm.RecentRouteFailure(30) && !calm.RecentRouteFailure(113), "recent failure preference expires");
var before = stressed.Stress;
stressed.Update(8, false, false, false, false, true, 1, 1, 3);
Check(stressed.Stress == before, "out-of-order sample ignored");
stressed.Update(double.NaN, false, false, false, false, true, 1, 1, 3);
Check(stressed.Stress == before, "invalid timestamps ignored");
for (int i = 1; i <= 1000; i++)
    stressed.Update(10 + i * 12, true, true, true, true, false, 1, 1, 3);
Check(stressed.Stress == 1 && stressed.Fatigue == 1 && stressed.Confidence == 0, "long stress remains bounded");
for (int i = 1; i <= 1000; i++)
    stressed.Update(12010 + i * 12, false, false, false, false, true, 1, 1, 3);
Check(stressed.Stress == 0 && stressed.Fatigue == 0 && stressed.Confidence <= 1 && stressed.Trust <= 1, "long recovery remains bounded");
var a = new HumanState();
var b = new HumanState();
a.Init(0, 0);
b.Init(10240, 0);
a.Update(10, true, false, false, true, false, -1, -1, 0);
b.Update(10, true, false, false, true, false, -1, -1, 0);
Check(a.Stress != b.Stress, "different fictional stress sensitivity");
var gap = new HumanState();
gap.Init(317, 0);
gap.Update(10000, true, false, false, true, false, -1, -1, 0);
Check(gap.Stress < .6f, "long unsampled gap is not treated as continuous observed stress");
Check(gap.Samples == 1 && gap.Events == 1, "one bounded sample for a long gap");
gap.Init(317, 10001);
Check(gap.LastEvent == HumanEvent.None && gap.Samples == 0 && gap.Events == 0, "new raid initialization clears state");
Check(GoalSchedule.RouteReady(20, 19, 20, 17, false), "route budget opens exactly after its original cooldown");
Check(!GoalSchedule.RouteReady(20, 21, 20, 17, false), "global route cooldown preserved");
Check(!GoalSchedule.RouteReady(20, 19, 21, 17, false), "global query cooldown preserved");
Check(!GoalSchedule.RouteReady(20, 19, 20, 18, false), "recent native query continues to block local route search");
Check(!GoalSchedule.RouteReady(20, 19, 20, 16, true), "low-impact longer route cooldown preserved");
Check(GoalSchedule.RouteReady(20, 19, 20, 15, true), "low-impact budget resumes at boundary");
Check(GoalSchedule.RouteRetryDelay(true) > GoalSchedule.RouteRetryDelay(false), "deferred route retry remains bounded and slower in low impact");
var gates = new GoalGateCounts();
gates.Add(GoalGate.Entered);
gates.Add(GoalGate.NativeMoving);
gates.Add(GoalGate.NativeMoving);
Check(gates[GoalGate.Entered] == 1 && gates[GoalGate.NativeMoving] == 2 && gates[GoalGate.RouteBudget] == 0, "independent aggregate counters");
Check(gates.Summary().Contains("NativeMoving=2") && gates.Summary().Contains("RouteBudget=0"), "aggregate labels report all gate reasons");
gates.Clear();
Check(gates[GoalGate.Entered] == 0 && gates[GoalGate.NativeMoving] == 0, "raid reset clears gate counters");
var probe = new QuietProbeCounts();
probe.Add(QuietProbeKind.NativeMoving);
probe.Add(QuietProbeKind.NativePathOnly);
probe.Add(QuietProbeKind.NativePathOnly);
Check(probe[QuietProbeKind.NativeMoving] == 1 && probe[QuietProbeKind.NativePathOnly] == 2, "moving and assigned path counted separately");
Check(QuietProbeCounts.CooldownSample(11, 10, true, true) == QuietProbeKind.CooldownFreshIdleSample, "fresh idle sample within 1 second");
Check(QuietProbeCounts.CooldownSample(11.001, 10, true, true) == QuietProbeKind.CooldownNoFreshSample, "stale observation cannot prove current idleness");
Check(QuietProbeCounts.CooldownSample(10, 10, true, false) == QuietProbeKind.CooldownFreshNonIdleSample, "fresh busy sample distinguished");
Check(QuietProbeCounts.CooldownSample(10, 11, true, true) == QuietProbeKind.CooldownNoFreshSample, "future sample rejected");
Check(QuietProbeCounts.CooldownSample(10, 10, false, true) == QuietProbeKind.CooldownNoFreshSample, "uninitialized sample rejected");
Check(QuietProbeCounts.CooldownSample(double.NaN, 10, true, true) == QuietProbeKind.CooldownNoFreshSample, "invalid sample time rejected");
probe.Clear();
Check(probe[QuietProbeKind.NativeMoving] == 0 && probe[QuietProbeKind.NativePathOnly] == 0, "quiet diagnostics reset at raid close");
// Expanded fictional psychophysiology: pure value-state tests, no Unity calls.
var pulse = new HumanState();
pulse.Init(317, 0);
pulse.Update(8, true, false, false, true, false, -1, -1, 0);
float firstPulse = pulse.Adrenaline;
Check(firstPulse >= .48f && firstPulse <= 1f, "adrenaline pulse on observed concern edge");
pulse.Update(16, true, false, false, true, false, -1, -1, 0);
Check(pulse.Adrenaline < firstPulse, "continuous concern does not retrigger adrenaline");
pulse.Update(24, false, false, false, false, true, -1, -1, 0);
pulse.Update(32, true, false, false, true, false, -1, -1, 0);
Check(pulse.Adrenaline == firstPulse, "new observed concern edge creates another pulse");
pulse.Update(40, true, false, true, true, false, -1, -1, 0);
Check(pulse.PainShock >= .85f && pulse.Adrenaline >= .82f && pulse.LastEvent == HumanEvent.Injury,
    "new serious wound produces temporary fictional shock and excitement");
float shock = pulse.PainShock;
pulse.Update(48, true, false, true, true, false, -1, -1, 0);
Check(pulse.PainShock < shock && pulse.PainShock > 0f, "continuing wound does not retrigger shock");
pulse.Update(56, true, false, false, true, false, -1, -1, 0, healthKnown: false);
float missing = pulse.PainShock;
Check(pulse.WasWounded && missing < shock, "missing health does not invent recovery or re-injury");
pulse.Update(64, true, false, true, true, false, -1, -1, 0);
Check(pulse.PainShock < missing && pulse.LastEvent != HumanEvent.Quiet, "restored sensor does not invent a new wound");
pulse.Update(72, false, false, false, false, true, -1, -1, 0);
pulse.Update(80, false, false, true, false, false, -1, -1, 0);
Check(pulse.PainShock >= .85f, "confirmed recovery followed by newly observed wound retriggers shock");

var panic = new HumanState();
panic.Init(10240, 0);
bool enteredPanic = false;
for (int i = 1; i <= 30; i++)
{
    panic.Update(i * 8, true, false, true, true, false, 1, 1, 3);
    enteredPanic |= panic.Panic;
}
Check(enteredPanic && panic.Fear >= .65f && panic.Panic, "sustained severe fictional distress can cross panic threshold");
Check(!panic.CanChat && panic.RestBias > 25 && panic.LootPenalty > 25,
    "panic reduces optional chatter and looting and increases restful preference");
for (int i = 1; i <= 60; i++)
    panic.Update(240 + i * 8, false, false, false, false, true, 1, 1, 3);
Check(!panic.Panic && panic.Fear < .44f && panic.PainShock == 0f && panic.CanChat,
    "panic resolves with hysteresis after quiet recovery");

var prior = new HumanState();
prior.Init(317, 0);
prior.Update(8, false, false, false, false, true, 1, 1, 3);
var steady = prior;
var disrupted = prior;
steady.Update(16, false, false, false, false, true, 1, 1, 3);
disrupted.Update(16, false, false, false, false, true, 1, 2, 2);
Check(disrupted.Morale < steady.Morale && disrupted.Trust < steady.Trust,
    "observed group disruption lowers morale and trust");
for (int i = 1; i <= 40; i++)
    disrupted.Update(16 + i * 8, false, false, false, false, true, 1, 2, 2);
Check(disrupted.Morale > .30f, "stable quiet group permits morale recovery");

var bored = new HumanState();
bored.Init(317, 0);
float baselineCuriosity = bored.Curiosity;
for (int i = 1; i <= 30; i++)
    bored.Update(i * 8, false, false, false, false, true, -1, -1, 0);
Check(bored.Curiosity > baselineCuriosity && bored.ExplorePenalty < 0,
    "quiet curiosity grows and favors optional exploration");
float beforeArrival = bored.Curiosity;
bored.Note(HumanEvent.RouteArrived, 240);
Check(bored.Curiosity < beforeArrival, "arrival satisfies a part of curiosity");
bored.Update(248, true, false, true, true, false, -1, -1, 0);
Check(bored.Curiosity < beforeArrival && bored.RestBias > 0, "observed distress reduces curiosity");

var habituated = new HumanState();
habituated.Init(317, 0);
for (int i = 1; i <= 40; i++)
    habituated.Update(i * 8, true, false, false, false, false, -1, -1, 0);
Check(habituated.Habituation >= .35f && habituated.Habituation <= .65f && habituated.Stress > 0,
    "habituation has a ceiling and never eliminates pressure");
float priorHabit = habituated.Habituation;
habituated.Update(328, false, false, false, false, true, -1, -1, 0);
Check(habituated.Habituation < priorHabit, "habituation decays after pressure ends");

var same = new HumanState();
var same2 = new HumanState();
var different = new HumanState();
same.Init(317, 0);
same2.Init(317, 0);
different.Init(318, 0);
Check(same.Sensitivity == same2.Sensitivity && same.BaselineCuriosity == same2.BaselineCuriosity &&
    same.Recovery == same2.Recovery && same.BaselineMorale == same2.BaselineMorale,
    "same profile seed yields repeatable traits");
Check(same.BaselineCuriosity != different.BaselineCuriosity || same.Recovery != different.Recovery,
    "distinct profiles express individual temperament");

var summary = new PsychophysiologySummary();
summary.Add(in pulse, false, true);
summary.Add(in panic, true, false);
Check(summary.Samples == 2 && summary.UnknownHealth == 1 && summary.PanicEnds == 1 &&
    summary.ShockHigh == 1 && summary.Summary().Contains("temperament sensitivity="),
    "bounded diagnostic covers state counts, missing data and transitions");
summary = default;
Check(summary.Samples == 0 && summary.PanicEnds == 0, "psychophysiology diagnostic resets with raid");

bool Valid(in HumanState h)
{
    static bool Unit(float v) => float.IsFinite(v) && v >= 0f && v <= 1f;
    return Unit(h.Stress) && Unit(h.Fatigue) && Unit(h.Fear) && Unit(h.PainShock) &&
        Unit(h.Morale) && Unit(h.Curiosity) && Unit(h.Adrenaline) && Unit(h.Habituation) &&
        Unit(h.Confidence) && Unit(h.Trust) && h.RestBias is >= 0 and <= 45 &&
        h.ExplorePenalty is >= -18 and <= 38 && h.LootPenalty is >= 0 and <= 38;
}
Random random = new(799);
bool valid = true;
for (int n = 0; n < 128; n++)
{
    var model = new HumanState();
    model.Init((uint)random.Next(), 0);
    double time = 0;
    for (int i = 0; i < 2048; i++)
    {
        time += random.NextDouble() * 40;
        bool threat = random.Next(4) == 0;
        bool unsure = !threat && random.Next(5) == 0;
        bool wounded = random.Next(10) == 0;
        bool walk = random.Next(2) == 0;
        model.Update(time, threat, unsure, wounded, walk, !walk && !threat && !unsure,
            random.Next(3), random.Next(4), random.Next(5), random.Next(8) != 0);
        valid &= Valid(in model);
    }
}
Check(valid, "262144 randomized independent NPC samples preserve finite bounded state and weights");
var alloc = new HumanState();
alloc.Init(317, 0);
alloc.Update(8, false, false, false, false, true, 1, 1, 2);
long allocationBefore = GC.GetAllocatedBytesForCurrentThread();
for (int i = 2; i < 10002; i++)
    alloc.Update(i * 8, i % 3 == 0, false, false, i % 2 == 0, i % 2 != 0, 1, 1, 2);
long allocated = GC.GetAllocatedBytesForCurrentThread() - allocationBefore;
Check(allocated == 0, $"10000 pure state observations allocate no managed bytes ({allocated})");

// Golden results from the 2.3.3 algorithm, generated independently of the new helper.
Check(ProfileRandom.Seed("") == 2166136261u, "empty profile deterministic hash");
Check(ProfileRandom.Seed("abc") == 440920331u, "profile hash golden value");
Check(ProfileRandom.Temperament("abc") == 3, "temperament preserves raw-hash mapping");
uint rng = 0;
Check(ProfileRandom.Next(ref rng, 100) == 69 && rng == 270369u, "zero state first golden RNG sample");
Check(ProfileRandom.Next(ref rng, 100) == 89 && rng == 67634689u, "second golden RNG sample");
Check(ProfileRandom.Next(ref rng, 100) == 61 && rng == 2647435461u, "third golden RNG sample");
uint firstSequence = ProfileRandom.Seed("profile-a");
uint secondSequence = firstSequence;
uint independent = ProfileRandom.Seed("profile-b");
bool sameSequence = true;
for (int i = 0; i < 8192; i++)
{
    int maximum = i % 97 + 1;
    int value = ProfileRandom.Next(ref firstSequence, maximum);
    ProfileRandom.Next(ref independent, maximum);
    sameSequence &= value == ProfileRandom.Next(ref secondSequence, maximum) && firstSequence == secondSequence && value >= 0 && value < maximum;
}
Check(sameSequence, "8192 independent seeded steps preserve sequence and bounds");
Check(ProfileRandom.PersonaIndex("profile-a", 7) == 6, "stable per-profile persona mapping");
Check(HistogramStatistics.Percentile(new[] { 0, 0, 0 }, 0, .95, 1) == 0, "empty histogram percentile");
Check(HistogramStatistics.Percentile(new[] { 0, 2, 3, 5 }, 10, .50, 1) == 2, "histogram median boundary");
Check(HistogramStatistics.Percentile(new[] { 0, 2, 3, 5 }, 10, .95, 1) == 3, "upper percentile boundary");
Check(Math.Abs(HistogramStatistics.Percentile(new[] { 0, 2, 3, 5 }, 10, .95, .1) - .3) < 1e-12, "histogram tick-bin unit conversion");
Check(HistogramStatistics.Percentile(new[] { 0, 1, 0 }, 4, .99, 1) == 2, "incomplete histogram keeps existing fallback");
Console.WriteLine($"PASS {count} scheduling, human-state and pure utility tests. Simulated roster, not actual Unity or FPS.");
