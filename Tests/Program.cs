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
Check(!ReleaseFeatures.ExperimentalJourneys, "release cannot activate experimental journeys with stale preview config");
Check(!ReleaseFeatures.ExperimentalPopulation, "release has no supplementary replacement waves");
Check(!ReleaseFeatures.SupplementalObjectives, "release leaves loot and exit search to native SPT");
Check(!ReleaseFeatures.SupplementalHearingQueries, "unverified supplemental hearing query disabled");
Check(ReleaseFeatures.AudioAttentionDefault, "observed native sound correlation enabled by default");
Console.WriteLine($"PASS {count} scheduling, human-state and pure utility tests. Simulated roster, not actual Unity or FPS.");
