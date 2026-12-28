// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Tags;

namespace Gamesmiths.Forge.Networking.Replication;

// The frames the server runs this client's ticks with: the one sent for each, or the one the server held where that
// never arrived. Every entity the client owns runs with them there, so one that joins here behind the newest tick takes
// the frames of the ticks since from here, having run none of them.
internal sealed class ClientInput(int capacity, TagsManager tagsManager)
{
	private readonly Entry[] _entries = new Entry[capacity];

	// The ticks the server ran without this client's input, heard of since the last check, oldest first.
	public List<MissedInput> Missed { get; } = [];

	// Whether the server gives this client's input to every entity it owns. When its host hands the input out itself,
	// only the host knows which entities run with it.
	public bool IsGiven { get; set; }

	// Notes the command as the server reads it, with its own events in place of the frame's. The first sent for a tick
	// stands, as it does there, and so does what the server said it ran the tick with.
	public void NoteSent(in InputCommand command)
	{
		Entry entry = _entries[Slot(command.Tick)];

		if (entry.Tick == command.Tick && entry.Frame is not null)
		{
			return;
		}

		InputFrame frame = command.Frame.WithoutEvents();

		foreach (ushort index in command.Events)
		{
			if (InputCommand.TryGetEvent(tagsManager, index, out Tag eventTag))
			{
				frame = frame.WithEvent(eventTag);
			}
		}

		_entries[Slot(command.Tick)] = new Entry(command.Tick, frame);
	}

	public void NoteMissed(in MissedInput missed)
	{
		Missed.Add(missed);

		for (long tick = Math.Max(missed.First, missed.Last - capacity + 1); tick <= missed.Last; tick++)
		{
			// One this old can have given its place to a newer tick.
			if (_entries[Slot(tick)].Tick <= tick)
			{
				_entries[Slot(tick)] = new Entry(tick, missed.Held);
			}
		}
	}

	// The tick's frame. One nothing is known of yet holds the frame before it, as the server does.
	public InputFrame? At(long tick)
	{
		for (long at = tick; IsGiven && at > tick - capacity; at--)
		{
			Entry entry = _entries[Slot(at)];

			if (entry.Tick == at && entry.Frame is InputFrame frame)
			{
				return at == tick ? frame : frame.WithoutEdges();
			}
		}

		return null;
	}

	public void Clear()
	{
		Array.Clear(_entries);
		Missed.Clear();
		IsGiven = false;
	}

	private int Slot(long tick)
	{
		return (int)(((tick % capacity) + capacity) % capacity);
	}

	private readonly record struct Entry(long Tick, InputFrame? Frame);
}
