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
// 2.5 isolated policy tests. No Unity runtime or native NPC behavior is exercised.
var curious = new JourneyTraits(.95f, .1f, .6f, .1f);
var cautious = new JourneyTraits(.2f, .95f, .2f, .65f);
var greedy = new JourneyTraits(.45f, .25f, .95f, .1f);
Check(JourneyPolicy.Classify(curious, .7f, 20, false) == PoiChoice.Visit, "curious NPC visits novel POI");
Check(JourneyPolicy.Classify(cautious, .2f, 30, false) == PoiChoice.Avoid, "cautious tired NPC avoids low-interest distant POI");
Check(JourneyPolicy.Classify(cautious, .6f, 14, false) == PoiChoice.Bypass, "intermediate POI is bypassed");
Check(JourneyPolicy.PoiScore(greedy, .9f, 12, false) > JourneyPolicy.PoiScore(greedy, .1f, 12, false), "value influences scavenger preference");
Check(JourneyPolicy.PoiScore(curious, .7f, 20, false) > JourneyPolicy.PoiScore(curious, .7f, 20, true), "recent visits reduce attraction");
Check(JourneyPolicy.Classify(curious, .7f, float.NaN, false) == PoiChoice.Avoid, "unknown distance rejected");
Check(JourneyPolicy.Intent(1, 1, .95f, .8f, 3600, 3600, true, false, 1e6) == JourneyIntent.Explore, "one valuable find cannot trigger optional exit");
Check(JourneyPolicy.Intent(3, 1, .95f, .7f, 700, 3600, true, false) == JourneyIntent.Explore, "multiple items at one location insufficient");
Check(JourneyPolicy.Intent(3, 2, .8f, .7f, 100, 3600, true, false) == JourneyIntent.Explore, "early supplementary exit deferred");
Check(JourneyPolicy.Intent(3, 2, .8f, .2f, 600, 3600, true, false) == JourneyIntent.ConsiderExit, "full inventory after multiple destinations");
Check(JourneyPolicy.Intent(3, 2, .2f, .2f, 600, 3600, true, false, 300000, 250000) == JourneyIntent.ConsiderExit, "collected value matters after full minimum journey");
Check(JourneyPolicy.Intent(8, 4, .9f, .8f, 1200, 3600, false, false) == JourneyIntent.Explore, "native exit not authorized");
Check(JourneyPolicy.Intent(1, 1, .1f, .2f, 7000, 200, true, false) == JourneyIntent.ConsiderExit, "native late raid exit suggestion remains possible");
Check(JourneyPolicy.Intent(0, 0, 0, .4f, 90, 3600, true, true) == JourneyIntent.ConsiderExit, "native wounded exit not delayed by loot target");
var journey = new JourneyMemory();
journey.Visit(1); journey.Visit(1); journey.Visit(2); journey.Acquire(3, 45000);
Check(journey.DistinctDestinations == 2 && journey.Acquisitions == 3 && journey.CollectedValue == 45000, "arrival and inventory evidence separate and deduplicated");
for (int j = 3; j < 80; j++) journey.Visit(j);
Check(!journey.Visited(1) && journey.Visited(79) && journey.DistinctDestinations == 16, "bounded recent POI memory");
journey.Acquire(-5, 1e8); journey.Acquire(1, double.NaN);
Check(journey.Acquisitions == 4 && journey.CollectedValue == 45000, "invalid acquisition inputs cannot alter value");
var replacement = new ReplacementBudget();
Check(replacement.CanRequest(0, 6000, 20, 21, true, false), "free native capacity allows one replacement request");
Check(!replacement.CanRequest(0, 6000, 21, 21, true, false), "native population maximum enforced");
Check(!replacement.CanRequest(0, 6000, 20, 21, false, false), "native spawn disabled respected");
Check(!replacement.CanRequest(0, 6000, 20, 21, true, true), "pending native spawn prevents overlap");
Check(!replacement.CanRequest(0, 200, 20, 21, true, false), "no extra late-raid waves");
Check(!replacement.CanRequest(0, -1, 20, 21, true, false), "unknown raid time fails closed");
replacement.RecordRequest(0);
Check(!replacement.CanRequest(89, 6000, 20, 21, true, false) && replacement.CanRequest(90, 6000, 20, 21, true, false), "replacement cooldown");
for (int j = 1; j < ReplacementBudget.Limit; j++) replacement.RecordRequest(j * 90);
Check(!replacement.CanRequest(6000, 6000, 0, 21, true, false), "per-raid replacement limit");
Check(JourneyPolicy.TryNarrowSearch(144, 4, out float narrowed) && narrowed == 64, "local preference remains inside native search radius");
Check(!JourneyPolicy.TryNarrowSearch(144, 7, out _), "cannot shift beyond half native radius");
Check(!JourneyPolicy.TryNarrowSearch(400, 9, out _), "absolute shift cap");
Check(!JourneyPolicy.TryNarrowSearch(144, 0, out _), "unchanged origin requires no override");
Check(!JourneyPolicy.TryNarrowSearch(float.NaN, 2, out _), "invalid native radius fails closed");
Check(!JourneyPolicy.TryNarrowSearch(144, float.NaN, out _), "invalid shift fails closed");
Check(!JourneyPolicy.TryNarrowSearch(9, 1, out _), "tiny native query remains intact");
var personalMemory = new JourneyMemory();
personalMemory.Visit(3);
personalMemory.Visit(4);
Check(personalMemory.RewardingLocations == 0, "a visit is not a rewarding location");
personalMemory.RecordRewardingLocation(3);
personalMemory.RecordRewardingLocation(3);
Check(personalMemory.RewardingLocations == 1, "same rewarding location counts once");
personalMemory.RecordRewardingLocation(99);
Check(personalMemory.RewardingLocations == 1, "unvisited location cannot count");
personalMemory.RecordRewardingLocation(4);
Check(personalMemory.RewardingLocations == 2, "two distinct observed rewarding locations");
personalMemory.DeferPreference(4, 20);
Check(personalMemory.IsDeferred(4, 109) && !personalMemory.IsDeferred(4, 110), "individual preference retry expires");
Check(!personalMemory.IsDeferred(3, 21), "retry memory changes only selected location");
for (int j = 0; j < 80; j++) personalMemory.DeferPreference(100 + j, 100 + j);
Check(!personalMemory.IsDeferred(100, 180) && personalMemory.IsDeferred(179, 180), "retry memory is bounded");
Check(JourneyPolicy.Intent(4, 1, .9f, .8f, 600, 900, true, false) != JourneyIntent.ConsiderExit, "one rewarding location does not justify optional early exit");
Check(JourneyPolicy.TryPointKey(0, out int firstPointKey) && firstPointKey == 1000000, "native loot point key separate from cluster");
Check(JourneyPolicy.TryPointKey(500000, out int finalPointKey) && finalPointKey == 1500000, "maximum point ID qualified");
Check(!JourneyPolicy.TryPointKey(-1, out _) && !JourneyPolicy.TryPointKey(500001, out _), "invalid point IDs rejected");
Check(JourneyPolicy.IsLocalPoint(4, 1.5f, 6), "local candidate accepted");
Check(!JourneyPolicy.IsLocalPoint(4, 2.01f, 6), "other floor rejected");
Check(!JourneyPolicy.IsLocalPoint(6.1f, 0, 6) && !JourneyPolicy.IsLocalPoint(.1f, 0, 6), "out of radius or negligible shift rejected");
Check(!JourneyPolicy.IsLocalPoint(float.NaN, 0, 6) && !JourneyPolicy.IsLocalPoint(4, float.NaN, 6), "nonfinite local point rejected");
Check(!JourneyPolicy.IsLocalPoint(4, 0, 9), "global search remains bounded");
var familiarTraits = new JourneyTraits(.5f, .5f, .5f, .2f);
Check(JourneyPolicy.ClassifyPoint(familiarTraits, .4f, 4, false, true, true) == PoiChoice.Visit, "new point inside assigned familiar cluster remains interesting");
Check(JourneyPolicy.ClassifyPoint(familiarTraits, .4f, 4, true, true, true) != PoiChoice.Visit, "actual repeat point retains penalty");
Check(JourneyPolicy.ClassifyPoint(familiarTraits, .4f, 4, false, true, false) == PoiChoice.Visit, "familiar area small novelty cost only");
Check(JourneyPolicy.PointScore(familiarTraits, .4f, 4, false, false, false) > JourneyPolicy.PointScore(familiarTraits, .4f, 4, false, true, false), "unassigned familiar area slightly less novel");
Check(JourneyPolicy.ClassifyPoint(new JourneyTraits(.1f, .9f, .1f, .9f), .05f, 8, false, true, true) != PoiChoice.Visit, "tired cautious NPC can still avoid low-interest new point");
Check(JourneyPolicy.ClassifyPoint(familiarTraits, .4f, float.NaN, false, true, true) == PoiChoice.Avoid, "invalid candidate fails closed");
var separateMemory = new JourneyMemory();
separateMemory.Visit(42);
Check(!separateMemory.PointObserved(1000001), "cluster visit does not mark individual point");
Check(separateMemory.ObservePoint(1000001) && separateMemory.PointObserved(1000001), "actual point observation recorded");
Check(!separateMemory.ObservePoint(1000001), "point observation deduplicated");
Check(separateMemory.DistinctDestinations == 1 && separateMemory.RewardingLocations == 0, "point observation cannot inflate journey destination evidence");
Check(!separateMemory.ObservePoint(42) && !separateMemory.ObservePoint(1500001), "point memory rejects invalid keys");
for (int k = 1000002; k <= 1000034; k++) separateMemory.ObservePoint(k);
Check(!separateMemory.PointObserved(1000001) && separateMemory.PointObserved(1000034), "point visit memory stays bounded");
Check(JourneyPolicy.CompletedReservation(true, true, false, false, true, 12, 3), "completed quiet cluster treated separately from active task");
Check(!JourneyPolicy.CompletedReservation(true, false, false, false, true, 90, 3), "unfinished cluster remains reserved");
Check(!JourneyPolicy.CompletedReservation(true, true, true, false, true, 90, 3), "cached individual loot point wins");
Check(!JourneyPolicy.CompletedReservation(true, true, false, true, true, 90, 3), "actual loot interaction wins");
Check(!JourneyPolicy.CompletedReservation(false, true, false, false, true, 90, 3), "missing cluster cannot be completed");
Check(!JourneyPolicy.CompletedReservation(true, true, false, false, false, 90, 3), "native completion needs independent quiet proof");
Check(!JourneyPolicy.CompletedReservation(true, true, false, false, true, 11.9, 3), "recent completion not yet stable");
Check(!JourneyPolicy.CompletedReservation(true, true, false, false, true, 90, 18.1), "stale observation rejected");
Check(!JourneyPolicy.CompletedReservation(true, true, false, false, true, double.NaN, 3), "invalid dwell rejected");
Check(!JourneyPolicy.CompletedReservation(true, true, false, false, true, 90, -1), "future sample rejected");
Check(JourneyPolicy.CanPreferAssignedPoint(3, 3), "next native point in same assignment");
Check(!JourneyPolicy.CanPreferAssignedPoint(3, 4), "no cross-cluster preference");
Check(!JourneyPolicy.CanPreferAssignedPoint(-1, -1), "unknown cluster rejected");
Check(JourneyPolicy.CanLeadJourney(1, false, false, false, false, false), "ordinary solo search remains eligible");
Check(!JourneyPolicy.CanLeadJourney(3, true, true, true, true, true), "native follower never becomes journey leader");
Check(JourneyPolicy.CanLeadJourney(3, false, true, true, true, false), "native leader takes priority over advisory choice");
Check(!JourneyPolicy.CanLeadJourney(3, false, true, false, true, true), "advisory choice cannot override native leader");
Check(JourneyPolicy.CanLeadJourney(3, false, false, false, true, true), "valid advisory leader when native leader absent");
Check(!JourneyPolicy.CanLeadJourney(3, false, false, false, false, true), "stale advisory roster cannot authorize group");
Check(!JourneyPolicy.CanLeadJourney(3, false, false, false, true, false), "ordinary group member cannot redirect");
Check(!JourneyPolicy.CanLeadJourney(9, false, true, true, true, true), "group size bounded");
Check(SearchEvidence.Classify(true, 1000001, -1) == NativeLootOutcome.Skipped, "native skipped call does not prove rejection");
Check(SearchEvidence.Classify(false, 1000001, -1) == NativeLootOutcome.NoCache, "native search returned no cache");
Check(SearchEvidence.Classify(false, 1000001, 1000002) == NativeLootOutcome.DifferentCache, "native selected other point");
Check(SearchEvidence.Classify(false, 1000001, 1000001) == NativeLootOutcome.PreferredCache, "native preferred cache");
Check(SearchEvidence.Classify(true, 1000001, 1000001) == NativeLootOutcome.PreferredCache, "actual matching cache takes priority");
Check(SearchEvidence.WithinWindow(20, 45), "bounded delayed evidence window");
Check(!SearchEvidence.WithinWindow(45, 45) && !SearchEvidence.WithinWindow(46, 45), "expired evidence excluded");
Check(!SearchEvidence.WithinWindow(double.NaN, 45) && !SearchEvidence.WithinWindow(0, double.PositiveInfinity), "invalid evidence times rejected");
Check(SearchEvidence.LeaveTimeIsUnavailable(float.MaxValue), "max float exit timer separated from finite ordinary values");
Check(SearchEvidence.LeaveTimeIsUnavailable(float.NaN) && !SearchEvidence.LeaveTimeIsUnavailable(120), "unavailable and ordinary native timer separated");
Check(SearchEvidence.CanProbeExit(30, 30, 0, 24), "physical exit probe allowed at global interval");
Check(!SearchEvidence.CanProbeExit(29.9, 30, 0, 24), "probe cooldown respected");
Check(!SearchEvidence.CanProbeExit(3000, 30, 24, 24), "raid probe cap");
Check(!SearchEvidence.CanProbeExit(double.NaN, 30, 1, 24) && !SearchEvidence.CanProbeExit(30, double.NaN, 1, 24), "invalid probe timing rejected");
Check(!SearchEvidence.CanProbeExit(30, -1, 1, 24) && !SearchEvidence.CanProbeExit(30, 0, -1, 24), "invalid probe state rejected");
Check(SearchEvidence.HasQuietApproachWindow(10, 39, 40), "independent approach requires stable thirty-second proof");
Check(!SearchEvidence.HasQuietApproachWindow(10, 39, 39.9), "short dwell cannot authorize independent approach");
Check(!SearchEvidence.HasQuietApproachWindow(10, 20, 40), "stale quiet sample");
Check(!SearchEvidence.HasQuietApproachWindow(10, 41, 40), "future quiet sample");
Check(!SearchEvidence.HasQuietApproachWindow(0, 40, 40), "missing quiet history");
Check(SearchEvidence.CanApproachReservation(true, 5, true, true), "quiet assigned cluster can retain its original objective");
Check(!SearchEvidence.CanApproachReservation(true, 5, true, false), "unverified active reservation never overwritten");
Check(!SearchEvidence.CanApproachReservation(false, -1, true, true), "unknown cluster flag blocks independent approach");
Check(SearchEvidence.CanApproachReservation(false, -1, false, false), "absence of reservation permits independent candidate search");
// Regression: the activity sample may be captured microseconds AFTER
// the enclosing world tick. The decision uses the clock after observation.
double enclosingTick = 40.0, activityStamp = 40.00001, decisionStamp = 40.00002;
Check(!SearchEvidence.HasQuietApproachWindow(10, activityStamp, enclosingTick),
    "earlier sweep clock correctly rejects later quiet sample");
Check(SearchEvidence.HasQuietApproachWindow(10, activityStamp, decisionStamp),
    "post-observation clock admits actual current quiet proof without weakening gate");
Check(!SearchEvidence.HasQuietApproachWindow(10, activityStamp, 59),
    "fresh clock still rejects an actually stale quiet sample");
Check(JourneyPolicy.CanReadAssignedPoints(7, 7, true, false, 40, 40), "verified assigned point list");
Check(!JourneyPolicy.CanReadAssignedPoints(7, 8, true, false, 40, 40), "different cluster list rejected");
Check(!JourneyPolicy.CanReadAssignedPoints(7, 7, false, false, 40, 40), "uninitialized list rejected");
Check(!JourneyPolicy.CanReadAssignedPoints(7, 7, true, true, 40, 40), "completed list rejected");
Check(!JourneyPolicy.CanReadAssignedPoints(7, 7, true, false, 40, 39), "inconsistent list rejected");
Check(!JourneyPolicy.CanReadAssignedPoints(7, 7, true, false, 0, 0), "empty list rejected");
Check(JourneyPolicy.RotatingPointIndex(38, 4, 40) == 2, "bounded slice wraps");
Check(JourneyPolicy.RotatingPointIndex(int.MaxValue, 23, 40) >= 0, "rotation avoids integer overflow");
Check(JourneyPolicy.RotatingPointIndex(0, 0, 0) == -1, "empty list never indexed");
Check(JourneyPolicy.RotatingPointIndex(0, -1, 40) == -1, "invalid negative sample rejected");
// Preview 2: matching native simulated identities, one independent choice,
// and stock run eligibility. These are pure tests, not in-game evidence.
Check(GameSoundPolicy.SameSource("pmc1", true, "pmc1", true, "scav1"), "NPC to NPC receipt matches");
Check(GameSoundPolicy.SameSource("human", false, "human", false, "scav1"), "player to NPC receipt matches");
Check(!GameSoundPolicy.SameSource("pmc1", true, "pmc2", true, "scav1"), "different NPCs never share a sound receipt");
Check(!GameSoundPolicy.SameSource("pmc1", true, "pmc1", false, "scav1"), "source kind must match");
Check(!GameSoundPolicy.SameSource("npc", true, "npc", true, "npc"), "self sound ignored");
Check(!GameSoundPolicy.SameSource("", true, "", true, "npc"), "missing identity rejected");
Check(!GameSoundPolicy.SameSource("npc", true, "npc", true, ""), "missing listener rejected");
Check(GameSoundPolicy.IsKnownOpponent("npc", "npc"), "native current opponent accepted");
Check(!GameSoundPolicy.IsKnownOpponent("npc", "other"), "no hostility invented");
Check(!GameSoundPolicy.IsKnownOpponent("npc", null), "no automatic new target");
Check(GameSoundPolicy.ChooseResponse(.7f, .2f, .1f, 0) == SoundChoice.ResumeNative, "individual permits reconsideration");
Check(GameSoundPolicy.ChooseResponse(.7f, .2f, .1f, 99) == SoundChoice.Observe, "same character can also refrain");
Check(GameSoundPolicy.ChooseResponse(.9f, .8f, .1f, 0) == SoundChoice.Observe, "caution vetoes optional reconsideration");
Check(GameSoundPolicy.ChooseResponse(.9f, .1f, .9f, 0) == SoundChoice.Observe, "fatigue vetoes optional reconsideration");
Check(GameSoundPolicy.ChooseResponse(float.NaN, .1f, .1f, 0) == SoundChoice.Observe, "unknown traits fail closed");
Check(GameSoundPolicy.ChooseResponse(.9f, .1f, .1f, -1) == SoundChoice.Observe, "invalid random input rejected");
Check(GameSoundPolicy.MayReleaseOwnHold(true, true, true, true, true, true, true), "bounded release of own hold allowed");
for (int veto = 0; veto < 7; veto++)
{
    var f = new bool[] { true, true, true, true, true, true, true };
    f[veto] = false;
    Check(!GameSoundPolicy.MayReleaseOwnHold(f[0], f[1], f[2], f[3], f[4], f[5], f[6]), "own hold guard " + veto);
}
Check(NativePacePolicy.MayRequestRun(true, true, true, true, false, true, true, false, false), "stock run can receive one native request");
for (int veto = 0; veto < 9; veto++)
{
    var f = new bool[] { true, true, true, true, false, true, true, false, false };
    f[veto] = !f[veto];
    Check(!NativePacePolicy.MayRequestRun(f[0], f[1], f[2], f[3], f[4], f[5], f[6], f[7], f[8]), "native run guard " + veto);
}

Check(GameSoundPolicy.Classify("Reload_MagIn") == GameSoundKind.Reload, "explicit reload sound name");
Check(GameSoundPolicy.Classify("medkit_use") == GameSoundKind.Medical, "explicit medical sound name");
Check(GameSoundPolicy.Classify("footstep") == GameSoundKind.None, "generic noise not a medical or reload cue");
Check(GameSoundPolicy.Classify("medkit_reload") == GameSoundKind.None, "ambiguous sound rejected");
Check(GameSoundPolicy.Classify(null) == GameSoundKind.None, "unknown sound rejected");
Check(GameSoundPolicy.MatchesNativeReceipt(10, 10.5, 1), "nearby native receipt correlation");
Check(!GameSoundPolicy.MatchesNativeReceipt(10, 11, 1), "unrelated time rejected");
Check(!GameSoundPolicy.MatchesNativeReceipt(10, 10.5, 3), "unrelated position rejected");
Check(GameSoundPolicy.ProbeRadius(30, 1f, 1f) == 8f, "bounded supplemental game hearing");
Check(GameSoundPolicy.ProbeRadius(8, 0.5f, 1f) == 4f, "actual volume constrains probe");
Check(GameSoundPolicy.ProbeRadius(30, 1f, 0f) == 0f, "nonspatial audio cannot trigger probe");
Check(GameSoundPolicy.ProbeRadius(30, float.NaN, 1f) == 0f, "invalid audio rejected");
Check(GameSoundPolicy.Attention(.8f, .2f, .2f) == SoundAttention.Curious, "curious individual");
Check(GameSoundPolicy.Attention(.8f, .8f, .2f) == SoundAttention.Cautious, "cautious individual");
Check(GameSoundPolicy.Attention(.8f, .2f, .9f) == SoundAttention.Brief, "tired individual brief response");
Check(GameSoundPolicy.Attention(float.NaN, .2f, .2f) == SoundAttention.None, "invalid traits rejected");
Check(GameSoundPolicy.AttentionSeconds(SoundAttention.Cautious) > GameSoundPolicy.AttentionSeconds(SoundAttention.Brief), "different bounded attention durations");
Check(GameSoundPolicy.ReplyDelay(1, .2f) != GameSoundPolicy.ReplyDelay(4, .8f), "individual reply timing");
Check(GameSoundPolicy.PeerScore(.8f, 4) > GameSoundPolicy.PeerScore(.4f, 4), "trust differentiates known group peers");
Check(double.IsNegativeInfinity(GameSoundPolicy.PeerScore(.9f, 145)), "distant peer rejected");
var mapIndex = new AssignedPoiIndex();
Check(mapIndex.TryAdd(17, new PoiLocator(false, 0, 170)), "native locator indexed");
Check(mapIndex.TryAdd(18, new PoiLocator(true, 0, 171)), "another assignment indexed separately");
Check(mapIndex.ForCluster(17)?.Count == 1 && mapIndex.ForCluster(17)?[0].PointId == 170, "exact assignment lookup only");
Check(mapIndex.ForCluster(19) == null, "unknown assignment has no candidates");
Check(!mapIndex.TryAdd(17, new PoiLocator(true, 99, 170)), "duplicate point cannot consume index");
Check(!mapIndex.TryAdd(-1, new PoiLocator(false, 0, 170)), "invalid assignment not indexed");
Check(!mapIndex.TryAdd(17, new PoiLocator(false, -1, 172)), "invalid index rejected");
for (int i = 0; i < 80; i++) mapIndex.TryAdd(17, new PoiLocator(false, i + 1, 1000 + i));
Check(mapIndex.ForCluster(17)?.Count == AssignedPoiIndex.MaximumPerCluster, "per-assignment index bounded");
mapIndex.Clear();
for (int i = 0; i < AssignedPoiIndex.MaximumPoints + 15; i++)
    mapIndex.TryAdd(i, new PoiLocator(false, i, i));
Check(mapIndex.Count == AssignedPoiIndex.MaximumPoints, "global locator capacity bounded");
mapIndex.Clear();
Check(mapIndex.Count == 0 && mapIndex.ClusterCount == 0 && mapIndex.ForCluster(17) == null, "raid or list identity reset clears locators");
Check(JourneyPolicy.IsApproachPoint(16, 1.8f, false), "solo route can explore nearby adjacent voxel");
Check(!JourneyPolicy.IsApproachPoint(16.1f, 0, false), "solo route remains local");
Check(JourneyPolicy.IsApproachPoint(8, 0, true), "group leader stays close");
Check(!JourneyPolicy.IsApproachPoint(8.1f, 0, true), "group leader never exceeds shorter radius");
Check(!JourneyPolicy.IsApproachPoint(5, 1.81f, false), "adjacent voxel does not permit other-floor goal");
Check(!JourneyPolicy.IsApproachPoint(2.9f, 0, false) && !JourneyPolicy.IsApproachPoint(float.NaN, 0, false), "tiny or invalid approach rejected");
Check(JourneyPolicy.GroupApproachDistance(100, 196), "group approach keeps existing formation within bounds");
Check(!JourneyPolicy.GroupApproachDistance(101, 100) && !JourneyPolicy.GroupApproachDistance(25, 197), "separated member blocks approach");
Check(!JourneyPolicy.GroupApproachDistance(float.NaN, 0) && !JourneyPolicy.GroupApproachDistance(-1, 0), "invalid group geometry fails closed");
Check(ReleaseFeatures.ExperimentalJourneys, "private preview retains opt-in native loot evidence");
Check(!ReleaseFeatures.ExperimentalIndependentPoi, "independent routes remain disabled for this preview");
Check(!ReleaseFeatures.ExperimentalPopulation, "release has no supplementary replacement waves");
Check(!ReleaseFeatures.SupplementalObjectives, "release leaves loot and exit search to native SPT");
Check(!ReleaseFeatures.SupplementalHearingQueries, "unverified supplemental hearing query disabled");
Check(!ReleaseFeatures.AudioAttentionDefault, "retired action-audio attention off by default");
// Preview 6 independent graph search and virtual native-hearing cue gates.
CoreRouteNode n1 = new(1, 0, 0, 0), n2 = new(2, 1, 0, 0), n3 = new(3, 2, 0, 0), n4 = new(4, 1, 0, 4), n5 = new(5, 3, 0, 0);
CoreRouteSearch RunCore(CoreRouteSearch search, Dictionary<int, CoreRouteNode[]> arcs, bool missing = false)
{
    for (int step = 0; step < 1000 && search.Result == CoreRouteResult.Searching; step++)
    {
        if (!search.BeginNext(out var n)) continue;
        if (arcs.TryGetValue(n.Id, out var next)) foreach (var v in next) search.AddNeighbor(v);
        else if (missing) search.MissingEdge();
        search.EndNode();
    }
    return search;
}
var g = new Dictionary<int, CoreRouteNode[]> { [1] = new[] { n4, n2 }, [2] = new[] { n1, n3 }, [3] = new[] { n5 }, [4] = new[] { n5 } };
var shortRoute = RunCore(new CoreRouteSearch(n1, n5), g);
Check(shortRoute.Result == CoreRouteResult.Found && shortRoute.Route.Length == 4 && shortRoute.Route[1].Id == 2, "own A star finds shorter authored directed chain");
Check(shortRoute.Route[0].Id == 1 && shortRoute.Route[^1].Id == 5, "route endpoints exact");
var detour = RunCore(new CoreRouteSearch(n1, n5), new() { [1] = new[] { n4 }, [4] = new[] { n5 } });
Check(detour.Result == CoreRouteResult.Found && detour.Route[1].Id == 4, "authored detour found when direct link absent");
Check(RunCore(new CoreRouteSearch(n5, n1), g).Result == CoreRouteResult.NoPath, "directed links never treated as bidirectional");
Check(RunCore(new CoreRouteSearch(n1, n5), new(), true).Result == CoreRouteResult.Incomplete, "missing graph evidence distinguished from no path");
Check(RunCore(new CoreRouteSearch(n1, n5, 2, 128, 768), g).Result == CoreRouteResult.Budget, "node cap fails closed");
Check(RunCore(new CoreRouteSearch(n1, n5, 256, 1, 768), g).Result == CoreRouteResult.Budget, "expansion cap fails closed");
Check(RunCore(new CoreRouteSearch(n1, n5, 256, 128, 1), g).Result == CoreRouteResult.Budget, "edge cap fails closed");
Check(RunCore(new CoreRouteSearch(n1, n1), g).Route.Length == 1, "same core valid structural chain");
Check(new CoreRouteSearch(new CoreRouteNode(-1, 0, 0, 0), n5).Result == CoreRouteResult.Incomplete, "invalid core identity rejected");
Check(new CoreRouteSearch(new CoreRouteNode(1, float.NaN, 0, 0), n5).Result == CoreRouteResult.Incomplete, "invalid core position rejected");
Check(RunCore(new CoreRouteSearch(n1, n5), new() { [1] = new[] { new CoreRouteNode(5, 1000, 0, 0) } }).Result == CoreRouteResult.Incomplete, "goal identity with contradictory location rejected");
Check(RunCore(new CoreRouteSearch(n1, n5), new() { [1] = new[] { n2 }, [2] = new[] { n1 } }).Result == CoreRouteResult.NoPath, "cycle terminates without infinite search");
Check(VirtualCuePolicy.MayEmit(true, true, true, GameSoundKind.Reload), "new virtualized NPC action creates a fictional cue");
Check(!VirtualCuePolicy.MayEmit(false, true, true, GameSoundKind.Reload), "unverified source never emits");
Check(!VirtualCuePolicy.MayEmit(true, false, true, GameSoundKind.Reload), "rendered audio retains original path");
Check(!VirtualCuePolicy.MayEmit(true, true, false, GameSoundKind.Reload), "ongoing action does not repeatedly emit");
Check(!VirtualCuePolicy.MayEmit(true, true, true, GameSoundKind.None), "unknown action does not emit");
Check(VirtualCuePolicy.MayMatch(true, true, "npc1", "npc1", "npc2", 10, 10.8, 1), "virtual cue matches actual same-source native heard receipt");
Check(!VirtualCuePolicy.MayMatch(true, false, "npc1", "npc1", "npc2", 10, 10.8, 1), "no native hearing no reaction");
Check(!VirtualCuePolicy.MayMatch(false, true, "npc1", "npc1", "npc2", 10, 10.8, 1), "unknown opponent never invented");
Check(!VirtualCuePolicy.MayMatch(true, true, "npc1", "npc3", "npc2", 10, 10.8, 1), "unrelated heard source rejected");
Check(!VirtualCuePolicy.MayMatch(true, true, "npc1", "npc1", "npc1", 10, 10.8, 1), "self cue rejected");
Check(!VirtualCuePolicy.MayMatch(true, true, "npc1", "npc1", "npc2", 10, 11.3, 1), "stale virtual cue rejected");
Check(!VirtualCuePolicy.MayMatch(true, true, "npc1", "npc1", "npc2", 10, 10.8, 4.1f), "different receipt location rejected");
Check(!VirtualCuePolicy.MayMatch(true, true, "npc1", "npc1", "npc2", double.NaN, 10.8, 1), "nonfinite cue clock rejected");
Check(GeometryStagePolicy.RoleBudgetForIntent(2, false), "diagnostic samples leave reserve for active intention");
Check(!GeometryStagePolicy.RoleBudgetForIntent(3, false) && GeometryStagePolicy.RoleBudgetForIntent(3, true), "last route slot reserved for own departure intention");
Check(!GeometryStagePolicy.RoleBudgetForIntent(4, true), "intent cannot exceed original per role cap");
Check(GraphApproachPolicy.MayArm(true, true, true, true, true), "validated regular trigger chain and current intent can arm optional approach");
for (int veto = 0; veto < 5; veto++) { var v = new[] { true, true, true, true, true }; v[veto] = false; Check(!GraphApproachPolicy.MayArm(v[0], v[1], v[2], v[3], v[4]), "approach arm veto " + veto); }
Check(GraphApproachPolicy.MayRequestWaypoint(true, true, true, true, true, 4), "near quiet free solo NPC may request verified waypoint");
Check(!GraphApproachPolicy.MayRequestWaypoint(true, true, true, true, true, 4.1f), "stale observed origin rejected");
Check(!GraphApproachPolicy.MayRequestWaypoint(true, false, true, true, true, 0), "native group not separated");
Check(!GraphApproachPolicy.MayRequestWaypoint(false, true, true, true, true, 0), "active danger preempts waypoint");
Check(!GraphApproachPolicy.MayRequestWaypoint(true, true, false, true, true, 0), "busy original game task preserved");
Check(!GraphApproachPolicy.MayRequestWaypoint(true, true, true, false, true, 0), "expired autonomous intent rejected");
Check(!GraphApproachPolicy.MayRequestWaypoint(true, true, true, true, false, 0), "recently failed waypoint rejected");

// Preview 5: physical geometry, native graph evidence and own exit intent.
Check(ExitPathEvidencePolicy.PhysicalPresent(true, false), "regular physical point available for geometry diagnostic");
Check(ExitPathEvidencePolicy.PhysicalPresent(false, true), "conditional physical point only eligible for geometry");
Check(!ExitPathEvidencePolicy.PhysicalPresent(false, false), "closed/hidden physical point not probed");
Check(ExitPathEvidencePolicy.IsInside(.01f), "partial corner inside actual collider metric");
Check(!ExitPathEvidencePolicy.IsInside(.011f), "outside collider not treated as actual trigger reach");
Check(!ExitPathEvidencePolicy.IsInside(float.NaN) && !ExitPathEvidencePolicy.IsInside(-1), "invalid trigger distance rejected");
Check(ExitPathEvidencePolicy.DistinctProjection(.25f) && !ExitPathEvidencePolicy.DistinctProjection(.24f), "retry must project to distinct actual target");
Check(ExitPathEvidencePolicy.RetryAvailable(5) && !ExitPathEvidencePolicy.RetryAvailable(6), "six extra geometry attempts cap");
Check(ExitPathEvidencePolicy.VerifiedCore(16, 1.8f, 0), "near same-floor authored core accepted");
Check(!ExitPathEvidencePolicy.VerifiedCore(16, 1.81f, 0), "stacked-floor core rejected");
Check(!ExitPathEvidencePolicy.VerifiedCore(17, 0, 0), "remote group point is not local graph evidence");
Check(!ExitPathEvidencePolicy.VerifiedCore(0, 0, -1), "unknown connection group rejected");
Check(ExitPathEvidencePolicy.CanFormExitIntent(true, true, true, true), "quiet ordinary NPC with sufficient loot forms intention");
Check(!ExitPathEvidencePolicy.CanFormExitIntent(false, true, true, true), "one item or insufficient loot never sets intent");
Check(!ExitPathEvidencePolicy.CanFormExitIntent(true, false, true, true), "unsupported character not assigned intent");
Check(!ExitPathEvidencePolicy.CanFormExitIntent(true, true, false, true), "immediate native danger takes priority");
Check(!ExitPathEvidencePolicy.CanFormExitIntent(true, true, true, false), "unknown native state no intent");
Check(ExitPathEvidencePolicy.CanOfferExitPlanning(true, true, false, false), "active quiet intent with free native state can be considered");
Check(!ExitPathEvidencePolicy.CanOfferExitPlanning(false, true, false, false), "no intention no optional planning");
Check(!ExitPathEvidencePolicy.CanOfferExitPlanning(true, false, false, false), "unknown or unsafe native window no optional planning");
Check(!ExitPathEvidencePolicy.CanOfferExitPlanning(true, true, true, false), "healing/reload remains native priority");
Check(!ExitPathEvidencePolicy.CanOfferExitPlanning(true, true, false, true), "busy native action not interrupted");
Check(MapExitPolicy.ExactSpawnGeometry(4, 4, .0625f), "geometry can be observed independently of entry label");
Check(!MapExitPolicy.ExactSpawnCandidate(4, 4, .0625f, ""), "geometry does not create missing native entry label");

// Preview 4: independent stage budgets and owned native audio evidence.
Check(GeometryStagePolicy.CanAdvance(11, 10.75, 10, 36), "geometry stage can advance after cadence");
Check(!GeometryStagePolicy.CanAdvance(10.5, 10.75, 10, 36), "stage cadence preserved");
Check(!GeometryStagePolicy.CanAdvance(47, 10.75, 10, 36), "stale geometry job expires");
Check(!GeometryStagePolicy.CanAdvance(9, 8, 10, 36), "future geometry job rejected");
Check(!GeometryStagePolicy.CanAdvance(double.NaN, 1, 1, 36), "invalid stage clock rejected");
Check(GeometryStagePolicy.RoleBudget(3) && !GeometryStagePolicy.RoleBudget(4), "4 jobs per role cap");
Check(!GeometryStagePolicy.IsSlow(4) && GeometryStagePolicy.IsSlow(4.01), "stage time boundary");
Check(GeometryStagePolicy.IsSlow(double.NaN), "unknown stage timing fails closed");
Check(!GeometryStagePolicy.StopPathProbes(1) && GeometryStagePolicy.StopPathProbes(2), "two slow paths stop new jobs");
Check(!GeometryStagePolicy.StopGeometry(5) && GeometryStagePolicy.StopGeometry(6), "six slow stages stop geometry");
Check(GeometryStagePolicy.NextIndex(32, 32) == 0 && GeometryStagePolicy.NextIndex(5, 3) == 2, "rotate numeric locators");
Check(GeometryStagePolicy.NextIndex(0, 33) == -1 && GeometryStagePolicy.NextIndex(0, 0) == -1, "map bounds enforced");
Check(!ReleaseFeatures.LegacyExitGridDiagnostics, "old per-frame diagnostics are disabled");
Check(OwnedAudioPolicy.CanUseOwnedPlayback(false, true, .3f, .5f, GameSoundKind.Reload), "early actual playing native cue");
Check(!OwnedAudioPolicy.CanUseOwnedPlayback(true, true, .2f, .5f, GameSoundKind.Reload), "virtualized source not audible proof");
Check(!OwnedAudioPolicy.CanUseOwnedPlayback(false, false, .2f, .5f, GameSoundKind.Reload), "no playback proof rejected");
Check(!OwnedAudioPolicy.CanUseOwnedPlayback(false, true, .31f, .5f, GameSoundKind.Reload), "late playback cannot time-match new cue");
Check(!OwnedAudioPolicy.CanUseOwnedPlayback(false, true, float.NaN, .5f, GameSoundKind.Medical), "invalid clip clock rejected");
Check(!OwnedAudioPolicy.CanUseOwnedPlayback(false, true, .1f, 0, GameSoundKind.Medical), "zero-volume source rejected");
Check(!OwnedAudioPolicy.CanUseOwnedPlayback(false, true, .1f, 1, GameSoundKind.None), "unclassified audio not guessed");
Check(OwnedAudioPolicy.ResolveScope(GameSoundKind.None, GameSoundKind.Reload, true) == GameSoundKind.Reload, "explicit matching point context identifies actual clip");
Check(OwnedAudioPolicy.ResolveScope(GameSoundKind.None, GameSoundKind.Reload, false) == GameSoundKind.None, "different or stale source context ignored");
Check(OwnedAudioPolicy.ResolveScope(GameSoundKind.Medical, GameSoundKind.Reload, true) == GameSoundKind.None, "conflicting explicit events rejected");
Check(OwnedAudioPolicy.ResolveScope(GameSoundKind.Medical, GameSoundKind.None, false) == GameSoundKind.Medical, "direct explicit clip remains valid");

Check(TeamCoordinationPolicy.DeferOptionalGroupGoal(true, true, true, .5f, .1f, .1f), "recent verified group disruption defers only optional goal");
Check(!TeamCoordinationPolicy.DeferOptionalGroupGoal(false, true, true, .5f, .1f, .1f), "unverified roster not interpreted as disruption");
Check(!TeamCoordinationPolicy.DeferOptionalGroupGoal(true, false, true, .5f, .1f, .1f), "missing individual state no invented preference");
Check(!TeamCoordinationPolicy.DeferOptionalGroupGoal(true, true, false, .6f, .1f, .1f), "stable group allowed native optional goal");
Check(TeamCoordinationPolicy.DeferOptionalGroupGoal(true, true, false, .6f, .9f, .1f), "fatigued fictional NPC prefers deferral");
Check(TeamCoordinationPolicy.DeferOptionalGroupGoal(true, true, false, .2f, .1f, .6f), "uncertain strained group defers optional activity");
Check(!TeamCoordinationPolicy.DeferOptionalGroupGoal(true, true, false, float.NaN, .9f, .1f), "invalid trust not used");
Check(TeamCoordinationPolicy.MayReply(true, true, .8f, .1f, .1f, 0), "quiet individual may respond");
Check(!TeamCoordinationPolicy.MayReply(true, true, .8f, .1f, .1f, 99), "quiet individual can remain silent");
Check(!TeamCoordinationPolicy.MayReply(false, true, .8f, .1f, .1f, 0), "busy group does not get added chatter");
Check(!TeamCoordinationPolicy.MayReply(true, false, .8f, .1f, .1f, 0), "unknown person no synthetic dialogue");
Check(!TeamCoordinationPolicy.MayReply(true, true, .8f, .9f, .1f, 0), "fatigue may suppress reply");
Check(!TeamCoordinationPolicy.MayReply(true, true, .8f, .1f, .9f, 0), "stress may suppress reply");

// Preview 3 alternative evidence: exact spawn identity and actual audio proof.
Check(MapExitPolicy.ResolveEntry(null, null, "east", null, out var ownerEntry) == ExitEntryEvidence.Owner && ownerEntry == "east", "native BotOwner entry fallback");
Check(MapExitPolicy.ResolveEntry(null, null, null, "west", out var capturedEntry) == ExitEntryEvidence.CapturedSpawn && capturedEntry == "west", "exact captured spawn fallback");
Check(MapExitPolicy.ResolveEntry("east", "east", "east", "east", out var agreedEntry) == ExitEntryEvidence.Profile && agreedEntry == "east", "all native entry sources agree");
Check(MapExitPolicy.ResolveEntry(null, "east", "west", null, out var conflictEntry) == ExitEntryEvidence.Conflict && conflictEntry == null, "owner conflict rejected");
Check(MapExitPolicy.ResolveEntry("east", null, null, "west", out _) == ExitEntryEvidence.Conflict, "captured conflict rejected");
Check(MapExitPolicy.ResolveEntry(null, "", " ", null, out _) == ExitEntryEvidence.Missing, "empty native entries not invented");
Check(MapExitPolicy.ResolveEntry(new string('x', 129), null, null, null, out _) == ExitEntryEvidence.Missing, "oversize native entry rejected");
Check(MapExitPolicy.ExactSpawnCandidate(4, 4, .0625f, "east"), "tight matching native birth position and core");
Check(!MapExitPolicy.ExactSpawnCandidate(4, 5, 0, "east"), "different native spawn core rejected");
Check(!MapExitPolicy.ExactSpawnCandidate(4, 4, .063f, "east"), "nearby but not matching spawn rejected");
Check(!MapExitPolicy.ExactSpawnCandidate(-1, -1, 0, "east"), "unknown native core rejected");
Check(!MapExitPolicy.ExactSpawnCandidate(4, 4, float.NaN, "east"), "invalid birth position rejected");
Check(!MapExitPolicy.ExactSpawnCandidate(4, 4, 0, ""), "empty spawn label rejected");
Check(GameSoundPolicy.AcceptAlternativePlayback(true, true, true, 4, 1), "actual native playback evidence allowed");
Check(!GameSoundPolicy.AcceptAlternativePlayback(false, true, true, 0, 1), "alternative unknown source rejected");
Check(!GameSoundPolicy.AcceptAlternativePlayback(true, false, true, 0, 1), "unplayed sound rejected");
Check(!GameSoundPolicy.AcceptAlternativePlayback(true, true, false, 0, 1), "nonmatching interaction clip rejected");
Check(!GameSoundPolicy.AcceptAlternativePlayback(true, true, true, 5, 1), "unrelated playback location rejected");
Check(!GameSoundPolicy.AcceptAlternativePlayback(true, true, true, 0, 0), "silent playback rejected");
Check(!GameSoundPolicy.AcceptAlternativePlayback(true, true, true, 0, float.NaN), "unknown playback volume rejected");

Check(MapExitPolicy.SideMatches(NpcExitSide.Scav, NpcExitSide.Scav), "Scav native side match");
Check(MapExitPolicy.SideMatches(NpcExitSide.Usec, NpcExitSide.Usec), "USEC native side match");
Check(MapExitPolicy.SideMatches(NpcExitSide.Bear, NpcExitSide.Bear), "BEAR native side match");
Check(!MapExitPolicy.SideMatches(NpcExitSide.Scav, NpcExitSide.Usec), "PMC exit list never borrowed for Scav");
Check(!MapExitPolicy.SideMatches(NpcExitSide.Unsupported, NpcExitSide.Unsupported), "unverified side rejected");
Check(MapExitPolicy.EntryEvidence("east", "east") == ExitEntryEvidence.Profile, "profile entry takes precedence if verified");
Check(MapExitPolicy.EntryEvidence("", "east") == ExitEntryEvidence.Spawn, "actual native spawn entry fallback");
Check(MapExitPolicy.EntryEvidence("east", "west") == ExitEntryEvidence.Conflict, "inconsistent entry evidence fails closed");
Check(MapExitPolicy.EntryEvidence(null, null) == ExitEntryEvidence.Missing, "missing entry not invented");
Check(!MapExitPolicy.LootReady(1, 1, .95f, 900000, .5f, 800, 1200), "single valuable item cannot trigger optional departure");
Check(!MapExitPolicy.LootReady(8, 1, .95f, 900000, .5f, 800, 1200), "one rewarding place insufficient");
Check(!MapExitPolicy.LootReady(8, 3, .95f, 900000, .5f, 200, 1200), "early optional departure deferred");
Check(MapExitPolicy.LootReady(6, 2, .5f, 100000, .5f, 800, 1200), "sufficient finds at several places");
Check(!MapExitPolicy.LootReady(5, 2, .5f, 100000, .9f, 800, 1200), "greedy NPC may prefer additional loot");
Check(!MapExitPolicy.LootReady(6, 2, .5f, 100000, .5f, double.NaN, 1200), "invalid elapsed rejected");
Check(MapExitPolicy.Score(270, new JourneyTraits(1, 0, .5f, 0), 1) > MapExitPolicy.Score(40, new JourneyTraits(1, 0, .5f, 0), 0), "farther authored exit can outrank nearest");
Check(MapExitPolicy.Score(270, new JourneyTraits(0, 1, .5f, 1), 1) < MapExitPolicy.Score(40, new JourneyTraits(0, 1, .5f, 1), 0), "cautious tired character prefers shorter route");
Check(double.IsFinite(MapExitPolicy.Score(3000, new JourneyTraits(.5f, .5f, .5f, .5f), .5)), "no arbitrary radial cutoff");
Check(double.IsNegativeInfinity(MapExitPolicy.Score(float.NaN, new JourneyTraits(.5f, .5f, .5f, .5f), .5)), "invalid location rejected");
Check(MapExitPolicy.RankedIndex(2, 3) == 2 && MapExitPolicy.RankedIndex(3, 3) == 0, "all available ranked exits rotate");
Check(MapExitPolicy.RankedIndex(1, 1) == 0 && MapExitPolicy.RankedIndex(0, 0) == -1, "do not invent missing alternatives");
Check(!MapExitPolicy.RoleBudgetAvailable(NpcExitSide.Usec, 1, 8, 0), "per-role cap eight");
Check(MapExitPolicy.RoleBudgetAvailable(NpcExitSide.Bear, 8, 8, 0), "budget reserved for BEAR");
Check(MapExitPolicy.RoleBudgetAvailable(NpcExitSide.Scav, 0, 8, 8), "budget reserved for Scavs");
Check(!MapExitPolicy.RoleBudgetAvailable(NpcExitSide.Unsupported, 0, 0, 0), "unsupported role no probe");
// Preview 7: cached navigation remains separate from actual intent and native exit permission.
Check(GraphApproachPolicy.MayCache(true, true, true, true), "regular verified route may wait for quiet intent");
Check(!GraphApproachPolicy.MayCache(false, true, true, true), "partial graph cannot be cached for approach");
Check(!GraphApproachPolicy.MayCache(true, false, true, true), "conditional point cannot be cached");
Check(!GraphApproachPolicy.MayCache(true, true, false, true), "different identity cannot reuse route");
Check(!GraphApproachPolicy.MayCache(true, true, true, false), "cache cap preserved");
Check(GraphApproachPolicy.CanRejoin(4, 1.2f), "near previously verified waypoint");
Check(!GraphApproachPolicy.CanRejoin(4.01f, 0), "unproved distant rejoin");
Check(!GraphApproachPolicy.CanRejoin(1, 1.3f), "different floor not joined");
Check(!GraphApproachPolicy.CanRejoin(float.NaN, 0), "invalid waypoint distance rejected");
Check(GraphApproachPolicy.CanProbeConnector(400, 1.5f), "short connector may be independently verified");
Check(!GraphApproachPolicy.CanProbeConnector(401, 0), "long rejoin does not probe");
Check(!GraphApproachPolicy.CanProbeConnector(100, 1.6f), "connector floor mismatch rejected");
Check(!GraphApproachPolicy.CanProbeConnector(1, 0), "near waypoint should rejoin not probe");
Check(GraphApproachPolicy.AllowDirectProbe(6400), "bounded direct geometry diagnostic allowed");
Check(!GraphApproachPolicy.AllowDirectProbe(6401), "long direct query avoided");
Check(!GraphApproachPolicy.AllowDirectProbe(float.NaN), "unknown direct geometry rejected");
Check(GraphApproachPolicy.MayRequestConnectedWaypoint(true, true, true, true, 100), "fresh verified connector can replace stale origin");
Check(!GraphApproachPolicy.MayRequestConnectedWaypoint(true, true, true, false, 100), "stale origin without complete connector rejected");
Check(!GraphApproachPolicy.MayRequestConnectedWaypoint(false, true, true, true, 0), "travel requires active intention even with path");
Check(!GraphApproachPolicy.MayRequestConnectedWaypoint(true, false, true, true, 0), "busy native task preempts our connector");
Check(!GraphApproachPolicy.MayRequestConnectedWaypoint(true, true, false, true, 0), "recently rejected target remains blocked");
Check(!VirtualCuePolicy.ReceiptMature(10.24, 10), "actual audio priority grace");
Check(VirtualCuePolicy.ReceiptMature(10.71, 10), "receipt ready after native playback window");
Check(!VirtualCuePolicy.ReceiptMature(10.4, 10), "delayed real playback gets full original window");
Check(VirtualCuePolicy.ReceiptMature(12, 10), "bounded receipt lifetime inclusive");
Check(!VirtualCuePolicy.ReceiptMature(12.01, 10), "expired buffered receipt");
Check(!VirtualCuePolicy.ReceiptMature(9, 10), "future receipt rejected");
Check(!VirtualCuePolicy.ReceiptMature(double.NaN, 10), "invalid time rejected");

// Preview 8: geometry is not personal permission; a stale/aborted
// generation cannot be accepted as completion of the current native request.
Check(GraphApproachPolicy.MayUsePersonalExit(ExitPermission.Eligible, true, true), "personally eligible regular point and fresh intent");
Check(!GraphApproachPolicy.MayUsePersonalExit(ExitPermission.Unknown, true, true), "unknown eligibility is not permission");
Check(!GraphApproachPolicy.MayUsePersonalExit(ExitPermission.Denied, true, true), "other assigned exit never substitutes");
Check(!GraphApproachPolicy.MayUsePersonalExit(ExitPermission.Eligible, false, true), "point no longer valid");
Check(!GraphApproachPolicy.MayUsePersonalExit(ExitPermission.Eligible, true, false), "expired own intention");
Check(GraphApproachPolicy.ConfirmRequestArrival(2, 2, true, true, 1), "verified same generation arrival");
Check(!GraphApproachPolicy.ConfirmRequestArrival(2, 1, true, true, 0), "old generation cannot complete current request");
Check(!GraphApproachPolicy.ConfirmRequestArrival(2, 0, true, true, 0), "aborted but nearby not reached");
Check(!GraphApproachPolicy.ConfirmRequestArrival(0, 0, true, true, 0), "uninitialized request cannot succeed");
Check(!GraphApproachPolicy.ConfirmRequestArrival(2, 2, false, true, 0), "unobserved native request not confirmed");
Check(!GraphApproachPolicy.ConfirmRequestArrival(2, 2, true, false, 0), "invalid observation cannot produce arrival");
Check(!GraphApproachPolicy.ConfirmRequestArrival(2, 2, true, true, 2.26f), "arrival distance not reached");
Check(!GraphApproachPolicy.ConfirmRequestArrival(2, 2, true, true, float.NaN), "unknown arrival distance");
// Preview 9 regression gates.
Check(GraphApproachPolicy.CanBindImmediate(true, true, true, 0), "capture immediate matching native request");
Check(!GraphApproachPolicy.CanBindImmediate(true, true, false, 0), "late identity must not bind");
Check(!GraphApproachPolicy.CanBindImmediate(true, false, true, 0), "pre-existing request not ours");
Check(!GraphApproachPolicy.CanBindImmediate(true, true, true, .02f), "similar target not exact");
Check(!GraphApproachPolicy.CanBindImmediate(false, true, true, 0), "refused request cannot bind");
Check(!GraphApproachPolicy.FreshIntent(170, 330, 100, true, false, 600), "renewed intent is not fresh inventory");
Check(GraphApproachPolicy.FreshIntent(160, 330, 100, true, false, 600), "fresh boundary");
Check(!GraphApproachPolicy.FreshIntent(150, 330, 100, false, false, 600), "disabled feature never issues");
Check(!GraphApproachPolicy.FreshIntent(150, 330, 100, true, true, 600), "overflow never issues");
Check(!GraphApproachPolicy.FreshIntent(150, 330, 100, true, false, 299), "insufficient time preempts");
Check(!GraphApproachPolicy.FreshIntent(150, 330, 160, true, false, 600), "future evidence rejected");
Check(GraphApproachPolicy.CanRevalidateSegment(.49f, 0, 900, 0), "0.7 anchor gap can revalidate existing 30-unit segment");
Check(!GraphApproachPolicy.CanRevalidateSegment(4.01f, 0, 900, 0), "distant anchor cannot use segment budget");
Check(!GraphApproachPolicy.CanRevalidateSegment(.49f, 0, 6401, 0), "segment cap unchanged");
Check(!GraphApproachPolicy.CanRevalidateSegment(.49f, 0, 1, 0), "too-close waypoint needs subsequent verified connector");
var consumed = new ConsumedCueWindow(4);
Check(consumed.TryConsume(2), "newest positive cue consumed");
Check(consumed.TryConsume(1), "older distinct buffered cue remains eligible");
Check(!consumed.TryConsume(2), "same cue cannot react twice");
Check(!consumed.TryConsume(0), "invalid cue never consumed");
Check(consumed.TryConsume(3) && consumed.TryConsume(4) && consumed.TryConsume(5), "bounded cue history rotates");
Check(consumed.Contains(2) && consumed.Contains(1) && !consumed.TryConsume(1), "source ring slot cannot reconsume an overwritten older cue");
// Preview 10: filter before choosing a chain, preserve real directed links
// and distinguish policy-filtered results from missing native evidence.
CoreRouteNode a10 = new(101, 0, 0, 0), b10 = new(102, 45, 0, 0),
    c10 = new(103, 90, 0, 0), d10 = new(104, 135, 0, 0);
var arcs10 = new Dictionary<int, CoreRouteNode[]> { [101] = new[] { d10, b10 }, [102] = new[] { c10 }, [103] = new[] { d10 } };
var p10Search = RunCore(new CoreRouteSearch(a10, d10, maxEdgeLength: 80, segmentFirst: true), arcs10);
Check(p10Search.Result == CoreRouteResult.Found && p10Search.Route.Length == 4 && p10Search.FilteredLongEdges == 1, "long direct edge removed before choosing real short links");
Check(RunCore(new CoreRouteSearch(a10, d10, maxEdgeLength: 80, segmentFirst: true), new() { [101] = new[] { d10 } }).Result == CoreRouteResult.PolicyFiltered, "filtered is not no native path");
Check(RunCore(new CoreRouteSearch(d10, a10, maxEdgeLength: 80, segmentFirst: true), arcs10).Result == CoreRouteResult.NoPath, "never reverse an authored directed edge");
Check(RunCore(new CoreRouteSearch(a10, d10, maxEdgeLength: 80, segmentFirst: true), new() { [101] = new[] { d10, b10 } }, true).Result == CoreRouteResult.Incomplete, "missing evidence dominates filtered exhaustion");
Check(ExitDiagnosticBudget.MayQueue(false, 0, 1), "second diagnostic slot");
Check(!ExitDiagnosticBudget.MayQueue(false, 0, 2), "diagnostic cannot spend eligible reserve");
Check(ExitDiagnosticBudget.MayQueue(true, 3, 2), "last eligible slot remains available");
Check(!ExitDiagnosticBudget.MayQueue(true, 4, 0), "eligible cap four");
Check(ExitDiagnosticBudget.CanValidate(false, 0, 4, 4), "diagnostic only uses eight segments");
Check(!ExitDiagnosticBudget.CanValidate(false, 0, 4, 5), "do not start chain exceeding remaining quota");
Check(ExitDiagnosticBudget.CanValidate(true, 8, 8, 8), "reserved queries not consumed by diagnostic path");
Check(!ExitDiagnosticBudget.CanValidate(true, 8, 0, 9), "priority segment cap retained");
Check(SoundReceiptEvidence.Classify(false, ReceiptEvidence.None) == ReceiptEndReason.PlayerNoActualPlayback, "player receipt separate from virtual");
Check(SoundReceiptEvidence.Classify(true, ReceiptEvidence.None) == ReceiptEndReason.NotSampledInWindow, "no service during mature window");
Check(SoundReceiptEvidence.Classify(true, ReceiptEvidence.MaturePoll | ReceiptEvidence.OpponentMismatch) == ReceiptEndReason.OpponentUnavailable, "opponent unavailable after mature poll");
Check(SoundReceiptEvidence.Classify(true, ReceiptEvidence.MaturePoll | ReceiptEvidence.KnownSource) == ReceiptEndReason.NoSameSourceCue, "no actual same source cue in valid ring");
Check(SoundReceiptEvidence.Classify(true, ReceiptEvidence.MaturePoll | ReceiptEvidence.KnownSource | ReceiptEvidence.SameSourceCue) == ReceiptEndReason.TimeMismatch, "source identity not enough for timestamp");
Check(SoundReceiptEvidence.Classify(true, ReceiptEvidence.MaturePoll | ReceiptEvidence.KnownSource | ReceiptEvidence.SameSourceCue | ReceiptEvidence.TimeMatched) == ReceiptEndReason.PositionMismatch, "timestamp does not prove spatial match");
Check(SoundReceiptEvidence.Classify(true, ReceiptEvidence.MaturePoll | ReceiptEvidence.KnownSource | ReceiptEvidence.SameSourceCue | ReceiptEvidence.TimeMatched | ReceiptEvidence.PositionMatched) == ReceiptEndReason.OtherGate, "do not claim a match from diagnostic milestones");
// Preview 10A: every exit path shares one raid ledger; pending graph segments
// cannot be starved by an interleaved non-graph probe of the same quota.
var exitLedger10a = new ExitPathQueryLedger();
Check(exitLedger10a.CanReserve(false, 8), "fresh diagnostic quota eight");
Check(!exitLedger10a.CanReserveOutside(false, 8), "direct path cannot consume a reserved diagnostic chain");
Check(exitLedger10a.CanReserveOutside(true, 0), "diagnostic reservation does not affect priority");
for (int i = 0; i < 8; i++) Check(exitLedger10a.TryReserve(false), "diagnostic reservation consumes exactly one");
Check(!exitLedger10a.TryReserve(false) && exitLedger10a.DiagnosticUsed == 8, "all graph/direct diagnostic reservations share cap");
Check(exitLedger10a.CanReserve(true, 16), "diagnostic cannot spend priority reserve");
for (int i = 0; i < 16; i++) Check(exitLedger10a.TryReserve(true), "priority reservation consumes exactly one");
Check(!exitLedger10a.TryReserve(true) && exitLedger10a.PriorityUsed + exitLedger10a.DiagnosticUsed == 24, "no 25th exit query");
exitLedger10a.Reset();
Check(exitLedger10a.PriorityUsed == 0 && exitLedger10a.DiagnosticUsed == 0, "new raid resets ledger");
Check(exitLedger10a.TryReserve(true) && !exitLedger10a.CanReserveOutside(true, 15), "pending chain retains remaining budget");
Check(!exitLedger10a.CanReserveOutside(true, -1), "invalid reservation rejected");
var oldLeaveToken10a = new LeaveObservationToken();
Check(oldLeaveToken10a.Active && oldLeaveToken10a.Deactivate(), "leave token invalidated before detach");
Check(!oldLeaveToken10a.Active && !oldLeaveToken10a.Deactivate(), "detach is idempotent and late callback inert");
var newLeaveToken10a = new LeaveObservationToken();
Check(newLeaveToken10a.Active && !oldLeaveToken10a.Active, "new raid cannot reactivate old watch");
Check(!ReleaseFeatures.ExperimentalExitMovement && !ReleaseFeatures.ExperimentalVirtualCueResponse, "diagnostic preview has no exit movement or virtual reaction");
CoreRouteNode extremelyLong10a = new(105, 6000, 0, 0);
Check(RunCore(new CoreRouteSearch(a10, extremelyLong10a, maxEdgeLength: 80, segmentFirst: true), new() { [101] = new[] { extremelyLong10a } }).Result == CoreRouteResult.PolicyFiltered, "finite authored edge outside policy is filtered");
var hopFirst10a = RunCore(new CoreRouteSearch(n1, n5, maxEdgeLength: 80, segmentFirst: true), g);
Check(hopFirst10a.Result == CoreRouteResult.Found && hopFirst10a.Route.Length == 3 && hopFirst10a.Route[1].Id == n4.Id, "unit-cost policy minimizes segment count rather than geometric length");
// Astra 10A follow-up: diagnostic matching must not consume real receipts.
Check(!SoundReceiptEvidence.TerminalVirtualMatch(false), "virtual diagnostics leave real receipt pending");
Check(SoundReceiptEvidence.TerminalVirtualMatch(true), "terminal match requires enabled responses");
Check(SoundReceiptEvidence.AwaitTimestamp(10, 10.01), "future-to-tick native callback is deferred, not expired");
Check(!SoundReceiptEvidence.AwaitTimestamp(10, 10), "equal timestamp can be processed");
Check(!SoundReceiptEvidence.AwaitTimestamp(10, 9.99), "older timestamp can be processed or expired by TTL");
Check(!SoundReceiptEvidence.AwaitTimestamp(10, double.NaN), "invalid timestamp not deferred forever");
Check(SoundReceiptEvidence.MatureServiceWithoutVirtualPoll(ReceiptEvidence.MatureService), "mature real scan can skip virtual poll");
Check(!SoundReceiptEvidence.MatureServiceWithoutVirtualPoll(ReceiptEvidence.MatureService | ReceiptEvidence.MaturePoll), "actual mature virtual poll distinguished");
Check(!SoundReceiptEvidence.MatureServiceWithoutVirtualPoll(ReceiptEvidence.None), "no mature service distinct from no virtual poll");
var leaveFollowup = new LeaveObservationToken();
Check(leaveFollowup.MarkFirstNotification(), "first validated callback");
Check(!leaveFollowup.MarkFirstNotification(), "repeat callback not another unique observation");
Check(leaveFollowup.Deactivate() && !leaveFollowup.MarkFirstNotification(), "inactive callback cannot be counted as first");
Check(new LeaveObservationToken().MarkFirstNotification(), "separate watch has separate history");
// Scope 1.3: retired experiments cannot be reactivated by old config.
Check(!ReleaseFeatures.ExperimentalExitDiagnostics, "exit probe and graph diagnostics retired");
Check(!ReleaseFeatures.ExperimentalActionAudio, "action audio and virtual matching retired");
Check(ReleaseFeatures.IndividualGroupConversation, "quiet individual group conversation independent from action audio");
Check(!ReleaseFeatures.AllowLootEvidence(false, false), "no loot evidence by default");
Check(!ReleaseFeatures.AllowLootEvidence(true, false), "loot evidence cannot run without raid summary");
Check(!ReleaseFeatures.AllowLootEvidence(false, true), "raid timing alone does not activate inventory scans");
Check(ReleaseFeatures.AllowLootEvidence(true, true), "explicit loot evidence plus summary allows passive sampling");
Console.WriteLine($"PASS {count} scheduling, human-state and pure utility tests. Simulated roster, not actual Unity or FPS.");
