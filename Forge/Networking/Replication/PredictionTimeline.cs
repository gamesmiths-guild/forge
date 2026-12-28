// Copyright © Gamesmiths Guild.

using System.Runtime.ExceptionServices;
using Gamesmiths.Forge.Core;

namespace Gamesmiths.Forge.Networking.Replication;

// The entities a client predicts, on one timeline. They advance through each tick together, every one beginning the
// tick before any advances, and roll back and run again together, so what one does to another comes out the same each
// time. A spawn the client makes ahead of the server joins in the tick it was made in, recorded as that tick left it
// without advancing through it, and one freed leaves in the tick it was freed in. One that left, or that a rollback
// went back to before, waits in limbo, out of the simulation and having let go of everything, until a rollback to a
// tick it was in, or a run of the tick it was made in, brings it back.
internal sealed class PredictionTimeline
{
	private readonly List<Prediction> _joining = [];

	// What a tick's record captured, kept between ticks so recording allocates no list of its own.
	private readonly List<Recorded> _recorded = [];
	private readonly ClientInput _input;

	private IForgeEntity[] _live = [];

	// What was thrown first in the tick being advanced through, by it or by a listener as a member came back in it.
	private ExceptionDispatchInfo? _thrown;
	private long _newestTick;
	private int _count;

	// The tick the members advanced through last, when it couldn't be recorded: running it again only records it.
	private long? _unrecorded;

	// Raised as a member goes to limbo, once it let go of everything.
	public event Action<IForgeEntity>? EnteredLimbo;

	// Raised as a member comes back from limbo, before it's restored.
	public event Action<IForgeEntity>? LeftLimbo;

	public int Capacity { get; }

	public double FixedDeltaTime { get; }

	public ShownLog Shown { get; }

	// Every member, in the order they joined, the ones in limbo too. The list itself, so walking it every packet boxes
	// no enumerator; only the timeline changes it.
	public List<Prediction> Members { get; } = [];

	// The members advancing with the timeline, in the order they joined.
	public IReadOnlyList<IForgeEntity> Live => _live;

	public long? NewestTick => _count == 0 ? null : _newestTick;

	public long? OldestTick => _count == 0 ? null : _newestTick - _count + 1;

	// The tick the members are at: the one last recorded, rolled back to or run again.
	public long CurrentTick { get; private set; }

	// The tick the members are advancing through, while they are.
	public long? Advancing { get; private set; }

	public PredictionTimeline(int capacity, double fixedDeltaTime, ClientInput input)
	{
		_input = input;
		Capacity = capacity;
		FixedDeltaTime = fixedDeltaTime;
		Shown = new ShownLog(this);
	}

	// Adds a member. One made while the members advance through a tick joins as the tick is recorded, as the tick left
	// it, since it was made part way through it; one added between ticks joins at the tick given.
	public void Join(Prediction member, long tick)
	{
		Members.Add(member);

		if (Advancing is not null)
		{
			_joining.Add(member);
			return;
		}

		member.JoinTick = tick;
		member.History.Record(tick);

		if (_count == 0)
		{
			_count = 1;
			_newestTick = tick;
			CurrentTick = tick;
		}

		RefreshLive();
	}

	// Takes a member out as the tick it's freed in is recorded, or the next one: it goes to limbo, for a rollback to a
	// tick it was in to bring it back.
	public void Leave(Prediction member)
	{
		if (member.State == PredictionState.InWorld)
		{
			member.State = PredictionState.Leaving;
			RefreshLive();
		}
	}

	// Takes a member off the timeline for good.
	public void Remove(Prediction member)
	{
		Members.Remove(member);
		_joining.Remove(member);
		RefreshLive();
	}

	// Puts a member in limbo now, between ticks, and keeps it there through rollbacks: this client made it, and the
	// server's word is that it didn't.
	public void Shelve(Prediction member)
	{
		member.Unconfirmed = true;

		if (member.State == PredictionState.Limbo)
		{
			return;
		}

		EntitySimulation.ThrowIfCannotRestore([member.Entity], []);
		ExceptionDispatchInfo? failure = EntitySimulation.RestoreSnapshots([member.Entity], []);
		member.State = PredictionState.Limbo;
		RefreshLive();
		Raise(EnteredLimbo, member.Entity, ref failure);
		failure?.Throw();
	}

	// Advances the members through a tick and records it, even if a handler throws in it. The first exception is handed
	// back, or thrown if the tick can't be recorded.
	public ExceptionDispatchInfo? Tick(long tick, double deltaTime)
	{
		ExceptionDispatchInfo? failure = null;
		AdvanceAndRecord(tick, deltaTime, again: false, ref failure);
		return failure;
	}

	// Advances the members through a tick no input was submitted for, with the frame the server runs it with: what was
	// held, without presses or releases, unless one was sent for it. A frame waiting for a later tick waits on.
	public ExceptionDispatchInfo? TickHeld(long tick, double deltaTime)
	{
		List<WaitingFrame> waiting = WaitingFrame.Of(_live);

		foreach (Prediction member in Members)
		{
			if (IsInWorld(member))
			{
				member.Entity.Input?.Waiting = member.InputFor(tick, _input);
			}
		}

		try
		{
			return Tick(tick, deltaTime);
		}
		finally
		{
			foreach (WaitingFrame frame in waiting)
			{
				frame.PutBack();
			}
		}
	}

	// Puts the members back as the tick left them, as one: the ones in it then are restored, coming back from limbo if
	// they left since, and the others go to limbo. The first exception a hook threw is handed back.
	public ExceptionDispatchInfo? Rollback(long tick)
	{
		var detaching = Members.Where(x => x.State != PredictionState.Limbo).Select(x => x.Entity).ToList();
		var restored = Members.Where(x => x.WasIn(tick)).ToList();
		List<EntitySnapshot> snapshots = restored.ConvertAll(x => x.History.SnapshotAt(tick));
		EntitySimulation.ThrowIfCannotRestore(detaching, snapshots);

		ExceptionDispatchInfo? failure = null;

		foreach (Prediction member in restored.Where(x => x.State == PredictionState.Limbo))
		{
			Raise(LeftLimbo, member.Entity, ref failure);
		}

		ExceptionDispatchInfo? restoring = EntitySimulation.RestoreSnapshots(detaching, snapshots);
		failure ??= restoring;
		List<IForgeEntity> entered = [];

		// The ticks after it run again, so a member that left in them is in until it leaves again.
		foreach (Prediction member in Members)
		{
			if (member.LeaveTick > tick)
			{
				member.LeaveTick = null;
			}

			if (restored.Contains(member))
			{
				member.State = PredictionState.InWorld;
			}
			else if (member.State != PredictionState.Limbo)
			{
				member.State = PredictionState.Limbo;
				entered.Add(member.Entity);
			}
		}

		_joining.Clear();
		_unrecorded = null;
		CurrentTick = tick;
		Shown.Rewind(tick);
		RefreshLive();

		foreach (IForgeEntity entity in entered)
		{
			Raise(EnteredLimbo, entity, ref failure);
		}

		return failure;
	}

	// Runs the ticks after the one the members are at again, up to the given one, each member with the input frame it
	// first ran with, or this client's for a tick it wasn't here for, and records each tick anew. The tick they're at
	// is recorded anew first, so what was put right there is what a later rollback to it brings back. A tick a handler
	// throws in doesn't keep the ones after it from running, and the first exception is handed back.
	public ExceptionDispatchInfo? Replay(long toTick)
	{
		ExceptionDispatchInfo? failure = null;
		RecordAgain();

		for (long tick = CurrentTick + 1; tick <= toTick; tick++)
		{
#pragma warning disable S3267 // Loops should be simplified with "LINQ" expressions
			foreach (Prediction member in Members)
			{
				if (IsInWorld(member))
				{
					member.Entity.Input?.Waiting = member.History.Holds(tick)
						? member.History.InputAt(tick)
						: member.InputFor(tick, _input);
				}
			}
#pragma warning restore S3267 // Loops should be simplified with "LINQ" expressions

			AdvanceAndRecord(tick, FixedDeltaTime, again: true, ref failure);
		}

		return failure;
	}

	// Records the tick the members are at anew, as it leaves the ones in the world now.
	public void RecordAgain()
	{
		Capture(inWorld: true);

		foreach (Recorded recorded in _recorded)
		{
			Store(recorded.Member, CurrentTick, recorded.Snapshot, again: true);
		}

		_recorded.Clear();
	}

	// Brings back, as it was made, a member made under the key that a rollback went back to before, now that a run of
	// the tick it was made in makes it again: it joins again as the tick is recorded, or now, made between ticks. One
	// the server's word kept out, unbound, stays in limbo. Returns the member, or null when none was made under the
	// key. What a listener throws in a tick comes out of the tick, rather than of the node making the member again.
	public Prediction? Remake(SpawnKey key, bool keptOut)
	{
		Prediction? member = Members.Find(x => x.Key == key);

		if (member?.State != PredictionState.Limbo || (keptOut && !member.IsBound))
		{
			return member;
		}

		EntitySnapshot snapshot = member.History.SnapshotAt(member.JoinTick);
		EntitySimulation.ThrowIfCannotRestore([], [snapshot]);
		ExceptionDispatchInfo? failure = null;
		Raise(LeftLimbo, member.Entity, ref failure);
		ExceptionDispatchInfo? restoring = EntitySimulation.RestoreSnapshots([], [snapshot]);
		failure ??= restoring;
		member.State = PredictionState.InWorld;
		member.Unconfirmed = false;
		member.LeaveTick = null;

		if (Advancing is null)
		{
			RefreshLive();
		}
		else
		{
			_joining.Add(member);
			_thrown ??= failure;
			return member;
		}

		failure?.Throw();
		return member;
	}

	// Brings back from limbo, at a tick its history doesn't reach, a member the server's word says is in the world: it
	// comes back as it was last recorded, and joins at the tick, for a correction from there to put it right.
	public void Rejoin(Prediction member, long tick)
	{
		EntitySnapshot snapshot = member.History.SnapshotAt(member.History.NewestTick!.Value);
		EntitySimulation.ThrowIfCannotRestore([], [snapshot]);
		ExceptionDispatchInfo? failure = null;
		Raise(LeftLimbo, member.Entity, ref failure);
		ExceptionDispatchInfo? restoring = EntitySimulation.RestoreSnapshots([], [snapshot]);
		failure ??= restoring;
		member.State = PredictionState.InWorld;
		member.LeaveTick = null;
		member.JoinTick = tick;
		member.History.Record(tick, snapshot);
		RefreshLive();
		failure?.Throw();
	}

	// After ticks ran again from a rollback: a member the rollback went back to before that no run made again is no
	// longer what this client predicts.
	public void ForgetUnmade(long from)
	{
		foreach (Prediction member in Members)
		{
			if (member.State == PredictionState.Limbo && member.JoinTick > from && member.LeaveTick is null)
			{
				member.Unconfirmed = true;
			}
		}
	}

	private static void Raise(
		Action<IForgeEntity>? announcement,
		IForgeEntity entity,
		ref ExceptionDispatchInfo? failure)
	{
		try
		{
			Listeners.Raise(announcement, entity);
		}
		catch (Exception exception)
		{
			failure ??= ExceptionDispatchInfo.Capture(exception);
		}
	}

	private static void Store(Prediction member, long tick, EntitySnapshot snapshot, bool again)
	{
		if (again && member.History.Holds(tick))
		{
			member.History.Rewrite(tick, snapshot);
		}
		else
		{
			member.History.Record(tick, snapshot);
		}
	}

	// Takes a snapshot of every member in the world, or of every member out of limbo, into the recorded list.
	private void Capture(bool inWorld)
	{
		_recorded.Clear();

		foreach (Prediction member in Members)
		{
			if (inWorld ? IsInWorld(member) : member.State != PredictionState.Limbo)
			{
				_recorded.Add(new Recorded(member, EntitySimulation.CaptureSnapshot(member.Entity)));
			}
		}
	}

	// Keeps the first exception, and throws it if the tick then can't be recorded.
	private void AdvanceAndRecord(long tick, double deltaTime, bool again, ref ExceptionDispatchInfo? failure)
	{
		if (_unrecorded != tick)
		{
			ExceptionDispatchInfo? advancing = Advance(tick, deltaTime);
			failure ??= advancing;
			_unrecorded = tick;
		}

		try
		{
			ExceptionDispatchInfo? recording = Record(tick, again);
			failure ??= recording;
			_unrecorded = null;
		}
		catch (Exception) when (failure is not null)
		{
			failure.Throw();
		}
	}

	private ExceptionDispatchInfo? Advance(long tick, double deltaTime)
	{
		Advancing = tick;

		try
		{
			EntitySimulation.Tick(_live, tick, deltaTime, ref _thrown);
		}
		catch (Exception exception)
		{
			_thrown ??= ExceptionDispatchInfo.Capture(exception);
		}

		Advancing = null;
		ExceptionDispatchInfo? failure = _thrown;
		_thrown = null;
		return failure;
	}

	// Records the tick the members just advanced through, as it left each, the ones made in it joining: the ones freed
	// in it then go to limbo, keeping the tick, and its input, for a run of it again. Every snapshot is taken first, so
	// a tick that can't be recorded changes nothing. The first exception a hook of one that goes threw is handed back.
	private ExceptionDispatchInfo? Record(long tick, bool again)
	{
		Capture(inWorld: false);

		// Most ticks no member leaves, and nothing has to let go.
		List<Prediction>? leaving = null;

		foreach (Prediction member in Members)
		{
			if (member.State == PredictionState.Leaving)
			{
				leaving ??= [];
				leaving.Add(member);
			}
		}

		ExceptionDispatchInfo? failure = null;

		if (leaving is not null)
		{
			IForgeEntity[] entities = [.. leaving.Select(x => x.Entity)];
			EntitySimulation.ThrowIfCannotRestore(entities, []);
			failure = EntitySimulation.RestoreSnapshots(entities, []);

			foreach (Prediction member in leaving)
			{
				member.State = PredictionState.Limbo;
				member.LeaveTick = tick;
			}
		}

		foreach (Recorded member in _recorded)
		{
			if (_joining.Contains(member.Member))
			{
				member.Member.JoinTick = tick;
			}

			Store(member.Member, tick, member.Snapshot, again);
		}

		_recorded.Clear();
		_joining.Clear();

		if (!again)
		{
			bool continues = _count > 0 && tick == _newestTick + 1;
			_count = continues ? Math.Min(_count + 1, Capacity) : 1;
			_newestTick = tick;
		}

		CurrentTick = tick;
		RefreshLive();

		if (leaving is not null)
		{
			foreach (Prediction member in leaving)
			{
				Raise(EnteredLimbo, member.Entity, ref failure);
			}
		}

		return failure;
	}

	private bool IsInWorld(Prediction member)
	{
		return member.State == PredictionState.InWorld && !_joining.Contains(member);
	}

	// Makes a new array only when the members in the world changed: one being advanced through keeps going over the
	// array it started with, and a tick that changes nothing allocates nothing.
	private void RefreshLive()
	{
		int count = 0;
		bool same = true;

#pragma warning disable S3267 // Loops should be simplified with "LINQ" expressions
		foreach (Prediction member in Members)
		{
			if (IsInWorld(member))
			{
				same &= count < _live.Length && ReferenceEquals(_live[count], member.Entity);
				count++;
			}
		}

		if (same && count == _live.Length)
		{
			return;
		}

		var live = new IForgeEntity[count];
		int index = 0;

		foreach (Prediction member in Members)
		{
			if (IsInWorld(member))
			{
				live[index++] = member.Entity;
			}
		}
#pragma warning restore S3267 // Loops should be simplified with "LINQ" expressions

		_live = live;
	}

	private readonly record struct Recorded(Prediction Member, EntitySnapshot Snapshot);
}
