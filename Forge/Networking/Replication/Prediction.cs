// Copyright © Gamesmiths Guild.

using System.Runtime.ExceptionServices;
using Gamesmiths.Forge.Abilities;
using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Effects;
using Gamesmiths.Forge.Tags;

namespace Gamesmiths.Forge.Networking.Replication;

// Where an entity a client predicts is on the client's timeline.
internal enum PredictionState
{
	// Advancing with the timeline.
	InWorld = 0,

	// Freed in the tick being simulated, or since the last one, and out of the simulation once it's recorded.
	Leaving = 1,

	// Out of the simulation, having let go of everything, until something brings it back.
	Limbo = 2,
}

// An entity a client predicts, on the client's timeline: one the server spawned for this client's peer, or one this
// client spawned ahead of the server. It keeps the ticks the client simulated, and what the server last said of the
// entity, which a packet's tick is checked against.
internal sealed class Prediction(
	IForgeEntity entity,
	int attributeCount,
	int capacity,
	double fixedDeltaTime,
	SpawnKey? key)
{
	private readonly List<uint> _forgotten = [];

	private readonly HashSet<uint> _unmatched = [];

	private readonly List<AbilityInstance> _past = [];

	private readonly List<RunMatch> _matches = [];

	private readonly HashSet<AbilityInstance> _matched = [];

	// The ticks the server ran with other input than this client's command, as it told, oldest first.
	private readonly List<RanInput> _ran = [];

	// The ticks run here with input the server had yet to confirm, for want of any given to the entity here.
	private readonly HashSet<long> _assumed = [];

	// The first tick whose input hasn't been checked against what the server says it ran with.
	private long _inputCheckFrom;

	public IForgeEntity Entity { get; } = entity;

	public EntityHistory History { get; } = new EntityHistory(entity, capacity, fixedDeltaTime);

	// What the server's spawn of one this client made ahead of it is found by.
	public SpawnKey? Key { get; } = key;

	// Gives one this client made the id of the server's spawn of it.
	public Action<NetworkEntityId>? Bind { get; init; }

	// Whether the server spawned it, or its spawn of one this client made arrived.
	public bool IsBound { get; set; }

	public PredictionState State { get; set; }

	// The first tick recorded with it on the timeline, or -1 before it's recorded.
	public long JoinTick { get; set; } = -1;

	// The tick a spawn of the server's began from there, which it joins the timeline at.
	public long? StartTick { get; init; }

	// The first tick recorded without it after it was freed.
	public long? LeaveTick { get; set; }

	// Made by this client and no longer what its timeline makes: no rollback brings it back, but the server's spawn of
	// it does.
	public bool Unconfirmed { get; set; }

	// The base value, minimum and maximum of each attribute, as the server last sent them.
	public ServerAttribute?[] Attributes { get; } = new ServerAttribute?[attributeCount];

	// The tags the server says the entity has.
	public HashSet<Tag> Tags { get; } = [];

	// The tags the server says block the entity's abilities.
	public HashSet<Tag> BlockedAbilityTags { get; } = [];

	// The server's changes to those tags.
	public ServerChanges<HashSet<Tag>> BlockedChanges { get; } = new((x, y) => x.SetEquals(y));

	// The server's changes to the entity's abilities, each with all of them in the order they were granted.
	public ServerChanges<AbilityState[]> AbilityChanges { get; } = new((x, y) => x.SequenceEqual(y));

	// How many of those the server made up to the newest heard of.
	public uint AbilityChangesHeard { get; private set; }

	// The oldest tick among the changes heard of since the last check: a correction put the ones before in already,
	// and what it couldn't put right there, checking them again won't.
	public long ChangesCheckFrom { get; set; } = long.MaxValue;

	// The newest tick there was as an effect from outside ended here between ticks, its source coming or going, if one
	// did since the last check.
	public long? LostEffectAfter { get; set; }

	// The tick before the first whose input was put as the server ran it, if one was since the last correction.
	public long? InputRewrittenAfter { get; set; }

	// The effects the server says are on the entity, by instance, for the ones it heard of.
	public Dictionary<uint, ServerEffect> Effects { get; } = [];

	// This machine's copies of the effects that landed on the server's entity from outside its ticks.
	public Dictionary<uint, ActiveEffect> Taken { get; } = [];

	// The runs the server has of the abilities this client predicts, by the server's number for each. One that ended
	// stays while a correction can go back to before the client heard of it.
	public Dictionary<uint, ServerRun> Runs { get; } = [];

	// This machine's run for each of those, from the first time there is one.
	public Dictionary<uint, AbilityInstance> TakenRuns { get; } = [];

	// The ones this client started for the server.
	public HashSet<uint> StartedRuns { get; } = [];

	// The ones that ended here before the server's did, which a check starts again.
	public HashSet<uint> EndedRuns { get; } = [];

	// When each can next start again, kept until a tick agrees.
	public Dictionary<uint, RunRetry> RunRetries { get; } = [];

	// The last tick whose runs the server has told: one here that started before it and isn't among them, the server
	// never had.
	public long RunsHeardTo { get; set; } = -1;

	public QuantizedBody? Body { get; set; }

	public bool HasBody { get; set; }

	public ulong Checksum { get; set; }

	// The tick of the last packet read with the entity's state, or -1 before any.
	public long StateTick { get; set; } = -1;

	// The newest tick the server agreed with, or -1 before any.
	public long ConfirmedTick { get; set; } = -1;

	// Whether the abilities a tick left here are the ones the server says, standing as they do there.
	public static bool HasAbilitiesAsServer(
		EntitySnapshot snapshot,
		AbilityState[] server,
		PredictionScope scope,
		Func<NetworkEntityId, IForgeEntity?> resolve)
	{
		GrantedAbilitySnapshot[] here = Array.FindAll(snapshot.Abilities.Abilities, x => scope.Lists(x.Ability));
		Ability?[] matches = MatchAbilities(server, [.. here.Select(x => x.Ability)], scope, resolve);

		if (here.Length != server.Length)
		{
			return false;
		}

		for (int i = 0; i < here.Length; i++)
		{
			Ability ability = here[i].Ability;
			Ability.Snapshot state = here[i].State;

			if (matches[i] != ability
				|| state.Level != server[i].Level
				|| state.IsInhibited != server[i].IsInhibited
				|| !EntityAbilities.AreGrantsAs(here[i].GrantSources, server[i].Grants)
				|| (ability.FollowsTag
					&& ability.IsPredictable()
					&& state.TriggerTagState != Ability.TriggerTagState.Absent
					&& (state.TriggerTagState == Ability.TriggerTagState.Appeared) != server[i].Waits))
			{
				return false;
			}
		}

		return true;
	}

	// The ability here that each of the server's is, or null for one that isn't here. Each is known by the server's
	// number for it from the first time it's matched, by what it is and what granted it.
	public static Ability?[] MatchAbilities(
		AbilityState[] server,
		IReadOnlyList<Ability> here,
		PredictionScope scope,
		Func<NetworkEntityId, IForgeEntity?> resolve)
	{
		var matches = new Ability?[server.Length];
		Match((state, ability) => ability.ServerNumber == state.Number);
		Match((state, ability) => ability.ServerNumber == 0
			&& ability.Ownership.SourceId.Value == state.SourceId
			&& (state.SourceId != 0 || (!HasUnnamedSource(ability) && !state.HasUnnamedSource)));

		// One granted by a spawn this client made, whose id it may have yet to hear.
		Match((state, ability) => ability.ServerNumber == 0
			&& state.SourceKey is not null
			&& state.SourceKey == KeyOf(ability));

		// One from a source with no id here, nor on the server or only there, by the grant.
		Match((state, ability) => ability.ServerNumber == 0
			&& HasUnnamedSource(ability)
			&& state.GrantKey == ability.GrantKey
			&& (state.HasUnnamedSource
				|| (state.SourceId != 0
					&& state.SourceKey is null
					&& KeyOf(ability) is null
					&& resolve(new NetworkEntityId(state.SourceId)) is null)));
		return matches;

		void Match(Func<AbilityState, Ability, bool> isSame)
		{
			for (int i = 0; i < server.Length; i++)
			{
				AbilityState state = server[i];

				if (matches[i] is null
					&& here.FirstOrDefault(x => scope.IndexOf(x) == state.Asset
						&& isSame(state, x)
						&& !matches.Contains(x)) is Ability ability)
				{
					matches[i] = ability;
					ability.ServerNumber = state.Number;
				}
			}
		}

		static SpawnKey? KeyOf(Ability ability)
		{
			return ability.SourceEntity?.EffectsManager.Spawn?.Key;
		}

		static bool HasUnnamedSource(Ability ability)
		{
			return !ability.Ownership.SourceId.IsValid
				&& (ability.SourceEntity is not null || ability.Ownership.HasUnnamedSource);
		}
	}

	// Notes ticks the server says it ran with other input than this client's command. A packet tells all of them since
	// what this client acknowledged, oldest first.
	public void NoteRan(RanInput ran)
	{
		while (_ran.Count > 0 && (_ran[^1].First >= ran.First || _ran[0].Last < StateTick - capacity))
		{
			_ran.RemoveAt(_ran[^1].First >= ran.First ? _ran.Count - 1 : 0);
		}

		if (_ran.Count > 0 && _ran[^1].Last >= ran.First)
		{
			_ran[^1] = _ran[^1] with { Last = ran.First - 1 };
		}

		_ran.Add(ran);
		_inputCheckFrom = Math.Min(_inputCheckFrom, ran.First);
	}

	// The input for a tick the entity wasn't here for: what the server says it ran with, this client's command where it
	// says nothing, or the command it's likely to run with where it hasn't told of the tick yet. Null holds the last.
	public InputFrame? InputFor(long tick, ClientInput sent)
	{
		if (RanAt(tick) is InputFrame ran)
		{
			return ran;
		}

		if (tick <= StateTick)
		{
			return sent.At(tick);
		}

		_assumed.Add(tick);
		return sent.IsGiven ? sent.At(tick) : null;
	}

	// Has the ticks the server told of since the last check run again with the input it ran them with, and notes the
	// first that had other input here.
	public void TakeRanInput(ClientInput sent, long floor)
	{
		if (Entity.Input is null)
		{
			return;
		}

		long tick = Math.Max(_inputCheckFrom, Math.Max(JoinTick, floor) + 1);

		for (; tick <= StateTick && History.Holds(tick); tick++)
		{
			InputFrame? expected = RanAt(tick);

			if (_assumed.Remove(tick))
			{
				expected ??= sent.At(tick);
			}

			if (expected is InputFrame ran && !ran.IsSameAs(History.InputAt(tick)))
			{
				History.RewriteInput(tick, ran);
				InputRewrittenAfter = Math.Min(InputRewrittenAfter ?? tick, tick - 1);
			}
		}

		_inputCheckFrom = tick;

		if (_assumed.Count > 0)
		{
			ForgetAssumedBefore(tick);
		}
	}

	public void NoteBlocked(ServerChanges<HashSet<Tag>>.Change change)
	{
		if (!BlockedChanges.Note(change))
		{
			return;
		}

		ChangesCheckFrom = Math.Min(ChangesCheckFrom, change.After);

		BlockedAbilityTags.Clear();
		BlockedAbilityTags.UnionWith(BlockedChanges[^1].Value);
	}

	public void NoteAbilities(uint sequence, ServerChanges<AbilityState[]>.Change change)
	{
		AbilityChangesHeard = sequence + 1;

		if (AbilityChanges.Note(change))
		{
			ChangesCheckFrom = Math.Min(ChangesCheckFrom, change.After);
		}
	}

	// The abilities the server says a tick left, or null for a tick it hasn't told of. A packet with the entity's state
	// tells of any the server has, so with none heard of there are none.
	public AbilityState[]? AbilitiesAt(long tick)
	{
		if (tick > StateTick)
		{
			return null;
		}

		return AbilityChanges.Count > 0 ? AbilityChanges.At(tick) : [];
	}

	// The ability's ownership, with the source the server names for it when the one it has here has no id, unless
	// that's a spawn this client still predicts, which gets the server's id as the server confirms it.
	public EffectOwnership OwnershipOf(Ability ability)
	{
		if (ability.SourceEntity is null or { NetworkId.IsValid: false, EffectsManager.IsPredicted: false }
			&& ability.ServerNumber != 0
			&& AbilityChanges.Count > 0
			&& Array.Find(AbilityChanges[^1].Value, x => x.Number == ability.ServerNumber) is { SourceId: not 0 } state)
		{
			return ability.Ownership with
			{
				Source = null,
				MissingSource = new NetworkEntityId(state.SourceId),
				HasUnnamedSource = false,
			};
		}

		return ability.Ownership;
	}

	public Ability? AbilityOf(uint serverNumber)
	{
		return Entity.Abilities.GrantOrder.Find(x => x.Ability!.ServerNumber == serverNumber)?.Ability;
	}

	// Finds this machine's run for each of the server's among the ones a tick left here, and leaves the list with those
	// the server never had. One the entity's own ticks started is the one of the same ability at the same target that
	// started after the same tick, or before the entity joined on both, with the nearest magnitude. Where either
	// machine has no id for its target, it can be the other's, and one the client doesn't have can be none here.
	public void MatchRuns(List<AbilityInstance> here, Func<NetworkEntityId, IForgeEntity?> resolve)
	{
		_past.Clear();
		MatchWithPast(here, resolve);
	}

	// The same for a check, whose runs can be over here by its tick: those since the last one count too, and the ones
	// the server never had join the list.
	public void MatchRunsSince(
		List<AbilityInstance> here,
		long tick,
		PredictionScope scope,
		Func<NetworkEntityId, IForgeEntity?> resolve)
	{
		_past.Clear();

		long since = Math.Max(RunsHeardTo, JoinTick) + 1;

		for (long at = Math.Max(since, History.OldestTick ?? tick); at < tick; at++)
		{
			AddRunsAt(at, scope, _past);
		}

		for (int i = _past.Count - 1; i >= 0; i--)
		{
			if (_past[i].IsActive || here.Contains(_past[i]) || TakenRuns.ContainsValue(_past[i]))
			{
				_past.RemoveAt(i);
			}
		}

		MatchWithPast(here, resolve);
	}

	// Adds the runs the server has too, or should, that a tick left here.
	public void AddRunsAt(long tick, PredictionScope scope, List<AbilityInstance> runs)
	{
		foreach (GrantedAbilitySnapshot granted in History.SnapshotAt(tick).Abilities.Abilities)
		{
			if (!scope.Lists(granted.Ability))
			{
				continue;
			}

			foreach (Ability.InstanceSnapshot run in granted.State.ActiveInstances)
			{
				if (run.Instance.RunsOnOwner && !runs.Contains(run.Instance))
				{
					runs.Add(run.Instance);
				}
			}
		}
	}

	// The first tick after which a run started or ended here otherwise than on the server, or null if none did. The
	// ticks since run again, for what else here went by it.
	public long? FirstWrongRun(List<AbilityInstance> unmatched, long oldest)
	{
		long? first = unmatched.Count > 0 ? unmatched.Min(x => x.AfterTick + 1) : null;

		foreach (KeyValuePair<uint, ServerRun> run in Runs)
		{
			long started = Math.Max(run.Value.AfterTick, JoinTick);
			long? wrong = null;

			if (!TakenRuns.TryGetValue(run.Key, out AbilityInstance? here) || EndedRuns.Contains(run.Key))
			{
				wrong = run.Value.End is RunEnd missed && missed.AfterTick <= Math.Max(started, oldest)
					? null
					: started;
			}
			else if (run.Value.End is RunEnd end)
			{
				wrong = here.IsActive || (here.EndedAfterTick > end.AfterTick && end.AfterTick >= oldest)
					? end.AfterTick
					: null;
			}

			if (wrong is long at && !(first <= at))
			{
				first = at;
			}
		}

		return first;
	}

	// The runs here that have to have ended by the tick: the server's had, or the server never had it.
	public AbilityInstance[] WrongRuns(List<AbilityInstance> unmatched, long tick)
	{
		return
		[
			.. Runs.Keys.Where(x => HasToEnd(x, tick)).Select(x => TakenRuns[x]),
			.. unmatched.Where(x => x.AfterTick < tick),
		];
	}

	// The server says how a run started until it knows the client has heard, and again once its target has an id.
	public void StartRun(uint id, in ServerRun run)
	{
		if (!Runs.TryAdd(id, run))
		{
			Runs[id] = Runs[id] with { TargetId = run.TargetId };
		}
	}

	public void EndRun(uint id, long afterTick, long heardAt)
	{
		if (Runs.TryGetValue(id, out ServerRun run) && run.End is null)
		{
			Runs[id] = run with { End = new RunEnd(afterTick, heardAt) };
		}
	}

	// Forgets the runs that ended before any tick a correction can go back to.
	public void ForgetRunsBefore(long oldest)
	{
		_forgotten.Clear();

		foreach (KeyValuePair<uint, ServerRun> run in Runs)
		{
			if (run.Value.End?.HeardAt < oldest)
			{
				_forgotten.Add(run.Key);
			}
		}

		foreach (uint id in _forgotten)
		{
			Runs.Remove(id);
			TakenRuns.Remove(id);
			StartedRuns.Remove(id);
			EndedRuns.Remove(id);
			RunRetries.Remove(id);
		}
	}

	// Notes the ones that had ended here by the time the server's did, for the check that first knows of the server's
	// end: it runs them as long as the server did.
	public void NoteShortRuns()
	{
		foreach (KeyValuePair<uint, ServerRun> run in Runs)
		{
			if (run.Value.End is not RunEnd end || end.HeardAt <= RunsHeardTo)
			{
				continue;
			}

			EndedRuns.Remove(run.Key);

			if (TakenRuns.TryGetValue(run.Key, out AbilityInstance? here)
				&& !here.IsActive
				&& here.EndedAfterTick < end.AfterTick)
			{
				EndedRuns.Add(run.Key);
			}
		}
	}

	// Notes the ones that a check's tick left ended here though the server's go on. One that keeps ending here waits
	// twice as long each time, as each start shows.
	public void NoteEndedRuns(long tick)
	{
		EndedRuns.Clear();

		foreach (KeyValuePair<uint, ServerRun> run in Runs)
		{
			if (run.Value.End is not null
				|| !TakenRuns.TryGetValue(run.Key, out AbilityInstance? here)
				|| here.IsActive)
			{
				continue;
			}

			RunRetry retry = RunRetries.GetValueOrDefault(run.Key, new RunRetry(tick, 1));

			if (tick >= retry.From)
			{
				EndedRuns.Add(run.Key);
				RunRetries[run.Key] = new RunRetry(tick + retry.Wait, retry.Wait * 2);
			}
		}
	}

	// Whether a run of the server's has to be started for it, with the entity rolled back to the tick: one that never
	// was here or ended here first, or one started for the server that the rollback took away. What else the entity's
	// own ticks started here starts as they run again.
	public bool HasToStart(uint id, long from)
	{
		ServerRun server = Runs[id];

		if (server.End?.AfterTick <= Math.Max(Math.Max(server.AfterTick, JoinTick), from))
		{
			return false;
		}

		return !TakenRuns.TryGetValue(id, out AbilityInstance? run)
			|| (!run.IsActive
				&& (EndedRuns.Contains(id) || (StartedRuns.Contains(id) && run.AfterTick >= from)));
	}

	// The change that granted the ability on the server, of the ones the timeline can go back to.
	public ServerChanges<AbilityState[]>.Change? GrantOf(uint serverNumber)
	{
		for (int i = 0; i < AbilityChanges.Count; i++)
		{
			if (Array.Exists(AbilityChanges[i].Value, x => x.Number == serverNumber))
			{
				return AbilityChanges[i];
			}
		}

		return null;
	}

	// Whether a run the server still has is of the ability. One it didn't have yet as a tick was over, it granted in
	// the next, which started the run.
	public bool RunsAlready(Ability ability)
	{
		return Runs.Values.Any(x => x.End is null && x.AbilityNumber == ability.ServerNumber);
	}

	// Has the abilities stand with their runs and tags as the server's did once the tick was over, for a tick it has
	// told of: one it leaves to finish its run goes after it here too, and each trigger has answered its tag or not. A
	// tag that isn't here yet has nothing to answer. A handler that throws doesn't keep the rest from it.
	public void SettleRuns(long tick, ref ExceptionDispatchInfo? failure)
	{
		if (State != PredictionState.InWorld)
		{
			return;
		}

		foreach (AbilityState server in AbilitiesAt(tick) ?? [])
		{
			if (AbilityOf(server.Number) is not Ability ability)
			{
				continue;
			}

			ability.TakeServerTriggerTag(server.Waits);

			if (server.Grants.IsLeaving)
			{
				try
				{
					Entity.Abilities.LeaveForServer(ability);
				}
				catch (Exception exception)
				{
					failure ??= ExceptionDispatchInfo.Capture(exception);
				}
			}
		}
	}

	// Whether a rollback to the tick has it come back as the tick left it.
	public bool WasIn(long tick)
	{
		return !Unconfirmed
			&& JoinTick >= 0
			&& JoinTick <= tick
			&& (LeaveTick is null || tick < LeaveTick)
			&& History.Holds(tick);
	}

	// How far from sure it is that a run here has the target the server's has, or null where it has another.
	private static int? DoubtOfTarget(
		uint? server,
		AbilityInstance here,
		Func<NetworkEntityId, IForgeEntity?> resolve)
	{
		if (server is null ? here.Target is null : server > 0 && server == here.TargetId)
		{
			return 0;
		}

		return server switch
		{
			null => null,
			0 => here.TargetId > 0 ? 1 : 2,
			uint id when here.TargetId > 0
				|| (here.Target is null && resolve(new NetworkEntityId(id)) is not null) => null,
			_ => 1,
		};
	}

	private static int CompareMatches(RunMatch one, RunMatch other)
	{
		int order = one.Doubt.CompareTo(other.Doubt);
		order = order != 0 ? order : one.Distance.CompareTo(other.Distance);
		order = order != 0 ? order : one.HasOtherData.CompareTo(other.HasOtherData);
		order = order != 0 ? order : one.Id.CompareTo(other.Id);
		return order != 0 ? order : one.Index.CompareTo(other.Index);
	}

	private void ForgetAssumedBefore(long tick)
	{
		_assumed.RemoveWhere(x => x < tick);
	}

	private InputFrame? RanAt(long tick)
	{
		for (int i = _ran.Count - 1; i >= 0; i--)
		{
			if (_ran[i].First <= tick)
			{
				return tick <= _ran[i].Last ? _ran[i].At(tick) : null;
			}
		}

		return null;
	}

	// The surest first, so that a target only one machine has an id for goes with one the other lacks, and then the
	// nearest in magnitude, and of those as near one with the same data, as either machine can have some the other
	// doesn't.
	private void MatchWithPast(List<AbilityInstance> here, Func<NetworkEntityId, IForgeEntity?> resolve)
	{
		_unmatched.Clear();

		foreach (KeyValuePair<uint, ServerRun> run in Runs)
		{
			if (TakenRuns.TryGetValue(run.Key, out AbilityInstance? taken) && here.Contains(taken))
			{
				if (DoubtOfTarget(run.Value.TargetId, taken, resolve) is not null)
				{
					here.Remove(taken);
					continue;
				}

				// Its target, or the server's, has an id here only now, and it isn't the other's.
				TakenRuns.Remove(run.Key);
			}

			if (!run.Value.IsFromOutside)
			{
				_unmatched.Add(run.Key);
			}
		}

		int current = here.Count;
		here.AddRange(_past);
		_matches.Clear();
		_matched.Clear();

		foreach (uint id in _unmatched)
		{
			// One that had its run here has it still, though it's over.
			FindMatches(id, here, TakenRuns.ContainsKey(id) ? current : here.Count, resolve);
		}

		_matches.Sort(CompareMatches);

		foreach (RunMatch match in _matches)
		{
			AbilityInstance run = here[match.Index];

			if (_matched.Contains(run) || !_unmatched.Remove(match.Id))
			{
				continue;
			}

			TakenRuns[match.Id] = run;
			_matched.Add(run);
		}

		if (_matched.Count > 0)
		{
			here.RemoveAll(_matched.Contains);
		}
	}

	// Notes the runs here that can be the server's, or only the first that can't be any nearer to it.
	private void FindMatches(
		uint id,
		List<AbilityInstance> here,
		int count,
		Func<NetworkEntityId, IForgeEntity?> resolve)
	{
		ServerRun run = Runs[id];

		for (int i = 0; i < count; i++)
		{
			if (here[i].ServerAbilityNumber != run.AbilityNumber
				|| Math.Max(here[i].AfterTick, JoinTick) != Math.Max(run.AfterTick, JoinTick)
				|| _matched.Contains(here[i])
				|| DoubtOfTarget(run.TargetId, here[i], resolve) is not int doubt)
			{
				continue;
			}

			float distance = Math.Abs(here[i].Magnitude - run.Magnitude);
			bool hasOtherData = run.Activation is null
				? here[i].Context?.UntypedData is not null
				: !run.Activation.HasDataOf(here[i].Context);

			// Once the tick it started in is forgotten, so can be a nearer one that's over.
			if ((distance > 0 || (hasOtherData && run.Activation is not null))
				&& here[i].AfterTick + 1 < History.OldestTick)
			{
				continue;
			}

			if (doubt == 0 && distance <= 0 && !hasOtherData)
			{
				TakenRuns[id] = here[i];
				_matched.Add(here[i]);
				_unmatched.Remove(id);
				return;
			}

			_matches.Add(new RunMatch(doubt, distance, hasOtherData, id, i));
		}
	}

	private bool HasToEnd(uint id, long tick)
	{
		return Runs[id].End?.AfterTick <= tick
			&& TakenRuns.TryGetValue(id, out AbilityInstance? here)
			&& here.IsActive;
	}

	public readonly record struct ServerAttribute(int CurrentValue, int BaseValue, int Min, int Max);

	// A run the server has, and the tick it started after. A target with no id there is 0.
	public readonly record struct ServerRun(
		bool IsFromOutside,
		uint AbilityNumber,
		uint? TargetId,
		int Level,
		float Magnitude,
		long AfterTick,
		IServerActivation? Activation,
		RunEnd? End = null);

	// The first tick whose check can have a run start again, and how long the next one waits after that.
	public readonly record struct RunRetry(long From, long Wait);

	// The tick a run ended after, or in, and the tick of the packet that said so.
	public readonly record struct RunEnd(long AfterTick, long HeardAt);

	// A run of the server's and one here that can be it, by its place in the list.
	private readonly record struct RunMatch(int Doubt, float Distance, bool HasOtherData, uint Id, int Index);
}
