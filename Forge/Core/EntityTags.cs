// Copyright © Gamesmiths Guild.

using System.Runtime.ExceptionServices;
using Gamesmiths.Forge.Tags;

namespace Gamesmiths.Forge.Core;

/// <summary>
/// Provides comprehensive tag management for an entity, integrating both original and inherited tags.
/// Tracks inherited tags with reference counts and ensures the consistency of the entity's complete tag set.
/// </summary>
public class EntityTags
{
	private readonly Dictionary<Tag, int> _modifierTagCounts = [];

	/// <summary>
	/// Event raised whenever <see cref="AllTags"/> changes, carrying that same container.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Raised after the change has landed, so the container already reflects it. A change that adds a tag the entity
	/// already had — a second effect granting the same modifier tag — raises nothing, since <see cref="AllTags"/> did
	/// not change.
	/// </para>
	/// <para>
	/// The argument is the live <see cref="AllTags"/> container, not a copy: it keeps changing after the handler
	/// returns, so read what you need inside the handler rather than storing the container.
	/// </para>
	/// </remarks>
	public event Action<TagContainer>? OnTagsChanged;

	// Raised before OnTagsChanged, for what keeps track of a tag. A handler of that event may change the tags again,
	// and the later ones then never see a tag that went and came back.
	internal event Action<TagContainer>? OnTagsTracked;

	/// <summary>
	/// Gets a container with the base tags for this entity.
	/// </summary>
	public TagContainer BaseTags { get; }

	/// <summary>
	/// Gets a container with the modifier tags for this entity (temporarily added tags).
	/// </summary>
	public TagContainer ModifierTags { get; }

	/// <summary>
	/// Gets a container with all tags (base + modifier) from the entity.
	/// </summary>
	public TagContainer AllTags { get; }

	/// <summary>
	/// Initializes a new instance of the <see cref="EntityTags"/> class.
	/// </summary>
	/// <param name="baseTags">The original, immutable tags for this entity.</param>
	public EntityTags(TagContainer baseTags)
	{
		BaseTags = baseTags;
		AllTags = new TagContainer(baseTags.TagsManager);
		ModifierTags = new TagContainer(baseTags.TagsManager);

		AllTags.AppendTags(BaseTags);
	}

	internal void AddBaseTag(Tag tag)
	{
		if (BaseTags.HasTag(tag))
		{
			return;
		}

		BaseTags.AddTagFast(tag);
		AllTags.AddTagFast(tag);

		NotifyTagsChanged();
	}

	internal void AddBaseTags(TagContainer tags)
	{
		if (BaseTags.HasAllExact(tags))
		{
			return;
		}

		BaseTags.AppendTags(tags);
		AllTags.AppendTags(tags);

		NotifyTagsChanged();
	}

	internal void RemoveBaseTag(Tag tag)
	{
		bool removedAnyTag = false;

		foreach (Tag removedTag in BaseTags.RemoveTag(tag))
		{
			removedAnyTag = true;

			if (!_modifierTagCounts.TryGetValue(removedTag, out int count) || count == 0)
			{
				AllTags.RemoveTag(removedTag);
			}
		}

		if (removedAnyTag)
		{
			NotifyTagsChanged();
		}
	}

	internal void RemoveBaseTags(TagContainer tags)
	{
		bool removedAnyTag = false;

		foreach (Tag removedTag in BaseTags.RemoveTags(tags))
		{
			removedAnyTag = true;

			if (!_modifierTagCounts.TryGetValue(removedTag, out int count) || count == 0)
			{
				AllTags.RemoveTag(removedTag);
			}
		}

		if (removedAnyTag)
		{
			NotifyTagsChanged();
		}
	}

	// Puts the tags the server sent on a mirror: the ones added since the client last heard and the ones removed, as
	// base tags, since a mirror holds no effects of its own. On an entity a client predicts, a removed tag its own
	// effects or abilities give stays for them. Raises OnTagsChanged once when anything changed.
	internal void MirrorTags(IReadOnlyList<Tag> added, IReadOnlyList<Tag> removed)
	{
		bool changed = false;

		foreach (Tag tag in added)
		{
			if (!BaseTags.HasTagExact(tag))
			{
				BaseTags.AddTagFast(tag);
				AllTags.AddTagFast(tag);
				changed = true;
			}
		}

		foreach (Tag tag in removed)
		{
			bool removedBase = BaseTags.RemoveTagExact(tag);
			bool removedAll = !(_modifierTagCounts.TryGetValue(tag, out int count) && count > 0)
				&& AllTags.RemoveTagExact(tag);
			changed = changed || removedBase || removedAll;
		}

		if (changed)
		{
			NotifyTagsChanged();
		}
	}

	// Takes every tag off a mirror, so what the server sends is all it has. Raises OnTagsChanged if it had any.
	internal void MirrorClear()
	{
		if (AllTags.IsEmpty && BaseTags.IsEmpty)
		{
			return;
		}

		BaseTags.Reset(0);
		ModifierTags.Reset(0);
		AllTags.Reset(0);
		_modifierTagCounts.Clear();
		NotifyTagsChanged();
	}

	internal void AddModifierTag(Tag tag)
	{
		if (_modifierTagCounts.TryGetValue(tag, out int modifierTagCount))
		{
			_modifierTagCounts[tag] = ++modifierTagCount;

			if (modifierTagCount != 1)
			{
				return;
			}
		}
		else
		{
			_modifierTagCounts[tag] = 1;
		}

		ModifierTags.AddTagFast(tag);
		AllTags.AddTagFast(tag);

		NotifyTagsChanged();
	}

	// A listener that throws does not keep the other tags from being counted, so what adds a set can always take all of
	// it back. The first exception is rethrown after.
	internal void AddModifierTags(TagContainer tags)
	{
		ExceptionDispatchInfo? failure = null;

		foreach (Tag tag in tags)
		{
			try
			{
				AddModifierTag(tag);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		failure?.Throw();
	}

	internal void RemoveModifierTag(Tag tag)
	{
		if (!_modifierTagCounts.TryGetValue(tag, out int modifierTagCount))
		{
			return;
		}

		_modifierTagCounts[tag] = --modifierTagCount;

		Validation.Assert(
			modifierTagCount >= 0,
			$"{nameof(modifierTagCount)} count should never reach a negative value.");

		if (modifierTagCount == 0)
		{
			ModifierTags.RemoveTagExact(tag);

			if (!BaseTags.HasTagExact(tag))
			{
				AllTags.RemoveTagExact(tag);
			}

			NotifyTagsChanged();
		}
	}

	internal void RemoveModifierTags(TagContainer tags)
	{
		ExceptionDispatchInfo? failure = null;

		foreach (Tag tag in tags)
		{
			try
			{
				RemoveModifierTag(tag);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		failure?.Throw();
	}

	// After a restore, counts tags for a holder the snapshot didn't count them for, or stops counting them for one it
	// did, without raising OnTagsChanged.
	internal void RestoreModifierTags(TagContainer tags, bool held)
	{
		foreach (Tag tag in tags)
		{
			_modifierTagCounts.TryGetValue(tag, out int count);

			if (held)
			{
				_modifierTagCounts[tag] = count + 1;

				if (count == 0)
				{
					ModifierTags.AddTagFast(tag);
					AllTags.AddTagFast(tag);
				}
			}
			else if (count > 0)
			{
				_modifierTagCounts[tag] = count - 1;

				if (count == 1)
				{
					ModifierTags.RemoveTagExact(tag);

					if (!BaseTags.HasTagExact(tag))
					{
						AllTags.RemoveTagExact(tag);
					}
				}
			}
		}
	}

	internal EntityTagsSnapshot CaptureSnapshot()
	{
		return new EntityTagsSnapshot([.. BaseTags], [.. _modifierTagCounts]);
	}

	// Puts the tags back into the same containers without raising OnTagsChanged.
	internal void RestoreSnapshot(EntityTagsSnapshot snapshot)
	{
		BaseTags.Reset(snapshot.BaseTags.Length);

		foreach (Tag tag in snapshot.BaseTags)
		{
			BaseTags.AddTagFast(tag);
		}

		_modifierTagCounts.Clear();
		ModifierTags.Reset(snapshot.ModifierTagCounts.Length);

		foreach (KeyValuePair<Tag, int> modifierTagCount in snapshot.ModifierTagCounts)
		{
			_modifierTagCounts.Add(modifierTagCount.Key, modifierTagCount.Value);

			if (modifierTagCount.Value > 0)
			{
				ModifierTags.AddTagFast(modifierTagCount.Key);
			}
		}

		AllTags.Reset(BaseTags.InternalTags.Count + ModifierTags.InternalTags.Count);
		AllTags.AppendTags(BaseTags);
		AllTags.AppendTags(ModifierTags);
	}

	private void NotifyTagsChanged()
	{
		OnTagsTracked?.Invoke(AllTags);
		Listeners.Raise(OnTagsChanged, AllTags);
	}
}
