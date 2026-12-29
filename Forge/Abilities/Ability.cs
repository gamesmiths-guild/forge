// Copyright © Gamesmiths Guild.

using System.Runtime.ExceptionServices;
using Gamesmiths.Forge.Attributes;
using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Effects;
using Gamesmiths.Forge.Effects.Calculator;
using Gamesmiths.Forge.Effects.Components;
using Gamesmiths.Forge.Effects.Modifiers;
using Gamesmiths.Forge.Events;
using Gamesmiths.Forge.Tags;

namespace Gamesmiths.Forge.Abilities;

/// <summary>
/// Instance of an ability that has been granted to an entity.
/// </summary>
internal sealed class Ability
{
	internal enum TriggerTagState : byte
	{
		Absent = 0,

		// The tag is there, and no run answered it yet.
		Appeared = 1,

		// A run answered the tag, and may have ended since.
		Answered = 2,

		// The run that answered the tag ended as it went, and a restore brought back the tag alone. The next tag change
		// has the tag answered anew.
		AnswerLost = 3,
	}

	// A run's behavior with the context it was started with, and when it took hold: a coded behavior's run holds as
	// one.
	internal record struct BehaviorBinding(IAbilityBehavior Behavior, AbilityBehaviorContext Context, long HoldOrder);

	/// <summary>
	/// A running instance, with where it stood with the trigger's tag.
	/// </summary>
	/// <param name="Instance">The running instance.</param>
	/// <param name="TagLink">Where the instance stood with the trigger's tag.</param>
	internal readonly record struct InstanceSnapshot(
		AbilityInstance Instance,
		AbilityInstance.TriggerTagLink TagLink);

	/// <summary>
	/// A running instance's behavior, with what it was started with and its captured run.
	/// </summary>
	/// <param name="Instance">The running instance.</param>
	/// <param name="Binding">The behavior the instance runs, with its context and when it took hold.</param>
	/// <param name="State">The behavior's captured run.</param>
	internal readonly record struct BehaviorSnapshot(AbilityInstance Instance, BehaviorBinding Binding, object? State);

	/// <summary>
	/// What applying the cost effect would do to one attribute: the net change it produces, and whether every step of
	/// it lands inside the attribute's bounds.
	/// </summary>
	/// <param name="Attribute">The attribute the cost is charged against.</param>
	/// <param name="Cost">The nominal net change the cost effect asks of the attribute, whether or not it fits.</param>
	/// <param name="AppliesInFull">Whether the cost lands without being clamped, which is what makes it affordable.
	/// </param>
	private readonly record struct CostProjection(StringKey Attribute, int Cost, bool AppliesInFull);

	private readonly Effect[]? _cooldownEffects;

	private readonly ActiveEffectHandle?[]? _activeCooldownHandles;

	private readonly Effect? _costEffect;

	private readonly TagContainer? _abilityTags;

	private readonly List<AbilityInstance> _activeInstances = [];

	private readonly Dictionary<AbilityInstance, BehaviorBinding> _behaviors = [];

	// Reused by both update rails so the per-frame walk allocates nothing. Sharing one list is what makes the walk
	// non-re-entrant, which BufferBehaviorInstances enforces rather than leaves to trust.
	private readonly List<AbilityInstance> _behaviorBuffer = [];

	private readonly Action<TagContainer>? _tagChangedHandler;

	// How many runs are starting and can't be canceled yet, one inside another. What their tag does meanwhile is
	// settled once they can.
	private int _startsPending;

	// Whether the start running now is the answer to the trigger's tag.
	private bool _isAnsweringTag;

	private EventSubscriptionToken? _eventSubscriptionToken;

	private AbilityInstance? _persistentInstance;

	// Whether the ability was announced as activated, and not as ended yet. One started again by the end of its last
	// run never stopped being active.
	private bool _isAnnounced;

	private bool _updating;

	private bool? _behaviorIsPredictable;

	internal event Action<Ability>? OnAbilityDeactivated;

	/// <summary>
	/// Gets the owner of this ability.
	/// </summary>
	public IForgeEntity Owner { get; }

	internal AbilityData AbilityData { get; }

	internal int Level { get; private set; }

	// The ability's owner, and what granted it, which its costs and cooldowns come from too.
	internal EffectOwnership Ownership { get; private set; }

	internal IForgeEntity? SourceEntity => Ownership.Source;

	internal AbilityHandle Handle { get; }

	internal bool IsInhibited { get; set; }

	internal bool IsActive => _activeInstances.Count > 0;

	// Tells the ability from every other the entity has had, on this machine.
	internal uint Number { get; init; }

	// The number the server has it by, on the client predicting the entity, or 0 before that's known.
	internal uint ServerNumber { get; set; }

	// The tick that granted it on the server, for one the client predicting the entity granted ahead of it for a run
	// that tick started: on the server it wasn't there for the tick's input.
	internal long? GrantTick { get; init; }

	// None for one granted from outside the entity's ticks.
	internal GrantKey? GrantKey { get; init; }

	// When the grant took hold of what the ability's trigger watches.
	internal long HoldOrder { get; set; } = HoldSequence.Next();

	internal bool IsChanging =>
		_updating || _behaviors.Values.Any(x => x.Behavior is INodeHoldingBehavior { IsChanging: true });

	internal bool FollowsTag => AbilityData.AbilityTriggerData is { TriggerSource: AbilityTriggerSource.TagPresent };

	// Whether the trigger's tag is there with no run having answered it, on an ability the owner's client may predict:
	// the next change to the owner's tags tries again. Whether the client does is left to it: finding out can make a
	// behavior, and grants, removals and restores ask this midway.
	internal bool WaitsForTag => FollowsTag && TriggerTag == TriggerTagState.Appeared && !AbilityData.ServerOnly;

	// Whether the client predicting the owner has the ability's runs too.
	internal bool RunsOnOwner => Owner.Abilities.TracksPrediction && IsPredictable();

	private TriggerTagState TriggerTag
	{
		get;

		set
		{
			bool waited = field == TriggerTagState.Appeared;
			field = value;

			if (FollowsTag && waited != (value == TriggerTagState.Appeared))
			{
				Owner.Abilities.NotifyStateChanged();
			}
		}
	}

	// What the client predicting the owner leaves to the server: an ability it can't predict, and a start from outside
	// the owner's ticks.
	private bool IsLeftToServer => Owner.Abilities.IsPredicted
		&& (!IsPredictable() || (Owner.EffectsManager.FromOutside && !Owner.Abilities.ActivatingForServer));

	/// <summary>
	/// Initializes a new instance of the <see cref="Ability"/> class.
	/// </summary>
	/// <param name="owner">The entity that owns this ability.</param>
	/// <param name="abilityData">The data defining this ability.</param>
	/// <param name="level">The level of the ability.</param>
	/// <param name="grantedBy">The ownership whose source granted us this ability.</param>
	internal Ability(
		IForgeEntity owner,
		AbilityData abilityData,
		int level,
		EffectOwnership grantedBy)
	{
		Owner = owner;
		AbilityData = abilityData;
		Level = level;
		Ownership = grantedBy with { Owner = owner, MissingOwner = NetworkEntityId.None };
		IsInhibited = false;

		if (abilityData.CooldownEffects is not null)
		{
			_cooldownEffects = new Effect[abilityData.CooldownEffects.Length];
			_activeCooldownHandles = new ActiveEffectHandle[abilityData.CooldownEffects.Length];

			for (int i = 0; i < abilityData.CooldownEffects.Length; i++)
			{
				_cooldownEffects[i] = new Effect(
					abilityData.CooldownEffects[i],
					Ownership,
					level);
			}
		}

		if (abilityData.CostEffect is not null)
		{
			_costEffect = new Effect(
				abilityData.CostEffect.Value,
				Ownership,
				level);
		}

		if (abilityData.AbilityTags is not null)
		{
			_abilityTags = abilityData.AbilityTags;
		}

		if (abilityData.AbilityTriggerData is not null)
		{
			AbilityTriggerData triggerData = abilityData.AbilityTriggerData.Value;

			switch (triggerData.TriggerSource)
			{
				case AbilityTriggerSource.TagAdded:
					_tagChangedHandler = TagAdded_OnTagChanged;
					break;
				case AbilityTriggerSource.TagPresent:
					_tagChangedHandler = TagPresent_OnTagChanged;
					break;
			}

			SubscribeTrigger();
		}

		Handle = new AbilityHandle(this);
	}

	// Goes on at another level, and so do its costs and cooldowns, each even if one before it throws: the first
	// exception is handed back.
	internal ExceptionDispatchInfo? SetLevel(int level)
	{
		if (level == Level)
		{
			return null;
		}

		Level = level;
		ExceptionDispatchInfo? failure = null;
		Effect[] cooldowns = _cooldownEffects ?? [];

		foreach (Effect effect in _costEffect is null ? cooldowns : [.. cooldowns, _costEffect])
		{
			try
			{
				// A handler of one before it can have taken the ability to yet another level.
				effect.SetLevel(Level);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		return failure;
	}

	// Goes on with another entity as what granted it, and so do its costs and cooldowns, each even if one before it
	// throws: the first exception is handed back.
	internal ExceptionDispatchInfo? ChangeOwnership(EffectOwnership ownership)
	{
		Ownership = ownership;
		ExceptionDispatchInfo? failure = null;

		foreach (Effect cooldown in _cooldownEffects ?? [])
		{
			ExceptionDispatchInfo? following = cooldown.ChangeOwnership(ownership);
			failure ??= following;
		}

		ExceptionDispatchInfo? followingCost = _costEffect?.ChangeOwnership(ownership);
		return failure ?? followingCost;
	}

	// Whether the ownership's source granted the ability, by the id every machine knows it by if it has one.
	internal bool IsGrantedBy(EffectOwnership ownership)
	{
		return Ownership.HasSameSource(ownership);
	}

	internal bool TryActivateAbility(
		IForgeEntity? abilityTarget,
		out AbilityActivationFailures failureFlags,
		float magnitude,
		object? payload = null)
	{
		EndRunsOfLostTag();

		if (CanActivate(abilityTarget, out failureFlags)
			&& Activate(abilityTarget, magnitude, payload, false, out failureFlags) is not null)
		{
			return true;
		}

		Owner.Abilities.NotifyAbilityActivationFailed(Handle, failureFlags);
		return false;
	}

	internal bool TryActivateAbility<TData>(
		IForgeEntity? abilityTarget,
		out AbilityActivationFailures failureFlags,
		TData data,
		float magnitude)
	{
		EndRunsOfLostTag();

		if (CanActivate(abilityTarget, out failureFlags)
			&& Activate(abilityTarget, data, magnitude, false, out failureFlags) is not null)
		{
			return true;
		}

		Owner.Abilities.NotifyAbilityActivationFailed(Handle, failureFlags);
		return false;
	}

	internal EventSubscriptionToken SubscribeTypedEvent<TPayload>(Tag tag, int priority)
	{
		return Owner.Events.Subscribe<TPayload>(
			tag,
			x => TryActivateAbility(x.Target, out _, x.Payload, x.EventMagnitude),
			priority: priority);
	}

	internal bool TryCommitAbility()
	{
		// Both checks run before either application so the commit is all-or-nothing: an affordable cost must never be
		// paid for a cooldown that is still running, and vice versa.
		if (!CanCommitCooldown() || !CanCommitCost())
		{
			return false;
		}

		// The cost goes first because it is the half that cannot be undone. An effect component or a registered
		// application blocker can still turn either of them away, and an instant attribute change cannot be rolled
		// back, so a cost turned away leaves nothing spent and no cooldown running, while the reverse would not.
		// A handler that throws as the cost lands doesn't make the ability free of its cooldown.
		ExceptionDispatchInfo? failure = null;
		bool committed = ApplyCost(ref failure) && ApplyCooldown(ref failure);
		failure?.Throw();
		return committed;
	}

	internal bool TryCommitCooldown()
	{
		ExceptionDispatchInfo? failure = null;
		bool committed = CanCommitCooldown() && ApplyCooldown(ref failure);
		failure?.Throw();
		return committed;
	}

	internal bool TryCommitCost()
	{
		ExceptionDispatchInfo? failure = null;
		bool committed = CanCommitCost() && ApplyCost(ref failure);
		failure?.Throw();
		return committed;
	}

	internal void End()
	{
		if (_activeInstances.Count == 0)
		{
			return;
		}

		// OnInstanceEnded raises the ability-ended notification when the last instance ends.
		AbilityInstance last = _activeInstances[^1];
		last.End();
	}

	internal void CancelAllInstances()
	{
		// Copy to avoid modification during iteration. OnInstanceEnded raises the ability-ended notification (with
		// the canceled flag) when the last instance ends.
		CancelInstances([.. _activeInstances]);
	}

	internal void Cleanup()
	{
		if (_tagChangedHandler is not null)
		{
			Owner.Tags.OnTagsTracked -= TrackTriggerTag;
			Owner.Tags.OnTagsChanged -= _tagChangedHandler;
		}

		if (_eventSubscriptionToken is not null)
		{
			Owner.Events.Unsubscribe(_eventSubscriptionToken.Value);
		}
	}

	internal Snapshot CaptureSnapshot()
	{
		var behaviors = new List<BehaviorSnapshot>(_behaviors.Count);
		var instances = new List<InstanceSnapshot>(_activeInstances.Count);
		var unreached = new List<InstanceSnapshot>();

		foreach (AbilityInstance instance in _activeInstances)
		{
			var captured = new InstanceSnapshot(instance, instance.TagLink);

			if (!_behaviors.TryGetValue(instance, out BehaviorBinding binding))
			{
				instances.Add(captured);
				continue;
			}

			// A run the snapshot can't reach is left out of it.
			if (binding.Behavior is not ISnapshotAbilityBehavior behavior)
			{
				unreached.Add(captured);
				continue;
			}

			instances.Add(captured);
			behaviors.Add(new BehaviorSnapshot(instance, binding, behavior.CaptureSnapshot()));
		}

		return new Snapshot(
			Level,
			IsInhibited,
			[.. instances],
			[.. unreached],
			instances.Exists(x => x.Instance == _persistentInstance) ? _persistentInstance : null,
			_activeCooldownHandles is null ? [] : [.. _activeCooldownHandles],
			[.. behaviors],
			OnAbilityDeactivated,
			TriggerTag);
	}

	// Puts the ability back into this same object without raising anything. An instance started since the snapshot is
	// dropped rather than ended: its graph stops without running a node, and the next presentation pass ends what it
	// showed. A run the snapshot left out goes on as it is.
	internal void RestoreSnapshot(Snapshot snapshot)
	{
		Handle.Restore(this);
		var unreached = new List<KeyValuePair<AbilityInstance, BehaviorBinding>>();

		foreach (AbilityInstance instance in _activeInstances)
		{
			if (_behaviors.TryGetValue(instance, out BehaviorBinding binding)
				&& binding.Behavior is not ISnapshotAbilityBehavior)
			{
				unreached.Add(new KeyValuePair<AbilityInstance, BehaviorBinding>(instance, binding));
			}
			else if (!Array.Exists(snapshot.ActiveInstances, x => x.Instance == instance))
			{
				DropInstance(instance);
			}
		}

		// The entity's tags are back as the snapshot counted them, with the runs it left out that ran then. One of
		// those that started since still holds its tags, and one that ended since holds none.
		foreach (KeyValuePair<AbilityInstance, BehaviorBinding> run in unreached)
		{
			if (!Array.Exists(snapshot.UnreachedInstances, x => x.Instance == run.Key))
			{
				RestoreOwnedTags(held: true);

				// The restored tags tell whether it's gone.
				if (run.Key.TagLink == AbilityInstance.TriggerTagLink.Lost)
				{
					run.Key.TagLink = AbilityInstance.TriggerTagLink.Held;
				}
			}
		}

		foreach (InstanceSnapshot captured in snapshot.UnreachedInstances)
		{
			if (unreached.Exists(x => x.Key == captured.Instance))
			{
				captured.Instance.TagLink = captured.TagLink;
			}
			else
			{
				RestoreOwnedTags(held: false);
			}
		}

		Level = snapshot.Level;
		_costEffect?.RestoreLevel(Level);

		foreach (Effect cooldown in _cooldownEffects ?? [])
		{
			cooldown.RestoreLevel(Level);
		}

		IsInhibited = snapshot.IsInhibited;
		_activeInstances.Clear();
		_behaviors.Clear();

		foreach (InstanceSnapshot captured in snapshot.ActiveInstances)
		{
			captured.Instance.Restore(captured.TagLink);
			_activeInstances.Add(captured.Instance);
		}

		foreach (KeyValuePair<AbilityInstance, BehaviorBinding> run in unreached)
		{
			_activeInstances.Add(run.Key);
			_behaviors[run.Key] = run.Value;
		}

		foreach (BehaviorSnapshot behavior in snapshot.Behaviors)
		{
			_behaviors[behavior.Instance] = behavior.Binding;
			((ISnapshotAbilityBehavior)behavior.Binding.Behavior).RestoreSnapshot(behavior.State);
			Owner.Abilities.UnretireBehavior(behavior.Binding.Behavior);
		}

		if (!unreached.Exists(x => x.Key == _persistentInstance))
		{
			_persistentInstance = snapshot.PersistentInstance;
		}

		if (_activeCooldownHandles is not null)
		{
			Array.Copy(snapshot.CooldownHandles, _activeCooldownHandles, _activeCooldownHandles.Length);
		}

		OnAbilityDeactivated = snapshot.OnAbilityDeactivated;
		_isAnnounced = IsActive;
		TriggerTag = snapshot.TriggerTagState == TriggerTagState.Answered
			&& Array.Exists(snapshot.UnreachedInstances, HasEndedWithItsTag)
				? TriggerTagState.AnswerLost
				: snapshot.TriggerTagState;

		static bool HasEndedWithItsTag(InstanceSnapshot captured)
		{
			return captured.TagLink == AbilityInstance.TriggerTagLink.Held
				&& captured.Instance.TagLink == AbilityInstance.TriggerTagLink.Lost;
		}
	}

	// Takes the ability away without raising anything, for a restore to before it was granted.
	internal void Drop()
	{
		foreach (AbilityInstance instance in _activeInstances)
		{
			DropInstance(instance);
		}

		_activeInstances.Clear();
		_behaviors.Clear();
		_persistentInstance = null;
		_isAnnounced = false;
		Handle.Free();
	}

	internal void DetachForRestore()
	{
		Cleanup();
	}

	internal void AttachForRestore()
	{
		SubscribeTrigger();
	}

	// The trigger, the running nodes of each graph its instances run and each coded run a snapshot reaches; a behavior
	// two instances share counts once.
	internal void AddHolds(List<EntityHold> holds)
	{
		if (AbilityData.AbilityTriggerData is not null)
		{
			holds.Add(new EntityHold(HoldOrder, this));
		}

		var behaviors = new List<IAbilityBehavior>(_behaviors.Count);

		foreach (AbilityInstance instance in _activeInstances)
		{
			if (!_behaviors.TryGetValue(instance, out BehaviorBinding binding) || behaviors.Contains(binding.Behavior))
			{
				continue;
			}

			behaviors.Add(binding.Behavior);

			if (binding.Behavior is INodeHoldingBehavior graph)
			{
				graph.AddHolds(holds);
			}
			else if (binding.Behavior is ISnapshotAbilityBehavior coded)
			{
				holds.Add(new EntityHold(binding.HoldOrder, coded));
			}
		}
	}

	// The behaviors the running instances run, in the order the instances started, each with the context it was started
	// with. A behavior two instances share counts once, with the first one's.
	internal void AddRunningBehaviors(List<BehaviorBinding> behaviors)
	{
		int added = behaviors.Count;

		foreach (AbilityInstance instance in _activeInstances)
		{
			if (_behaviors.TryGetValue(instance, out BehaviorBinding binding) && !Lists(behaviors, added, binding))
			{
				behaviors.Add(binding);
			}
		}
	}

	// The running instances the client predicting the owner has too, in the order they started. One that started before
	// that client had the owner keeps its data now.
	internal void AddRunsOnOwner(List<AbilityInstance> runs)
	{
		foreach (AbilityInstance instance in _activeInstances)
		{
			if (instance.RunsOnOwner)
			{
				instance.KeepData();
				runs.Add(instance);
			}
		}
	}

	internal void OnInstanceStarted(AbilityInstance instance, float magnitude, object? payload)
	{
		IAbilityBehavior? behavior = CreateBehavior(instance);
		if (behavior is null || !instance.IsActive)
		{
			return;
		}

		var context = new AbilityBehaviorContext(this, instance, magnitude, payload);
		_behaviors[instance] = new BehaviorBinding(behavior, context, HoldSequence.Next());
		instance.Context = context;
		instance.KeepData();

		try
		{
			behavior.OnStarted(context);
		}
		catch (Exception ex)
		{
			Console.WriteLine($"Ability behavior threw on start: {ex}");
			instance.Cancel();
		}
	}

	internal void OnInstanceStarted<TPayload>(AbilityInstance instance, TPayload payload, float magnitude)
	{
		IAbilityBehavior? behavior = CreateBehavior(instance);
		if (behavior is null || !instance.IsActive)
		{
			return;
		}

		var context = new AbilityBehaviorContext<TPayload>(this, instance, payload, magnitude);
		_behaviors[instance] = new BehaviorBinding(behavior, context, HoldSequence.Next());
		instance.Context = context;
		instance.KeepData();

		try
		{
			if (behavior is IAbilityBehavior<TPayload> typedBehavior)
			{
				typedBehavior.OnStarted(context, payload);
			}
			else
			{
				behavior.OnStarted(context);
			}
		}
		catch (Exception ex)
		{
			Console.WriteLine($"Ability behavior threw on start: {ex}");
			instance.Cancel();
		}
	}

	// A listener that throws doesn't keep the rest of the end from happening, and the first exception is handed back.
	internal void OnInstanceEnded(AbilityInstance instance, bool wasCanceled, ref ExceptionDispatchInfo? failure)
	{
		_activeInstances.Remove(instance);

		if (_persistentInstance == instance)
		{
			_persistentInstance = null;
		}

		if (_behaviors.Remove(instance, out BehaviorBinding binding))
		{
			var unpredicted = UnpredictedWork.EnterRun(Owner.Abilities, this);

			try
			{
				binding.Behavior.OnEnded(binding.Context);
			}
			catch (Exception ex)
			{
				Console.WriteLine($"Ability behavior threw on end: {ex}");
			}
			finally
			{
				unpredicted.Exit();
			}

			// What it still shows - an animation, a held property - only the next presentation pass can end.
			if (binding.Behavior.IsPresenting)
			{
				Owner.Abilities.RetireBehavior(binding.Behavior);
			}
		}

		instance.Handle.Free();

		// The owner is told whether an inhibited ability still runs.
		if (IsInhibited)
		{
			Owner.Abilities.NotifyStateChanged();
		}

		if (_activeInstances.Count == 0 && _isAnnounced)
		{
			_isAnnounced = false;

			// OnAbilityDeactivated may free the handle (e.g. RemoveOnEnd grants), so AbilityData is captured in the
			// payload beforehand.
			AbilityEndedData endedData = new(Handle, AbilityData, wasCanceled);

			Listeners.Raise(OnAbilityDeactivated, this, ref failure);
			Owner.Abilities.NotifyAbilityEnded(endedData, ref failure);

			FollowTriggerTag(ref failure);
		}
	}

	internal void UpdateBehaviors(double deltaTime)
	{
		if (!BufferBehaviorInstances())
		{
			return;
		}

		ExceptionDispatchInfo? failure = null;

		try
		{
			for (int i = 0; i < _behaviorBuffer.Count; i++)
			{
				if (_behaviors.TryGetValue(_behaviorBuffer[i], out BehaviorBinding binding))
				{
					var unpredicted = UnpredictedWork.EnterRun(Owner.Abilities, this);

					try
					{
						binding.Behavior.OnUpdate(deltaTime);
					}
					catch (Exception exception)
					{
						failure ??= ExceptionDispatchInfo.Capture(exception);
					}
					finally
					{
						unpredicted.Exit();
					}
				}
			}
		}
		finally
		{
			_updating = false;
		}

		failure?.Throw();
	}

	internal void FixedUpdateBehaviors(double deltaTime)
	{
		if (!BufferBehaviorInstances())
		{
			return;
		}

		ExceptionDispatchInfo? failure = null;

		try
		{
			for (int i = 0; i < _behaviorBuffer.Count; i++)
			{
				// Looked up rather than snapshotted, so an instance ended earlier in this same walk - by itself or by
				// another behavior - is skipped instead of being advanced after it finished.
				if (_behaviors.TryGetValue(_behaviorBuffer[i], out BehaviorBinding binding))
				{
					_behaviorBuffer[i].BeginUpdate();
					var unpredicted = UnpredictedWork.EnterRun(Owner.Abilities, this);

					try
					{
						binding.Behavior.OnFixedUpdate(deltaTime);
					}
					catch (Exception exception)
					{
						failure ??= ExceptionDispatchInfo.Capture(exception);
					}
					finally
					{
						unpredicted.Exit();
					}
				}
			}
		}
		finally
		{
			_updating = false;
		}

		failure?.Throw();
	}

	// A behavior that throws does not keep the other instances from being presented, and the first exception is
	// rethrown after.
	internal void PresentBehaviors()
	{
		if (!BufferBehaviorInstances())
		{
			return;
		}

		ExceptionDispatchInfo? failure = null;

		for (int i = 0; i < _behaviorBuffer.Count; i++)
		{
			if (_behaviors.TryGetValue(_behaviorBuffer[i], out BehaviorBinding binding))
			{
				try
				{
					binding.Behavior.OnPresent();
				}
				catch (Exception exception)
				{
					failure ??= ExceptionDispatchInfo.Capture(exception);
				}
			}
		}

		_updating = false;
		failure?.Throw();
	}

	internal bool CanActivate(
		IForgeEntity? abilityTarget,
		out AbilityActivationFailures failureFlags,
		bool startedByServer = false)
	{
		bool canActivate = true;
		failureFlags = AbilityActivationFailures.None;

		if (IsLeftToServer)
		{
			failureFlags |= AbilityActivationFailures.ServerOnly;
			canActivate = false;
		}

		if (!IsHeld(startedByServer))
		{
			failureFlags |= AbilityActivationFailures.InvalidHandler;
			canActivate = false;
		}

		// Check instance policy for non re-triggerable persistent instance.
		if (AbilityData.InstancingPolicy == AbilityInstancingPolicy.PerEntity
			&& _persistentInstance is not null
			&& (!AbilityData.RetriggerInstancedAbility || _persistentInstance.IsEnding))
		{
			failureFlags |= AbilityActivationFailures.PersistentInstanceActive;
			canActivate = false;
		}

		// The server let it start already, and what's here may have come later in the same tick.
		if (startedByServer)
		{
			return canActivate;
		}

		if (IsInhibited)
		{
			failureFlags |= AbilityActivationFailures.Inhibited;
			canActivate = false;
		}

		// Check cooldown.
		if (!CanCommitCooldown())
		{
			failureFlags |= AbilityActivationFailures.Cooldown;
			canActivate = false;
		}

		// Check resources.
		if (!CanCommitCost())
		{
			failureFlags |= AbilityActivationFailures.InsufficientResources;
			canActivate = false;
		}

		// Check tags condition.
		TagContainer ownerTags = Owner.Tags.AllTags;
		TagContainer? sourceTags = SourceEntity?.Tags.AllTags;
		TagContainer? targetTags = abilityTarget?.Tags.AllTags;

		// Owner tags.
		if (FailsRequiredTags(AbilityData.ActivationRequiredTags, ownerTags)
			|| HasBlockedTags(AbilityData.ActivationBlockedTags, ownerTags))
		{
			failureFlags |= AbilityActivationFailures.OwnerTagRequirements;
			canActivate = false;
		}

		// Source tags.
		if (FailsRequiredTags(AbilityData.SourceRequiredTags, sourceTags)
			|| HasBlockedTags(AbilityData.SourceBlockedTags, sourceTags))
		{
			failureFlags |= AbilityActivationFailures.SourceTagRequirements;
			canActivate = false;
		}

		// Target tags.
		if (FailsRequiredTags(AbilityData.TargetRequiredTags, targetTags)
			|| HasBlockedTags(AbilityData.TargetBlockedTags, targetTags))
		{
			failureFlags |= AbilityActivationFailures.TargetTagRequirements;
			canActivate = false;
		}

		// Check ability tags against BlockAbilitiesWithTag
		if (_abilityTags?.HasAny(Owner.Abilities.BlockedAbilityTags.AllTags) == true)
		{
			failureFlags |= AbilityActivationFailures.BlockedByTags;
			canActivate = false;
		}

		return canActivate;
	}

	// Starts, on the client predicting the owner, a run the server started from outside the owner's tick, as the server
	// did, at the level the ability had then, which the rest of that tick can have changed. Returns the run, or null
	// when the ability can't run here.
	internal AbilityInstance? ActivateForServer(
		IForgeEntity? abilityTarget,
		int level,
		float magnitude,
		IServerActivation? activation,
		ref ExceptionDispatchInfo? failure)
	{
		int levelAfter = Level;
		ExceptionDispatchInfo? raising = SetLevel(level);
		failure ??= raising;
		Owner.Abilities.ActivatingForServer = true;

		try
		{
			if (CanActivate(abilityTarget, out AbilityActivationFailures failureFlags, startedByServer: true))
			{
				AbilityInstance? instance = activation is null
					? Activate(abilityTarget, magnitude, null, true, out failureFlags)
					: activation.Activate(this, abilityTarget, magnitude, out failureFlags);

				if (instance is not null)
				{
					return instance;
				}
			}

			Owner.Abilities.NotifyAbilityActivationFailed(Handle, failureFlags);
			return null;
		}
		finally
		{
			Owner.Abilities.ActivatingForServer = false;
			raising = SetLevel(levelAfter);
			failure ??= raising;
		}
	}

	internal AbilityInstance? Activate(
		IForgeEntity? abilityTarget,
		float magnitude,
		object? payload,
		bool startedByServer,
		out AbilityActivationFailures failureFlags)
	{
		Owner.Abilities.BeginChange();
		var unpredicted = UnpredictedWork.EnterStart(Owner.Abilities, this);
		int? outer = Owner.Abilities.EnterRunChange(RunsOnOwner);

		try
		{
			AbilityInstance? instance = BeginRun(abilityTarget, magnitude, startedByServer, out failureFlags);

			if (instance?.IsActive == true)
			{
				OnInstanceStarted(instance, magnitude, payload);
			}

			FollowTriggerTag();
			return instance;
		}
		catch
		{
			FollowTriggerTagAfterFailedStart();
			throw;
		}
		finally
		{
			Owner.Abilities.SharedRunDepth = outer;
			unpredicted.Exit();
			Owner.Abilities.EndChange();
		}
	}

	internal AbilityInstance? Activate<TData>(
		IForgeEntity? abilityTarget,
		TData data,
		float magnitude,
		bool startedByServer,
		out AbilityActivationFailures failureFlags)
	{
		Owner.Abilities.BeginChange();
		var unpredicted = UnpredictedWork.EnterStart(Owner.Abilities, this);
		int? outer = Owner.Abilities.EnterRunChange(RunsOnOwner);

		try
		{
			AbilityInstance? instance = BeginRun(abilityTarget, magnitude, startedByServer, out failureFlags);

			if (instance?.IsActive == true)
			{
				OnInstanceStarted(instance, data, magnitude);
			}

			FollowTriggerTag();
			return instance;
		}
		catch
		{
			FollowTriggerTagAfterFailedStart();
			throw;
		}
		finally
		{
			Owner.Abilities.SharedRunDepth = outer;
			unpredicted.Exit();
			Owner.Abilities.EndChange();
		}
	}

	// Makes the trigger stand with its tag as it does on the server, on the client predicting the owner.
	internal void TakeServerTriggerTag(bool waits)
	{
		if (FollowsTag && TriggerTag != TriggerTagState.Absent)
		{
			TriggerTag = waits ? TriggerTagState.Appeared : TriggerTagState.Answered;
		}
	}

	// Whether a client predicting the owner runs the ability: one that isn't Server Only, whose behavior's run a
	// snapshot reaches. The behavior's kind is found by making one, once.
	internal bool IsPredictable()
	{
		if (AbilityData.ServerOnly)
		{
			return false;
		}

		_behaviorIsPredictable ??= AbilityData.BehaviorFactory?.Invoke() is null or ISnapshotAbilityBehavior;
		return _behaviorIsPredictable.Value;
	}

	internal CooldownData[] GetCooldownData()
	{
		var cooldownData = new CooldownData[_activeCooldownHandles?.Length ?? 0];

		for (int i = 0; i < cooldownData.Length; i++)
		{
			ActiveEffect? activeEffect = FindRunningCooldown(i);

			if (activeEffect is not null)
			{
				cooldownData[i] = new CooldownData(
					activeEffect.Effect.CachedGrantedTags!,
					activeEffect.EffectEvaluatedData.Duration,
					(float)activeEffect.RemainingDuration);

				continue;
			}

			EffectData effectData = _cooldownEffects![i].EffectData;

			ModifierTagsEffectComponent modifierTagsComponent =
				effectData.EffectComponents.OfType<ModifierTagsEffectComponent>().First();

			float totalTime = effectData.DurationData.DurationMagnitude!.Value.GetMagnitude(
				_cooldownEffects[i], Owner, Level);

			cooldownData[i] = new CooldownData(modifierTagsComponent.TagsToAdd, totalTime, 0f);
		}

		return cooldownData;
	}

	internal float GetRemainingCooldownTime(Tag tag)
	{
		for (int i = 0; i < (_activeCooldownHandles?.Length ?? 0); i++)
		{
			ActiveEffect? activeEffect = FindRunningCooldown(i);

			if (activeEffect?.Effect.CachedGrantedTags?.HasTag(tag) == true)
			{
				return (float)activeEffect.RemainingDuration;
			}
		}

		return 0f;
	}

	internal CostData[]? GetCostData(StringKey? specificAttribute = null)
	{
		if (_costEffect is null)
		{
			return null;
		}

		CostProjection[] projections = ProjectCost(specificAttribute);
		var costData = new CostData[projections.Length];

		for (int i = 0; i < projections.Length; i++)
		{
			costData[i] = new CostData(projections[i].Attribute, projections[i].Cost);
		}

		return costData;
	}

	internal int GetCostForAttribute(StringKey attributeKey)
	{
		CostData[]? costData = GetCostData(attributeKey);

		if (costData is null)
		{
			return 0;
		}

		foreach (CostData cost in costData)
		{
			if (cost.Attribute == attributeKey)
			{
				return cost.Cost;
			}
		}

		return 0;
	}

	/// <summary>
	/// Replays every modifier charged against one attribute the way an instant application would: in order, each one
	/// building on the value the previous one produced, clamped to the attribute's bounds at every step.
	/// </summary>
	/// <remarks>
	/// <para>A step landing outside the bounds is one the attribute could not absorb in full, which is exactly what
	/// makes a cost unaffordable. The projection deliberately carries the <b>unclamped</b> value forward, so the cost
	/// stays the nominal ask — a UI showing "150 mana" against a pool of 100 wants the 150, not the 100 the target
	/// could scrape together.</para>
	/// <para>When nothing falls out of bounds no clamping would happen either, so the projected cost is then exactly
	/// the change an application would make.</para>
	/// </remarks>
	/// <param name="attribute">The attribute being charged.</param>
	/// <param name="evaluatedModifiers">Every evaluated modifier of the cost effect, in application order.</param>
	/// <returns>The projected outcome for this attribute.</returns>
	private static CostProjection ProjectAttributeCost(
		EntityAttribute attribute,
		ModifierEvaluatedData[] evaluatedModifiers)
	{
		// An instant application mutates the base value, so that is the value the projection has to start from.
		int value = attribute.BaseValue;
		bool appliesInFull = true;

		foreach (ModifierEvaluatedData evaluatedModifier in evaluatedModifiers)
		{
			if (evaluatedModifier.Attribute.Key != attribute.Key)
			{
				continue;
			}

			// Mirrors EntityAttribute.Execute*: the same truncation and the same rounding.
			value = evaluatedModifier.ModifierOperation switch
			{
				ModifierOperation.FlatBonus => value + (int)evaluatedModifier.Magnitude,
				ModifierOperation.PercentBonus => (int)(value * Math.Round(1 + evaluatedModifier.Magnitude, 6)),
				ModifierOperation.Override => (int)evaluatedModifier.Magnitude,
				_ => value,
			};

			if (value < attribute.Min || value > attribute.Max)
			{
				appliesInFull = false;
			}
		}

		return new CostProjection(attribute.Key, value - attribute.BaseValue, appliesInFull);
	}

	private static bool Lists(List<BehaviorBinding> behaviors, int from, BehaviorBinding binding)
	{
		for (int i = from; i < behaviors.Count; i++)
		{
			if (behaviors[i].Behavior == binding.Behavior)
			{
				return true;
			}
		}

		return false;
	}

	// A listener that throws does not keep the other instances from being canceled, and the first exception is rethrown
	// after.
	private static void CancelInstances(List<AbilityInstance> instances)
	{
		ExceptionDispatchInfo? failure = null;

		foreach (AbilityInstance instance in instances)
		{
			try
			{
				instance.Cancel();
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		failure?.Throw();
	}

	private static bool FailsRequiredTags(TagContainer? required, TagContainer? present)
	{
		return required is not null && (present?.HasAll(required) != true);
	}

	private static bool HasBlockedTags(TagContainer? blocked, TagContainer? present)
	{
		return blocked is not null && (present?.HasAny(blocked) == true);
	}

	private ActiveEffect? FindRunningCooldown(int index)
	{
		ActiveEffect? activeEffect = _activeCooldownHandles?[index]?.ActiveEffect;

		return activeEffect ?? Owner.EffectsManager.FindActiveEffectByData(_cooldownEffects![index].EffectData);
	}

	// Snapshots the instances before an update walks their behaviors. A behavior may start or end an instance from
	// inside its own update - a graph completing on this rail ends its own - and starting one adds to the dictionary,
	// which invalidates any enumerator open over it.
	//
	// What it may not do is drive another update of this same ability, because the buffer is one list reused per call:
	// a nested pass would clear and refill the list the outer walk is still indexing, advancing some behaviors twice
	// and skipping others. Refused rather than tolerated, so a validation-disabled build drops the nested pass instead
	// of miscounting time.
	private bool BufferBehaviorInstances()
	{
		if (_updating)
		{
			Validation.Fail(
				$"An update of ability '{AbilityData.Name}' was re-entered while one was already running, which " +
				"would corrupt the walk in progress. Drive ability updates from the game loop, never from inside a " +
				"behavior.");

			return false;
		}

		_updating = true;

		// In start order. The dictionary's order also depends on which slots ended instances freed, which a restore
		// doesn't bring back.
		_behaviorBuffer.Clear();
		_behaviorBuffer.AddRange(_activeInstances);

		return true;
	}

	private bool CanCommitCooldown()
	{
		if (_cooldownEffects is null)
		{
			return true;
		}

		foreach (Effect effect in _cooldownEffects)
		{
			if (effect?.CachedGrantedTags is not null && Owner.Tags.AllTags.HasAny(effect.CachedGrantedTags))
			{
				return false;
			}
		}

		return true;
	}

	private bool CanCommitCost()
	{
		if (_costEffect is null)
		{
			return true;
		}

		// A cost charged against an attribute the owner does not have can never be paid. Applying the effect would
		// quietly skip that modifier, so refusing here is what stops the ability from being cast for free — the check
		// is deliberately stricter than the application on this one point.
		foreach (Modifier modifier in _costEffect.EffectData.Modifiers)
		{
			if (!Owner.Attributes.ContainsAttribute(modifier.Attribute))
			{
				return false;
			}
		}

		foreach (CostProjection projection in ProjectCost(specificAttribute: null))
		{
			if (!projection.AppliesInFull)
			{
				return false;
			}
		}

		return true;
	}

	/// <summary>
	/// Projects what applying the cost effect would do, without touching a single attribute.
	/// </summary>
	/// <remarks>
	/// <para>This is the one place the cost is computed. Both the number a player is shown through
	/// <see cref="GetCostData"/> and the affordability behind <see cref="CanCommitCost"/> read it, so the cost quoted
	/// and the cost charged cannot drift apart, and neither can drift from what an instant
	/// <see cref="Effect"/> application would really do.</para>
	/// <para>Modifiers are grouped per attribute because that is the granularity the bounds apply at; several
	/// modifiers charged against the same attribute compound, exactly as they would when executed.</para>
	/// </remarks>
	/// <param name="specificAttribute">Restricts the projection to a single attribute, or <see langword="null"/> for
	/// every attribute the cost touches.</param>
	/// <returns>One projection per attribute the cost effect charges.</returns>
	private CostProjection[] ProjectCost(StringKey? specificAttribute)
	{
		Validation.Assert(_costEffect is not null, "There is no cost to project without a cost effect.");

		ModifierEvaluatedData[] evaluatedModifiers = EvaluateInstantModifiers(_costEffect, specificAttribute);

		List<CostProjection> projections = [];

		foreach (EntityAttribute attribute in evaluatedModifiers.Select(x => x.Attribute))
		{
			if (projections.Exists(x => x.Attribute == attribute.Key))
			{
				continue;
			}

			projections.Add(ProjectAttributeCost(attribute, evaluatedModifiers));
		}

		return [.. projections];
	}

	/// <summary>
	/// Applies the cooldown effects and reports whether every one of them landed.
	/// </summary>
	/// <remarks>
	/// Passing <see cref="CanCommitCooldown"/> is not enough on its own: an effect component or a registered
	/// application blocker — an immunity, typically — can still turn a cooldown effect away, and a commit must not
	/// claim to have started a cooldown that never began.
	/// </remarks>
	/// <param name="failure">The first exception thrown as the cooldowns landed, unless there was one before.</param>
	/// <returns><see langword="true"/> when there was nothing to apply or every cooldown effect was applied.</returns>
	private bool ApplyCooldown(ref ExceptionDispatchInfo? failure)
	{
		if (_cooldownEffects is null)
		{
			return true;
		}

		Validation.Assert(
			_activeCooldownHandles is not null
			&& _activeCooldownHandles.Length == _cooldownEffects.Length,
			"Active cooldown handles array should have been properly initialized.");

		bool applied = true;

		for (int i = 0; i < _cooldownEffects.Length; i++)
		{
			Effect effect = _cooldownEffects[i];
			applied &= Owner.EffectsManager.TryApplyEffect(
				effect,
				out ActiveEffectHandle? activeEffectHandle,
				ref failure);
			_activeCooldownHandles[i] = activeEffectHandle;
		}

		return applied;
	}

	/// <summary>
	/// Applies the cost effect and reports whether it landed.
	/// </summary>
	/// <remarks>
	/// Affordability is only half the question — see <see cref="ApplyCooldown"/> for the other half.
	/// </remarks>
	/// <param name="failure">The first exception thrown as the cost landed, unless there was one before.</param>
	/// <returns><see langword="true"/> when there was no cost or the cost effect was applied.</returns>
	private bool ApplyCost(ref ExceptionDispatchInfo? failure)
	{
		return _costEffect is null || Owner.EffectsManager.TryApplyEffect(_costEffect, out _, ref failure);
	}

	// Brings a run up to where its behavior starts. Listeners hear of each step and may act on the ability: one that
	// takes the ability or starts it first refuses the run, and one that cancels it ends it once it has its tags.
	private AbilityInstance? BeginRun(
		IForgeEntity? abilityTarget,
		float magnitude,
		bool startedByServer,
		out AbilityActivationFailures failureFlags)
	{
		int startsPending = _startsPending++;
		bool hadTag = TriggerTag != TriggerTagState.Absent;
		AbilityInstance instance;

		try
		{
			CancelConflicts();
			failureFlags = AbilityActivationFailures.None;

			if (!IsHeld(startedByServer))
			{
				failureFlags |= AbilityActivationFailures.InvalidHandler;
			}

			if (_persistentInstance is not null)
			{
				failureFlags |= AbilityActivationFailures.PersistentInstanceActive;
			}

			if (failureFlags != AbilityActivationFailures.None)
			{
				return null;
			}

			instance = new AbilityInstance(this, abilityTarget, magnitude);

			if (AbilityData.InstancingPolicy == AbilityInstancingPolicy.PerEntity)
			{
				_persistentInstance = instance;
			}

			_activeInstances.Add(instance);

			if (FollowsTag && hadTag)
			{
				instance.TagLink = AbilityInstance.TriggerTagLink.Lost;
			}

			LinkRunsToTag();

			try
			{
				NotifyActivated();
			}
			catch
			{
				instance.Abort(hasTags: false);
				throw;
			}

			instance.TakeTags();
		}
		finally
		{
			_startsPending = startsPending;
		}

		if (instance.TagLink == AbilityInstance.TriggerTagLink.Lost)
		{
			instance.Cancel();
		}

		return instance;
	}

	private IAbilityBehavior? CreateBehavior(AbilityInstance instance)
	{
		try
		{
			return AbilityData.BehaviorFactory?.Invoke();
		}
		catch
		{
			instance.Abort(hasTags: true);
			throw;
		}
	}

	// Whether the ability is there to run. A run the server started had its grant there.
	private bool IsHeld(bool startedByServer)
	{
		return Handle.IsValid && (startedByServer || Owner.Abilities.IsGranted(this));
	}

	private void NotifyActivated()
	{
		if (_isAnnounced)
		{
			return;
		}

		_isAnnounced = true;
		Owner.Abilities.NotifyAbilityActivated(Handle);
	}

	private void CancelConflicts()
	{
		// Cancel conflicting abilities before we start this one. An empty container means this ability conflicts with
		// nothing, so it must not reach CancelAbilities, where an empty filter would match every ability instead.
		if (AbilityData.CancelAbilitiesWithTag?.IsEmpty == false)
		{
			Owner.Abilities.CancelAbilities(AbilityData.CancelAbilitiesWithTag, null);
		}

		if (AbilityData.RetriggerInstancedAbility && _persistentInstance is AbilityInstance running)
		{
			running.Cancel();

			// One that's starting ends later, without getting to its behavior.
			if (_persistentInstance == running && running.IsStarting)
			{
				_persistentInstance = null;
			}
		}
	}

	private ModifierEvaluatedData[] EvaluateInstantModifiers(Effect effect, StringKey? specificAttribute = null)
	{
		var modifiersEvaluatedData = new List<ModifierEvaluatedData>(effect.EffectData.Modifiers.Length);

		foreach (Modifier modifier in effect.EffectData.Modifiers)
		{
			// Ignore modifiers for attributes not present in the target.
			if (!Owner.Attributes.ContainsAttribute(modifier.Attribute) ||
				(specificAttribute.HasValue && specificAttribute.Value != modifier.Attribute))
			{
				continue;
			}

			modifiersEvaluatedData.Add(
				new ModifierEvaluatedData(
					Owner.Attributes[modifier.Attribute],
					modifier.Operation,
					modifier.Magnitude.GetMagnitude(effect, Owner, Level, null),
					modifier.Channel,
					modifier.AggregationMode));
		}

		foreach (CustomExecution execution in effect.EffectData.CustomExecutions)
		{
			if (CustomExecution.ExecutionHasInvalidAttributeCaptures(execution, effect, Owner, null))
			{
				continue;
			}

			modifiersEvaluatedData.AddRange(execution.EvaluateExecution(effect, Owner, null));
		}

		return [.. modifiersEvaluatedData];
	}

	private void SubscribeTrigger()
	{
		if (_tagChangedHandler is not null)
		{
			AbilityTriggerData tagTrigger = AbilityData.AbilityTriggerData!.Value;

			// A tag that was there before the trigger was isn't an added one.
			if (!Owner.Tags.AllTags.HasTag(tagTrigger.TriggerTag))
			{
				TriggerTag = TriggerTagState.Absent;
			}
			else if (TriggerTag == TriggerTagState.Absent)
			{
				TriggerTag = tagTrigger.TriggerSource == AbilityTriggerSource.TagPresent
					? TriggerTagState.Appeared
					: TriggerTagState.Answered;
			}

			LinkRunsToTag();

			Owner.Tags.OnTagsTracked += TrackTriggerTag;
			Owner.Tags.OnTagsChanged += _tagChangedHandler;
			return;
		}

		if (AbilityData.AbilityTriggerData is not { TriggerSource: AbilityTriggerSource.Event } triggerData)
		{
			return;
		}

		if (triggerData.SubscribeTypedEvent is not null)
		{
			_eventSubscriptionToken = triggerData.SubscribeTypedEvent(
				this,
				triggerData.TriggerTag,
				triggerData.Priority);

			return;
		}

		_eventSubscriptionToken = Owner.Events.Subscribe(
			triggerData.TriggerTag,
			x => TryActivateAbility(x.Target, out _, x.EventMagnitude, x.Payload),
			triggerData.Priority);
	}

	private void RestoreOwnedTags(bool held)
	{
		if (AbilityData.ActivationOwnedTags is TagContainer owned)
		{
			Owner.Tags.RestoreModifierTags(owned, held);
		}

		if (AbilityData.BlockAbilitiesWithTag is TagContainer blocked)
		{
			Owner.Abilities.BlockedAbilityTags.RestoreModifierTags(blocked, held);
		}
	}

	private void DropInstance(AbilityInstance instance)
	{
		instance.Drop();

		if (!_behaviors.TryGetValue(instance, out BehaviorBinding binding))
		{
			return;
		}

		(binding.Behavior as ISnapshotAbilityBehavior)?.DropRun();

		if (binding.Behavior.IsPresenting)
		{
			Owner.Abilities.RetireBehavior(binding.Behavior);
		}
	}

	// Hears of every tag change first, before a listener can change the tags again.
	private void TrackTriggerTag(TagContainer container)
	{
		if (container.HasTag(AbilityData.AbilityTriggerData!.Value.TriggerTag))
		{
			if (TriggerTag is TriggerTagState.Absent or TriggerTagState.AnswerLost)
			{
				TriggerTag = TriggerTagState.Appeared;
			}

			LinkRunsToTag();
			return;
		}

		TriggerTag = TriggerTagState.Absent;

		foreach (AbilityInstance instance in _activeInstances)
		{
			if (instance.TagLink == AbilityInstance.TriggerTagLink.Held)
			{
				instance.TagLink = AbilityInstance.TriggerTagLink.Lost;
			}
		}
	}

	// A run that goes on as the tag is there answers it. One that's starting may have lost it and goes on now that it's
	// back.
	private void LinkRunsToTag()
	{
		if (!FollowsTag || TriggerTag == TriggerTagState.Absent)
		{
			return;
		}

		foreach (AbilityInstance instance in _activeInstances)
		{
			if (instance.TagLink == AbilityInstance.TriggerTagLink.None || instance.IsStarting)
			{
				instance.TagLink = AbilityInstance.TriggerTagLink.Held;
			}

			if (instance.TagLink == AbilityInstance.TriggerTagLink.Held && !instance.IsEnding)
			{
				TriggerTag = TriggerTagState.Answered;
			}
		}
	}

	private void TagPresent_OnTagChanged(TagContainer container)
	{
		FollowTriggerTag();
	}

	// Brings the runs of an ability with a "tag present" trigger in line with its tag: they end when it goes, and each
	// time it appears one run answers it.
	private void FollowTriggerTag()
	{
		ExceptionDispatchInfo? failure = null;
		FollowTriggerTag(ref failure);
		failure?.Throw();
	}

	// What an end throws doesn't keep the tag from being answered, and the first exception is handed back.
	private void FollowTriggerTag(ref ExceptionDispatchInfo? failure)
	{
		if (!FollowsTag)
		{
			return;
		}

		EndRunsOfLostTag(ref failure);

		if (_startsPending > 0 || TriggerTag != TriggerTagState.Appeared || !Handle.IsValid)
		{
			return;
		}

		// The server says whether it answered a tag that came from outside the owner's ticks, and sends the run.
		if (IsActive || IsLeftToServer)
		{
			return;
		}

		bool wasAnsweringTag = _isAnsweringTag;
		_isAnsweringTag = true;

		try
		{
			TryActivateAbility(null, out _, 0f);
		}
		catch (Exception exception)
		{
			failure ??= ExceptionDispatchInfo.Capture(exception);
		}
		finally
		{
			_isAnsweringTag = wasAnsweringTag;
		}
	}

	// A tag that appeared during a start that threw still gets its answer. When that start was the answer, another
	// would only throw again: the tag waits, as after a refused one. The start's own exception is the first.
	private void FollowTriggerTagAfterFailedStart()
	{
		ExceptionDispatchInfo? failure = null;

		if (_isAnsweringTag)
		{
			EndRunsOfLostTag(ref failure);
			return;
		}

		FollowTriggerTag(ref failure);
	}

	private void EndRunsOfLostTag(ref ExceptionDispatchInfo? failure)
	{
		try
		{
			EndRunsOfLostTag();
		}
		catch (Exception exception)
		{
			failure ??= ExceptionDispatchInfo.Capture(exception);
		}
	}

	// Before a start is checked too: a listener that heard of the tag going first may be asking for it, and what ends
	// here can refuse it.
	private void EndRunsOfLostTag()
	{
		// One that's starting is settled once it has its tags.
		if (!_activeInstances.Exists(x => x.TagLink == AbilityInstance.TriggerTagLink.Lost && !x.IsStarting))
		{
			return;
		}

		int startsPending = _startsPending++;

		try
		{
			CancelInstances(_activeInstances.FindAll(
				x => x.TagLink == AbilityInstance.TriggerTagLink.Lost && !x.IsStarting));
		}
		finally
		{
			_startsPending = startsPending;
		}
	}

	private void TagAdded_OnTagChanged(TagContainer container)
	{
		if (TriggerTag != TriggerTagState.Appeared)
		{
			return;
		}

		TriggerTag = TriggerTagState.Answered;

		// An earlier listener of the same change may have had the ability removed.
		if (Handle.IsValid)
		{
			TryActivateAbility(null, out _, 0f);
		}
	}

	/// <summary>
	/// The ability as an entity snapshot took it: its level and inhibition, its running instances, the cooldowns its
	/// last commit applied, the run of each instance's graph, and who waits for it to end.
	/// </summary>
	/// <param name="Level">The ability's level.</param>
	/// <param name="IsInhibited">Whether the ability was inhibited.</param>
	/// <param name="ActiveInstances">The running instances, in start order.</param>
	/// <param name="UnreachedInstances">The running instances left out, whose runs the snapshot can't reach.</param>
	/// <param name="PersistentInstance">The instance a per-entity ability reuses.</param>
	/// <param name="CooldownHandles">The cooldowns the last commit applied.</param>
	/// <param name="Behaviors">Each running instance's behavior and its captured run.</param>
	/// <param name="OnAbilityDeactivated">Who waits for the ability to end, such as a pending removal.</param>
	/// <param name="TriggerTagState">Where the trigger stood with its tag.</param>
	internal sealed record Snapshot(
		int Level,
		bool IsInhibited,
		InstanceSnapshot[] ActiveInstances,
		InstanceSnapshot[] UnreachedInstances,
		AbilityInstance? PersistentInstance,
		ActiveEffectHandle?[] CooldownHandles,
		BehaviorSnapshot[] Behaviors,
		Action<Ability>? OnAbilityDeactivated,
		TriggerTagState TriggerTagState);
}
