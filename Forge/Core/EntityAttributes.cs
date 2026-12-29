// Copyright © Gamesmiths Guild.

using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;
using Gamesmiths.Forge.Attributes;
using Gamesmiths.Forge.Effects;

namespace Gamesmiths.Forge.Core;

/// <summary>
/// Container class which handles and manages all <see cref="AttributeSet"/>s and <see cref="EntityAttribute"/>s of an
/// entity.
/// Attributes can be accessed with the indexer.
/// </summary>
/// <remarks>
/// Initializes a new instance of the <see cref="EntityAttributes"/> class.
/// </remarks>
/// <param name="owner">The owner of this manager.</param>
public class EntityAttributes(IForgeEntity owner) : IEnumerable<EntityAttribute>
{
	private readonly List<AttributeSet> _attributeSets = [];
	private readonly HashSet<ActiveEffect> _dependentEffects = [];
	private readonly List<AttributeChangeSet> _openChanges = [];
	private readonly Stack<AttributeChangeSet> _changeSetPool = new();

	// Replaced rather than changed as a set comes or goes, since a listener can do that while a loop goes over it.
	private Dictionary<StringKey, EntityAttribute> _attributes = [];

	/// <summary>
	/// Event invoked when an attribute set is added to this entity, carrying the set.
	/// </summary>
	/// <remarks>
	/// Raised after the entity's attributes and its active effects have settled around the new set, so handlers
	/// observe the finished state.
	/// </remarks>
	public event Action<AttributeSet>? OnAttributeSetAdded;

	/// <summary>
	/// Event invoked when an attribute set is removed from this entity, carrying the set.
	/// </summary>
	/// <remarks>
	/// Raised after the set's attributes have been detached and the active effects have been re-evaluated without
	/// them. The set itself keeps its attributes and their values, so it can be added back later.
	/// </remarks>
	public event Action<AttributeSet>? OnAttributeSetRemoved;

	/// <summary>
	/// Gets the owner of this manager.
	/// </summary>
	public IForgeEntity Owner { get; } = owner;

	/// <summary>
	/// Gets the attribute sets of this entity.
	/// </summary>
	/// <remarks>
	/// Read-only: the manager keeps this list in step with the attribute mapping behind the indexer, so sets are
	/// added and removed through <see cref="AddAttributeSet"/> and <see cref="RemoveAttributeSet"/> rather than
	/// through this list.
	/// </remarks>
	public IReadOnlyList<AttributeSet> AttributeSets => _attributeSets;

	internal IReadOnlyDictionary<StringKey, EntityAttribute> AttributesMap => _attributes;

	internal IReadOnlyCollection<ActiveEffect> DependentEffects => _dependentEffects;

	// An operation part way through writing attributes keeps a change scope open.
	internal bool IsChanging => _openChanges.Count > 0;

	/// <summary>
	/// Gets the mapping for the attributes of this container.
	/// </summary>
	/// <param name="key">The attribute key.</param>
	/// <returns>The attribute for the given key.</returns>
	public EntityAttribute this[StringKey key] => _attributes[key];

	/// <summary>
	/// Initializes a new instance of the <see cref="EntityAttributes"/> class.
	/// </summary>
	/// <param name="owner">The owner of this manager.</param>
	/// <param name="attributeSet">An initial attribute set for initialization.</param>
	public EntityAttributes(IForgeEntity owner, AttributeSet attributeSet)
		: this(owner)
	{
		AttachAttributeSet(attributeSet);
	}

	/// <summary>
	/// Initializes a new instance of the <see cref="EntityAttributes"/> class.
	/// </summary>
	/// <param name="owner">The owner of this manager.</param>
	/// <param name="attributeSets">A number of attribute sets for initialization.</param>
	public EntityAttributes(IForgeEntity owner, AttributeSet[] attributeSets)
		: this(owner)
	{
		foreach (AttributeSet attributeSet in attributeSets)
		{
			AttachAttributeSet(attributeSet);
		}
	}

	/// <summary>
	/// Adds an attribute set to this manager's attribute sets while handling the mapping of
	/// <see cref="EntityAttributes"/>.
	/// </summary>
	/// <remarks>
	/// Adding a set to a live entity re-evaluates its active effects, so an effect carrying a modifier for one of the
	/// new attributes starts contributing immediately instead of waiting for something else to trigger a
	/// re-evaluation. The set keeps whatever values its attributes already hold, so a set that was removed earlier
	/// comes back exactly as it left.
	/// </remarks>
	/// <param name="attributeSet">The attribute set to be added.</param>
	/// <exception cref="ArgumentException">Thrown when the entity already has an attribute for one of this set's keys.
	/// Keys derive from the set's type name, so an entity cannot hold two instances of the same
	/// <see cref="AttributeSet"/> subclass. Nothing is changed when this throws.</exception>
	public void AddAttributeSet(AttributeSet attributeSet)
	{
		Validation.Assert(attributeSet is not null, "AttributeSet is not initialized.");
		Validation.Assert(
			Owner.EffectsManager is not null,
			"The owner's EffectsManager must exist before its attribute sets can change at runtime.");

		StringKey[] collisions = [.. attributeSet.AttributesMap.Keys.Where(_attributes.ContainsKey)];

		if (collisions.Length > 0)
		{
			throw new ArgumentException(
				$"The attribute '{collisions[0]}' is already present on this entity. Attribute keys derive from the "
				+ "set's type name, so an entity cannot hold two instances of the same AttributeSet.",
				nameof(attributeSet));
		}

		ExceptionDispatchInfo? failure = null;

		try
		{
			Owner.EffectsManager.RebuildAroundAttributeChange(() => AttachAttributeSet(attributeSet));
		}
		catch (Exception exception)
		{
			failure = ExceptionDispatchInfo.Capture(exception);
		}

		Listeners.Raise(OnAttributeSetAdded, attributeSet, ref failure);
		failure?.Throw();
	}

	/// <summary>
	/// Removes an attribute set from this manager's attribute sets while handling the mapping of
	/// <see cref="EntityAttributes"/>.
	/// </summary>
	/// <remarks>
	/// <para>Active effects survive the removal. Their modifiers for the departing attributes are unwound first and
	/// then dropped on re-evaluation, so an effect that also modifies attributes the entity keeps goes on applying
	/// those. This matches how the rest of the system treats a modifier naming an attribute the target does not have:
	/// it is skipped, not an error.</para>
	/// <para>Two consequences are worth knowing. Values already captured into an effect's snapshots are **not**
	/// rolled back, since a snapshot is a reading taken at a point in time. And an ability whose cost is charged
	/// against a departing attribute becomes uncastable, because a cost that can never be paid is refused rather than
	/// quietly skipped.</para>
	/// <para>The set is not modified: it keeps its attributes and their current values, so it can be added back to
	/// this entity later.</para>
	/// </remarks>
	/// <param name="attributeSet">The attribute set to be removed.</param>
	/// <returns><see langword="true"/> if the attribute set was found and removed; otherwise,
	/// <see langword="false"/>.</returns>
	public bool RemoveAttributeSet(AttributeSet attributeSet)
	{
		Validation.Assert(attributeSet is not null, "AttributeSet is not initialized.");
		Validation.Assert(
			Owner.EffectsManager is not null,
			"The owner's EffectsManager must exist before its attribute sets can change at runtime.");

		if (!_attributeSets.Contains(attributeSet))
		{
			return false;
		}

		ExceptionDispatchInfo? failure = null;

		try
		{
			Owner.EffectsManager.RebuildAroundAttributeChange(() => DetachAttributeSet(attributeSet));
		}
		catch (Exception exception)
		{
			failure = ExceptionDispatchInfo.Capture(exception);
		}

		ApplyPendingValueChanges(attributeSet.AttributesMap, ref failure);
		Listeners.Raise(OnAttributeSetRemoved, attributeSet, ref failure);
		failure?.Throw();

		return true;
	}

	/// <summary>
	/// Tries to get an attribute of this entity from its key.
	/// </summary>
	/// <param name="key">The attribute key.</param>
	/// <param name="attribute">The attribute for the given key.</param>
	/// <returns><see langword="true"/> if the entity has an attribute for that key; otherwise,
	/// <see langword="false"/>.</returns>
	public bool TryGetAttribute(StringKey key, [NotNullWhen(true)] out EntityAttribute? attribute)
	{
		return _attributes.TryGetValue(key, out attribute);
	}

	/// <inheritdoc/>
	public IEnumerator<EntityAttribute> GetEnumerator()
	{
		return _attributes.Values.GetEnumerator();
	}

	/// <inheritdoc/>
	IEnumerator IEnumerable.GetEnumerator()
	{
		return _attributes.Values.GetEnumerator();
	}

#pragma warning disable T0009 // Internal Styling Rule T0009
	// A listener that throws doesn't keep the other changes from being announced, and the first exception comes out.
	internal void ApplyPendingValueChanges()
	{
		ExceptionDispatchInfo? failure = null;
		ApplyPendingValueChanges(_attributes, ref failure);
		failure?.Throw();
	}

	internal bool ContainsAttribute(StringKey attributeKey)
	{
		return _attributes.ContainsKey(attributeKey);
	}

	internal void RegisterDependent(ActiveEffect activeEffect)
	{
		_dependentEffects.Add(activeEffect);
	}

	internal void UnregisterDependent(ActiveEffect activeEffect)
	{
		_dependentEffects.Remove(activeEffect);
	}

	/// <summary>
	/// Opens a scope that tallies, into the returned set, the net change every attribute write makes until
	/// <see cref="EndChanges"/> closes it. Scopes nest, and a write lands in the innermost open one, so an operation
	/// that re-enters through a hook — an event activating an ability that applies its own effects — keeps its tally
	/// apart from theirs.
	/// </summary>
	/// <param name="changes">A set closed earlier to keep adding to, when one operation spans two scopes, or
	/// <see langword="null"/> for a fresh one.</param>
	/// <returns>The set the scope tallies into.</returns>
	internal AttributeChangeSet BeginChanges(AttributeChangeSet? changes = null)
	{
		changes ??= _changeSetPool.TryPop(out AttributeChangeSet? pooled) ? pooled : new AttributeChangeSet();
		_openChanges.Add(changes);

		return changes;
	}

	/// <summary>
	/// Closes the innermost scope. Its set stays readable until <see cref="ReleaseChanges"/> hands it back.
	/// </summary>
	/// <param name="changes">The set the scope being closed tallies into.</param>
	internal void EndChanges(AttributeChangeSet changes)
	{
		Validation.Assert(
			_openChanges.Count > 0 && _openChanges[^1] == changes,
			"Change scopes close innermost first.");

		_openChanges.RemoveAt(_openChanges.Count - 1);
	}

	/// <summary>
	/// Returns a set whose scope is closed to the pool once nothing reads it anymore.
	/// </summary>
	/// <param name="changes">The set to hand back.</param>
	internal void ReleaseChanges(AttributeChangeSet changes)
	{
		changes.Clear();
		_changeSetPool.Push(changes);
	}

	internal void RecordChange(EntityAttribute attribute, int delta)
	{
		if (_openChanges.Count > 0)
		{
			_openChanges[^1].Record(attribute, delta);
		}
	}

	internal KeyValuePair<EntityAttribute, AttributeSnapshot>[] CaptureSnapshot()
	{
		var attributes = new List<KeyValuePair<EntityAttribute, AttributeSnapshot>>(_attributes.Count);

		foreach (AttributeSet attributeSet in _attributeSets)
		{
			foreach (EntityAttribute attribute in attributeSet.AttributesMap.Values)
			{
				attributes.Add(
					new KeyValuePair<EntityAttribute, AttributeSnapshot>(attribute, attribute.CaptureSnapshot()));
			}
		}

		return [.. attributes];
	}

	// Puts the sets and their values back without raising anything. The restored effects bring their own modifiers
	// back, so nothing is rebuilt around a change of sets. A set added since the snapshot leaves without the modifiers
	// the effects gave it, as a removed set does, so none comes back with it if it is added again.
	internal void RestoreSnapshot(
		AttributeSet[] attributeSets,
		KeyValuePair<EntityAttribute, AttributeSnapshot>[] attributes)
	{
		if (!_attributeSets.SequenceEqual(attributeSets))
		{
			foreach (AttributeSet attributeSet in _attributeSets.ToArray())
			{
				DetachAttributeSet(attributeSet);

				if (Array.IndexOf(attributeSets, attributeSet) < 0)
				{
					foreach (EntityAttribute attribute in attributeSet.AttributesMap.Values)
					{
						attribute.DropModifiers();
					}
				}
			}

			foreach (AttributeSet attributeSet in attributeSets)
			{
				AttachAttributeSet(attributeSet);
			}
		}

		foreach (KeyValuePair<EntityAttribute, AttributeSnapshot> attribute in attributes)
		{
			attribute.Key.RestoreSnapshot(attribute.Value);
		}
	}
#pragma warning restore T0009 // Internal Styling Rule T0009

	private static void ApplyPendingValueChanges(
		Dictionary<StringKey, EntityAttribute> attributes,
		ref ExceptionDispatchInfo? failure)
	{
		foreach (EntityAttribute attribute in attributes.Values)
		{
			try
			{
				attribute.ApplyPendingValueChanges();
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}
	}

	private void AttachAttributeSet(AttributeSet attributeSet)
	{
		_attributes = new Dictionary<StringKey, EntityAttribute>(_attributes);

		foreach (KeyValuePair<StringKey, EntityAttribute> attribute in attributeSet.AttributesMap)
		{
			_attributes.Add(attribute.Key, attribute.Value);
			attribute.Value.Container = this;
		}

		_attributeSets.Add(attributeSet);
	}

	private void DetachAttributeSet(AttributeSet attributeSet)
	{
		_attributes = new Dictionary<StringKey, EntityAttribute>(_attributes);

		foreach (KeyValuePair<StringKey, EntityAttribute> attribute in attributeSet.AttributesMap)
		{
			_attributes.Remove(attribute.Key);
			attribute.Value.Container = null;
		}

		_attributeSets.Remove(attributeSet);
	}
}
