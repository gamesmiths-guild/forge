// Copyright © Gamesmiths Guild.

using System.Runtime.ExceptionServices;
using Gamesmiths.Forge.Attributes;
using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Cues;
using Gamesmiths.Forge.Effects.Components;
using Gamesmiths.Forge.Effects.Duration;
using Gamesmiths.Forge.Effects.Stacking;
using Gamesmiths.Forge.Networking;
using Gamesmiths.Forge.Networking.Replication;
using Gamesmiths.Forge.Tags;

namespace Gamesmiths.Forge.Effects;

/// <summary>
/// Manages the <see cref="Effect"/> application and instances of an entity.
/// </summary>
/// <remarks>
/// On a client's mirror of a networked entity it holds what the server says is active: the queries answer as they do on
/// the server, and <see cref="OnActiveEffectAdded"/>, <see cref="OnActiveEffectChanged"/> and
/// <see cref="OnActiveEffectRemoved"/> follow those effects. Nothing else runs: no modifiers, periodic executions,
/// components or cues, nothing applies or removes, and instant effects never reach it, since what they do arrives as
/// attribute values and cues.
/// </remarks>
/// <param name="owner">The owner of this manager.</param>
/// <param name="cuesManager">The cues manager to be used to trigger cues by this effects manager.</param>
public class EffectsManager(IForgeEntity owner, CuesManager cuesManager)
{
	/// <summary>
	/// How deep an effect application may cascade into further applications before the chain is treated as a cycle.
	/// </summary>
	/// <remarks>
	/// Components that apply effects — <see cref="AdditionalEffectsEffectComponent"/> above all — make it possible for
	/// A to apply B while B applies A. The limit is high enough that no honest chain of effects reaches it and low
	/// enough to stop a cycle long before the call stack does.
	/// </remarks>
	private const int MaxApplicationDepth = 16;

	private readonly CuesManager _cuesManager = cuesManager;

	private readonly List<ActiveEffect> _activeEffects = [];

	private readonly List<IEffectApplicationBlocker> _applicationBlockers = [];

	// Reused by every update, so a tick allocates nothing. Sharing one list is what makes the update non-re-entrant.
	private readonly List<ActiveEffect> _updateBuffer = [];

	// The tag grants a lag-compensated check put as the hit's instigator saw them, with whether each was put in.
	private readonly List<HeldGrant> _heldGrants = [];

	// The effects being removed, one inside another's removal included, and how many of each one's tag grants its
	// removal took away so far.
	private readonly Dictionary<ActiveEffect, int> _removals = [];

	private int _applicationDepth;

	// Removals and updates in progress, which like applications run callbacks part way through.
	private int _changeDepth;

	private bool _updating;

	// Set once the owner is torn down, after which nothing applies to it.
	private bool _tornDown;

	// Set while a predicting client applies an effect the server says is on the owner, with where it came from there.
	private bool _applyingServerEffect;

	private bool _serverEffectFromOutside;

	// The effects held as a lag-compensated hit's instigator saw them, while a check reads them, and whether each was
	// there then.
	private LagCompensation.HeldEffect[]? _held;

	private bool[]? _heldThen;

	/// <summary>
	/// Event triggered whenever an effect lands on the owner, carrying its evaluated data.
	/// </summary>
	/// <remarks>
	/// <para>
	/// The manager-wide counterpart of <see cref="IEffectComponent.OnEffectApplied"/>, with the same meaning of
	/// "applied": every effect raises it, including instant ones that never become active, and a stackable effect
	/// raises it again on each successful application.
	/// </para>
	/// <para>
	/// For newly applied effects, this is the registration phase, so the effect's attribute changes have not
	/// necessarily landed yet: an instant effect has yet to execute, and a duration effect has yet to apply its
	/// modifiers. For stack applications, the existing active effect may already have re-evaluated and applied its
	/// modifiers by the time this event fires. Use <see cref="OnEffectExecuted"/>, <see cref="OnActiveEffectAdded"/>,
	/// <see cref="OnActiveEffectChanged"/> or <see cref="EntityAttribute.OnValueChanged"/> when you need a settled
	/// post-change view.
	/// </para>
	/// <para>
	/// For the buff-bar lifecycle — one event per active effect appearing and disappearing — use
	/// <see cref="OnActiveEffectAdded"/> and <see cref="OnActiveEffectRemoved"/> instead.
	/// </para>
	/// </remarks>
	public event Action<EffectEvaluatedData>? OnEffectApplied;

	/// <summary>
	/// Event triggered whenever an effect executes on the owner, carrying its evaluated data.
	/// </summary>
	/// <remarks>
	/// The manager-wide counterpart of <see cref="IEffectComponent.OnEffectExecuted"/>: only instant and periodic
	/// effects execute, and a periodic effect raises it on every tick. The execution has already changed the base
	/// values by this point, so handlers read post-execution attributes. Its cues fire after the handlers, but read
	/// their magnitudes before, so a handler that applies further effects to the owner cannot disturb what they report.
	/// </remarks>
	public event Action<EffectEvaluatedData>? OnEffectExecuted;

	/// <summary>
	/// Event triggered when an effect becomes active on the owner, carrying its handle.
	/// </summary>
	/// <remarks>
	/// Raised once per <see cref="ActiveEffect"/>, after every component has finished processing the application, so
	/// the handle already reports its settled stack count, level and inhibition state. Instant effects never become
	/// active and never raise it; a new stack on an already-active effect raises
	/// <see cref="OnActiveEffectChanged"/> rather than this.
	/// </remarks>
	public event Action<ActiveEffectHandle>? OnActiveEffectAdded;

	/// <summary>
	/// Event triggered when an active effect on the owner changes, carrying its handle.
	/// </summary>
	/// <remarks>
	/// The manager-wide counterpart of <see cref="IEffectComponent.OnActiveEffectChanged"/>: stack count, level,
	/// re-evaluated magnitudes and inhibition all report through it. An application that changes nothing — a stack
	/// arriving at an effect already at its limit under
	/// <see cref="StackOverflowPolicy.DenyApplication"/> — does not raise it.
	/// </remarks>
	public event Action<ActiveEffectHandle>? OnActiveEffectChanged;

	/// <summary>
	/// Event triggered when an active effect is removed from the owner, carrying its handle and why it ended.
	/// </summary>
	/// <remarks>
	/// <para>
	/// Raised once per <see cref="ActiveEffect"/>, after every component has processed the removal but before the
	/// handle is invalidated, so the handle can still be read inside the handler and reports
	/// <see cref="ActiveEffectHandle.IsValid"/> as <see langword="false"/> afterwards. Losing a single stack of an
	/// effect that survives raises <see cref="OnActiveEffectChanged"/> instead.
	/// </para>
	/// <para>
	/// The owner's attributes still carry the effect's modifiers at this point; they are released immediately after,
	/// and <see cref="EntityAttribute.OnValueChanged"/> is the seam for observing that.
	/// </para>
	/// </remarks>
	public event Action<ActiveEffectHandle, EffectRemovalReason>? OnActiveEffectRemoved;

	/// <summary>
	/// Event triggered when a registered <see cref="IEffectApplicationBlocker"/> denies an effect application. Carries
	/// the effect that was blocked and the blocker that denied it.
	/// </summary>
	/// <remarks>
	/// Effects denied by their own <see cref="IEffectComponent.CanApplyEffect"/> never reach the blockers and do not
	/// raise this event.
	/// </remarks>
	public event Action<Effect, IEffectApplicationBlocker>? OnEffectApplicationBlocked;

	/// <summary>
	/// Event triggered when an effect reaches an active effect it would stack onto and its <see cref="StackingData"/>
	/// refuses the application. Carries the effect that was refused and the handle of the active effect that refused
	/// it.
	/// </summary>
	/// <remarks>
	/// The stacking counterpart of <see cref="OnEffectApplicationBlocked"/>, covering every stacking-driven denial:
	/// <see cref="StackOverflowPolicy.DenyApplication"/> at the stack limit,
	/// <see cref="StackingData.LevelDenialPolicy"/>, and <see cref="StackOwnerDenialPolicy.DenyIfDifferent"/>. These
	/// applications are otherwise invisible, since <see cref="ApplyEffect(Effect)"/> still returns the handle of the
	/// effect already in place.
	/// </remarks>
	public event Action<Effect, ActiveEffectHandle>? OnEffectStackDenied;

	/// <summary>
	/// Gets the owner of this effects manager.
	/// </summary>
	public IForgeEntity Owner { get; } = owner;

	internal bool IsChanging => _applicationDepth > 0 || _changeDepth > 0;

	// The tick the owner last began, or -1 before its first: an effect applied before it is part of how the owner
	// starts, as one applied while it advances is part of its own tick.
	internal long Tick { get; private set; } = -1;

	// The tick the owner last advanced through, -1 before its first: an effect landing from outside its ticks lands
	// after this tick and before the next one's advance.
	internal long AdvancedTick { get; private set; } = -1;

	// The first tick the owner advanced through, -1 before it: how long it has run is what a client predicting it
	// starts from.
	internal long FirstTick { get; private set; } = -1;

	internal bool IsAdvancing { get; set; }

	// The clock of the server the owner replicates from, for an owner whose client predicts it.
	internal SimulationClock? ServerClock { get; set; }

	// The tick a change made now comes after: the one the owner advances through, or, from outside its ticks, the last
	// one done.
	internal long ChangeTick => IsAdvancing ? OnServer(Tick) : LastTick;

	// The tick what starts now starts after: the last one done.
	internal long LastTick
	{
		get
		{
			if (ServerClock is null)
			{
				return AdvancedTick;
			}

			return OnServer(IsAdvancing ? Tick - 1 : Math.Max(AdvancedTick, ServerClock.Tick - 1));
		}
	}

	// Set while an effect that landed from outside the owner's ticks executes, so what it raises isn't taken for the
	// owner's own doing.
	internal bool IsExecutingOutsideEffect { get; set; }

	// Whether what the owner raises now comes from its own tick, which the client predicting it runs too.
	internal bool RaisesOwnTick => IsAdvancing && !IsExecutingOutsideEffect && Owner.Abilities.UnpredictedDepth == 0;

	// Whether what lands on the owner now comes from outside its ticks: from another entity, the host between ticks or
	// what the owner doesn't predict. The rest before its first tick is how the owner starts.
	internal bool FromOutside => Owner.Abilities.UnpredictedDepth > 0 || (Tick >= 0 && !RaisesOwnTick);

	// Who hears of an effect whose data leaves it to the session, for the effects that go active from here on.
	internal EffectVisibility DefaultVisibility { get; set; }

	// On the client that predicts the owner, only what the owner's own ticks apply lands, and what the server applied
	// from elsewhere arrives through ApplyServerEffect.
	internal bool IsPredicted { get; set; }

	// The spawn the owner came from, one the server and a client each make: what it grants before that client hears of
	// its id is known by it.
	internal PredictedSpawn? Spawn { get; set; }

	// The server's lag compensation, on an entity it replicates: while a compensated hit is tested, an application's
	// checks read the effects that count as the instigator saw them as they were.
	internal LagCompensation? LagCompensation { get; set; }

	// The client, on an entity it mirrors: what its predicted runs apply here is refused, and shown as it predicts.
	internal IMirrorPresenter? MirrorPresenter { get; set; }

	internal IReadOnlyList<ActiveEffect> ActiveEffects => _activeEffects;

	/// <summary>
	/// Applies an effect to the owner of this manager.
	/// </summary>
	/// <param name="effect">The instance of the effect to be applied.</param>
	/// <returns>A handle to the applied effect if it was successfully applied as an <see cref="ActiveEffect"/>.
	/// </returns>
	public ActiveEffectHandle? ApplyEffect(Effect effect)
	{
		return ApplyEffectInternal(effect, applicationContext: null);
	}

	/// <summary>
	/// Applies an effect to the owner of this manager with custom context data.
	/// </summary>
	/// <typeparam name="TData">The type of custom data to pass through the effect pipeline.</typeparam>
	/// <param name="effect">The instance of the effect to be applied.</param>
	/// <param name="contextData">Custom data to pass through the effect pipeline to CustomCalculators and
	/// CustomExecutions.</param>
	/// <returns>A handle to the applied effect if it was successfully applied as an <see cref="ActiveEffect"/>.
	/// </returns>
	/// <remarks>
	/// The context data can be accessed in <see cref="Calculator.CustomExecution"/> or
	/// <see cref="Calculator.CustomModifierMagnitudeCalculator"/> via
	/// <see cref="EffectEvaluatedData.TryGetContextData{TData}(out TData)"/>.
	/// </remarks>
	public ActiveEffectHandle? ApplyEffect<TData>(Effect effect, TData contextData)
	{
		return ApplyEffectInternal(effect, new EffectApplicationContext<TData>(contextData));
	}

	/// <summary>
	/// Removes an application of an <see cref="ActiveEffect"/> or an stack if it's a stackable effect with
	/// <see cref="StackExpirationPolicy.RemoveSingleStackAndRefreshDuration"/>.
	/// </summary>
	/// <param name="activeEffect">The instance of the active effect to be removed.</param>
	/// <param name="forceRemoval">Forces removal even if <see cref="StackExpirationPolicy"/> is set to
	/// <see cref="StackExpirationPolicy.RemoveSingleStackAndRefreshDuration"/>.</param>
	public void RemoveEffect(ActiveEffectHandle activeEffect, bool forceRemoval = false)
	{
		RemoveStackOrUnapply(activeEffect.ActiveEffect, forceRemoval);
	}

	/// <summary>
	/// Removes a set number of stacks from an <see cref="ActiveEffect"/>, removing it outright once nothing is left.
	/// </summary>
	/// <remarks>
	/// The handle counterpart of
	/// <see cref="RemoveEffects(EffectQuery, int, IReadOnlyCollection{ActiveEffectHandle})"/>: partial removal is
	/// explicit rather than driven by <see cref="StackExpirationPolicy"/>, and it never refreshes the remaining
	/// duration of what survives.
	/// </remarks>
	/// <param name="activeEffect">The instance of the active effect to take stacks from.</param>
	/// <param name="stacksToRemove">How many stacks to remove. Any negative value removes the effect entirely,
	/// regardless of its stack count.</param>
	public void RemoveEffect(ActiveEffectHandle activeEffect, int stacksToRemove)
	{
		if (activeEffect.ActiveEffect is null || stacksToRemove == 0)
		{
			return;
		}

		RemoveStacks(activeEffect.ActiveEffect, stacksToRemove);
	}

	/// <summary>
	/// Removes an application of a <see cref="Effect"/> or an stack if it's a stackable effect with
	/// <see cref="StackExpirationPolicy.RemoveSingleStackAndRefreshDuration"/>.
	/// </summary>
	/// <param name="effect">The instance of the effect to be removed.</param>
	/// <param name="forceRemoval">Forces removal even if <see cref="StackExpirationPolicy"/> is set to
	/// <see cref="StackExpirationPolicy.RemoveSingleStackAndRefreshDuration"/>.</param>
	public void RemoveEffect(Effect effect, bool forceRemoval = false)
	{
		RemoveStackOrUnapply(FilterEffectsByEffect(effect).FirstOrDefault(), forceRemoval);
	}

	/// <summary>
	/// Removes an effect based on an <see cref="EffectData"/> or an stack if it's a stackable effect with
	/// <see cref="StackExpirationPolicy.RemoveSingleStackAndRefreshDuration"/>.
	/// </summary>
	/// <remarks>
	/// This method searches for the first instance of the given effect data it can find and removes it.
	/// </remarks>
	/// <param name="effectData">Which effect data to look for to removal.</param>
	/// /// <param name="forceRemoval">Forces removal even if <see cref="StackExpirationPolicy"/> is set to
	/// <see cref="StackExpirationPolicy.RemoveSingleStackAndRefreshDuration"/>.</param>
	public void RemoveEffectData(EffectData effectData, bool forceRemoval = false)
	{
		RemoveStackOrUnapply(FilterEffectsByData(effectData).FirstOrDefault(), forceRemoval);
	}

	/// <summary>
	/// Updates effects and their time.
	/// </summary>
	/// <remarks>
	/// This could be hook up into the engine's time or controlled by your game's logic updating only when turns passes.
	/// A listener that throws does not keep the other effects from advancing, and the first exception is rethrown
	/// after.
	/// </remarks>
	/// <param name="deltaTime">Time passed since the last update call.</param>
	public void UpdateEffects(double deltaTime)
	{
		// All that can be left on a torn-down entity is a mirror's effects, which end when the server says.
		if (_tornDown)
		{
			return;
		}

		if (_updating)
		{
			Validation.Fail(
				"An effect update was re-entered while one was already running on this entity, which would corrupt " +
				"the walk in progress. Drive UpdateEffects from the game loop, never from inside an effect.");

			return;
		}

		_updating = true;
		_changeDepth++;
		ExceptionDispatchInfo? failure = null;

		try
		{
			// The effects active as the update starts each advance once, even when an earlier one's update removes
			// them or applies others.
			_updateBuffer.AddRange(_activeEffects);

			for (int i = 0; i < _updateBuffer.Count; i++)
			{
				try
				{
					_updateBuffer[i].Update(deltaTime);
				}
				catch (Exception exception)
				{
					failure ??= ExceptionDispatchInfo.Capture(exception);
				}
			}

			// Every expired one is picked before any is removed, since a removal's callbacks can change the others.
			int expired = 0;

			for (int i = 0; i < _updateBuffer.Count; i++)
			{
				if (_updateBuffer[i].IsExpired)
				{
					_updateBuffer[expired++] = _updateBuffer[i];
				}
			}

			for (int i = 0; i < expired; i++)
			{
				try
				{
					RemoveActiveEffect(_updateBuffer[i], EffectRemovalReason.Expired);
				}
				catch (Exception exception)
				{
					failure ??= ExceptionDispatchInfo.Capture(exception);
				}
			}
		}
		finally
		{
			_updateBuffer.Clear();
			_changeDepth--;
			_updating = false;
		}

		failure?.Throw();
	}

	/// <summary>
	/// Queries and gets the stack data for the active applications of a given <see cref="EffectData"/>.
	/// </summary>
	/// <param name="effectData">Which effect to query for.</param>
	/// <returns>An enumerable of <see cref="EffectStackInstanceData"/> grouped by their stack configuration.</returns>
	public IEnumerable<EffectStackInstanceData> GetEffectStackData(EffectData effectData)
	{
		IEnumerable<ActiveEffect> filteredEffects = FilterEffectsByData(effectData);
		return ConvertToStackInstanceData(filteredEffects);
	}

	/// <summary>
	/// Queries and gets the stack data for the active effects matching the given <see cref="EffectQuery"/>.
	/// </summary>
	/// <param name="query">The query the active effects must match. An empty query matches every active effect.
	/// </param>
	/// <returns>An enumerable of <see cref="EffectStackInstanceData"/> grouped by their stack configuration.</returns>
	public IEnumerable<EffectStackInstanceData> GetEffectStackData(EffectQuery query)
	{
		return ConvertToStackInstanceData(FilterEffectsByQuery(query));
	}

	/// <summary>
	/// Queries and gets the handles for all effects currently active on the owner.
	/// </summary>
	/// <returns>The handles for all currently active effects.</returns>
	public IEnumerable<ActiveEffectHandle> GetActiveEffects()
	{
		return _activeEffects.Select(x => x.Handle);
	}

	/// <summary>
	/// Queries and gets the handles for all active effects matching the given <see cref="EffectQuery"/>.
	/// </summary>
	/// <remarks>
	/// To select the applications of one specific effect, set <see cref="EffectQuery.EffectDefinition"/>.
	/// </remarks>
	/// <param name="query">The query the active effects must match. An empty query matches every active effect.
	/// </param>
	/// <returns>The handles for the currently active effects matching the given query.</returns>
	public IEnumerable<ActiveEffectHandle> GetActiveEffects(EffectQuery query)
	{
		return FilterEffectsByQuery(query).Select(x => x.Handle);
	}

	/// <summary>
	/// Checks whether any effect matching the given <see cref="EffectQuery"/> is currently active on the owner.
	/// </summary>
	/// <remarks>
	/// Cheaper than <see cref="GetActiveEffects(EffectQuery)"/> when only the answer matters, since it stops at the
	/// first match.
	/// </remarks>
	/// <param name="query">The query the active effects must match. An empty query matches every active effect.
	/// </param>
	/// <returns><see langword="true"/> if at least one active effect matches; <see langword="false"/> otherwise.
	/// </returns>
	public bool HasAnyActiveEffect(EffectQuery query)
	{
		return _activeEffects.Exists(x => query.Matches(x.Handle));
	}

	/// <summary>
	/// Removes every active effect matching the given <see cref="EffectQuery"/>.
	/// </summary>
	/// <remarks>
	/// Unlike <see cref="RemoveEffect(ActiveEffectHandle, bool)"/>, partial removal here is explicit rather than driven
	/// by <see cref="StackExpirationPolicy"/>, and it never refreshes the remaining duration.
	/// </remarks>
	/// <param name="query">The query the active effects must match. An empty query matches every active effect.
	/// </param>
	/// <param name="stacksToRemove">How many stacks to remove from each matching effect. Any negative value removes
	/// the effects entirely, regardless of their stack count.</param>
	/// <param name="ignoredHandles">Handles that are never removed, even when they match the query.</param>
	/// <returns>The number of active effects that matched the query.</returns>
	public int RemoveEffects(
		EffectQuery query,
		int stacksToRemove = -1,
		IReadOnlyCollection<ActiveEffectHandle>? ignoredHandles = null)
	{
		if (stacksToRemove == 0)
		{
			return 0;
		}

		// Snapshotting is required: removal callbacks can apply or remove further effects.
		ActiveEffect[] matchingEffects =
			[.. _activeEffects.Where(x => query.Matches(x.Handle, ignoredHandles))];

		foreach (ActiveEffect matchingEffect in matchingEffects)
		{
			RemoveStacks(matchingEffect, stacksToRemove);
		}

		return matchingEffects.Length;
	}

	/// <summary>
	/// Registers a blocker that gets to veto every effect applied to the owner from now on.
	/// </summary>
	/// <remarks>
	/// Registering the same blocker twice has no effect, so a blocker is always removed by a single
	/// <see cref="UnregisterApplicationBlocker(IEffectApplicationBlocker)"/> call.
	/// </remarks>
	/// <param name="blocker">The blocker to be consulted before each application.</param>
	public void RegisterApplicationBlocker(IEffectApplicationBlocker blocker)
	{
		if (_applicationBlockers.Contains(blocker))
		{
			return;
		}

		_applicationBlockers.Add(blocker);
	}

	/// <summary>
	/// Unregisters a previously registered blocker, which stops vetoing applications immediately.
	/// </summary>
	/// <param name="blocker">The blocker to stop consulting.</param>
	public void UnregisterApplicationBlocker(IEffectApplicationBlocker blocker)
	{
		_applicationBlockers.Remove(blocker);
	}

	internal ExceptionDispatchInfo? OnEffectExecuted_InternalCall(
		EffectEvaluatedData executedEffectEvaluatedData,
		IEffectComponent[] componentInstances,
		ActiveEffect? application,
		AttributeChangeSet changes)
	{
		// Read before the hooks, so every cue of this execution sees the state its own writes left — the change from
		// the closed set, the rest from the attributes as they stand — and dispatched after them, so the handlers keep
		// running behind the components, which an accumulator tallying this execution relies on.
		CueData[] cues = executedEffectEvaluatedData.Effect.EffectData.Cues;
		Span<int> cueMagnitudes = cues.Length <= CuesManager.MaxStackCueMagnitudes
			? stackalloc int[cues.Length]
			: new int[cues.Length];
		bool triggerCues = CuesManager.TryCaptureCueMagnitudes(
			in executedEffectEvaluatedData,
			CueTriggerRequirement.OnExecute,
			changes,
			cueMagnitudes);
		ExceptionDispatchInfo? failure = null;

		foreach (IEffectComponent component in componentInstances)
		{
			// What the execution set off can end the effect, and its components have heard of that then.
			if (application?.Handle.IsValid == false)
			{
				break;
			}

			try
			{
				component.OnEffectExecuted(Owner, in executedEffectEvaluatedData);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		try
		{
			Listeners.Raise(OnEffectExecuted, executedEffectEvaluatedData);
		}
		catch (Exception exception)
		{
			failure ??= ExceptionDispatchInfo.Capture(exception);
		}

		if (triggerCues)
		{
			try
			{
				_cuesManager.ExecuteCues(in executedEffectEvaluatedData, cueMagnitudes);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		return failure;
	}

	internal ExceptionDispatchInfo? OnActiveEffectUnapplied_InternalCall(
		ActiveEffect removedEffect,
		EffectRemovalReason reason)
	{
		if (_tornDown)
		{
			reason = EffectRemovalReason.Destroyed;
		}

		return removedEffect.TellComponents(
			(component, target, in data) => component.OnActiveEffectUnapplied(target, data, false, reason));
	}

	internal ExceptionDispatchInfo? OnActiveEffectChanged_InternalCall(ActiveEffect changedEffect)
	{
		ExceptionDispatchInfo? failure = changedEffect.TellComponents(
			static (component, target, in data) => component.OnActiveEffectChanged(target, data));

		// One of them can end it, and one that hasn't been applied yet is announced once it is.
		if (changedEffect.IsApplied)
		{
			try
			{
				Listeners.Raise(OnActiveEffectChanged, changedEffect.Handle);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		return failure;
	}

	// Updates the cues of an active effect whose change ran no hooks, reading and dispatching them in one go.
	internal void TriggerCuesUpdate_InternalCall(ActiveEffect activeEffect, AttributeChangeSet? changes)
	{
		EffectEvaluatedData effectEvaluatedData = activeEffect.EffectEvaluatedData;
		CueData[] cues = effectEvaluatedData.Effect.EffectData.Cues;
		Span<int> magnitudes = cues.Length <= CuesManager.MaxStackCueMagnitudes
			? stackalloc int[cues.Length]
			: new int[cues.Length];

		if (CuesManager.TryCaptureCueMagnitudes(
			in effectEvaluatedData,
			CueTriggerRequirement.OnUpdate,
			changes,
			magnitudes))
		{
			TriggerCuesUpdate_InternalCall(activeEffect, magnitudes);
		}
	}

	internal void TriggerCuesUpdate_InternalCall(ActiveEffect activeEffect, ReadOnlySpan<int> magnitudes)
	{
		activeEffect.UpdateAppliedCues(magnitudes);

		EffectEvaluatedData effectEvaluatedData = activeEffect.EffectEvaluatedData;
		_cuesManager.UpdateCues(in effectEvaluatedData, magnitudes);
	}

	internal void RemoveActiveEffect_InternalCall(ActiveEffect effect)
	{
		RemoveActiveEffect(effect, EffectRemovalReason.Expired);
	}

	// Ends every active effect for its owner's teardown, the way a removal through the API ends it, and refuses every
	// effect applied to the owner from then on, so nothing a removal callback applies to it outlives the teardown.
	internal void Teardown()
	{
		_tornDown = true;
		_changeDepth++;
		ExceptionDispatchInfo? failure = null;

		try
		{
			// Snapshotting is required: removal callbacks can remove further effects.
			foreach (ActiveEffect effect in _activeEffects.ToArray())
			{
				if (!_activeEffects.Contains(effect))
				{
					continue;
				}

				try
				{
					effect.Unapply();
					RemoveActiveEffect(effect, EffectRemovalReason.Destroyed);
				}
				catch (Exception exception)
				{
					failure ??= ExceptionDispatchInfo.Capture(exception);
				}
			}
		}
		finally
		{
			_changeDepth--;
		}

		failure?.Throw();
	}

	// Has a session say who hears of the owner's effects, as it takes the owner in: of the ones on it already too,
	// whatever an earlier session said.
	internal void EnterSession(EffectVisibility defaultVisibility)
	{
		DefaultVisibility = defaultVisibility;

		foreach (ActiveEffect effect in _activeEffects)
		{
			effect.Visibility = VisibilityOf(effect.EffectData);
		}
	}

	internal void BeginTick(long tick)
	{
		Tick = tick;
		Owner.Abilities.ForgetGrantsInTick();
	}

	internal void EndAdvance()
	{
		AdvancedTick = Tick;
		Owner.Abilities.ForgetGrantsInTick();

		if (FirstTick < 0)
		{
			FirstTick = Tick;
		}
	}

	// A restore puts the owner as a tick left it.
	internal void RestoreTick(long tick)
	{
		Tick = tick;
		AdvancedTick = tick;
	}

	// Applies, as the predicting client of the owner, an effect the server says is on it: what applying it sets off on
	// the owner arrives from the server too, so nothing further lands meanwhile. One the server applied from outside
	// the owner's ticks never executes, since executions are the server's; one the owner's own tick applied there,
	// which this client failed to predict, runs as the owner's own from then on.
	internal ActiveEffect? ApplyServerEffect(
		Effect effect,
		EffectApplicationContext? applicationContext,
		bool fromOutside)
	{
		_applyingServerEffect = true;
		_serverEffectFromOutside = fromOutside;

		try
		{
			return ApplyEffectInternal(effect, applicationContext)?.ActiveEffect;
		}
		finally
		{
			_applyingServerEffect = false;
		}
	}

	internal ActiveEffect? FindActiveEffectByData(EffectData effectData)
	{
		return FilterEffectsByData(effectData).FirstOrDefault();
	}

	// Takes in an effect the server says is active on this mirror. The caller records it and then raises the event, so
	// whatever a handler does finds the effect already known.
	internal ActiveEffect AddMirrorEffect(
		Effect effect,
		EffectApplicationContext? applicationContext,
		int level,
		int stackCount,
		float duration,
		bool isInhibited,
		double remainingDuration,
		int executionCount)
	{
		var activeEffect =
			new ActiveEffect(effect, Owner, applicationContext, level, stackCount, duration, isInhibited)
			{
				RemainingDuration = remainingDuration,
			};

		activeEffect.SetMirroredExecutionCount(executionCount);
		_activeEffects.Add(activeEffect);
		return activeEffect;
	}

	internal void RaiseMirrorEffect(ActiveEffect activeEffect, bool added)
	{
		_changeDepth++;

		try
		{
			Listeners.Raise(added ? OnActiveEffectAdded : OnActiveEffectChanged, activeEffect.Handle);
		}
		finally
		{
			_changeDepth--;
		}
	}

	// Lets go of an effect the server says ended on this mirror. One that ended with the entity's teardown is gone.
	internal void RemoveMirrorEffect(ActiveEffect activeEffect, EffectRemovalReason reason)
	{
		if (!_activeEffects.Remove(activeEffect))
		{
			return;
		}

		_changeDepth++;

		try
		{
			Listeners.Raise(OnActiveEffectRemoved, activeEffect.Handle, reason);
		}
		finally
		{
			_changeDepth--;
			activeEffect.Handle.Free();
		}
	}

	/// <summary>
	/// Unwinds every active effect's modifiers, runs a change to the entity's attribute set membership, then
	/// re-evaluates and re-applies them. The unwind has to precede the detach, or a departing attribute keeps this
	/// entity's modifiers baked into its channels and overrides and comes back dirty if the set is re-added. Every
	/// effect participates, not just those whose modifiers name a departing attribute, because an effect can depend on
	/// one indirectly through an attribute-based magnitude, a custom calculator or its own duration.
	/// </summary>
	/// <remarks>
	/// Covers this entity's own effects and, through the dependent registry, effects living on other entities that
	/// read this one's attributes — a non-snapshot capture resolving to the source or owner, or a source-requirement
	/// component watching this entity. A dependent effect's modifiers sit on its own target, not here, so it is
	/// rebuilt in place: its magnitudes are re-evaluated and its capture subscriptions move to the attributes this
	/// entity has now.
	/// </remarks>
	/// <param name="applyChange">The action that applies the attribute set membership change.</param>
	internal void RebuildAroundAttributeChange(Action applyChange)
	{
		ActiveEffect[] activeEffects =
			[.. _activeEffects.Where(x => !x.IsMirror), .. Owner.Attributes.DependentEffects];

		// Each effect's writes are tallied across its unapply here and its rebuild below, so its update cues report
		// the net change the membership change made through it — nothing for an attribute it modified before and
		// after, its full modifier for one that just arrived. The scope belongs to the effect's own target, which is
		// where a dependent effect's modifiers live.
		var changeSets = new AttributeChangeSet[activeEffects.Length];
		ExceptionDispatchInfo? failure = null;

		for (int i = 0; i < activeEffects.Length; i++)
		{
			ActiveEffect activeEffect = activeEffects[i];
			EntityAttributes targetAttributes = activeEffect.EffectEvaluatedData.Target.Attributes;

			changeSets[i] = targetAttributes.BeginChanges();
			activeEffect.DetachAttributeBindings();
			activeEffect.Unapply(reApplication: true);
			targetAttributes.EndChanges(changeSets[i]);
		}

		try
		{
			applyChange();
		}
		catch (Exception exception)
		{
			failure = ExceptionDispatchInfo.Capture(exception);
		}

		var changedEffects = new List<int>();

		for (int i = 0; i < activeEffects.Length; i++)
		{
			ActiveEffect activeEffect = activeEffects[i];

			if (!IsStillActive(activeEffect))
			{
				continue;
			}

			EntityAttributes targetAttributes = activeEffect.EffectEvaluatedData.Target.Attributes;

			targetAttributes.BeginChanges(changeSets[i]);
			bool changed = activeEffect.RebuildAfterAttributeChange(ref failure);
			targetAttributes.EndChanges(changeSets[i]);

			if (changed)
			{
				changedEffects.Add(i);
			}
		}

		foreach (EntityAttributes attributes in activeEffects
			.Select(x => x.EffectEvaluatedData.Target.Attributes)
			.Prepend(Owner.Attributes))
		{
			try
			{
				attributes.ApplyPendingValueChanges();
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		// Every changed effect's cues are read here, on the settled attributes, before any of their hooks run; a hook
		// of one effect must not move what another's cues report. A rare path, so the buffers can live on the heap.
		int[]?[] cueMagnitudes = new int[changedEffects.Count][];

		for (int j = 0; j < changedEffects.Count; j++)
		{
			ActiveEffect activeEffect = activeEffects[changedEffects[j]];

			if (!IsStillActive(activeEffect))
			{
				continue;
			}

			EffectEvaluatedData effectEvaluatedData = activeEffect.EffectEvaluatedData;
			int[] magnitudes = new int[effectEvaluatedData.Effect.EffectData.Cues.Length];

			if (CuesManager.TryCaptureCueMagnitudes(
				in effectEvaluatedData,
				CueTriggerRequirement.OnUpdate,
				changeSets[changedEffects[j]],
				magnitudes))
			{
				cueMagnitudes[j] = magnitudes;
			}
		}

		for (int j = 0; j < changedEffects.Count; j++)
		{
			ActiveEffect activeEffect = activeEffects[changedEffects[j]];

			if (!IsStillActive(activeEffect))
			{
				continue;
			}

			EffectsManager effectsManager = activeEffect.EffectEvaluatedData.Target.EffectsManager;
			ExceptionDispatchInfo? telling = effectsManager.OnActiveEffectChanged_InternalCall(activeEffect);
			failure ??= telling;

			if (cueMagnitudes[j] is int[] magnitudes && activeEffect.IsApplied)
			{
				try
				{
					effectsManager.TriggerCuesUpdate_InternalCall(activeEffect, magnitudes);
				}
				catch (Exception exception)
				{
					failure ??= ExceptionDispatchInfo.Capture(exception);
				}
			}
		}

		for (int i = 0; i < activeEffects.Length; i++)
		{
			activeEffects[i].EffectEvaluatedData.Target.Attributes.ReleaseChanges(changeSets[i]);
		}

		foreach (ActiveEffect activeEffect in activeEffects)
		{
			ExceptionDispatchInfo? telling = activeEffect.TellComponents(
				(component, _, in data) => component.OnAttributeMembershipChanged(Owner, data));
			failure ??= telling;
		}

		failure?.Throw();
	}

	internal ActiveEffectHandle? ApplyEffectInternal(Effect effect, EffectApplicationContext? applicationContext)
	{
		return ApplyEffectInternal(effect, applicationContext, out _);
	}

	/// <summary>
	/// Applies an effect and reports whether it actually landed.
	/// </summary>
	/// <remarks>
	/// A returned handle cannot answer this on its own: an instant effect has no <see cref="ActiveEffect"/> to hand
	/// back, so it returns <see langword="null"/> whether it executed or was turned away by a component's
	/// <see cref="IEffectComponent.CanApplyEffect"/> or by a registered <see cref="IEffectApplicationBlocker"/>.
	/// Callers that must know — an ability committing its cost, say — need this instead of re-running those checks up
	/// front, which would fire the blocked notification twice and burn through a single-use immunity.
	/// </remarks>
	/// <param name="effect">The instance of the effect to be applied.</param>
	/// <param name="activeEffectHandle">A handle to the applied effect when it became an <see cref="ActiveEffect"/>.
	/// </param>
	/// <returns><see langword="true"/> when the effect was applied.</returns>
	internal bool TryApplyEffect(Effect effect, out ActiveEffectHandle? activeEffectHandle)
	{
		activeEffectHandle = ApplyEffectInternal(effect, applicationContext: null, out bool applied);
		return applied;
	}

	internal KeyValuePair<ActiveEffect, ActiveEffectSnapshot>[] CaptureSnapshot()
	{
		var effects = new KeyValuePair<ActiveEffect, ActiveEffectSnapshot>[_activeEffects.Count];

		for (int i = 0; i < effects.Length; i++)
		{
			ActiveEffect activeEffect = _activeEffects[i];
			effects[i] = new KeyValuePair<ActiveEffect, ActiveEffectSnapshot>(
				activeEffect,
				activeEffect.CaptureSnapshot());
		}

		return effects;
	}

	// Puts the active effects back as the same objects, in the same order, without raising anything. An effect applied
	// since the snapshot is dropped with its handle freed, and none of its removal callbacks run. A component that
	// throws doesn't keep the rest from being put back, and the first exception is handed back.
	internal ExceptionDispatchInfo? RestoreSnapshot(KeyValuePair<ActiveEffect, ActiveEffectSnapshot>[] effects)
	{
		foreach (ActiveEffect activeEffect in _activeEffects)
		{
			if (!Array.Exists(effects, x => x.Key == activeEffect))
			{
				activeEffect.Handle.Free();
			}
		}

		_activeEffects.Clear();

		ExceptionDispatchInfo? failure = null;

		foreach (KeyValuePair<ActiveEffect, ActiveEffectSnapshot> effect in effects)
		{
			_activeEffects.Add(effect.Key);
			ExceptionDispatchInfo? effectFailure = effect.Key.RestoreSnapshot(effect.Value);
			failure ??= effectFailure;
		}

		return failure;
	}

	internal void AddHolds(List<EntityHold> holds)
	{
		foreach (ActiveEffect activeEffect in _activeEffects)
		{
			activeEffect.AddHolds(holds);
		}
	}

	private static bool IsStillActive(ActiveEffect activeEffect)
	{
		return activeEffect.EffectEvaluatedData.Target.EffectsManager._activeEffects.Contains(activeEffect);
	}

	private static bool MatchesStackPolicy(ActiveEffect existingEffect, Effect newEffect)
	{
		Validation.Assert(
			newEffect.EffectData.StackingData.HasValue,
			"StackingData should always be valid at this point.");

		return newEffect.EffectData.StackingData.Value.StackPolicy == StackPolicy.AggregateByTarget
			|| existingEffect.EffectEvaluatedData.Effect.Ownership.HasSameOwner(newEffect.Ownership);
	}

	private static bool MatchesStackLevelPolicy(ActiveEffect existingEffect, Effect newEffect)
	{
		Validation.Assert(
			newEffect.EffectData.StackingData.HasValue,
			"StackingData should always be valid at this point.");

		return newEffect.EffectData.StackingData.Value.StackLevelPolicy == StackLevelPolicy.AggregateLevels
			|| existingEffect.EffectEvaluatedData.Level == newEffect.Level;
	}

	private static IEnumerable<EffectStackInstanceData> ConvertToStackInstanceData(
		IEnumerable<ActiveEffect> filteredEffects)
	{
		return filteredEffects.Select(CreateStackInstanceData);
	}

	private static EffectStackInstanceData CreateStackInstanceData(ActiveEffect effect)
	{
		EffectEvaluatedData evaluatedData = effect.EffectEvaluatedData;
		return new EffectStackInstanceData(
			evaluatedData.Effect.Ownership.Owner,
			evaluatedData.Level,
			evaluatedData.Stack);
	}

	private ActiveEffectHandle? ApplyEffectInternal(
		Effect effect,
		EffectApplicationContext? applicationContext,
		out bool applied)
	{
		// Applications can cascade: a component reacting to one effect landing can apply another, which can apply
		// another. The chain is cut here rather than left to overflow the stack, so a build with validation disabled
		// drops the offending application instead of taking the process down with it.
		if (_applicationDepth >= MaxApplicationDepth)
		{
			Validation.Fail(
				$"Effect application exceeded {MaxApplicationDepth} levels of nesting while applying " +
				$"'{effect.EffectData.Name}', which means two or more effects are applying each other in a cycle. " +
				"Break the cycle, usually by gating one of the applications on a tag the other grants.");

			applied = false;
			return null;
		}

		var unpredicted = UnpredictedWork.EnterEffect(Owner.Abilities);
		_applicationDepth++;

		try
		{
			return ApplyEffectUnguarded(effect, applicationContext, out applied);
		}
		finally
		{
			_applicationDepth--;
			unpredicted.Exit();
		}
	}

	private ActiveEffectHandle? ApplyEffectUnguarded(
		Effect effect,
		EffectApplicationContext? applicationContext,
		out bool applied)
	{
		applied = false;

		if (_tornDown)
		{
			MirrorPresenter?.Refused(Owner, effect, applicationContext);
			return null;
		}

		// What the server says is active passed its checks there, and is an effect of its own, not another's stack.
		if (RefusesOutsideApplication() || (!_applyingServerEffect && !CanApply(effect)))
		{
			return null;
		}

		if (effect.EffectData.DurationData.DurationType == DurationType.Instant)
		{
			var evaluatedData = new EffectEvaluatedData(effect, Owner, applicationContext: applicationContext);

			// Create component instances for instant effects to ensure stateful components
			IEffectComponent[] definitions = effect.EffectData.EffectComponents;
			var componentInstances = new IEffectComponent[definitions.Length];
			for (int i = 0; i < definitions.Length; i++)
			{
				componentInstances[i] = definitions[i].CreateInstance();
			}

			ExceptionDispatchInfo? failure = null;

			foreach (IEffectComponent component in componentInstances)
			{
				try
				{
					component.OnEffectApplied(Owner, in evaluatedData);
				}
				catch (Exception exception)
				{
					failure ??= ExceptionDispatchInfo.Capture(exception);
				}
			}

			try
			{
				Listeners.Raise(OnEffectApplied, evaluatedData);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}

			try
			{
				Effect.Execute(in evaluatedData, componentInstances);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}

			failure?.Throw();
			applied = true;
			return null;
		}

		if (_applyingServerEffect || !effect.EffectData.StackingData.HasValue)
		{
			applied = true;
			return ApplyNewEffect(effect, applicationContext).Handle;
		}

		ActiveEffect? stackableEffect = FindStackableEffect(effect);

		if (stackableEffect is not null)
		{
			bool successfulApplication = stackableEffect.AddStack(effect, out ExceptionDispatchInfo? failure);

			if (successfulApplication)
			{
				ExceptionDispatchInfo? telling = stackableEffect.TellComponents(
					static (component, target, in data) => component.OnEffectApplied(target, data.EffectEvaluatedData));
				failure ??= telling;

				try
				{
					Listeners.Raise(OnEffectApplied, stackableEffect.EffectEvaluatedData);
				}
				catch (Exception exception)
				{
					failure ??= ExceptionDispatchInfo.Capture(exception);
				}

				failure?.Throw();
			}
			else
			{
				Listeners.Raise(OnEffectStackDenied, effect, stackableEffect.Handle);
			}

			// A denied stack hands back the existing handle but changed nothing, so it is not an application.
			applied = successfulApplication;
			return stackableEffect.Handle;
		}

		applied = true;
		return ApplyNewEffect(effect, applicationContext).Handle;
	}

	// A client hears of an effect the server tells it of, whatever its own default says.
	private EffectVisibility VisibilityOf(EffectData effectData)
	{
		if (_applyingServerEffect)
		{
			return EffectVisibility.Public;
		}

		return effectData.Visibility == EffectVisibility.Default ? DefaultVisibility : effectData.Visibility;
	}

	// A predicted owner takes what its own ticks apply, and the effect a predicting client applies for the server, but
	// not what that effect sets off: the server sends that as well.
	private bool RefusesOutsideApplication()
	{
		if (!IsPredicted)
		{
			return false;
		}

		return _applyingServerEffect ? _applicationDepth > 1 : FromOutside;
	}

	private bool CanApply(Effect effect)
	{
		// A check that another one sets off, as a blocked application's handler applying an effect here, reads the
		// tags as they're held already.
		if (_held is not null || !HoldRewound())
		{
			return effect.CanApply(Owner) && !IsApplicationBlocked(effect);
		}

		try
		{
			return effect.CanApply(Owner) && !IsApplicationBlocked(effect);
		}
		finally
		{
			ReleaseRewound();
		}
	}

	// Puts the tags of the effects that changed since the instigator's tick as they were then, without raising
	// anything: one removed since was there then, one added since wasn't. False when nothing changed since.
	private bool HoldRewound()
	{
		IReadOnlyList<LagCompensation.HeldEffect>? adjustments = LagCompensation?.Adjustments(Owner, _removals);

		if (adjustments is null || adjustments.Count == 0)
		{
			return false;
		}

		// Copied, since what a check sets off can test another hit's application.
		_held = [.. adjustments];
		_heldThen = [.. _held.Select(LagCompensation!.WasThere)];

		// Each grant is put as it was where it differs from how it counts now: one of the effect being removed counts
		// until its removal takes it away.
		for (int i = 0; i < _held.Length; i++)
		{
			LagCompensation.HeldEffect held = _held[i];

			for (int grant = 0; grant < held.Tags.Length; grant++)
			{
				bool counted = held.EndTick is null
					&& (!_removals.TryGetValue(held.Effect, out int taken) || grant >= taken);

				if (counted != _heldThen[i])
				{
					_heldGrants.Add(new HeldGrant(held.Tags[grant], _heldThen[i]));
					Owner.Tags.RestoreModifierTags(held.Tags[grant], _heldThen[i]);
				}
			}
		}

		return true;
	}

	// Puts the held tags back as they are.
	private void ReleaseRewound()
	{
		if (_held is null)
		{
			return;
		}

		foreach (HeldGrant grant in _heldGrants)
		{
			Owner.Tags.RestoreModifierTags(grant.Tags, !grant.Added);
		}

		_heldGrants.Clear();
		_held = null;
		_heldThen = null;
	}

	// Whether a blocker is one an effect added since the instigator's tick has: it wasn't there then.
	private bool AddedSince(IEffectApplicationBlocker blocker)
	{
		for (int i = 0; i < (_held?.Length ?? 0); i++)
		{
			if (!_heldThen![i] && Array.IndexOf(_held![i].Blockers, blocker) >= 0)
			{
				return true;
			}
		}

		return false;
	}

	private bool IsApplicationBlocked(Effect effect)
	{
		for (int h = 0; h < (_held?.Length ?? 0); h++)
		{
			LagCompensation.HeldEffect removed = _held![h];

			// One there then that's gone, or going, now.
			if (!_heldThen![h] || (removed.EndTick is null && !_removals.ContainsKey(removed.Effect)))
			{
				continue;
			}

			// A removed immunity lets everything through, so its queries are read as it would have.
			ImmunityEffectComponent? immunity = Array.Find(
				removed.Immunities,
				x => Array.Exists(x.ImmunityQueries, query => !query.IsEmpty && query.Matches(effect)));

			if (immunity is not null)
			{
				Listeners.Raise(OnEffectApplicationBlocked, effect, immunity);
				return true;
			}
		}

		// Indexed rather than foreach so that a blocker unregistering itself while being consulted — an immunity effect
		// that removes itself on its first block, say — doesn't invalidate the iteration. Costs nothing when the list
		// is empty, which is the common case.
		int i = 0;

		while (i < _applicationBlockers.Count)
		{
			IEffectApplicationBlocker blocker = _applicationBlockers[i];

			if (!AddedSince(blocker) && !blocker.AllowEffectApplication(in effect))
			{
				Listeners.Raise(OnEffectApplicationBlocked, effect, blocker);
				return true;
			}

			// Advance only when the list didn't shift underneath: a blocker that unregistered itself, or an earlier
			// one, during the call moved its successor into this index, and skipping it would let through an effect
			// that successor would have vetoed.
			if (i < _applicationBlockers.Count && ReferenceEquals(_applicationBlockers[i], blocker))
			{
				i++;
			}
		}

		return false;
	}

	private IEnumerable<ActiveEffect> FilterEffectsByData(EffectData effectData)
	{
		return _activeEffects.Where(x => x.EffectEvaluatedData.Effect.EffectData == effectData);
	}

	private IEnumerable<ActiveEffect> FilterEffectsByEffect(Effect effect)
	{
		return _activeEffects.Where(x => x.EffectEvaluatedData.Effect == effect);
	}

	private IEnumerable<ActiveEffect> FilterEffectsByQuery(EffectQuery query)
	{
		return _activeEffects.Where(x => query.Matches(x.Handle));
	}

	// None comes after the server's clock: an owner can carry ticks from ahead of it, or from an earlier session. A
	// restore puts the owner's ticks back and not the server's, so what's outside a tick goes by the server's too.
	private long OnServer(long tick)
	{
		return ServerClock is null ? tick : Math.Min(tick, ServerClock.Tick);
	}

	private ActiveEffect? FindStackableEffect(Effect effect)
	{
		return FilterEffectsByData(effect.EffectData).FirstOrDefault(x =>
			MatchesStackPolicy(x, effect) &&
			MatchesStackLevelPolicy(x, effect));
	}

	private ActiveEffect ApplyNewEffect(Effect effect, EffectApplicationContext? applicationContext)
	{
		var activeEffect = new ActiveEffect(effect, Owner, applicationContext)
		{
			AfterTick = LastTick,
			IsFromOutside = _applyingServerEffect ? _serverEffectFromOutside : FromOutside,
			ExecutesOnServer = _applyingServerEffect && _serverEffectFromOutside,
			Visibility = VisibilityOf(effect.EffectData),
		};

		_activeEffects.Add(activeEffect);

		// A handler that throws doesn't keep the effect from landing whole, and the first exception comes out. One that
		// ends the effect while it lands ends the landing too.
		ExceptionDispatchInfo? failure = null;

		while (activeEffect.Handle.IsValid
			&& activeEffect.StartedComponents < activeEffect.ComponentInstances.Length)
		{
			int index = activeEffect.StartedComponents++;
			IEffectComponent component = activeEffect.ComponentInstances[index];
			activeEffect.ComponentHoldOrders[index] = HoldSequence.Next();

			try
			{
				if (!component.OnActiveEffectAdded(Owner, activeEffect.ComponentData))
				{
					activeEffect.StartInhibited();
				}
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}

			if (!activeEffect.Handle.IsValid)
			{
				break;
			}

			try
			{
				component.OnEffectApplied(Owner, activeEffect.EffectEvaluatedData);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		try
		{
			Listeners.Raise(OnEffectApplied, activeEffect.EffectEvaluatedData);
		}
		catch (Exception exception)
		{
			failure ??= ExceptionDispatchInfo.Capture(exception);
		}

		if (activeEffect.Handle.IsValid)
		{
			Land(activeEffect, ref failure);
		}

		failure?.Throw();
		return activeEffect;
	}

	// Has the effect stand on its target, its components having heard of it.
	private void Land(ActiveEffect activeEffect, ref ExceptionDispatchInfo? failure)
	{
		EffectEvaluatedData effectEvaluatedData = activeEffect.EffectEvaluatedData;
		EntityAttributes targetAttributes = effectEvaluatedData.Target.Attributes;
		AttributeChangeSet changes = targetAttributes.BeginChanges();

		bool triggerApplyCuesEarly = activeEffect.EffectData.PeriodicData.HasValue
			&& activeEffect.EffectData.PeriodicData.Value.ExecuteOnApplication
			&& !activeEffect.IsInhibited;

		if (triggerApplyCuesEarly)
		{
			// Handlers only ever run on a closed set: a handler writing an attribute directly must not tally into the
			// application it is answering. The set is still empty here and is reopened for the application itself.
			targetAttributes.EndChanges(changes);
			ApplyCues(activeEffect, changes, ref failure);
			targetAttributes.BeginChanges(changes);
		}

		if (activeEffect.Handle.IsValid)
		{
			try
			{
				activeEffect.Apply();
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		targetAttributes.EndChanges(changes);

		if (!triggerApplyCuesEarly)
		{
			ApplyCues(activeEffect, changes, ref failure);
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

		ExceptionDispatchInfo? telling = activeEffect.TellComponents(
			static (component, target, in data) => component.OnPostActiveEffectAdded(target, data));
		failure ??= telling;

		// Announcing an addition that already ended would leave every listener holding an entry nothing ever removes,
		// so the already-raised removal is left as the last word.
		if (activeEffect.Handle.IsValid)
		{
			try
			{
				Listeners.Raise(OnActiveEffectAdded, activeEffect.Handle);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}
	}

	private void ApplyCues(ActiveEffect activeEffect, AttributeChangeSet changes, ref ExceptionDispatchInfo? failure)
	{
		if (!activeEffect.Handle.IsValid)
		{
			return;
		}

		try
		{
			_cuesManager.ApplyCues(activeEffect, activeEffect.EffectEvaluatedData, changes);
		}
		catch (Exception exception)
		{
			failure ??= ExceptionDispatchInfo.Capture(exception);
		}
	}

	private void RemoveStackOrUnapply(ActiveEffect? effectToRemove, bool forceRemoval)
	{
		if (effectToRemove?.IsMirror != false)
		{
			return;
		}

		_changeDepth++;

		try
		{
			if (!forceRemoval
				&& effectToRemove.EffectData.StackingData.HasValue
				&& effectToRemove.EffectData.StackingData.Value.ExpirationPolicy
				== StackExpirationPolicy.RemoveSingleStackAndRefreshDuration)
			{
				ExceptionDispatchInfo? removing = effectToRemove.RemoveStack(EffectRemovalReason.Removed);
				effectToRemove.RemainingDuration = effectToRemove.EffectEvaluatedData.Duration;

				if (effectToRemove.StackCount == 0)
				{
					RemoveActiveEffect(effectToRemove, EffectRemovalReason.Removed);
				}

				removing?.Throw();
				return;
			}

			effectToRemove.Unapply();

			// This method is only ever reached through the public removal API, so the effect never got the chance to
			// expire on its own, regardless of its duration type.
			RemoveActiveEffect(effectToRemove, EffectRemovalReason.Removed);
		}
		finally
		{
			_changeDepth--;
		}
	}

	private void RemoveStacks(ActiveEffect effectToRemove, int stacksToRemove)
	{
		if (effectToRemove.IsMirror)
		{
			return;
		}

		_changeDepth++;

		try
		{
			if (stacksToRemove < 0)
			{
				effectToRemove.Unapply();
				RemoveActiveEffect(effectToRemove, EffectRemovalReason.Removed);
				return;
			}

			ExceptionDispatchInfo? failure = null;

			for (int i = 0; i < stacksToRemove && effectToRemove.StackCount > 0; i++)
			{
				ExceptionDispatchInfo? removing = effectToRemove.RemoveStack(EffectRemovalReason.Removed);
				failure ??= removing;

				if (effectToRemove.StackCount == 0)
				{
					RemoveActiveEffect(effectToRemove, EffectRemovalReason.Removed);
				}
			}

			failure?.Throw();
		}
		finally
		{
			_changeDepth--;
		}
	}

	// A component or handler that throws doesn't keep the effect from ending whole, and the first exception comes out.
	private void RemoveActiveEffect(ActiveEffect effectToRemove, EffectRemovalReason reason)
	{
		if (!_activeEffects.Contains(effectToRemove))
		{
			return;
		}

		// What a removal callback removes during the teardown ends with it.
		if (_tornDown)
		{
			reason = EffectRemovalReason.Destroyed;
		}

		// One removed during a lag-compensated check, by what the check set off, takes away tags as they are, and the
		// check goes on as the instigator saw what's left.
		bool rewound = _held is not null;
		ReleaseRewound();
		_changeDepth++;
		_removals[effectToRemove] = 0;
		ExceptionDispatchInfo? failure = null;

		try
		{
			_activeEffects.Remove(effectToRemove);

			EffectEvaluatedData effectEvaluatedData = effectToRemove.EffectEvaluatedData;

			for (int i = 0; i < effectToRemove.StartedComponents; i++)
			{
				IEffectComponent component = effectToRemove.ComponentInstances[i];

				// A grant counts as taken as its removal starts: what its tags' change sets off sees it gone.
				if (component is ModifierTagsEffectComponent)
				{
					_removals[effectToRemove]++;
				}

				try
				{
					component.OnActiveEffectUnapplied(
						Owner,
						new ActiveEffectEvaluatedData(
							effectToRemove.Handle,
							effectEvaluatedData,
							effectToRemove.RemainingDuration,
							effectToRemove.NextPeriodicTick,
							effectToRemove.ExecutionCount),
						true,
						reason);
				}
				catch (Exception exception)
				{
					failure ??= ExceptionDispatchInfo.Capture(exception);
				}
			}

			// Raised before the handle is freed so that handlers can still read what ended, and not before the
			// component callbacks so that the effect's own components — the ones that can still change the outcome — go
			// first.
			try
			{
				Listeners.Raise(OnActiveEffectRemoved, effectToRemove.Handle, reason);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}

			effectToRemove.Handle.Free();

			try
			{
				effectToRemove.EffectEvaluatedData.Target.Attributes.ApplyPendingValueChanges();
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}

			// A mirror's cues aren't its effects': they come and go as the server's do.
			if (!effectToRemove.IsMirror)
			{
				_cuesManager.RemoveCues(in effectEvaluatedData, reason != EffectRemovalReason.Expired);
			}
		}
		catch (Exception exception)
		{
			failure ??= ExceptionDispatchInfo.Capture(exception);
		}
		finally
		{
			_changeDepth--;
			_removals.Remove(effectToRemove);

			if (rewound)
			{
				HoldRewound();
			}
		}

		failure?.Throw();
	}

	// A tag grant a held check put as it was: in, or taken out.
	private readonly record struct HeldGrant(TagContainer Tags, bool Added);
}
