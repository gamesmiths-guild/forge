// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Tags;

namespace Gamesmiths.Forge.Networking;

/// <summary>
/// What a client tells the server about one tick: the input frame its entity reads that tick, and the discrete
/// input events it raised, as tag indices. The only thing a client ever sends about its intent.
/// </summary>
/// <param name="Tick">The tick the command is for.</param>
/// <param name="Frame">The input frame the entity reads that tick.</param>
/// <param name="Events">The net indices of the tags of the discrete input events raised that tick, such as a menu
/// choice, in the order they were raised. Empty for most ticks.</param>
public readonly record struct InputCommand(long Tick, InputFrame Frame, ushort[] Events)
{
	/// <summary>
	/// Gets how many ticks behind the command's tick the client showed the entities it mirrors as it simulated the
	/// tick: the server tests the client's action against them as they were that long ago (<see
	/// cref="Replication.LagCompensation"/>). It travels in eighths of a tick, and as 0 when negative or not a number.
	/// </summary>
	public double ViewDelay { get; init; }

	/// <summary>
	/// Initializes a new instance of the <see cref="InputCommand"/> struct.
	/// A command with no events.
	/// </summary>
	/// <param name="tick">The tick the command is for.</param>
	/// <param name="frame">The input frame.</param>
	public InputCommand(long tick, InputFrame frame)
		: this(tick, frame, [])
	{
	}

	/// <summary>
	/// Gets the index a tag travels as in a command's <see cref="Events"/>.
	/// </summary>
	/// <param name="tagsManager">The tags manager the tag is registered in.</param>
	/// <param name="tag">The tag.</param>
	/// <returns>The tag's net index.</returns>
	public static ushort EventIndex(TagsManager tagsManager, Tag tag)
	{
		return tagsManager.GetNetIndexFromTag(tag);
	}

	/// <summary>
	/// Submits the command's events to an entity's input (<see cref="EntityInput.SubmitEvent"/>), for its next tick's
	/// input stage to raise as Forge events with the tag the index names and the entity as both source and target, so
	/// abilities triggered by the tag activate as part of the entity's tick, on the server and on the client predicting
	/// it alike. <see cref="NetworkSession.TakeInput"/> does this for the owning entity before the tick begins.
	/// </summary>
	/// <remarks>
	/// A client can send any index, so only tags that match one of <paramref name="inputEvents"/> are submitted: a
	/// client can't trigger an ability meant for a server event. An index that names no tag, or a tag that doesn't
	/// match, is skipped.
	/// </remarks>
	/// <param name="entity">The entity the input belongs to. One without an input is left as it is.</param>
	/// <param name="inputEvents">The tags a client may raise, children included, from the tags manager the indices
	/// come from.</param>
	public void SubmitEvents(IForgeEntity entity, TagContainer inputEvents)
	{
		if (entity.Input is not EntityInput input)
		{
			return;
		}

		TagsManager tagsManager = inputEvents.TagsManager;

		foreach (ushort index in Events)
		{
			if (TryGetEvent(tagsManager, index, out Tag tag) && tag.MatchesAny(inputEvents))
			{
				input.SubmitEvent(tag);
			}
		}
	}

	internal static bool TryGetEvent(TagsManager tagsManager, ushort index, out Tag eventTag)
	{
		bool isKnown = index < tagsManager.NetIndexCount;
		eventTag = isKnown ? Tag.RequestTag(tagsManager, tagsManager.GetTagKeyFromNetIndex(index)) : Tag.Empty;
		return isKnown;
	}

	// The frame an entity given the command runs with, with the command's own events in place of the frame's.
	internal InputFrame ToFrame(TagsManager tagsManager)
	{
		InputFrame frame = Frame.WithoutEvents();

		foreach (ushort index in Events)
		{
			if (TryGetEvent(tagsManager, index, out Tag eventTag))
			{
				frame = frame.WithEvent(eventTag);
			}
		}

		return frame;
	}
}
