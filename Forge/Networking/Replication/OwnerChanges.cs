// Copyright © Gamesmiths Guild.

using System.Runtime.InteropServices;

namespace Gamesmiths.Forge.Networking.Replication;

// The latest changes to a set of the entity's that only its owner hears of, oldest first, each the whole set as it left
// it: the owner replays its ticks against each from the tick it came after.
internal sealed class OwnerChanges<T>
{
	// How many are kept for an owner that hasn't heard of them, far more than a round trip sees; past it, the oldest a
	// send took go, and past what a packet carries, the oldest of any, far older than an owner can go back to.
	private const int MaxKept = 16;

	private readonly List<Change> _changes = [];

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
		}

		_changes.Add(new Change(after, [.. values]));

		while (_changes.Count > MaxKept
			&& (_changes[0].Stamp != ReplicatedEntity.Pending || _changes.Count > ReplicationCodec.MaxCount))
		{
			_changes.RemoveAt(0);
		}
	}

	// Has the send's tick take the changes no send took yet.
	public void Stamp(long tick)
	{
		for (int i = _changes.Count - 1; i >= 0 && _changes[i].Stamp == ReplicatedEntity.Pending; i--)
		{
			_changes[i].Stamp = tick;
		}
	}

	public bool HasSince(long acked)
	{
		return _changes.Count > 0 && _changes[^1].Stamp > acked;
	}

	// The changes since what the owner acknowledged.
	public ReadOnlySpan<Change> Since(long acked)
	{
		int first = _changes.Count;

		while (first > 0 && _changes[first - 1].Stamp > acked)
		{
			first--;
		}

		return CollectionsMarshal.AsSpan(_changes)[first..];
	}

	// The set as a change left it, with the tick it came after and the send that took it.
	public sealed class Change(long after, T[] values)
	{
		public long After { get; } = after;

		public T[] Values { get; } = values;

		public long Stamp { get; set; } = ReplicatedEntity.Pending;
	}
}
