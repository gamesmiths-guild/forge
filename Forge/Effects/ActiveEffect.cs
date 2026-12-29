// Copyright © Gamesmiths Guild.

using System.Runtime.ExceptionServices;
using Gamesmiths.Forge.Attributes;
using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Cues;
using Gamesmiths.Forge.Effects.Components;
using Gamesmiths.Forge.Effects.Duration;
using Gamesmiths.Forge.Effects.Magnitudes;
using Gamesmiths.Forge.Effects.Modifiers;
using Gamesmiths.Forge.Effects.Periodic;
using Gamesmiths.Forge.Effects.Stacking;
using Gamesmiths.Forge.Networking.Replication;
using Gamesmiths.Forge.Tags;

namespace Gamesmiths.Forge.Effects;

/// <summary>
/// Represents an active effect that is currently affecting an entity.
/// </summary>
internal sealed class ActiveEffect
{
	private readonly HashSet<Tag> _nonSnapshotSetByCallerTags;

	private readonly List<EntityAttributes> _attributeDependencies = [];

	// Whose attributes the effect reads live, which its data and components say once.
	private readonly HashSet<AttributeCaptureSource> _watchedSources;

	private double _internalTime;

	// Whether it was last evaluated from other values than the ones it has from the server now.
	private bool _isOutOfDate;

	internal delegate void ComponentCall(
		IEffectComponent component,
		IForgeEntity target,
		in ActiveEffectEvaluatedData activeEffectEvaluatedData);

	internal ActiveEffectHandle Handle { get; }

	// Whether it stands on its target: from its application, after its components heard of it, until its removal.
	internal bool IsApplied { get; private set; }

	// The Effect's list of live applications, threaded through them. See Effect.AttachApplication.
	internal ActiveEffect? PreviousApplication { get; set; }

	internal ActiveEffect? NextApplication { get; set; }

	internal bool IsAttachedToEffect { get; set; }

	// When the application took hold of what the effect itself holds outside it, after its components did.
	internal long HoldOrder { get; private set; }

	// When each component took hold of what it holds outside the effect, just before its OnActiveEffectAdded, so what
	// one grants or applies there takes hold between it and the next.
	internal long[] ComponentHoldOrders { get; }

	internal EffectEvaluatedData EffectEvaluatedData { get; }

	internal bool IsInhibited { get; private set; }

	internal double RemainingDuration { get; set; }

	internal double NextPeriodicTick { get; private set; }

	internal int ExecutionCount { get; private set; }

	// How many times a stack handed the effect to another owner.
	internal int Handovers { get; private set; }

	internal int StackCount { get; private set; }

	internal bool IsExpired => EffectData.DurationData.DurationType ==
		DurationType.HasDuration &&
		SteppedTime.HasPassed(0, RemainingDuration);

	// How long until the next of its periodic executions.
	internal double UntilNextExecution => NextPeriodicTick - _internalTime;

	// What each of the effect's cues was last applied or updated with, or null while its persistent cues aren't
	// applied: the application didn't fire them. Replaced rather than changed, so a snapshot can share it.
	internal CueParameters[]? AppliedCues { get; set; }

	// What the server says of it, on the client predicting its target, or null before that's known.
	internal ServerEffect? Server { get; private set; }

	internal EffectData EffectData => EffectEvaluatedData.Effect.EffectData;

	internal Effect Effect => EffectEvaluatedData.Effect;

	/// <summary>
	/// Gets the component instances for this active effect.
	/// </summary>
	/// <remarks>
	/// These are created via <see cref="IEffectComponent.CreateInstance"/> when the effect is applied,
	/// allowing stateful components to maintain per-effect-instance state.
	/// </remarks>
	internal IEffectComponent[] ComponentInstances { get; }

	// How many of its components, from the first, have been told of its start. The others hear nothing of it: a
	// handler can change or end it while they're being told.
	internal int StartedComponents { get; set; }

	// What its components are told of it.
	internal ActiveEffectEvaluatedData ComponentData =>
		new(Handle, EffectEvaluatedData, RemainingDuration, NextPeriodicTick, ExecutionCount);

	// A client's copy of an effect active on the server: it holds what the server says and runs nothing.
	internal bool IsMirror { get; }

	// The tick its target had last advanced through when it was applied, -1 before the target's first: it landed
	// after that tick's advance and before the next one's.
	internal long AfterTick { get; init; } = -1;

	// Whether it landed from outside its target's own ticks, from another entity or the host between ticks, rather
	// than from what the target's own tick or its setup did. A client predicting the target can't foresee those.
	internal bool IsFromOutside { get; init; }

	// Who hears of it, settled as it goes active or as a session takes its target in: Default only before any did.
	internal EffectVisibility Visibility { get; set; }

	// A predicting client's copy of an effect the server applied from outside: its executions count and time as the
	// server's do, and change nothing, since the server sends what they did.
	internal bool ExecutesOnServer { get; init; }

	// The server's number for the effect it's such a copy of, which it keeps through a rollback.
	internal uint? ServerNumber { get; set; }

	internal AttributeCaptureDefinition[] SnapshotCaptures =>
		field ??= EffectEvaluatedData.SnapshotCaptures(EffectData);

	internal ActiveEffect(
		Effect effect,
		IForgeEntity target,
		EffectApplicationContext? applicationContext,
		int level,
		int stackCount,
		float duration,
		bool isInhibited)
	{
		IsMirror = true;
		Handle = new ActiveEffectHandle(this);
		ComponentInstances = [];
		ComponentHoldOrders = [];
		_nonSnapshotSetByCallerTags = [];
		_watchedSources = [];
		StackCount = stackCount;
		IsInhibited = isInhibited;
		EffectEvaluatedData = new EffectEvaluatedData(effect, target, stackCount, level, duration, applicationContext);
	}

	internal ActiveEffect(Effect effect, IForgeEntity target, EffectApplicationContext? applicationContext)
	{
		Handle = new ActiveEffectHandle(this);

		// Create component instances for this specific effect application
		IEffectComponent[] definitions = effect.EffectData.EffectComponents;
		ComponentInstances = new IEffectComponent[definitions.Length];
		for (int i = 0; i < definitions.Length; i++)
		{
			ComponentInstances[i] = definitions[i].CreateInstance();
		}

		ComponentHoldOrders = new long[definitions.Length];

		if (effect.EffectData.StackingData.HasValue)
		{
			StackCount = effect.EffectData.StackingData.Value.InitialStack.GetValue(effect.Level);
		}
		else
		{
			StackCount = 1;
		}

		EffectEvaluatedData = new EffectEvaluatedData(
			effect,
			target,
			StackCount,
			applicationContext: applicationContext);

		_watchedSources = EffectEvaluatedData.CollectLiveCaptureSources();

		foreach (IEffectComponent component in ComponentInstances)
		{
			_watchedSources.Add(component.WatchedAttributeSource);
		}

		_nonSnapshotSetByCallerTags = [];

		ModifierMagnitude? durationMagnitude = effect.EffectData.DurationData.DurationMagnitude;
		if (durationMagnitude.HasValue
			&& durationMagnitude.Value.MagnitudeCalculationType == MagnitudeCalculationType.SetByCaller
			&& !durationMagnitude.Value.SetByCallerFloat!.Value.Snapshot)
		{
			_nonSnapshotSetByCallerTags.Add(
				effect.EffectData.DurationData.DurationMagnitude!.Value.SetByCallerFloat!.Value.Tag);
		}

		for (int i = 0; i < EffectEvaluatedData.Effect.EffectData.Modifiers.Length; i++)
		{
			SetByCallerFloat? setByCallerFloat =
				EffectEvaluatedData.Effect.EffectData.Modifiers[i].Magnitude.SetByCallerFloat;
			if (setByCallerFloat.HasValue && !setByCallerFloat.Value.Snapshot)
			{
				_nonSnapshotSetByCallerTags.Add(setByCallerFloat.Value.Tag);
			}
		}
	}

	internal void Apply(bool reApplication = false)
	{
		if (!reApplication)
		{
			IsApplied = true;
			ExecutionCount = 0;
			_internalTime = 0;
			RemainingDuration = EffectEvaluatedData.Duration;
			HoldOrder = HoldSequence.Next();

			// A change that came as it started can have bound it already.
			DetachAttributeBindings();

			foreach (EntityAttribute attribute in EffectEvaluatedData.AttributesToCapture)
			{
				attribute.OnValueChanged += Attribute_OnValueChanged;
			}

			RegisterAttributeDependencies();

			if (!IsAttachedToEffect)
			{
				Effect.AttachApplication(this);
			}
		}

		if (EffectData.PeriodicData.HasValue)
		{
			if (EffectData.PeriodicData.Value.ExecuteOnApplication &&
				!reApplication && !IsInhibited)
			{
				Execute();
			}

			if (!reApplication)
			{
				NextPeriodicTick = EffectEvaluatedData.Period;
			}
		}
		else if (!IsInhibited)
		{
			ApplyModifiers();
		}
	}

	internal void Unapply(bool reApplication = false)
	{
		if (!EffectData.PeriodicData.HasValue && !IsInhibited)
		{
			ApplyModifiers(true);
		}

		if (!reApplication)
		{
			IsApplied = false;
			StackCount = 0;

			foreach (EntityAttribute attribute in EffectEvaluatedData.AttributesToCapture)
			{
				attribute.OnValueChanged -= Attribute_OnValueChanged;
			}

			UnregisterAttributeDependencies();

			Effect.DetachApplication(this);
		}
	}

	// Whether the stack was added. It lands whole even if a handler throws, and the first exception is handed back.
	internal bool AddStack(Effect effect, out ExceptionDispatchInfo? failure, int stacks = 1)
	{
		failure = null;

		Validation.Assert(
			stacks > 0,
			"Number of stacks should be higher than 1.");

		Validation.Assert(
			EffectData.StackingData.HasValue,
			"StackingData should never be null at this point.");

		bool hasChanges = false;
		bool resetStacks = false;

		StackingData stackingData = EffectData.StackingData.Value;
		int evaluatedLevel = EffectEvaluatedData.Level;

		// We have to evaluate level before checking the stack count since the level could change.
		if (stackingData.LevelDenialPolicy.HasValue)
		{
			Validation.Assert(
				stackingData.LevelOverridePolicy.HasValue,
				"LevelOverridePolicy should never be null at this point.");

			// Determine the relationship.
			LevelComparison relation;
			if (effect.Level > evaluatedLevel)
			{
				relation = LevelComparison.Higher;
			}
			else if (effect.Level < evaluatedLevel)
			{
				relation = LevelComparison.Lower;
			}
			else
			{
				relation = LevelComparison.Equal;
			}

			// Check if the relevant flag is set in the denial policy.
			if ((stackingData.LevelDenialPolicy.Value & relation) != 0)
			{
				return false;
			}

			if ((stackingData.LevelOverridePolicy.Value & relation) != 0)
			{
				Validation.Assert(
					stackingData.LevelOverrideStackCountPolicy.HasValue,
					"LevelOverrideStackCountPolicy should never be null at this point.");

				evaluatedLevel = effect.Level;
				hasChanges = true;

				resetStacks = stackingData.LevelOverrideStackCountPolicy.Value ==
					StackLevelOverrideStackCountPolicy.ResetStacks;
			}
		}

		int stackLimit = stackingData.StackLimit.GetValue(evaluatedLevel);

		if (StackCount == stackLimit &&
			stackingData.OverflowPolicy == StackOverflowPolicy.DenyApplication)
		{
			return false;
		}

		Effect evaluatedEffect = Effect;

		if (stackingData.OwnerDenialPolicy.HasValue)
		{
			if (stackingData.OwnerDenialPolicy.Value == StackOwnerDenialPolicy.DenyIfDifferent &&
				!Effect.Ownership.HasSameOwner(effect.Ownership))
			{
				return false;
			}

			if (stackingData.OwnerOverridePolicy == StackOwnerOverridePolicy.Override &&
				!Effect.Ownership.HasSameOwner(effect.Ownership))
			{
				evaluatedEffect = effect;
				hasChanges = true;

				Validation.Assert(
					stackingData.OwnerOverrideStackCountPolicy.HasValue,
					"OwnerOverrideStackCountPolicy should never be null at this point.");

				switch (stackingData.OwnerOverrideStackCountPolicy.Value)
				{
					case StackOwnerOverrideStackCountPolicy.ResetStacks:
						resetStacks = true;
						break;

					case StackOwnerOverrideStackCountPolicy.IncreaseStacks:
						break;
				}
			}
		}

		// It can be a successful application and still not increase stack count.
		// In some cases we can even skip re-application.
		if (resetStacks)
		{
			int initialStack = stackingData.InitialStack.GetValue(evaluatedLevel);

			if (StackCount != initialStack)
			{
				StackCount = initialStack;
				hasChanges = true;
			}
		}
		else if (StackCount < stackLimit)
		{
			StackCount = Math.Min(StackCount + stacks, stackLimit);
			hasChanges = true;
		}

		bool changesOwner = evaluatedEffect != Effect;
		Handovers += changesOwner ? 1 : 0;

		try
		{
			if (hasChanges)
			{
				ReapplyEffect(evaluatedEffect, evaluatedLevel, true);
			}
			else
			{
				// Nothing was re-applied, so there are no attribute changes for the update cues to report.
				EffectEvaluatedData.Target.EffectsManager.TriggerCuesUpdate_InternalCall(this, changes: null);
			}
		}
		catch (Exception exception)
		{
			failure = ExceptionDispatchInfo.Capture(exception);
		}

		if (changesOwner)
		{
			ExceptionDispatchInfo? notifying = NotifyOwnershipChanged();
			failure ??= notifying;
		}

		if (stackingData.ApplicationRefreshPolicy == StackApplicationRefreshPolicy.RefreshOnSuccessfulApplication)
		{
			RemainingDuration = EffectEvaluatedData.Duration;
		}

		if (stackingData.ApplicationResetPeriodPolicy == StackApplicationResetPeriodPolicy.ResetOnSuccessfulApplication)
		{
			_internalTime = 0;
			NextPeriodicTick = EffectEvaluatedData.Period;
		}

		// A handler of the change can have ended the effect.
		if (stackingData.ExecuteOnSuccessfulApplication == true && IsApplied && !IsInhibited)
		{
			try
			{
				Execute();
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		return true;
	}

	// Takes a stack off, whole even if a handler throws, and hands the first exception back.
	internal ExceptionDispatchInfo? RemoveStack(EffectRemovalReason reason)
	{
		bool removed = StackCount == 1;

		if (removed)
		{
			Unapply();
			return null;
		}

		ExceptionDispatchInfo? failure =
			EffectEvaluatedData.Target.EffectsManager.OnActiveEffectUnapplied_InternalCall(this, reason);

		// A component that hears of it can end the effect.
		if (Handle.IsValid)
		{
			StackCount--;

			try
			{
				ReapplyEffect(Effect, isStackingCall: true);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		return failure;
	}

	// Calls each component that was told of the effect's start, until one ends the effect. One that throws doesn't keep
	// the others from hearing, and the first exception is handed back.
	internal ExceptionDispatchInfo? TellComponents(ComponentCall call)
	{
		ExceptionDispatchInfo? failure = null;

		for (int i = 0; i < StartedComponents && Handle.IsValid; i++)
		{
			try
			{
				call(ComponentInstances[i], EffectEvaluatedData.Target, ComponentData);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		return failure;
	}

	// A handler that throws doesn't keep the effect from advancing, and the first exception comes out.
	internal void Update(double deltaTime)
	{
		ExceptionDispatchInfo? failure = null;

		if (EffectData.DurationData.DurationType == DurationType.HasDuration)
		{
			RemainingDuration -= deltaTime;

			if (IsExpired)
			{
				ExecutePeriodicEffects(deltaTime + RemainingDuration, ref failure);

				if (EffectData.StackingData.HasValue &&
					EffectData.StackingData.Value.ExpirationPolicy ==
					StackExpirationPolicy.RemoveSingleStackAndRefreshDuration)
				{
					while (StackCount >= 1 && IsExpired)
					{
						ExceptionDispatchInfo? removing = RemoveStack(EffectRemovalReason.Expired);
						failure ??= removing;

#pragma warning disable S2589 // Boolean expressions should not be gratuitous
						if (StackCount > 0)
#pragma warning restore S2589 // Boolean expressions should not be gratuitous
						{
							double periodicDelta = Math.Min(-RemainingDuration, EffectEvaluatedData.Duration);
							ExecutePeriodicEffects(periodicDelta, ref failure);
							RemainingDuration += EffectEvaluatedData.Duration;
						}
					}

					failure?.Throw();
					return;
				}

				Unapply();
			}
			else
			{
				ExecutePeriodicEffects(deltaTime, ref failure);
			}
		}
		else
		{
			ExecutePeriodicEffects(deltaTime, ref failure);
		}

		try
		{
			EffectEvaluatedData.Target.Attributes.ApplyPendingValueChanges();
		}
		catch (Exception exception)
		{
			failure ??= ExceptionDispatchInfo.Capture(exception);
		}

		failure?.Throw();
	}

	internal void SetMirrored(int level, int stackCount, float duration, bool isInhibited)
	{
		StackCount = stackCount;
		IsInhibited = isInhibited;
		EffectEvaluatedData.SetMirrored(stackCount, level, duration);
	}

	internal void SetMirroredExecutionCount(int executionCount)
	{
		ExecutionCount = executionCount;
	}

	// Takes what the server says of this application, on the client predicting its target. The server can have applied
	// different effects where the same one was applied here, and each application goes on with one of its own then.
	internal void FollowServer(ServerEffect server)
	{
		Server = server;

		if (!IsAttachedToEffect || !Effect.IsAnotherOnServer(this, server))
		{
			return;
		}

		Effect own = Effect.Copy();
		Effect.DetachApplication(this);
		EffectEvaluatedData.HandTo(own);
		own.AttachApplication(this);
	}

	// Puts the effect as the server says a tick left it, on the client predicting its target. A level, set by caller
	// values or a stack count that changed re-evaluate it as any change of them does, and an inhibition that changed
	// applies. It takes all of it even if a handler throws, and the first exception is handed back.
	internal ExceptionDispatchInfo? TakeServerState(
		ServerEffect server,
		long tick,
		double fixedDeltaTime,
		int executionCount)
	{
		ExceptionDispatchInfo? failure = null;

		TakeServerValues(server);

		if (_isOutOfDate)
		{
			try
			{
				ReapplyEffect(Effect, server.Level);
			}
			catch (Exception exception)
			{
				failure = ExceptionDispatchInfo.Capture(exception);
			}

			// A handler of the change can end it, and the server's effect is taken in again.
			if (!Handle.IsValid)
			{
				return failure;
			}
		}

		try
		{
			SetInhibit(server.IsInhibited);
		}
		catch (Exception exception)
		{
			failure ??= ExceptionDispatchInfo.Capture(exception);
		}

		if (server.IsTimed)
		{
			RemainingDuration = Math.Max(((server.EndTick - tick) * fixedDeltaTime) - server.EndEarly, 0);
		}

		// Before the tick it's known for, its clock is the one it started with here.
		if (server.NextTick is long next && tick >= server.ClockTick)
		{
			double until = ((next - tick) * fixedDeltaTime) - server.NextEarly;
			NextPeriodicTick = _internalTime + SteppedTime.UntilNext(until, EffectEvaluatedData.Period);
		}

		ExecutionCount = executionCount;
		return failure;
	}

	// Hands the effect to the owner and source the server has it from, with the values its magnitudes keep there, so
	// the components that hear of the new owner find them in place. Where neither the former owner nor the new one is
	// networked, only the count of handovers tells of it.
	internal ExceptionDispatchInfo? FollowServerOwner(ServerEffect server, EffectOwnership ownership)
	{
		if (!Effect.IsFrom(ownership))
		{
			return Effect.ChangeOwnership(ownership, fromServer: true);
		}

		if (Handovers == server.Handovers)
		{
			return null;
		}

		TakeServerValues(server);
		return FollowOwnership(reevaluates: false, server.Level);
	}

	// Has what the server evaluates the effect from, without evaluating it.
	internal void TakeServerValues(ServerEffect server)
	{
		if (!SameDataTags(server.SetByCallers))
		{
			Effect.PutApplicationsOutOfDate();
		}

		_isOutOfDate |= StackCount != server.StackCount || EffectEvaluatedData.Level != server.Level;
		StackCount = server.StackCount;
		Handovers = server.Handovers;
		Effect.RestoreSnapshot(server.EffectLevel, server.SetByCallers);
		_isOutOfDate |= EffectEvaluatedData.KeepSetByCallers(server.KeptSetByCallers);
		_isOutOfDate |= EffectEvaluatedData.KeepAttributes(server.KeptAttributes, SnapshotCaptures);
		_isOutOfDate |= server.KnowsContext && EffectEvaluatedData.KeepContext(server.Context);
	}

	internal void PutOutOfDate()
	{
		_isOutOfDate = true;
	}

	// Goes on with the attributes and tags of the owner and source the effect was handed to. What's left of its
	// duration stays: this happens on a client, which has it from the server. The components hear of it even if a
	// handler of the re-application throws, and the first exception is handed back.
	internal ExceptionDispatchInfo? FollowOwnership(bool reevaluates, int? level = null)
	{
		ExceptionDispatchInfo? failure = null;

		try
		{
			RebindAttributes();

			if (reevaluates || _isOutOfDate)
			{
				ReapplyEffect(Effect, level);
			}
		}
		catch (Exception exception)
		{
			failure = ExceptionDispatchInfo.Capture(exception);
		}

		ExceptionDispatchInfo? notifying = NotifyOwnershipChanged();
		return failure ?? notifying;
	}

	// Reads the other entities its magnitudes follow again after a restore, which brought back what they were read as
	// then, and not those entities. One this client doesn't have is as it was last read, which can be since. An
	// exception from a handler of the change is handed back.
	internal ExceptionDispatchInfo? ReadOthersAgain()
	{
		if (_watchedSources.All(
			x => x.Resolve(EffectEvaluatedData.Target, Effect.Ownership) == EffectEvaluatedData.Target))
		{
			return null;
		}

		try
		{
			EffectEvaluatedData now = EffectEvaluatedData.Copy();
			now.ReEvaluate(Effect, StackCount);

			if (!SteppedTime.AreSame(EffectEvaluatedData.Duration, now.Duration)
				|| ModifiersChanged(EffectEvaluatedData.ModifiersEvaluatedData, now.ModifiersEvaluatedData))
			{
				UpdateEffectEvaluation();
			}

			return null;
		}
		catch (Exception exception)
		{
			return ExceptionDispatchInfo.Capture(exception);
		}
	}

	internal void DetachAttributeBindings()
	{
		foreach (EntityAttribute attribute in EffectEvaluatedData.AttributesToCapture)
		{
			attribute.OnValueChanged -= Attribute_OnValueChanged;
		}
	}

	internal ActiveEffectSnapshot CaptureSnapshot()
	{
		object?[] components = new object?[ComponentInstances.Length];

		for (int i = 0; i < components.Length; i++)
		{
			components[i] = ComponentInstances[i].CaptureSnapshot();
		}

		return new ActiveEffectSnapshot(
			RemainingDuration,
			NextPeriodicTick,
			_internalTime,
			ExecutionCount,
			Handovers,
			StackCount,
			IsInhibited,
			EffectEvaluatedData.Copy(),
			Effect.Ownership,
			Effect.Level,
			[.. Effect.DataTag],
			components,
			AppliedCues);
	}

	// Puts the effect back into this same object, silently, so its handle and its evaluated data are the ones that
	// already point at it. A component that throws doesn't keep the others from being put back, and the first exception
	// is handed back.
	internal ExceptionDispatchInfo? RestoreSnapshot(ActiveEffectSnapshot snapshot)
	{
		Handle.Restore(this);
		IsApplied = true;
		RemainingDuration = snapshot.RemainingDuration;
		NextPeriodicTick = snapshot.NextPeriodicTick;
		_internalTime = snapshot.InternalTime;
		ExecutionCount = snapshot.ExecutionCount;
		Handovers = snapshot.Handovers;
		StackCount = snapshot.StackCount;
		IsInhibited = snapshot.IsInhibited;
		AppliedCues = snapshot.AppliedCues;
		EffectEvaluatedData.RestoreSnapshot(snapshot.EffectEvaluatedData);
		Effect.RestoreOwnership(snapshot.EffectOwnership);
		Effect.RestoreSnapshot(snapshot.EffectLevel, snapshot.EffectDataTags);

		ExceptionDispatchInfo? failure = null;

		for (int i = 0; i < ComponentInstances.Length; i++)
		{
			try
			{
				ComponentInstances[i].RestoreSnapshot(snapshot.Components[i]);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		return failure;
	}

	// Keeps what an update sends to cues the effect holds applied.
	internal void UpdateAppliedCues(ReadOnlySpan<int> magnitudes)
	{
		if (AppliedCues is null)
		{
			return;
		}

		CueData[] cues = EffectData.Cues;

		for (int i = 0; i < cues.Length; i++)
		{
			if (!CuesManager.SameParameters(
				AppliedCues[i],
				CuesManager.ParametersOf(EffectEvaluatedData, cues[i], magnitudes[i])))
			{
				AppliedCues = CuesManager.ParametersOf(EffectEvaluatedData, magnitudes);
				return;
			}
		}
	}

	// The persistent cues the effect holds applied on its target, for a restore to compare.
	internal void AddPersistentCues(List<PersistentCue> cues)
	{
		if (AppliedCues is not CueParameters[] parameters)
		{
			return;
		}

		CueData[] cueData = EffectData.Cues;

		for (int i = 0; i < cueData.Length; i++)
		{
			if (cueData[i].CueTags is not TagContainer cueTags)
			{
				continue;
			}

			foreach (Tag cueTag in cueTags)
			{
				cues.Add(new PersistentCue(EffectEvaluatedData, cueTag, EffectEvaluatedData.Target, parameters[i]));
			}
		}
	}

	// The effect's own subscriptions and each component's, with the order each took hold in, for an entity restore to
	// let go and take hold again across the entity.
	internal void AddHolds(List<EntityHold> holds)
	{
		if (IsMirror)
		{
			return;
		}

		holds.Add(new EntityHold(HoldOrder, this));

		for (int i = 0; i < ComponentInstances.Length; i++)
		{
			holds.Add(new EntityHold(ComponentHoldOrders[i], this, Component: i));
		}
	}

	// Lets go of what one of the effect's components, or the effect itself, holds outside it before an entity restore
	// puts its state back.
	internal void DetachForRestore(int? component)
	{
		if (component is int index)
		{
			ComponentInstances[index].OnRestoreDetach(
				EffectEvaluatedData.Target,
				new ActiveEffectEvaluatedData(
					Handle,
					EffectEvaluatedData,
					RemainingDuration,
					NextPeriodicTick,
					ExecutionCount));

			return;
		}

		Effect.DetachApplication(this);
		UnregisterAttributeDependencies();
		DetachAttributeBindings();
	}

	// Takes hold again, after an entity restore put the effect's state back.
	internal void AttachForRestore(int? component)
	{
		if (component is int index)
		{
			ComponentInstances[index].OnRestoreAttach(
				EffectEvaluatedData.Target,
				new ActiveEffectEvaluatedData(
					Handle,
					EffectEvaluatedData,
					RemainingDuration,
					NextPeriodicTick,
					ExecutionCount));

			return;
		}

		foreach (EntityAttribute attribute in EffectEvaluatedData.AttributesToCapture)
		{
			attribute.OnValueChanged += Attribute_OnValueChanged;
		}

		RegisterAttributeDependencies();
		Effect.AttachApplication(this);
	}

	internal bool RebuildAfterAttributeChange(ref ExceptionDispatchInfo? failure)
	{
		float previousDuration = EffectEvaluatedData.Duration;
		ModifierEvaluatedData[] previousModifiers = EffectEvaluatedData.ModifiersEvaluatedData;

		// A calculator that throws leaves the effect without modifiers.
		try
		{
			EffectEvaluatedData.ReEvaluate(Effect, StackCount);
		}
		catch (Exception exception)
		{
			failure ??= ExceptionDispatchInfo.Capture(exception);
		}

		EffectEvaluatedData.RefreshAttributesToCapture();

		foreach (EntityAttribute attribute in EffectEvaluatedData.AttributesToCapture)
		{
			attribute.OnValueChanged += Attribute_OnValueChanged;
		}

		RegisterAttributeDependencies();

		Apply(reApplication: true);

		bool durationChanged = false;

		if (EffectData.DurationData.DurationMagnitude.HasValue)
		{
			float updatedDuration = EffectEvaluatedData.Duration;

			durationChanged = !SteppedTime.AreSame(previousDuration, updatedDuration);

			if (durationChanged)
			{
				RemainingDuration += updatedDuration - previousDuration;
			}

			if (IsExpired && StackCount == 1)
			{
				Unapply();
				EffectEvaluatedData.Target.EffectsManager.RemoveActiveEffect_InternalCall(this, ref failure);

				return false;
			}
		}

		return durationChanged || ModifiersChanged(previousModifiers, EffectEvaluatedData.ModifiersEvaluatedData);
	}

	// Has the effect start inhibited, as one of its components says, unless that changes before it's applied.
	internal void StartInhibited()
	{
		IsInhibited = true;
	}

	internal void SetInhibit(bool value)
	{
		if (IsInhibited == value || IsMirror)
		{
			return;
		}

		IsInhibited = value;

		// Its components are told once it's applied.
		if (!IsApplied)
		{
			return;
		}

		if (EffectData.PeriodicData.HasValue)
		{
			if (IsInhibited)
			{
				return;
			}

			ExceptionDispatchInfo? failure = null;

			if (EffectData.PeriodicData.Value.PeriodInhibitionRemovedPolicy
				== PeriodInhibitionRemovedPolicy.ExecuteAndResetPeriod)
			{
				try
				{
					Execute();
				}
				catch (Exception exception)
				{
					failure ??= ExceptionDispatchInfo.Capture(exception);
				}
			}

			if (EffectData.PeriodicData.Value.PeriodInhibitionRemovedPolicy
				!= PeriodInhibitionRemovedPolicy.NeverReset)
			{
				NextPeriodicTick = _internalTime + EffectEvaluatedData.Period;
			}

			failure?.Throw();
			return;
		}

		ApplyModifiers(IsInhibited);

		EffectEvaluatedData.Target.EffectsManager.OnActiveEffectChanged_InternalCall(this)?.Throw();
	}

	// Called by the Effect for each live application when its level changes.
	internal void OnEffectLevelChanged()
	{
		if (EffectData.SnapshotLevel)
		{
			return;
		}

		EffectEvaluatedData.FollowLevel(Effect.Level);
		UpdateEffectEvaluation();
	}

	// Called by the Effect for each live application when one of its set-by-caller values changes.
	internal void OnEffectSetByCallerFloatChanged(Tag identifierTag)
	{
		if (!_nonSnapshotSetByCallerTags.Contains(identifierTag))
		{
			return;
		}

		UpdateEffectEvaluation();
	}

	private static bool ModifiersChanged(ModifierEvaluatedData[] previous, ModifierEvaluatedData[] current)
	{
		if (previous.Length != current.Length)
		{
			return true;
		}

		for (int i = 0; i < previous.Length; i++)
		{
			if (!previous[i].Equals(current[i]))
			{
				return true;
			}
		}

		return false;
	}

	private void ExecutePeriodicEffects(double deltaTime, ref ExceptionDispatchInfo? failure)
	{
		_internalTime += deltaTime;

		if (EffectData.PeriodicData.HasValue)
		{
			// What an execution sets off can end the effect.
			while (IsApplied && SteppedTime.HasPassed(_internalTime, NextPeriodicTick))
			{
				if (!IsInhibited)
				{
					try
					{
						Execute();
					}
					catch (Exception exception)
					{
						failure ??= ExceptionDispatchInfo.Capture(exception);
					}
				}

				NextPeriodicTick += EffectEvaluatedData.Period;
			}
		}
	}

	private void RegisterAttributeDependencies()
	{
		UnregisterAttributeDependencies();

		foreach (AttributeCaptureSource captureSource in _watchedSources)
		{
			IForgeEntity? entity = captureSource.Resolve(EffectEvaluatedData.Target, Effect.Ownership);

			if (entity is null
				|| entity == EffectEvaluatedData.Target
				|| _attributeDependencies.Contains(entity.Attributes))
			{
				continue;
			}

			entity.Attributes.RegisterDependent(this);
			_attributeDependencies.Add(entity.Attributes);
		}
	}

	private void UnregisterAttributeDependencies()
	{
		foreach (EntityAttributes attributeDependency in _attributeDependencies)
		{
			attributeDependency.UnregisterDependent(this);
		}

		_attributeDependencies.Clear();
	}

	private void RebindAttributes()
	{
		DetachAttributeBindings();
		EffectEvaluatedData.RefreshAttributesToCapture();

		foreach (EntityAttribute attribute in EffectEvaluatedData.AttributesToCapture)
		{
			attribute.OnValueChanged += Attribute_OnValueChanged;
		}

		RegisterAttributeDependencies();
	}

	private ExceptionDispatchInfo? NotifyOwnershipChanged()
	{
		return TellComponents(static (component, target, in data) => component.OnOwnershipChanged(target, data));
	}

	private void ReapplyEffect(Effect effect, int? level = null, bool isStackingCall = false)
	{
		// Tallied across the unapply and the re-application, and closed before any hook runs, so the update cues report
		// the net change this re-application made and nothing a changed hook goes on to apply.
		EntityAttributes targetAttributes = EffectEvaluatedData.Target.Attributes;
		AttributeChangeSet changes = targetAttributes.BeginChanges();

		Effect previousEffect = Effect;
		ExceptionDispatchInfo? failure = null;
		_isOutOfDate = false;

		Unapply(true);

		// A calculator that throws leaves the effect without modifiers.
		try
		{
			EffectEvaluatedData.ReEvaluate(effect, StackCount, level);
		}
		catch (Exception exception)
		{
			failure = ExceptionDispatchInfo.Capture(exception);
		}

		// An owner override hands the application over to the new owner's effect, and to the new owner's attributes.
		if (Effect != previousEffect)
		{
			previousEffect.DetachApplication(this);
			RebindAttributes();
			Effect.AttachApplication(this);
		}

		Apply(reApplication: true);

		targetAttributes.EndChanges(changes);

		EffectEvaluatedData effectEvaluatedData = EffectEvaluatedData;
		EffectsManager effectsManager = effectEvaluatedData.Target.EffectsManager;

		// Read before the changed hooks, on the state this re-application left, and dispatched after them, on a handle
		// the hooks saw whole.
		CueData[] cues = effectEvaluatedData.Effect.EffectData.Cues;
		Span<int> cueMagnitudes = cues.Length <= CuesManager.MaxStackCueMagnitudes
			? stackalloc int[cues.Length]
			: new int[cues.Length];
		bool triggerCues = (!Effect.EffectData.SuppressStackingCues || !isStackingCall)
			&& CuesManager.TryCaptureCueMagnitudes(
				in effectEvaluatedData,
				CueTriggerRequirement.OnUpdate,
				changes,
				cueMagnitudes);

		ExceptionDispatchInfo? telling = effectsManager.OnActiveEffectChanged_InternalCall(this);
		failure ??= telling;

		if (triggerCues && Handle.IsValid)
		{
			try
			{
				effectsManager.TriggerCuesUpdate_InternalCall(this, cueMagnitudes);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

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

	private void ApplyModifiers(bool unapply = false)
	{
		if (!IsApplied)
		{
			return;
		}

		foreach (ModifierEvaluatedData modifier in EffectEvaluatedData.ModifiersEvaluatedData)
		{
			switch (modifier.ModifierOperation)
			{
				case ModifierOperation.FlatBonus:
					if (unapply)
					{
						modifier.Attribute.RemoveFlatModifier(
							(int)modifier.Magnitude,
							modifier.Channel,
							modifier.AggregationMode);
						break;
					}

					modifier.Attribute.AddFlatModifier(
						(int)modifier.Magnitude,
						modifier.Channel,
						modifier.AggregationMode);
					break;

				case ModifierOperation.PercentBonus:
					if (unapply)
					{
						modifier.Attribute.RemovePercentModifier(
							modifier.Magnitude,
							modifier.Channel,
							modifier.AggregationMode);
						break;
					}

					modifier.Attribute.AddPercentModifier(
						modifier.Magnitude,
						modifier.Channel,
						modifier.AggregationMode);
					break;

				case ModifierOperation.Override:
					Validation.Assert(
						modifier.AttributeOverride is not null,
						"AttributeOverrideData should never be null at this point.");

					if (unapply)
					{
						modifier.Attribute.ClearOverride(modifier.AttributeOverride.Value);
						break;
					}

					modifier.Attribute.AddOverride(modifier.AttributeOverride.Value);
					break;
			}
		}
	}

	private bool SameDataTags(KeyValuePair<Tag, float>[] setByCallers)
	{
		if (Effect.DataTag.Count != setByCallers.Length)
		{
			return false;
		}

		foreach (KeyValuePair<Tag, float> setByCaller in setByCallers)
		{
#pragma warning disable S1244 // Copies of the same value, which match exactly or not at all.
			if (!Effect.DataTag.TryGetValue(setByCaller.Key, out float value) || !value.Equals(setByCaller.Value))
#pragma warning restore S1244 // Copies of the same value, which match exactly or not at all.
			{
				return false;
			}
		}

		return true;
	}

	private void Execute()
	{
		if (!ExecutesOnServer)
		{
			EffectsManager effects = EffectEvaluatedData.Target.EffectsManager;
			bool outside = effects.IsExecutingOutsideEffect;
			effects.IsExecutingOutsideEffect = outside || IsFromOutside;

			try
			{
				EffectEvaluatedData effectEvaluatedData = EffectEvaluatedData;
				Effect.Execute(in effectEvaluatedData, ComponentInstances, this);
			}
			finally
			{
				effects.IsExecutingOutsideEffect = outside;
				ExecutionCount++;
			}

			return;
		}

		ExecutionCount++;
	}

	private void UpdateEffectEvaluation()
	{
		if (!EffectData.DurationData.DurationMagnitude.HasValue)
		{
			ReapplyEffect(Effect);
			return;
		}

		float updatedDuration = EffectEvaluatedData.EvaluateDuration(EffectData.DurationData);

		if (!SteppedTime.AreSame(EffectEvaluatedData.Duration, updatedDuration))
		{
			RemainingDuration += updatedDuration - EffectEvaluatedData.Duration;
		}

		if (IsExpired && StackCount == 1)
		{
			Unapply();
			ExceptionDispatchInfo? failure = null;
			EffectEvaluatedData.Target.EffectsManager.RemoveActiveEffect_InternalCall(this, ref failure);
			failure?.Throw();
			return;
		}

		ReapplyEffect(Effect);
	}

	private void Attribute_OnValueChanged(EntityAttribute attribute, int change)
	{
		if (!EffectEvaluatedData.AttributesToCapture.Contains(attribute))
		{
			return;
		}

		UpdateEffectEvaluation();
	}
}
