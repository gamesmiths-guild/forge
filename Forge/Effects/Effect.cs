// Copyright © Gamesmiths Guild.

using System.Runtime.ExceptionServices;
using Gamesmiths.Forge.Attributes;
using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Effects.Calculator;
using Gamesmiths.Forge.Effects.Components;
using Gamesmiths.Forge.Effects.Magnitudes;
using Gamesmiths.Forge.Effects.Modifiers;
using Gamesmiths.Forge.Networking.Replication;
using Gamesmiths.Forge.Tags;

namespace Gamesmiths.Forge.Effects;

/// <summary>
/// A runtime version of a <see cref="Effects.EffectData"/> used to apply the effects with level and ownership
/// information.
/// </summary>
public class Effect
{
	private TagContainer? _owningTags;
	private bool _owningTagsResolved;

	// What its magnitudes last read of its networked owner and source, for when a client no longer has the entity.
	private Dictionary<LastReadKey, int[]>? _lastReads;

	// The live applications of this effect, as an intrusive list threaded through the ActiveEffects themselves, in
	// application order. They used to subscribe to the events below, but a multicast delegate copies its whole
	// invocation list on every unsubscribe, which made a crowd of applications ending together quadratic in time
	// and allocation. The list detaches in constant time, and keeps the order a restore puts the applications back in.
	private ActiveEffect? _firstApplication;
	private ActiveEffect? _lastApplication;
	private int _applicationCount;

	// Applications are notified from a copy, since one updating its evaluation can end itself or another. The copy
	// is reused across notifications; a notification raised from inside another takes its own.
	private ActiveEffect[] _notifyBuffer = [];
	private int _notifyDepth;

	/// <summary>
	/// Event triggered when the level of this effect changes, after the effect's live applications have updated
	/// their evaluation to the new level.
	/// </summary>
	public event Action<int>? OnLevelChanged;

	/// <summary>
	/// Event triggered when a <see cref="SetByCallerFloat"/> magnitude changes, after the effect's live applications
	/// have updated their evaluation to the new value.
	/// </summary>
	public event Action<Tag, float>? OnSetByCallerFloatChanged;

	/// <summary>
	/// Gets the configuration data for this effect.
	/// </summary>
	public EffectData EffectData { get; }

	/// <summary>
	/// Gets information about the ownership and source of this effect.
	/// </summary>
	public EffectOwnership Ownership { get; private set; }

	/// <summary>
	/// Gets the current level o this effect.
	/// </summary>
	public int Level { get; private set; }

	/// <summary>
	/// Gets the mapping for custom <see cref="SetByCallerFloat"/> magnitudes.
	/// </summary>
	public Dictionary<Tag, float> DataTag { get; } = [];

	// What the server's application keeps, while a client that predicts the target takes it in from there.
	internal ServerEffect? TakenIn { get; set; }

	internal TagContainer? CachedGrantedTags { get; }

	/// <summary>
	/// Initializes a new instance of the <see cref="Effect"/> class.
	/// </summary>
	/// <param name="effectData">The configuration data for this effect.</param>
	/// <param name="ownership">The ownership info for this effect.</param>
	/// <param name="level">The initial level for this effect.</param>
	public Effect(EffectData effectData, EffectOwnership ownership, int level = 1)
	{
		EffectData = effectData;
		Ownership = ownership;
		Level = level;

		foreach (IEffectComponent component in EffectData.EffectComponents)
		{
			if (component is ModifierTagsEffectComponent modifierTagsComponent)
			{
				if (CachedGrantedTags is null)
				{
					CachedGrantedTags = new TagContainer(modifierTagsComponent.TagsToAdd);
					continue;
				}

				CachedGrantedTags.AppendTags(modifierTagsComponent.TagsToAdd);
			}
		}
	}

	/// <summary>
	/// Creates an effect that continues another one: same ownership, same level, and the same
	/// <see cref="SetByCallerFloat"/> magnitudes.
	/// </summary>
	/// <remarks>
	/// <para>
	/// This is how a component spawns a child effect that should read as the parent's doing rather than as an unrelated
	/// application — a debuff riding a damage effect, or the aftermath a buff leaves behind when it ends. Ownership
	/// carries over so the child credits the same source, and the magnitudes carry over so a child keyed on the same
	/// <see cref="Tag"/> resolves to the value the caller set on the parent.
	/// </para>
	/// <para>
	/// The magnitudes are copied, not shared: setting one on the parent afterwards does not reach the child.
	/// </para>
	/// </remarks>
	/// <param name="effectData">The configuration data for the new effect.</param>
	/// <param name="parentEffect">The effect whose context the new one inherits.</param>
	/// <param name="level">The level for the new effect, usually the parent's evaluated level.</param>
	/// <returns>A new effect carrying the parent's context.</returns>
	public static Effect CreateLinkedEffect(EffectData effectData, Effect parentEffect, int level)
	{
		var linkedEffect = new Effect(effectData, parentEffect.Ownership, level);

		foreach (KeyValuePair<Tag, float> setByCaller in parentEffect.DataTag)
		{
			linkedEffect.DataTag[setByCaller.Key] = setByCaller.Value;
		}

		return linkedEffect;
	}

	/// <summary>
	/// Level up this effect by exactly one level.
	/// </summary>
	public void LevelUp()
	{
		Level++;
		NotifyChange(changedSetByCaller: null);
	}

	/// <summary>
	/// Sets the current level of this effect.
	/// </summary>
	/// <param name="level">The level for the effect to be set at.</param>
	public void SetLevel(int level)
	{
		Level = level;
		NotifyChange(changedSetByCaller: null);
	}

	/// <summary>
	/// Sets a custom magnitude to be used by <see cref="SetByCallerFloat"/> magnitudes.
	/// </summary>
	/// <param name="identifierTag">Tag used to identify a custom value to be used.</param>
	/// <param name="magnitude">The magnitude to be set for the given tag.</param>
	public void SetSetByCallerMagnitude(Tag identifierTag, float magnitude)
	{
		DataTag[identifierTag] = magnitude;
		NotifyChange(identifierTag, magnitude);
	}

	// Executes the effect, for the given application of it unless it's an instant one. A handler that throws doesn't
	// keep the rest of the execution from following, and the first exception comes out.
	internal static void Execute(
		in EffectEvaluatedData effectEvaluatedData,
		IEffectComponent[] componentInstances,
		ActiveEffect? application = null)
	{
		ExceptionDispatchInfo? failure = null;
		CustomExecution[] customExecutions = effectEvaluatedData.Effect.EffectData.CustomExecutions;
		EntityAttributes targetAttributes = effectEvaluatedData.Target.Attributes;

		// A hook can add or remove sets, so both loops walk the sets the execution started with. The hooks write in a
		// scope of their own, so no tally counts them, not even one of an execution this one runs inside.
		AttributeSet[] attributeSets = [.. targetAttributes.AttributeSets];
		AttributeChangeSet hookChanges = targetAttributes.BeginChanges();

		foreach (AttributeSet attributeSet in attributeSets)
		{
			try
			{
				attributeSet.NotifyPreEffectExecute(effectEvaluatedData);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		targetAttributes.EndChanges(hookChanges);

		// Tallied per execution, and closed before any hook runs, so the cues report what this execution did to the
		// attributes and nothing an executed hook goes on to apply.
		AttributeChangeSet changes = targetAttributes.BeginChanges();

		if (customExecutions.Length > 0)
		{
			var allModifiers = new List<ModifierEvaluatedData>(effectEvaluatedData.ModifierCount);

			for (int i = 0; i < effectEvaluatedData.ModifierCount; i++)
			{
				allModifiers.Add(effectEvaluatedData.ModifiersEvaluatedData[i]);
			}

			foreach (CustomExecution execution in customExecutions)
			{
				if (CustomExecution.ExecutionHasInvalidAttributeCaptures(
					execution,
					effectEvaluatedData.Effect,
					effectEvaluatedData.Target,
					effectEvaluatedData))
				{
					continue;
				}

				try
				{
					allModifiers.AddRange(execution.EvaluateExecution(
						effectEvaluatedData.Effect,
						effectEvaluatedData.Target,
						effectEvaluatedData));
				}
				catch (Exception exception)
				{
					failure ??= ExceptionDispatchInfo.Capture(exception);
				}
			}

			try
			{
				effectEvaluatedData.RefreshCustomCueParameters();
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}

			foreach (ModifierEvaluatedData modifier in allModifiers)
			{
				switch (modifier.ModifierOperation)
				{
					case ModifierOperation.FlatBonus:
						modifier.Attribute.ExecuteFlatModifier((int)modifier.Magnitude);
						break;

					case ModifierOperation.PercentBonus:
						modifier.Attribute.ExecutePercentModifier(modifier.Magnitude);
						break;

					case ModifierOperation.Override:
						modifier.Attribute.ExecuteOverride((int)modifier.Magnitude);
						break;
				}
			}
		}
		else
		{
			foreach (ModifierEvaluatedData modifier in effectEvaluatedData.ModifiersEvaluatedData)
			{
				switch (modifier.ModifierOperation)
				{
					case ModifierOperation.FlatBonus:
						modifier.Attribute.ExecuteFlatModifier((int)modifier.Magnitude);
						break;

					case ModifierOperation.PercentBonus:
						modifier.Attribute.ExecutePercentModifier(modifier.Magnitude);
						break;

					case ModifierOperation.Override:
						modifier.Attribute.ExecuteOverride((int)modifier.Magnitude);
						break;
				}
			}
		}

		targetAttributes.EndChanges(changes);

		targetAttributes.BeginChanges(hookChanges);

		foreach (AttributeSet attributeSet in attributeSets)
		{
			try
			{
				attributeSet.NotifyPostEffectExecute(effectEvaluatedData);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		targetAttributes.EndChanges(hookChanges);
		targetAttributes.ReleaseChanges(hookChanges);

		ExceptionDispatchInfo? telling =
			effectEvaluatedData.Target.EffectsManager.OnEffectExecuted_InternalCall(
				effectEvaluatedData,
				componentInstances,
				application,
				changes);
		failure ??= telling;

		targetAttributes.ReleaseChanges(changes);

		try
		{
			targetAttributes.ApplyPendingValueChanges();
		}
		catch (Exception exception)
		{
			failure ??= ExceptionDispatchInfo.Capture(exception);
		}

		failure?.Throw();
	}

	// Another effect with the same data, ownership, level, values and last reads, applied to nothing.
	internal Effect Copy()
	{
		Effect copy = CreateLinkedEffect(EffectData, this, Level);
		copy._lastReads = _lastReads?.ToDictionary(x => x.Key, x => (int[])x.Value.Clone());
		return copy;
	}

	// Whether the server says that one of this effect's other applications has another effect than this one does. One
	// it says nothing of yet has the effect as it is here, whose owner and source never change there.
	internal bool IsAnotherOnServer(ActiveEffect application, ServerEffect server)
	{
		bool isHandedOver = Ownership.OwnerId.Value != server.OwnerId
			|| Ownership.SourceId.Value != server.SourceId
			|| application.Handovers != server.Handovers;

		for (ActiveEffect? other = _firstApplication; other is not null; other = other.NextApplication)
		{
			if (other != application && !(other.Server?.CanShareEffectWith(server) ?? !isHandedOver))
			{
				return true;
			}
		}

		return false;
	}

	// Adds a live application at the end of the list. Each ActiveEffect attaches once per application and detaches
	// when it ends or lets go for a restore; a restore attaches again in the order the applications first took hold.
	internal void AttachApplication(ActiveEffect application)
	{
		Validation.Assert(!application.IsAttachedToEffect, "The application is already attached.");

		application.PreviousApplication = _lastApplication;
		application.NextApplication = null;
		application.IsAttachedToEffect = true;

		if (_lastApplication is null)
		{
			_firstApplication = application;
		}
		else
		{
			_lastApplication.NextApplication = application;
		}

		_lastApplication = application;
		_applicationCount++;
	}

	internal void DetachApplication(ActiveEffect application)
	{
		if (!application.IsAttachedToEffect)
		{
			return;
		}

		if (application.PreviousApplication is null)
		{
			_firstApplication = application.NextApplication;
		}
		else
		{
			application.PreviousApplication.NextApplication = application.NextApplication;
		}

		if (application.NextApplication is null)
		{
			_lastApplication = application.PreviousApplication;
		}
		else
		{
			application.NextApplication.PreviousApplication = application.PreviousApplication;
		}

		application.PreviousApplication = null;
		application.NextApplication = null;
		application.IsAttachedToEffect = false;
		_applicationCount--;
	}

	/// <summary>
	/// Gets the union of this effect's own tags and the tags it grants to its target.
	/// </summary>
	/// <remarks>
	/// Both inputs are fixed at construction, so the union is built once on first use and cached. Query filtering calls
	/// this once per effect per pass, and the union is the only case that has to allocate.
	/// </remarks>
	/// <returns>A container with both sets of tags, or <see langword="null"/> when the effect has neither.</returns>
	internal TagContainer? GetOwningTags()
	{
		if (_owningTagsResolved)
		{
			return _owningTags;
		}

		TagContainer? effectTags = EffectData.EffectTags;

		if (effectTags is null)
		{
			_owningTags = CachedGrantedTags;
		}
		else if (CachedGrantedTags is null)
		{
			_owningTags = effectTags;
		}
		else
		{
			var owningTags = new TagContainer(effectTags);
			owningTags.AppendTags(CachedGrantedTags);
			_owningTags = owningTags;
		}

		_owningTagsResolved = true;
		return _owningTags;
	}

	/// <summary>
	/// Evaluates a query against one of this effect's tag containers.
	/// </summary>
	/// <remarks>
	/// An effect that carries no container of its own is still evaluated, as an empty one, so that negative queries
	/// behave the way they read. The tags manager only supplies tag indexing, so any reachable one gives the same
	/// answer; when none is reachable the effect has no tag context at all and never matches.
	/// </remarks>
	/// <param name="query">The query to evaluate.</param>
	/// <param name="container">The container to evaluate against, or <see langword="null"/> when the effect carries
	/// none.</param>
	/// <returns><see langword="true"/> if the query matches; <see langword="false"/> otherwise.</returns>
	internal bool MatchesTagQuery(TagQuery query, TagContainer? container)
	{
		if (container is not null)
		{
			return query.Matches(container);
		}

		TagsManager? tagsManager = ResolveTagsManager();

		return tagsManager is not null && query.Matches(new TagContainer(tagsManager));
	}

	internal TagsManager? ResolveTagsManager()
	{
		return EffectData.EffectTags?.TagsManager
			?? CachedGrantedTags?.TagsManager
			?? Ownership.Source?.Tags.BaseTags.TagsManager
			?? Ownership.Owner?.Tags.BaseTags.TagsManager;
	}

	/// <summary>
	/// Gets the tags of the entity that applied this effect, for requirements evaluated against the source.
	/// </summary>
	/// <remarks>
	/// A missing source falls back to an empty container rather than to no evaluation at all, which keeps the semantics
	/// honest: it cannot satisfy required tags, but it trivially satisfies ignored ones. Building even an empty
	/// container needs a tags manager, so an effect with no tag context anywhere returns <see langword="null"/> and its
	/// caller decides what a source it cannot see means.
	/// </remarks>
	/// <returns>The source's tags, an empty container when there is no source, or <see langword="null"/> when the
	/// effect has no reachable <see cref="TagsManager"/>.</returns>
	internal TagContainer? ResolveSourceTags()
	{
		TagContainer? sourceTags = Ownership.Source?.Tags.AllTags;

		if (sourceTags is not null)
		{
			return sourceTags;
		}

		TagsManager? tagsManager = ResolveTagsManager();

		return tagsManager is null ? null : new TagContainer(tagsManager);
	}

	// Reads an attribute for a magnitude. A snapshot stays as it was first read, and an entity this client doesn't have
	// as it was last read.
	internal int ReadAttribute(
		AttributeCaptureDefinition capture,
		AttributeCalculationType calculationType,
		int finalChannel,
		IForgeEntity? target,
		EffectEvaluatedData? effectEvaluatedData)
	{
		Dictionary<AttributeSnapshotKey, int>? snapshots =
			capture.Snapshot ? effectEvaluatedData?.SnapshotAttributes : null;
		var snapshotKey = new AttributeSnapshotKey(capture.Attribute, capture.Source, calculationType, finalChannel);

		if (snapshots?.TryGetValue(snapshotKey, out int snapshot) == true)
		{
			return snapshot;
		}

		IForgeEntity? entity = capture.Source.Resolve(target, Ownership);

		if (!capture.TryGetAttribute(entity, out EntityAttribute? attribute))
		{
			return LastRead(capture)?[calculationType.IndexInAll(finalChannel)] ?? 0;
		}

		int value = calculationType.ResolveValue(attribute, finalChannel);
		snapshots?[snapshotKey] = value;

		if (capture.Source != AttributeCaptureSource.Target && entity!.NetworkId.IsValid)
		{
			// All of the attribute, since what reads it next can want another calculation of it.
			_lastReads ??= [];
			var key = new LastReadKey(entity.NetworkId, capture.Attribute);
			_lastReads[key] = AttributeCalculationTypeExtensions.ReadAll(attribute, _lastReads.GetValueOrDefault(key));
		}

		return value;
	}

	// Whether the attribute is one of an entity this client doesn't have, and was read while it did.
	internal bool HasLastRead(AttributeCaptureDefinition capture)
	{
		return LastRead(capture) is not null;
	}

	// Hands the effect to another owner or source, whose attributes and tags its live applications go on with. Each one
	// follows even if one before it throws, and the first exception is handed back. Handed over by the server, they
	// all have its values before the first component hears of it.
	internal ExceptionDispatchInfo? ChangeOwnership(EffectOwnership ownership, bool fromServer = false)
	{
		if (IsFrom(ownership))
		{
			Ownership = ownership;
			return null;
		}

		EffectOwnership previous = Ownership;
		Ownership = ownership;

		// What a magnitude last read from an entity this client no longer has is closer than reading nothing.
		bool reevaluates = (ownership.Owner != previous.Owner && !ownership.IsOwnerMissing)
			|| (ownership.Source != previous.Source && !ownership.IsSourceMissing);
		ExceptionDispatchInfo? failure = null;
		int count = CopyApplications(out ActiveEffect[] applications);

		if (fromServer)
		{
			for (int i = 0; i < count; i++)
			{
				if (applications[i].Server is ServerEffect server)
				{
					applications[i].TakeServerValues(server);
				}
			}
		}

		for (int i = 0; i < count; i++)
		{
			if (applications[i].Effect == this && applications[i].IsAttachedToEffect)
			{
				ExceptionDispatchInfo? following =
					applications[i].FollowOwnership(reevaluates, fromServer ? applications[i].Server?.Level : null);
				failure ??= following;
			}
		}

		ReleaseApplications(applications, count);
		return failure;
	}

	// The values it holds changed, and each live application evaluates them once it's settled.
	internal void PutApplicationsOutOfDate()
	{
		for (ActiveEffect? application = _firstApplication;
			application is not null;
			application = application.NextApplication)
		{
			application.PutOutOfDate();
		}
	}

	internal bool IsFrom(EffectOwnership ownership)
	{
		return ownership.Owner == Ownership.Owner && ownership.Source == Ownership.Source
			&& ownership.MissingOwner == Ownership.MissingOwner
			&& ownership.MissingSource == Ownership.MissingSource;
	}

	// Puts back whose effect it was, before its applications take hold of that owner and source again.
	internal void RestoreOwnership(EffectOwnership ownership)
	{
		Ownership = ownership;
	}

	// Puts the level back without raising OnLevelChanged.
	internal void RestoreLevel(int level)
	{
		Level = level;
	}

	// Puts the level and set by caller values back without raising OnLevelChanged or OnSetByCallerFloatChanged.
	internal void RestoreSnapshot(int level, KeyValuePair<Tag, float>[] dataTags)
	{
		RestoreLevel(level);
		DataTag.Clear();

		foreach (KeyValuePair<Tag, float> dataTag in dataTags)
		{
			DataTag.Add(dataTag.Key, dataTag.Value);
		}
	}

	internal bool CanApply(IForgeEntity target)
	{
		foreach (IEffectComponent component in EffectData.EffectComponents)
		{
			Effect effect = this;
			if (!component.CanApplyEffect(in target, in effect))
			{
				return false;
			}
		}

		return true;
	}

	// Tells each live application the level changed, or the given set-by-caller value did, and then the listeners. One
	// that throws doesn't keep the rest from hearing of it, and the first exception comes out.
	private void NotifyChange(Tag? changedSetByCaller, float magnitude = 0)
	{
		ExceptionDispatchInfo? failure = null;
		int count = CopyApplications(out ActiveEffect[] applications);

		for (int i = 0; i < count; i++)
		{
			ActiveEffect application = applications[i];

			if (application.Effect != this || !application.IsAttachedToEffect)
			{
				continue;
			}

			try
			{
				if (changedSetByCaller is Tag tag)
				{
					application.OnEffectSetByCallerFloatChanged(tag);
				}
				else
				{
					application.OnEffectLevelChanged();
				}
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		ReleaseApplications(applications, count);

		try
		{
			if (changedSetByCaller is Tag changed)
			{
				Listeners.Raise(OnSetByCallerFloatChanged, changed, magnitude);
			}
			else
			{
				Listeners.Raise(OnLevelChanged, Level);
			}
		}
		catch (Exception) when (failure is not null)
		{
			failure.Throw();
		}

		failure?.Throw();
	}

	private int CopyApplications(out ActiveEffect[] applications)
	{
		_notifyDepth++;

		if (_notifyDepth == 1)
		{
			if (_notifyBuffer.Length < _applicationCount)
			{
				_notifyBuffer = new ActiveEffect[Math.Max(_applicationCount, _notifyBuffer.Length * 2)];
			}

			applications = _notifyBuffer;
		}
		else
		{
			applications = new ActiveEffect[_applicationCount];
		}

		int count = 0;

		for (ActiveEffect? application = _firstApplication;
			application is not null;
			application = application.NextApplication)
		{
			applications[count++] = application;
		}

		return count;
	}

	private int[]? LastRead(AttributeCaptureDefinition capture)
	{
		return _lastReads?.GetValueOrDefault(
			new LastReadKey(Ownership.MissingId(capture.Source), capture.Attribute));
	}

	private void ReleaseApplications(ActiveEffect[] applications, int count)
	{
		// Cleared so the buffer doesn't keep ended applications, and their targets, reachable.
		Array.Clear(applications, 0, count);
		_notifyDepth--;
	}

	private readonly record struct LastReadKey(NetworkEntityId Entity, StringKey Attribute);
}
