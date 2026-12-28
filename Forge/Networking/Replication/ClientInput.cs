// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Tags;

namespace Gamesmiths.Forge.Networking.Replication;

// The commands this client sent, for an entity that joins behind the newest tick to run the ticks since with.
internal sealed class ClientInput(int capacity, TagsManager tagsManager)
{
	private readonly InputCommand?[] _commands = new InputCommand?[capacity];

	// Whether the server gives this client's commands to every entity it owns, as far as it said. When its host hands
	// them out itself, only the host knows which entities the next ones go to.
	public bool IsGiven { get; set; }

	// Notes every command of a packet. One sent anew for a tick is what this client ran it with.
	public void NoteSent(IReadOnlyList<InputCommand> commands)
	{
		for (int i = 0; i < commands.Count; i++)
		{
			_commands[Slot(commands[i].Tick)] = commands[i];
		}
	}

	public InputFrame? At(long tick)
	{
		return _commands[Slot(tick)] is InputCommand command && command.Tick == tick
			? command.ToFrame(tagsManager)
			: null;
	}

	public void Clear()
	{
		Array.Clear(_commands);
		IsGiven = false;
	}

	private int Slot(long tick)
	{
		return (int)(((tick % capacity) + capacity) % capacity);
	}
}
