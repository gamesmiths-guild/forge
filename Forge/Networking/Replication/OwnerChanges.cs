// Copyright © Gamesmiths Guild.

using System.Runtime.InteropServices;

namespace Gamesmiths.Forge.Networking.Replication;

// The latest changes to a set of the entity's that only its owner hears of, oldest first, each the whole set as it left
// it: the owner replays its ticks against each from the tick it came after. An owner goes back no more than some ticks,
// so only what the set was within those is kept.
internal sealed class OwnerChanges<T>(long ticksKept)
{
	private readonly List<Change> _changes = [];

	private uint _made;

	public void Note(List<T> values, long after)
	{
		Change? last = _changes.Count > 0 ? _changes[^1] : null;

		if (values.SequenceEqual(last?.Values ?? []))
		{
			return;
		}

		// One the entity made running ahead of the server's clock comes after the ones it follows, and so takes their
		// place.
		after = Math.Max(after, last?.After ?? after);

		// Only the last change in a tick tells what the tick left, unless a send already took the one before.
		if (last is not null && last.After == after && last.Stamp == ReplicatedEntity.Pending)
		{
			_changes.RemoveAt(_changes.Count - 1);
			_made--;
		}

		_changes.Add(new Change(after, [.. values], _made++));
		ForgetBefore(after - ticksKept);
	}

	// Has the send's tick take the changes no send took yet.
	public void Stamp(long tick)
	{
		for (int i = _changes.Count - 1; i >= 0 && _changes[i].Stamp == ReplicatedEntity.Pending; i--)
		{
			_changes[i].Stamp = tick;
		}

		ForgetBefore(tick - ticksKept);
	}

	public bool HasSince(long acked)
	{
		return _changes.Count > 0 && _changes[^1].Stamp > acked;
	}

	// The changes since what the owner acknowledged.
	public ReadOnlySpan<Change> Since(long acked)
	{
		return CollectionsMarshal.AsSpan(_changes)[FirstSince(acked)..];
	}

	// What the owner acknowledged the set was before those, or null when that's forgotten or it acknowledged none.
	public T[]? Before(long acked)
	{
		int first = FirstSince(acked);
		return first > 0 ? _changes[first - 1].Values : null;
	}

	private int FirstSince(long acked)
	{
		int first = _changes.Count;

		while (first > 0 && _changes[first - 1].Stamp > acked)
		{
			first--;
		}

		return first;
	}

	// Forgets the changes before the last one a tick had.
	private void ForgetBefore(long tick)
	{
		while (_changes.Count > 1 && _changes[1].After <= tick)
		{
			_changes.RemoveAt(0);
		}
	}

	// The set as a change left it, with the tick it came after, its place among all the changes and the send that took
	// it.
	public sealed class Change(long after, T[] values, uint sequence)
	{
		public uint Sequence { get; } = sequence;

		public long After { get; } = after;

		public T[] Values { get; } = values;

		public long Stamp { get; set; } = ReplicatedEntity.Pending;
	}
}
