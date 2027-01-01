using System;
using BepInEx.Configuration;
using EFT;
using Il2CppInterop.Runtime;

namespace LivingTarkov.Core;
public static partial class TacticalIntegration
{
    private static ConfigEntry<bool>? _humanEnabled, _humanPsychology, _humanMemory, _humanGoals, _humanObjectives, _humanSocial, _humanChatter;
    private static bool HumanEnabled => _humanEnabled?.Value ?? true;
    private static bool HumanPsychology => HumanEnabled && (_humanPsychology?.Value ?? true);
    private static bool HumanMemory => HumanEnabled && (_humanMemory?.Value ?? true);
    private static bool HumanGoals => HumanEnabled && (_humanGoals?.Value ?? true);
    private static bool HumanObjectives => ReleaseFeatures.SupplementalObjectives && HumanEnabled && (_humanObjectives?.Value ?? true);
    private static bool HumanSocial => HumanEnabled && (_humanSocial?.Value ?? true);
    private static bool HumanChatter => HumanEnabled && (_humanChatter?.Value ?? true);

    private static bool _humanFault;
    private static bool _chatterFault;
    private static PsychophysiologySummary _psychoSummary;
    private static int _humanSamples;
    private static int _humanEvents;
    private static int _humanUncertain;
    private static int _humanStressed;
    private static int _humanGroupChanges;
    private static int _humanChatterRequests;
    private static int _humanChatterReplies;
    private static int _humanChatterMisses;
    private static readonly GoalGateCounts _goalGates = new();
    private static readonly QuietProbeCounts _quietProbe = new();
    private static void CountGoalGate(GoalGate gate)
    {
        if (PerformanceDiagnostics)
            _goalGates.Add(gate);
    }

    private static double _nextHumanSpeech;
    private static PendingSpeech? _humanReply;
    private sealed record PendingSpeech(BotOwner A, BotOwner B, int Group, double Due, double Expires);
    private static readonly EPhraseTrigger? [] QuietLines = ResolveHumanPhrases("OnMutter", "OnGreeting", "OnHello");
    private static readonly EPhraseTrigger? [] ReplyLines = ResolveHumanPhrases("OnAffirmative", "OnRoger", "OnAgree", "OnMutter");
    private static EPhraseTrigger? [] ResolveHumanPhrases(params string[] names)
    {
        var result = new EPhraseTrigger? [names.Length];
        for (int i = 0; i < names.Length; i++)
            if (Enum.TryParse<EPhraseTrigger>(names[i], false, out var v) && Enum.IsDefined(v))
                result[i] = v;
        return result;
    }

    private static void BindHuman(ConfigFile cfg)
    {
        _humanEnabled = cfg.Bind("Human Behavior", "Enabled", true, "Experimental local NPC behavior. Off restores 2.2.1 supplemental logic.");
        _humanPsychology = cfg.Bind("Human Behavior", "Psychology", true, "Fictional adrenaline, fear/panic, stress, fatigue, shock, morale, curiosity, habituation and individual mood. Affects extra peaceful preferences only.");
        _humanMemory = cfg.Bind("Human Behavior", "Recent event memory", true, "In-RAM recent event and existing route history; never writes profiles.");
        _humanGoals = cfg.Bind("Human Behavior", "Peaceful goals", true, "Request safe quiet local exploration and observation; native actions take priority.");
        _humanObjectives = cfg.Bind("Human Behavior", "Native loot and exit goals", false, "Reserved for further development; no supplementary loot or exit requests in 2.5.0. Native game behavior remains active regardless of this setting.");
        _humanSocial = cfg.Bind("Human Behavior", "Group relationships", true, "Track existing group changes and trust; never change faction or native group membership.");
        _humanChatter = cfg.Bind("Human Behavior", "Native group chatter", true, "Occasional native ambient lines between nearby quiet group members. No synthesized off-screen dialogue or forced action.");
    }

    private static void HumanObserve(BotOwner bot, BotState state, GroupState? group, double now)
    {
        if (!HumanEnabled || _humanFault)
            return;
        try
        {
            if (!state.Human.Initialized)
                state.Human.Init(ProfileSeed(state.ProfileId), now);
            if (now < state.NextHuman)
                return;
            state.NextHuman = now + (LowImpact ? 12 : 8);
            var mem = bot.Memory;
            if (mem == null)
                return;
            ObserveHealth(bot, state, now);
            var enemy = mem.GoalEnemy;
            bool soundAware = SoundAware(state, now);
            bool uncertain = (enemy != null && (!enemy.HaveSeenPersonal || !enemy.IsVisible)) ||
                (soundAware && state.SoundAttention == SoundAttention.Cautious);
            bool concerned = mem.IsUnderFire || mem.IsHit(10f) || (enemy != null && enemy.HaveSeenPersonal && enemy.IsVisible);
            var mover = bot.Mover;
            bool moving = mover != null && mover.IsMoving;
            bool quiet = enemy == null && !concerned && !soundAware;
            if (soundAware && group != null && group.RosterValid) _soundGroupQuiet++;
            int gid = state.Human.Group, leader = state.Human.Leader, size = state.Human.GroupSize;
            if (HumanSocial)
            {
                var native = bot.BotsGroup;
                if (native != null && native.MembersCount > 1 && group != null && group.RosterValid)
                {
                    gid = native.Id;
                    leader = group.LeaderId;
                    size = group.RosterCount;
                }
                else if (native != null && native.MembersCount <= 1)
                {
                    gid = leader = -1;
                    size = 0;
                }
                else if (native == null || native.MembersCount > 1) // unknown roster, not a confirmed loss
                {
                    gid = state.Human.Group;
                    leader = state.Human.Leader;
                    size = state.Human.GroupSize;
                }
            }

            int count = state.Human.Events;
            bool rosterChanged = state.Human.Group >= 0 && (gid != state.Human.Group || (leader >= 0 && state.Human.Leader >= 0 && leader != state.Human.Leader) || (size > 0 && size < state.Human.GroupSize));
            bool healthKnown = !_healthSensorFailed && state.HealthKnown;
            bool wasPanicked = state.Human.Panic;
            if (!state.Human.Update(now, concerned, uncertain, state.Wounded,
                moving, quiet && !moving, gid, leader, size, healthKnown))
                return;
            if (PerformanceDiagnostics && HumanPsychology)
                _psychoSummary.Add(in state.Human, wasPanicked, healthKnown);
            _humanSamples++;
            if (uncertain)
                _humanUncertain++;
            if (state.Human.Stress > .7f)
                _humanStressed++;
            if (state.Human.Events != count)
                _humanEvents += state.Human.Events - count;
            if (rosterChanged)
                _humanGroupChanges++;
            if (!HumanMemory)
            {
                state.Human.LastEvent = HumanEvent.None;
                state.Human.LastEventAt = 0;
            }

            if (quiet && HumanChatter && group != null && group.RosterValid)
                TryHumanChatter(bot, state, group, now);
        }
        catch (Exception ex)
        {
            _humanFault = true;
            Warn("[Human230] supplemental state disabled for raid: " + ex.GetType().Name);
        }
    }

    private static void HumanNote(BotState state, HumanEvent e, double now)
    {
        if (HumanMemory && state.Human.Initialized)
        {
            state.Human.Note(e, now);
            _humanEvents++;
        }
    }

    private static bool QuietSpeaker(BotOwner b, int group)
    {
        return b != null && !b.IsDead && b.BotState == EBotState.Active && Ordinary(b) && b.BotsGroup != null && b.BotsGroup.Id == group && b.Memory != null && b.Memory.GoalEnemy == null && !b.Memory.IsUnderFire && !b.Memory.IsHit(10f) && b.Medecine != null && !b.Medecine.Using && b.ShootData != null && !b.ShootData.Shooting;
    }

    private static bool SayHuman(BotOwner b, EPhraseTrigger? [] lines)
    {
        var talk = b.BotTalk;
        if (talk == null)
            return false;
        foreach (var line in lines)
            if (line.HasValue)
            {
                talk.TrySay(line.Value);
                return true;
            }

        return false;
    }

    private static void TryHumanChatter(BotOwner bot, BotState state, GroupState g, double now)
    {
        if (_chatterFault || _humanReply != null || now < _nextHumanSpeech || now < g.NextHumanSpeech || (HumanSocial
            && state.Human.Trust <= .18f) || (HumanPsychology && state.Human.Initialized && !state.Human.CanChat))
            return;
        _nextHumanSpeech = now + (LowImpact ? 45 : 30);
        g.NextHumanSpeech = now + 120;
        try
        {
            var group = bot.BotsGroup;
            if (group == null || group.MembersCount < 2 || !QuietSpeaker(bot, group.Id))
                return;
            var peer = GameSoundHooksEnabled ? ChooseIndividualPeer(bot, group, now) : group.GetRandomMember();
            if (!GameSoundHooksEnabled && peer != null && peer.Id == bot.Id)
                peer = group.GetRandomMember();
            if (peer == null || peer.Id == bot.Id || !QuietSpeaker(peer, group.Id) || !Finite(bot.Position)
                || !Finite(peer.Position) || (bot.Position - peer.Position).sqrMagnitude > 144f)
                return;
            if (!SayHuman(bot, QuietLines))
            {
                _humanChatterMisses++;
                return;
            }

            _humanChatterRequests++;
            double delay = 2;
            if (GameSoundHooksEnabled && States.TryGetValue(peer.Id, out var peerState))
                delay = GameSoundPolicy.ReplyDelay(ProfileSeed(peerState.ProfileId), peerState.Human.Trust);
            _humanReply = new(bot, peer, group.Id, now + delay, now + delay + 4);
        }
        catch (Exception ex)
        {
            _chatterFault = true;
            _humanReply = null;
            Warn("[Human230] native group speech disabled: " + ex.GetType().Name);
        }
    }

    private static BotOwner? ChooseIndividualPeer(BotOwner bot, BotsGroup group, double now)
    {
        if (group.MembersCount > MaxNativeGroupMembers) return null;
        BotOwner? chosen = null;
        double best = double.NegativeInfinity;
        for (int i = 0; i < group.MembersCount; i++)
        {
            var peer = group.Member(i)?.TryCast<BotOwner>();
            if (peer == null || peer.Id == bot.Id || !QuietSpeaker(peer, group.Id) ||
                !States.TryGetValue(peer.Id, out var state) || state.ProfileId != peer.ProfileId ||
                SoundAware(state, now) || !Finite(peer.Position)) continue;
            double score = GameSoundPolicy.PeerScore(state.Human.Initialized ? state.Human.Trust : .45f,
                (peer.Position - bot.Position).sqrMagnitude);
            if (score <= best) continue;
            chosen = peer;
            best = score;
        }
        if (chosen != null) _soundPeerSelections++;
        return chosen;
    }

    private static void TickHumanReply(double now)
    {
        var r = _humanReply;
        if (r == null)
            return;
        if (!Adaptive || !HumanChatter || _chatterFault || now > r.Expires)
        {
            _humanReply = null;
            return;
        }

        if (now < r.Due)
            return;
        _humanReply = null;
        try
        {
            if ((GameSoundHooksEnabled && ((States.TryGetValue(r.A.Id, out var first) && SoundAware(first, now)) ||
                (States.TryGetValue(r.B.Id, out var second) && SoundAware(second, now)))) ||
                !QuietSpeaker(r.A, r.Group) || !QuietSpeaker(r.B, r.Group) || !Finite(r.A.Position) || !Finite(r.B.Position)
                || (r.A.Position - r.B.Position).sqrMagnitude > 144f)
                return;
            if (SayHuman(r.B, ReplyLines))
                _humanChatterReplies++;
            else
                _humanChatterMisses++;
        }
        catch (Exception ex)
        {
            _chatterFault = true;
            Warn("[Human230] native group reply disabled: " + ex.GetType().Name);
        }
    }

    private static void HumanReport()
    {
        if (PerformanceDiagnostics && _humanSamples > 0)
            Info($"[Human230] samples={_humanSamples}; events={_humanEvents}; unsure samples={_humanUncertain}; stressed samples={_humanStressed}; observed group changes={_humanGroupChanges}; speech requests={_humanChatterRequests}; reply requests={_humanChatterReplies}; phrase missing={_humanChatterMisses}; rest={_ambientRest}; exploration accepted={_ambientExplore}; observation accepted={_ambientObserve}; local arrivals={_ambientArrived}; loot lookups={_aiLootSearch}; loot adopted={_aiLootAdopted}; exit lookups={_aiExitSearch}; exit adopted={_aiExitAdopted}; state fault={_humanFault}; speech fault={_chatterFault}; goal fault={_localGoalFailed}; objective fault={_aiObjectiveFailed}");
        if (PerformanceDiagnostics && _psychoSummary.Samples > 0)
            Info("[Psycho233] fictional state samples (not unique NPCs): " + _psychoSummary.Summary());
        if (PerformanceDiagnostics && _diagnosticsSampled)
        {
            Info("[Goal231] " + _goalGates.Summary());
            Info("[Quiet232] " + _quietProbe.Summary());
            Info($"[Quiet232] activity sample details (not unique bots): loot decision={_realLootDecision}; individual loot point={_realLootPoint}; dead body task={_realDeadBody}; cluster classified busy={_realLootCluster}; cached task uncertain={_cachedLootUncertain}; reservation samples={_reservationSamples}; blocked decision={_reservationDecision}; blocked point={_reservationPoint}; blocked request={_reservationRequest}; blocked moving={_reservationMoving}; blocked mover={_reservationMover}; blocked patrol={_reservationPatrol}; blocked shooting={_reservationShooting}; stabilizing={_reservationStabilizing}; ready={_reservationReady}; completed cluster samples={_completedLootSamples}; completed cluster eligible={_completedLootEligible}; inactive peaceful samples={_peaceSamples}; inactive peaceful eligible={_peaceEligible}; unknown decision samples={_unknownDecision}; dormant paths={_dormantPaths}");
            Info($"[Goal231] native activity samples: idle={ActivitySamples[(int)Activity.Idle]}; moving={ActivitySamples[(int)Activity.Moving]}; patrol={ActivitySamples[(int)Activity.Patrol]}; alert={ActivitySamples[(int)Activity.Alert]}; loot={ActivitySamples[(int)Activity.Loot]}; extract={ActivitySamples[(int)Activity.Extract]}; healing={ActivitySamples[(int)Activity.Healing]}; unknown={ActivitySamples[(int)Activity.Unknown]}; quiet windows={_ambientIdleWindows}; route attempts={_ambientAttempts}; accepted routes={_ambientAccepted}; no destination={_ambientNoDestination}; rejected paths={_ambientPathRejected}; tracked states remaining={States.Count}; state records created={_stateRecords}");
        }
    }

    private static void HumanReset()
    {
        _psychoSummary = default;
        _goalGates.Clear();
        _quietProbe.Clear();
        _humanReply = null;
        _nextHumanSpeech = 0;
        _humanFault = _chatterFault = false;
        _humanSamples = _humanEvents = _humanUncertain = _humanStressed = _humanGroupChanges = _humanChatterRequests = _humanChatterReplies = _humanChatterMisses = 0;
    }
}
