// Copyright © Gamesmiths Guild.

namespace Gamesmiths.Forge.Networking.Replication;

// The server's changes to something of an entity's that the timeline can still go back to, oldest first, which a
// correction puts in at the tick each came after.
internal sealed class ServerChanges<T>(Func<T, T, bool> areSame)
	where T : class
{
	private readonly List<Change> _changes = [];

	public int Count => _changes.Count;

	public Change this[int index] => _changes[index];

	// A change sent again, or one after the same tick, takes the place of the one held for that tick. Returns whether
	// it's news.
	public bool Note(Change change)
	{
		int at = _changes.Count;

		while (at > 0 && _changes[at - 1].After >= change.After)
		{
			at--;
		}

		if (at == _changes.Count || _changes[at].After != change.After)
		{
			_changes.Insert(at, change);
			return true;
		}

		if (areSame(_changes[at].Value, change.Value))
		{
			return false;
		}

		_changes[at] = change;
		return true;
	}

	// What it was as the tick left it, or null before the first change.
	public T? At(long tick)
	{
		for (int i = _changes.Count - 1; i >= 0; i--)
		{
			if (_changes[i].After <= tick)
			{
				return _changes[i].Value;
			}
		}

		return null;
	}

	// Forgets the changes before the last one a tick had.
	public void ForgetBefore(long tick)
	{
		while (_changes.Count > 1 && _changes[1].After <= tick)
		{
			_changes.RemoveAt(0);
		}
	}

	// What a change on the server left, after the tick it came after.
	public readonly record struct Change(long After, T Value);
}
