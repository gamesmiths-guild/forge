// Copyright © Gamesmiths Guild.

using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;
using Gamesmiths.Forge.Abilities;
using Gamesmiths.Forge.Effects;
using Gamesmiths.Forge.Networking;
using Gamesmiths.Forge.Networking.Replication;
using Gamesmiths.Forge.Statescript;
using Gamesmiths.Forge.Tags;

namespace Gamesmiths.Forge.Core;

/// <summary>
/// Manager for handling an entity's abilities.
/// </summary>
/// <remarks>
/// Initializes a new instance of the <see cref="EntityAbilities"/> class.
/// </remarks>
/// <param name="owner">The owner of this manager.</param>
public class EntityAbilities(IForgeEntity owner)
{
	private readonly Dictionary<Ability, List<IAbilityGrantSource>> _grantSources = [];
	private readonly HashSet<AbilityHandle> _grantedAbilities = [];

	// Reused by both update rails and the presentation pass so the per-frame walk allocates nothing. Sharing one list
	// is what makes the walk non-re-entrant, which BufferGrantedAbilities enforces rather than leaves to trust.
	private readonly List<AbilityHandle> _updateBuffer = [];

	// How often the setup and the current tick granted each ability, even if the entity had it already or it's gone
	// since. The entity is being set up until a session holds it, and again once one lets go of it.
	private readonly Dictionary<AbilityData, int> _grantedInSetup = [];
	private readonly Dictionary<AbilityData, int> _grantedInTick = [];

	// Behaviors whose instance ended while still showing something, waiting for the presentation pass to end it.
	private readonly List<IAbilityBehavior> _retiredBehaviors = [];

	private readonly List<IAbilityBehavior> _retiredBuffer = [];

	// On a client, the copies of the graphs the server's entity runs, which run as the server says.
	private readonly List<IAbilityBehavior> _remoteBehaviors = [];

	private bool _updating;

	private bool _tornDown;

	// Activations, ends and removals in progress, which raise their notifications part way through.
	private int _changeDepth;

	private uint _lastNumber;

	private Action<Ability>? _removeAbility;
	private Action<Ability>? _inhibitAbility;

	/// <summary>
	/// Event invoked when an ability is granted to the entity, carrying its handle.
	/// </summary>
	/// <remarks>
	/// Raised once per <see cref="Ability"/>, after the grant has settled, so the handle already reports its level and
	/// inhibition state. Granting an ability the entity already has adds a grant source instead of a second ability,
	/// and raises <see cref="OnAbilityChanged"/> if that changed anything.
	/// </remarks>
	public event Action<AbilityHandle>? OnAbilityGranted;

	/// <summary>
	/// Event invoked when a granted ability's level or inhibition changes, carrying its handle.
	/// </summary>
	/// <remarks>
	/// A change that resolves to the same values — a repeat grant that neither overrides the level nor flips
	/// inhibition — raises nothing.
	/// </remarks>
	public event Action<AbilityHandle>? OnAbilityChanged;

	/// <summary>
	/// Event invoked when an ability is removed from the entity, carrying its handle.
	/// </summary>
	/// <remarks>
	/// Raised once the last grant source is gone, before the handle is invalidated, so the handle can still be read
	/// inside the handler and reports <see cref="AbilityHandle.IsValid"/> as <see langword="false"/> afterwards.
	/// The ability is off the entity by then, so granting it again there adds a new one with its own handle.
	/// Losing one of several grant sources keeps the ability and raises <see cref="OnAbilityChanged"/> instead.
	/// </remarks>
	public event Action<AbilityHandle>? OnAbilityRemoved;

	/// <summary>
	/// Event invoked when an ability becomes active, carrying its handle.
	/// </summary>
	/// <remarks>
	/// The exact counterpart of <see cref="OnAbilityEnded"/>: both track the ability, not its instances, so a second
	/// concurrent instance of a per-execution ability raises neither. Raised as the ability becomes active and before
	/// its behavior starts, so it always precedes the matching <see cref="OnAbilityEnded"/> — including for a behavior
	/// that finishes synchronously.
	/// </remarks>
	public event Action<AbilityHandle>? OnAbilityActivated;

	/// <summary>
	/// Event invoked when an ability ends.
	/// </summary>
	public event Action<AbilityEndedData>? OnAbilityEnded;

	/// <summary>
	/// Event invoked when an activation attempt is refused, carrying the ability's handle and every reason it failed.
	/// </summary>
	/// <remarks>
	/// The direct callers of the activation API already receive these flags as an out parameter. This event covers the
	/// activations nobody is holding the result of — those driven by <see cref="AbilityTriggerData"/> tags and events,
	/// and by the Statescript activation nodes — which are otherwise silent.
	/// </remarks>
	public event Action<AbilityHandle, AbilityActivationFailures>? OnAbilityActivationFailed;

	/// <summary>
	/// Gets the owner of this effects manager.
	/// </summary>
	public IForgeEntity Owner { get; } = owner;

	/// <summary>
	/// Gets the abilities currently granted to the entity, in the order they were granted.
	/// </summary>
	/// <remarks>
	/// Read-only: the manager keeps this collection in step with the grant sources behind each ability, so grant and
	/// removal go through <see cref="GrantAbilityPermanently"/>, <c>TryGrantAbilityAndActivateOnce</c>,
	/// <see cref="RevokeAbility"/>, <see cref="ClearAbility"/> and the effect components rather than through this
	/// collection. It is live, so copy it first when the loop body can grant or clear abilities: either invalidates any
	/// open enumerator.
	/// </remarks>
	public IReadOnlyCollection<AbilityHandle> GrantedAbilities => GrantOrder;

	/// <summary>
	/// Gets the tags that block abilities from being used.
	/// </summary>
	public EntityTags BlockedAbilityTags { get; } = new EntityTags(new TagContainer(owner.Tags.BaseTags.TagsManager));

	// Hears of the actions the entity's graphs execute, for a server to tell clients.
	internal IGraphObserver? GraphObserver { get; set; }

	// The granted abilities, in the order they were granted. Walks and lookups follow this order rather than the set's,
	// whose order also depends on which slots earlier removals freed.
	internal List<AbilityHandle> GrantOrder { get; } = [];

	// Hears, on the server, of any change to what the entity's owner is told of its abilities.
	internal Action? OnStateChanged { get; set; }

	// On the client that predicts the entity: only the abilities that client can predict activate.
	internal bool IsPredicted { get; set; }

	// The client that predicts the entity, set on the server and on that client. What that client doesn't run counts
	// UnpredictedDepth while it runs, so what it raises is told from what the client raises itself.
	internal PeerId Predictor { get; set; }

	internal bool TracksPrediction => Predictor.IsValid;

	// Set with it: what writes the activation data of the runs that client has too.
	internal RunDataWriter? DataWriter { get; set; }

	internal int UnpredictedDepth { get; set; }

	// The UnpredictedDepth a run starts or ends at that the client predicting the entity starts or ends too, while it
	// does. What that sets off, it sets off there as well.
	internal int? SharedRunDepth { get; set; }

	// Whether what happens to the entity now happens on the client predicting it too.
	internal bool HappensOnOwner => !Owner.EffectsManager.FromOutside || SharedRunDepth == UnpredictedDepth;

	// Set while the client predicting the entity starts a run the server started from outside the entity's tick.
	internal bool ActivatingForServer { get; set; }

	// Set with it for a run the server started in the entity's own tick.
	internal bool IsStartingOwnRun { get; set; }

	// On the client that predicts the entity: what its ticks showed once.
	internal ShownLog? Shown { get; set; }

	// Whether what happens to the entity now is its own tick's doing, which only the client predicting it shows it.
	internal bool ShowsOwnTick => IsStartingOwnRun || Owner.EffectsManager.RaisesOwnTick;

	// Set while a predicting client runs the entity's ticks again: the copies of the server's runs it shows aren't
	// advanced again for ticks they already ran.
	internal bool IsReplaying { get; set; }

	internal bool IsChanging
	{
		get
		{
			if (_updating || _changeDepth > 0)
			{
				return true;
			}

			foreach (AbilityHandle handle in GrantOrder)
			{
				if (handle.Ability?.IsChanging == true)
				{
					return true;
				}
			}

			return false;
		}
	}

	/// <summary>
	/// Tries to get a granted ability from its data.
	/// </summary>
	/// <remarks>
	/// When <paramref name="source"/> is <see langword="null"/> the lookup matches regardless of the granting source;
	/// if the same ability data was granted by multiple sources, which instance is returned is unspecified. Pass a
	/// source entity to find the instance granted by that specific source. Since <see langword="null"/> is itself a
	/// valid granting source, pass <paramref name="exactSourceMatch"/> as <see langword="true"/> to find the instance
	/// granted without a source.
	/// </remarks>
	/// <param name="abilityData">The data of the ability to find.</param>
	/// <param name="abilityHandle">The handle of the found ability.</param>
	/// <param name="source">The granting source entity to filter by, or <see langword="null"/> to match any source
	/// (or, when <paramref name="exactSourceMatch"/> is <see langword="true"/>, only the sourceless instance).</param>
	/// <param name="exactSourceMatch">When <see langword="true"/>, only the instance whose granting source is exactly
	/// <paramref name="source"/> matches, including <see langword="null"/> for abilities granted without a source.
	/// </param>
	/// <returns><see>true</see> if the ability was found; otherwise, <c>false</c>.</returns>
	public bool TryGetAbility(
		AbilityData abilityData,
		[NotNullWhen(true)] out AbilityHandle? abilityHandle,
		IForgeEntity? source = null,
		bool exactSourceMatch = false)
	{
		abilityHandle = FindGrant(abilityData, new EffectOwnership(null, source), exactSourceMatch)?.Handle;
		return abilityHandle is not null;
	}

	/// <summary>
	/// Cancels all active abilities that carry any of <paramref name="withTags"/> and none of
	/// <paramref name="withoutTags"/>.
	/// For PerEntity abilities, cancels the single active instance.
	/// For per-execution abilities, cancels all active instances.
	/// </summary>
	/// <remarks>
	/// <para>Each container is an independent filter: a <see langword="null"/> or empty container means "don't filter
	/// on this side". Passing nothing for either one therefore cancels every active ability, so guard against empty
	/// containers at the call site when they stand for "cancel nothing".</para>
	/// <para>An ability with no AbilityTags is never matched by <paramref name="withTags"/>, but it always satisfies
	/// <paramref name="withoutTags"/>, since it carries none of them.</para>
	/// </remarks>
	/// <param name="withTags">Abilities must have any of these tags to be canceled, or <see langword="null"/> to not
	/// filter by required tags.</param>
	/// <param name="withoutTags">Abilities having any of these tags are spared, or <see langword="null"/> to not filter
	/// by blocking tags.</param>
	public void CancelAbilities(TagContainer? withTags, TagContainer? withoutTags)
	{
		TagContainer? requiredTags = withTags?.IsEmpty == false ? withTags : null;
		TagContainer? blockingTags = withoutTags?.IsEmpty == false ? withoutTags : null;
		ExceptionDispatchInfo? failure = null;

		foreach (AbilityHandle? handle in GrantedAbilities.ToArray())
		{
			Ability? ability = handle?.Ability;
			if (ability is null)
			{
				continue;
			}

			TagContainer? abilityTags = ability.AbilityData.AbilityTags;

			if (requiredTags is not null && abilityTags?.HasAny(requiredTags) != true)
			{
				continue;
			}

			if (blockingTags is not null && abilityTags?.HasAny(blockingTags) == true)
			{
				continue;
			}

			try
			{
				ability.CancelAllInstances();
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		failure?.Throw();
	}

	/// <summary>
	/// Tries to activate all abilities whose AbilityTags overlap the provided tags.
	/// </summary>
	/// <param name="tagsToActivate">Tags that identify abilities to activate.</param>
	/// <param name="target">Optional target for the abilities.</param>
	/// <param name="failureFlags">Flags indicating the failure reasons for the abilities activation.</param>
	/// <returns>Returns <see langword="true"/> if any abilities were activated; otherwise, <see langword="false"/>.
	/// </returns>
	public bool TryActivateAbilitiesByTag(
		TagContainer tagsToActivate,
		IForgeEntity? target,
		out AbilityActivationFailures[] failureFlags)
	{
		if (!TryBeginActivationByTag(tagsToActivate, out AbilityHandle[] handles, out failureFlags))
		{
			return false;
		}

		bool anyActivated = false;
		ExceptionDispatchInfo? failure = null;

		for (int i = 0; i < handles.Length; i++)
		{
			Ability? ability = handles[i]?.Ability;
			if (ability is null || !MatchesTags(ability, tagsToActivate))
			{
				continue;
			}

			try
			{
				anyActivated |= ability.TryActivateAbility(target, out failureFlags[i], 0f);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		failure?.Throw();
		return anyActivated;
	}

	/// <summary>
	/// Tries to activate all abilities whose AbilityTags overlap the provided tags, passing strongly-typed activation
	/// data to each of them.
	/// </summary>
	/// <remarks>
	/// Because a tag can select several abilities, <typeparamref name="TData"/> is not guaranteed to match every one of
	/// them. Abilities whose behavior does not accept <typeparamref name="TData"/> simply ignore it and start through
	/// the untyped path, so mismatched data is never an error.
	/// </remarks>
	/// <typeparam name="TData">The type of the data to pass to the ability behaviors.</typeparam>
	/// <param name="tagsToActivate">Tags that identify abilities to activate.</param>
	/// <param name="target">Optional target for the abilities.</param>
	/// <param name="data">Additional data to pass to the behaviors.</param>
	/// <param name="failureFlags">Flags indicating the failure reasons for the abilities activation.</param>
	/// <returns>Returns <see langword="true"/> if any abilities were activated; otherwise, <see langword="false"/>.
	/// </returns>
	public bool TryActivateAbilitiesByTag<TData>(
		TagContainer tagsToActivate,
		IForgeEntity? target,
		TData data,
		out AbilityActivationFailures[] failureFlags)
	{
		if (!TryBeginActivationByTag(tagsToActivate, out AbilityHandle[] handles, out failureFlags))
		{
			return false;
		}

		bool anyActivated = false;
		ExceptionDispatchInfo? failure = null;

		for (int i = 0; i < handles.Length; i++)
		{
			Ability? ability = handles[i]?.Ability;
			if (ability is null || !MatchesTags(ability, tagsToActivate))
			{
				continue;
			}

			try
			{
				anyActivated |= ability.TryActivateAbility(target, out failureFlags[i], data, 0f);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		failure?.Throw();
		return anyActivated;
	}

	/// <summary>
	/// Grants an ability and activates it once. The ability grant will be removed if activation fails or after it ends.
	/// </summary>
	/// <remarks>
	/// <paramref name="grantedAbility"/> is only a handle to an ability that is <b>still running</b>. An ability that
	/// activates and ends within the call — the common one-shot case — leaves it <see langword="null"/> even though the
	/// activation succeeded, so read the return value, not the handle, to know whether the ability activated.
	/// </remarks>
	/// <param name="abilityData">The configuration data of the ability to grant and activate.</param>
	/// <param name="abilityLevel">The level at which to grant the ability.</param>
	/// <param name="levelOverridePolicy">The policy for overriding the level of an existing granted ability.</param>
	/// <param name="failureFlags">Flags indicating the failure reasons for the ability activation.</param>
	/// <param name="grantedAbility">The handle of the granted ability while it remains active, or
	/// <see langword="null"/> once the grant has been removed.</param>
	/// <param name="targetEntity">The target entity for the ability activation, if any.</param>
	/// <param name="sourceEntity">The source entity of the granted ability, if any.</param>
	/// <returns>Returns <see langword="true"/> if the ability was activated; otherwise, <see langword="false"/>.
	/// </returns>
	public bool TryGrantAbilityAndActivateOnce(
		AbilityData abilityData,
		int abilityLevel,
		LevelComparison levelOverridePolicy,
		out AbilityActivationFailures failureFlags,
		out AbilityHandle? grantedAbility,
		IForgeEntity? targetEntity = null,
		IForgeEntity? sourceEntity = null)
	{
		ExceptionDispatchInfo? failure = null;
		AbilityHandle abilityHandle = GrantTransiently(
			abilityData,
			abilityLevel,
			levelOverridePolicy,
			sourceEntity,
			out TransientGrantSource grantSource,
			ref failure);

		bool activated = false;
		failureFlags = AbilityActivationFailures.None;

		try
		{
			activated = abilityHandle.TryActivate(out failureFlags, targetEntity);
		}
		catch (Exception exception)
		{
			failure ??= ExceptionDispatchInfo.Capture(exception);
		}

		RemoveGrantedAbility(abilityHandle, grantSource, ref failure);

		// A still-valid handle is not proof this proc is alive: the same ability granted from another source shares
		// one handle, which outlives the transient grant. Only this activation still running earns the output.
		grantedAbility = activated && abilityHandle.IsActive ? abilityHandle : null;

		failure?.Throw();
		return activated;
	}

	/// <summary>
	/// Grants an ability and activates it once with strongly-typed activation data. The ability grant will be removed
	/// if activation fails or after it ends.
	/// </summary>
	/// <remarks>
	/// <para>Unlike <see cref="TryActivateAbilitiesByTag{TData}"/>, the activated ability is known up front, so
	/// <typeparamref name="TData"/> can be matched to it. An ability whose behavior does not accept
	/// <typeparamref name="TData"/> still activates, ignoring the data.</para>
	/// <para><paramref name="grantedAbility"/> is only a handle to an ability that is <b>still running</b>. An ability
	/// that activates and ends within the call — the common one-shot case — leaves it <see langword="null"/> even
	/// though the activation succeeded, so read the return value, not the handle, to know whether the ability
	/// activated.</para>
	/// </remarks>
	/// <typeparam name="TData">The type of the data to pass to the ability behavior.</typeparam>
	/// <param name="abilityData">The configuration data of the ability to grant and activate.</param>
	/// <param name="abilityLevel">The level at which to grant the ability.</param>
	/// <param name="levelOverridePolicy">The policy for overriding the level of an existing granted ability.</param>
	/// <param name="data">Additional data to pass to the behavior.</param>
	/// <param name="failureFlags">Flags indicating the failure reasons for the ability activation.</param>
	/// <param name="grantedAbility">The handle of the granted ability while it remains active, or
	/// <see langword="null"/> once the grant has been removed.</param>
	/// <param name="targetEntity">The target entity for the ability activation, if any.</param>
	/// <param name="sourceEntity">The source entity of the granted ability, if any.</param>
	/// <returns>Returns <see langword="true"/> if the ability was activated; otherwise, <see langword="false"/>.
	/// </returns>
	public bool TryGrantAbilityAndActivateOnce<TData>(
		AbilityData abilityData,
		int abilityLevel,
		LevelComparison levelOverridePolicy,
		TData data,
		out AbilityActivationFailures failureFlags,
		out AbilityHandle? grantedAbility,
		IForgeEntity? targetEntity = null,
		IForgeEntity? sourceEntity = null)
	{
		ExceptionDispatchInfo? failure = null;
		AbilityHandle abilityHandle = GrantTransiently(
			abilityData,
			abilityLevel,
			levelOverridePolicy,
			sourceEntity,
			out TransientGrantSource grantSource,
			ref failure);

		bool activated = false;
		failureFlags = AbilityActivationFailures.None;

		try
		{
			activated = abilityHandle.TryActivate(data, out failureFlags, targetEntity);
		}
		catch (Exception exception)
		{
			failure ??= ExceptionDispatchInfo.Capture(exception);
		}

		RemoveGrantedAbility(abilityHandle, grantSource, ref failure);

		// A still-valid handle is not proof this proc is alive: the same ability granted from another source shares
		// one handle, which outlives the transient grant. Only this activation still running earns the output.
		grantedAbility = activated && abilityHandle.IsActive ? abilityHandle : null;

		failure?.Throw();
		return activated;
	}

	/// <summary>
	/// Grants an ability permanently.
	/// </summary>
	/// <remarks>
	/// Abilities granted permanently cannot be inhibited, and the effects system never removes them. They are undone
	/// only by an explicit <see cref="RevokeAbility"/> or <see cref="ClearAbility"/>.
	/// </remarks>
	/// <param name="abilityData">The configuration data of the ability to grant.</param>
	/// <param name="abilityLevel">The level at which to grant the ability.</param>
	/// <param name="levelOverridePolicy">The policy for overriding the level of an existing granted ability.</param>
	/// <param name="sourceEntity">The source entity of the granted ability, if any.</param>
	/// <returns>The handle of the granted ability, or an invalid handle once the entity is torn down through
	/// <see cref="EntitySimulation.Teardown"/>.</returns>
	public AbilityHandle GrantAbilityPermanently(
		AbilityData abilityData,
		int abilityLevel,
		LevelComparison levelOverridePolicy,
		IForgeEntity? sourceEntity)
	{
		ExceptionDispatchInfo? failure = null;
		AbilityHandle abilityHandle = GrantPermanently(
			abilityData,
			abilityLevel,
			levelOverridePolicy,
			new EffectOwnership(null, sourceEntity),
			ref failure);
		failure?.Throw();
		return abilityHandle;
	}

	/// <summary>
	/// Revokes the permanent grants of an ability, the counterpart of <see cref="GrantAbilityPermanently"/>.
	/// </summary>
	/// <remarks>
	/// <para>Removes every permanent grant source behind the ability in one call, so an ability that was granted
	/// permanently more than once is revoked by a single call rather than by one call per grant.</para>
	/// <para>Grants owned by effects or by Statescript graphs are left alone. While any of them remain the ability
	/// stays granted and merely loses its permanent share, raising <see cref="OnAbilityChanged"/> if that changed its
	/// inhibition. Once no grant source is left the ability is removed exactly as an effect-driven ungrant removes it,
	/// raising <see cref="OnAbilityRemoved"/>.</para>
	/// <para>The ability's cooldown deliberately keeps running. Cooldowns live in effects on the owner and are checked
	/// by tag, so revoking and re-granting an ability cannot be used to skip one.</para>
	/// </remarks>
	/// <param name="abilityHandle">The handle of the ability to revoke.</param>
	/// <param name="removalPolicy">How active instances are treated once the last grant source is gone.
	/// <see cref="AbilityDeactivationPolicy.Ignore"/> is not a valid value here.</param>
	/// <returns><see langword="true"/> if a permanent grant was found and revoked; otherwise,
	/// <see langword="false"/>.</returns>
	public bool RevokeAbility(
		AbilityHandle abilityHandle,
		AbilityDeactivationPolicy removalPolicy = AbilityDeactivationPolicy.CancelImmediately)
	{
		return RemoveGrantSources(abilityHandle, removalPolicy, permanentOnly: true);
	}

	/// <summary>
	/// Clears an ability from the entity, dropping every grant source behind it whatever granted it.
	/// </summary>
	/// <remarks>
	/// <para>Unlike <see cref="RevokeAbility"/> this also drops grants owned by effects and by Statescript graphs, so
	/// the ability always goes away. Those owners keep their now-invalid <see cref="AbilityHandle"/>s and go inert
	/// with respect to the ability: their later removal and inhibition requests become no-ops, and they will not
	/// restore it if they are un-inhibited later. This orphans the grant rather than disabling its owner — applying
	/// the effect again grants the ability afresh, so re-equipping the item that provides it does bring it
	/// back.</para>
	/// <para>This is a teardown operation. To suppress an ability reversibly without orphaning its grants, prefer
	/// inhibition through <see cref="Effects.Components.BlockAbilityTagsEffectComponent"/>.</para>
	/// </remarks>
	/// <param name="abilityHandle">The handle of the ability to clear.</param>
	/// <param name="removalPolicy">How active instances are treated. <see cref="AbilityDeactivationPolicy.Ignore"/> is
	/// not a valid value here.</param>
	/// <returns><see langword="true"/> if the ability was granted on this entity and has been cleared; otherwise,
	/// <see langword="false"/>.</returns>
	public bool ClearAbility(
		AbilityHandle abilityHandle,
		AbilityDeactivationPolicy removalPolicy = AbilityDeactivationPolicy.CancelImmediately)
	{
		return RemoveGrantSources(abilityHandle, removalPolicy, permanentOnly: false);
	}

	/// <summary>
	/// Clears every ability granted to the entity, whatever granted them.
	/// </summary>
	/// <remarks>
	/// Intended for entity teardown — respawn, pooling, or disposal — where the whole ability set goes away at once.
	/// Active instances are cancelled immediately. Every caveat on <see cref="ClearAbility"/> applies to each ability.
	/// A listener that throws does not keep the other abilities from being cleared, and the first exception is rethrown
	/// after.
	/// </remarks>
	public void ClearAllAbilities()
	{
		ExceptionDispatchInfo? failure = null;

		// Copied because clearing an ability removes its handle from the backing list.
		foreach (AbilityHandle abilityHandle in GrantOrder.ToArray())
		{
			try
			{
				ClearAbility(abilityHandle);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		failure?.Throw();
	}

	/// <summary>
	/// Updates all active ability behaviors on the frame rail. Call this once per frame. A host with a fixed step
	/// advances effects together with the fixed rail through <see cref="EntitySimulation"/>; one without calls
	/// <see cref="EffectsManager.UpdateEffects(double)"/> alongside this.
	/// </summary>
	/// <param name="deltaTime">The time elapsed since the last update, in seconds.</param>
	public void UpdateAbilities(double deltaTime)
	{
		if (!BufferGrantedAbilities())
		{
			return;
		}

		ExceptionDispatchInfo? failure = null;

		for (int i = 0; i < _updateBuffer.Count; i++)
		{
			AbilityHandle handle = _updateBuffer[i];

			if (!_grantedAbilities.Contains(handle))
			{
				continue;
			}

			try
			{
				handle.Ability?.UpdateBehaviors(deltaTime);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		for (int i = 0; i < _remoteBehaviors.Count; i++)
		{
			try
			{
				_remoteBehaviors[i].OnUpdate(deltaTime);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		_updating = false;
		failure?.Throw();
	}

	/// <summary>
	/// Advances the parts of every active ability behavior that have to run at a rate agreed in advance. Call this from
	/// the game's fixed callback - a physics step, or a network tick - alongside
	/// <see cref="UpdateAbilities(double)"/> in its frame callback.
	/// </summary>
	/// <remarks>
	/// <see cref="EntitySimulation.Advance"/> calls this right after advancing effects, which is the usual way to drive
	/// it. A game with no fixed step of its own never calls this, and the behaviors that need one stop running rather
	/// than running at the frame rate.
	/// </remarks>
	/// <param name="deltaTime">The length of the fixed step, in seconds.</param>
	public void FixedUpdateAbilities(double deltaTime)
	{
		if (!BufferGrantedAbilities())
		{
			return;
		}

		ExceptionDispatchInfo? failure = null;

		try
		{
			for (int i = 0; i < _updateBuffer.Count; i++)
			{
				AbilityHandle handle = _updateBuffer[i];

				// Re-checked because an earlier behavior in this same walk may have cleared this ability, and an
				// ability that is no longer granted should not be advanced.
				if (_grantedAbilities.Contains(handle))
				{
					try
					{
						handle.Ability?.FixedUpdateBehaviors(deltaTime);
					}
					catch (Exception exception)
					{
						failure ??= ExceptionDispatchInfo.Capture(exception);
					}
				}
			}

			for (int i = 0; !IsReplaying && i < _remoteBehaviors.Count; i++)
			{
				try
				{
					_remoteBehaviors[i].OnFixedUpdate(deltaTime);
				}
				catch (Exception exception)
				{
					failure ??= ExceptionDispatchInfo.Capture(exception);
				}
			}
		}
		finally
		{
			_updating = false;
		}

		failure?.Throw();
	}

	/// <summary>
	/// Runs the presentation pass for the entity's abilities: each behavior brings what it shows in line with its
	/// current state, through <see cref="IAbilityBehavior.OnPresent"/>. Call this once at the end of each frame, after
	/// the frame's updates. A host with nothing to show, such as a dedicated server, never calls it.
	/// </summary>
	/// <remarks>
	/// Behaviors whose instance ended since the last pass while still showing something go first, so what they showed
	/// ends before anything new starts; the running ones follow, in grant order. A behavior that throws keeps neither
	/// the others from being presented nor an ended one from being dropped, and the first exception is rethrown after.
	/// </remarks>
	public void PresentAbilities()
	{
		ExceptionDispatchInfo? failure = null;

		_retiredBuffer.Clear();
		_retiredBuffer.AddRange(_retiredBehaviors);
		_retiredBehaviors.Clear();

		foreach (IAbilityBehavior behavior in _retiredBuffer)
		{
			try
			{
				behavior.OnPresent();
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		_retiredBuffer.Clear();

		if (BufferGrantedAbilities())
		{
			for (int i = 0; i < _updateBuffer.Count; i++)
			{
				AbilityHandle handle = _updateBuffer[i];

				if (!_grantedAbilities.Contains(handle))
				{
					continue;
				}

				try
				{
					handle.Ability?.PresentBehaviors();
				}
				catch (Exception exception)
				{
					failure ??= ExceptionDispatchInfo.Capture(exception);
				}
			}

			for (int i = 0; i < _remoteBehaviors.Count; i++)
			{
				try
				{
					_remoteBehaviors[i].OnPresent();
				}
				catch (Exception exception)
				{
					failure ??= ExceptionDispatchInfo.Capture(exception);
				}
			}

			_updating = false;
		}

		failure?.Throw();
	}

	// Whether nothing but a single activation grants an ability, which goes once its run ends.
	internal static bool IsLeaving(IReadOnlyList<IAbilityGrantSource> grantSources)
	{
		for (int i = 0; i < grantSources.Count; i++)
		{
			if (grantSources[i] is not TransientGrantSource)
			{
				return false;
			}
		}

		return true;
	}

	// Whether these grants, on the client predicting the entity, stand for the server's.
	internal static bool AreGrantsAs(IReadOnlyList<IAbilityGrantSource> grantSources, in ServerGrants server)
	{
		if (IsLeaving(grantSources))
		{
			return server.IsLeaving;
		}

		bool isPermanent = false;
		bool hasShared = false;
		bool? areHiddenInhibited = null;

		for (int i = 0; i < grantSources.Count; i++)
		{
			switch (grantSources[i])
			{
				case PermanentGrantSource:
					isPermanent = true;
					break;

				case ServerGrantSource { StandsIn: false } hidden:
					areHiddenInhibited = hidden.IsInhibited;
					break;

				case ServerGrantSource standIn when standIn.IsInhibited != server.AreSharedInhibited:
					return false;

				case not TransientGrantSource:
					hasShared = true;
					break;
			}
		}

		return isPermanent == server.IsPermanent
			&& areHiddenInhibited == server.AreHiddenInhibited
			&& (hasShared || server.AreSharedInhibited is null);
	}

	internal void ForgetGrantsInTick()
	{
		_grantedInTick.Clear();
	}

	// Begins another setup, which goes on from the abilities the entity keeps from the last one.
	internal void BeginSetup()
	{
		_grantedInSetup.Clear();

		foreach (AbilityHandle handle in GrantOrder)
		{
			if (handle.Ability is { GrantKey: { Tick: < 0 } key } ability)
			{
				_grantedInSetup[ability.AbilityData] =
					Math.Max(_grantedInSetup.GetValueOrDefault(ability.AbilityData), key.Sequence + 1);
			}
		}
	}

	internal void RetireBehavior(IAbilityBehavior behavior)
	{
		_retiredBehaviors.Add(behavior);
	}

	// The behaviors the abilities' running instances run, in grant order and then start order, with their contexts.
	internal void AddRunningBehaviors(List<Ability.BehaviorBinding> behaviors)
	{
		foreach (AbilityHandle handle in GrantOrder)
		{
			handle.Ability?.AddRunningBehaviors(behaviors);
		}
	}

	internal void AddRemoteBehavior(IAbilityBehavior behavior)
	{
		_remoteBehaviors.Add(behavior);
	}

	// The server's run ended. What it still shows ends in the next presentation pass.
	internal void RemoveRemoteBehavior(IAbilityBehavior behavior)
	{
		if (_remoteBehaviors.Remove(behavior) && behavior.IsPresenting)
		{
			_retiredBehaviors.Add(behavior);
		}
	}

	// A restore brought the behavior's instance back, so the active walk presents it again.
	internal void UnretireBehavior(IAbilityBehavior behavior)
	{
		_retiredBehaviors.Remove(behavior);
	}

	// The input stage of a tick: abilities bound to an action that showed their edge try to activate, in grant order.
	internal void ActivateBoundAbilities(EntityInput input)
	{
		if (!BufferGrantedAbilities())
		{
			return;
		}

		ExceptionDispatchInfo? failure = null;

		try
		{
			for (int i = 0; i < _updateBuffer.Count; i++)
			{
				AbilityHandle handle = _updateBuffer[i];

				// Re-checked because an ability activated earlier in this walk may have removed this one.
				if (!_grantedAbilities.Contains(handle)
					|| handle.Ability is not Ability ability
					|| ability.GrantTick >= Owner.EffectsManager.Tick
					|| ability.AbilityData.InputBinding is not AbilityInputBinding binding)
				{
					continue;
				}

				int action = input.Actions.IndexOf(binding.Action);

				if (action < 0)
				{
					continue;
				}

				bool changed = binding.Edge == InputEdge.Pressed
					? input.Current.WasPressed(action)
					: input.Current.WasReleased(action);

				if (changed)
				{
					try
					{
						binding.Activate(ability, input);
					}
					catch (Exception exception)
					{
						failure ??= ExceptionDispatchInfo.Capture(exception);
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

	// The ability the ownership's source granted, whether or not this machine has that source. Without an exact match,
	// an ownership with no source finds one from any.
	internal Ability? FindGrant(AbilityData abilityData, EffectOwnership grantedBy, bool exactSourceMatch = true)
	{
		bool isFromAny = !exactSourceMatch
			&& grantedBy.Source is null
			&& !grantedBy.SourceId.IsValid
			&& !grantedBy.HasUnnamedSource;

		return GrantOrder.Find(x => x.Ability!.AbilityData == abilityData
			&& (isFromAny || x.Ability.IsGrantedBy(grantedBy)))?.Ability;
	}

	// A listener that throws doesn't keep an ability from being granted, so whoever has to take the grant back or start
	// the ability needs its handle all the same: the first exception is handed back next to it.
	internal AbilityHandle GrantPermanently(
		AbilityData abilityData,
		int abilityLevel,
		LevelComparison levelOverridePolicy,
		EffectOwnership grantedBy,
		ref ExceptionDispatchInfo? failure)
	{
		if (_tornDown)
		{
			return new AbilityHandle(null);
		}

		GrantKey? grantKey = NextGrantKey(abilityData);

		if (FindGrant(abilityData, grantedBy) is Ability existingAbility)
		{
			bool wasInhibited = existingAbility.IsInhibited;
			int previousLevel = existingAbility.Level;

			_grantSources[existingAbility].Add(new PermanentGrantSource());

			// If the ability was fully inhibited, this permanent grant should re-enable it.
			existingAbility.IsInhibited = false;

			bool shouldOverride =
				(levelOverridePolicy.HasFlag(LevelComparison.Higher) && abilityLevel > existingAbility.Level) ||
				(levelOverridePolicy.HasFlag(LevelComparison.Lower) && abilityLevel < existingAbility.Level) ||
				(levelOverridePolicy.HasFlag(LevelComparison.Equal) && abilityLevel == existingAbility.Level);

			ExceptionDispatchInfo? leveling = shouldOverride ? existingAbility.SetLevel(abilityLevel) : null;
			failure ??= leveling;
			NotifyStateChanged();
			NotifyAbilityChanged(existingAbility, wasInhibited, previousLevel, ref failure);

			return existingAbility.Handle;
		}

		return Add(
			abilityData,
			abilityLevel,
			[new PermanentGrantSource()],
			false,
			grantedBy,
			grantKey,
			ref failure).Handle;
	}

	internal AbilityHandle GrantAbility(
		AbilityData abilityData,
		int abilityLevel,
		LevelComparison levelOverridePolicy,
		IAbilityGrantSource grantSource,
		EffectOwnership grantedBy,
		ref ExceptionDispatchInfo? failure)
	{
		if (_tornDown)
		{
			return new AbilityHandle(null);
		}

		GrantKey? grantKey = NextGrantKey(abilityData);

		if (FindGrant(abilityData, grantedBy) is Ability existingAbility)
		{
			bool wasInhibited = existingAbility.IsInhibited;
			int previousLevel = existingAbility.Level;

			// Ability already granted, just add the new source to the mapping, in the place of what stood for it. What
			// grants it for one activation stands for nothing.
			if (grantSource is not TransientGrantSource)
			{
				_grantSources[existingAbility].RemoveAll(x => x is ServerGrantSource { StandsIn: true });
			}

			_grantSources[existingAbility].Add(grantSource);

			// If the ability was fully inhibited, this new grant may need to re-enable it.
			existingAbility.IsInhibited = CheckIsInhibited(existingAbility);

			bool shouldOverride =
				(levelOverridePolicy.HasFlag(LevelComparison.Higher) && abilityLevel > existingAbility.Level) ||
				(levelOverridePolicy.HasFlag(LevelComparison.Lower) && abilityLevel < existingAbility.Level) ||
				(levelOverridePolicy.HasFlag(LevelComparison.Equal) && abilityLevel == existingAbility.Level);

			ExceptionDispatchInfo? leveling = shouldOverride ? existingAbility.SetLevel(abilityLevel) : null;
			failure ??= leveling;
			NotifyStateChanged();
			NotifyAbilityChanged(existingAbility, wasInhibited, previousLevel, ref failure);

			return existingAbility.Handle;
		}

		return Add(
			abilityData,
			abilityLevel,
			[grantSource],
			grantSource.IsInhibited,
			grantedBy,
			grantKey,
			ref failure).Handle;
	}

	// Grants an ability the server says the entity has, on the client predicting the entity, by all that grants it
	// there, so what hears of the grant finds it whole.
	internal void GrantForServer(
		AbilityData abilityData,
		uint serverNumber,
		int level,
		bool isInhibited,
		in ServerGrants server,
		EffectOwnership grantedBy,
		long? grantTick = null)
	{
		List<IAbilityGrantSource> grantSources = [];

		if (server.IsLeaving)
		{
			grantSources.Add(new ServerGrantSource(isInhibited, standsIn: true));
		}
		else
		{
			TakeServerGrants(grantSources, server);
		}

		ExceptionDispatchInfo? failure = null;
		Add(
			abilityData,
			level,
			grantSources,
			isInhibited,
			grantedBy,
			grantKey: null,
			ref failure,
			serverNumber,
			grantTick);
		failure?.Throw();
	}

	// Makes an ability stand as it does on the server, on the client predicting the entity. A listener that throws as
	// its runs end doesn't keep it from the rest.
	internal void TakeServerState(
		Ability ability,
		int level,
		bool isInhibited,
		bool runsInhibited,
		in ServerGrants server)
	{
		ExceptionDispatchInfo? failure = null;

		if (isInhibited && !runsInhibited)
		{
			try
			{
				ability.CancelAllInstances();
			}
			catch (Exception exception)
			{
				failure = ExceptionDispatchInfo.Capture(exception);
			}

			if (!ability.Handle.IsValid)
			{
				failure?.Throw();
				return;
			}
		}

		List<IAbilityGrantSource> grantSources = _grantSources[ability];
		bool wasInhibited = ability.IsInhibited;
		int previousLevel = ability.Level;

		if (level != previousLevel)
		{
			ExceptionDispatchInfo? raising = ability.SetLevel(level);
			failure ??= raising;
		}

		ability.IsInhibited = isInhibited;

		// One that goes once its run ends keeps its grants until its run is in.
		if (!server.IsLeaving)
		{
			TakeServerGrants(grantSources, server);
		}

		NotifyAbilityChanged(ability, wasInhibited, previousLevel, ref failure);
		failure?.Throw();
	}

	// Leaves an ability to finish its run and go, as the server did, on the client predicting the entity.
	internal void LeaveForServer(Ability ability)
	{
		if (ability.IsActive && !IsLeaving(_grantSources[ability]))
		{
			RemoveGrantSources(ability.Handle, AbilityDeactivationPolicy.RemoveOnEnd, permanentOnly: false);
		}
	}

	// Puts these abilities in this order, in the places they have among the entity's, and has their triggers answer in
	// it too: the entity takes hold of everything again, as a restore has it. The first exception is handed back.
	internal ExceptionDispatchInfo? OrderGrants(IReadOnlyCollection<Ability> abilities)
	{
		var order = new Queue<Ability>(abilities);

		for (int i = 0; i < GrantOrder.Count; i++)
		{
			if (abilities.Contains(GrantOrder[i].Ability))
			{
				GrantOrder[i] = order.Dequeue().Handle;
			}
		}

		Ability[] triggered = [.. abilities.Where(x => x.AbilityData.AbilityTriggerData is not null)];
		long[] holds = [.. triggered.Select(x => x.HoldOrder).Order()];

		if (triggered.Select(x => x.HoldOrder).SequenceEqual(holds))
		{
			return null;
		}

		for (int i = 0; i < triggered.Length; i++)
		{
			triggered[i].HoldOrder = holds[i];
		}

		return EntitySimulation.RestoreSnapshots([Owner], [EntitySimulation.CaptureSnapshot(Owner)]);
	}

	// Clears every ability and refuses every grant from then on, so nothing an ending ability or effect grants outlives
	// the owner's teardown.
	internal void Teardown()
	{
		_tornDown = true;
		ClearAllAbilities();
	}

	internal void RemoveGrantedAbility(
		AbilityHandle abilityHandle,
		IAbilityGrantSource grantSource,
		ref ExceptionDispatchInfo? failure)
	{
		if (GrantedAbilities.FirstOrDefault(x => x == abilityHandle)?.Ability is not Ability abilityToRemove)
		{
			return;
		}

		RemoveGrantSource(
			abilityToRemove,
			grantSource,
			grantSource.RemovalPolicy,
			grantSource.InhibitionPolicy,
			ref failure);
	}

	internal void InhibitGrantedAbility(
		AbilityHandle abilityHandle,
		IAbilityGrantSource grantSource,
		ref ExceptionDispatchInfo? failure)
	{
		if (GrantedAbilities.FirstOrDefault(x => x == abilityHandle)?.Ability is not Ability abilityToInhibit)
		{
			return;
		}

		InhibitAbilityBasedOnPolicy(abilityToInhibit, grantSource.InhibitionPolicy, ref failure);
	}

	// An ability whose last grant is gone may still finish what it runs, under RemoveOnEnd.
	internal bool IsGranted(Ability ability)
	{
		return _grantSources.TryGetValue(ability, out List<IAbilityGrantSource>? sources) && sources.Count > 0;
	}

	internal bool IsGrantedAs(Ability ability, in ServerGrants server)
	{
		return AreGrantsAs(_grantSources[ability], server);
	}

	// What grants the ability, but for a single activation, as the client predicting the entity hears it. The owner
	// has the effects this says.
	internal ServerGrants GrantsForOwner(Ability ability, Func<ActiveEffect, bool> ownerHas)
	{
		List<IAbilityGrantSource> grantSources = _grantSources[ability];
		bool isPermanent = grantSources.Exists(x => x is PermanentGrantSource);
		List<IAbilityGrantSource> rest =
			grantSources.FindAll(x => x is not (PermanentGrantSource or TransientGrantSource));
		List<IAbilityGrantSource> hidden = rest.FindAll(x => !OwnerHas(x));
		rest.RemoveAll(hidden.Contains);

		return new ServerGrants(
			isPermanent,
			rest.Count > 0 ? AreInhibited(rest) : null,
			hidden.Count > 0 ? AreInhibited(hidden) : null);

		bool OwnerHas(IAbilityGrantSource grantSource)
		{
			return grantSource switch
			{
				EffectGrantSource { EffectHandle.ActiveEffect: ActiveEffect effect } => ownerHas(effect),
				StatescriptGrantSource granted => granted.OwnerHas,
				_ => false,
			};
		}
	}

	// Whether what a run of an entity does to this one now happens on the client predicting this one too. That client
	// runs what another entity does in this one's ticks and shared runs, unless the server alone runs it or the other
	// is a networked one it doesn't predict.
	internal bool HappensOnOwnerFrom(EntityAbilities actor)
	{
		return actor == this
			? HappensOnOwner
			: (Owner.EffectsManager.RaisesOwnTick || SharedRunDepth == UnpredictedDepth)
				&& actor.UnpredictedDepth == 0
				&& (actor.Predictor == Predictor || !actor.Owner.NetworkId.IsValid);
	}

	// Returns what the exit puts back.
	internal int? EnterRunChange(bool runsOnOwner)
	{
		int? outer = SharedRunDepth;
		SharedRunDepth = runsOnOwner ? UnpredictedDepth : null;
		return outer;
	}

	internal void BeginChange()
	{
		_changeDepth++;
	}

	internal void EndChange()
	{
		_changeDepth--;
	}

	internal void NotifyAbilityEnded(AbilityEndedData abilityEndedData, ref ExceptionDispatchInfo? failure)
	{
		Listeners.Raise(OnAbilityEnded, abilityEndedData, ref failure);
	}

	internal void NotifyStateChanged()
	{
		OnStateChanged?.Invoke();
	}

	internal void NotifyAbilityActivated(AbilityHandle abilityHandle)
	{
		Listeners.Raise(OnAbilityActivated, abilityHandle);
	}

	// A refusal changes nothing, so the ticks a correction runs again only repeat the ones already raised.
	internal void NotifyAbilityActivationFailed(AbilityHandle abilityHandle, AbilityActivationFailures failureFlags)
	{
		if (!IsReplaying)
		{
			Listeners.Raise(OnAbilityActivationFailed, abilityHandle, failureFlags);
		}
	}

	internal EntityAbilitiesSnapshot CaptureSnapshot()
	{
		var abilities = new GrantedAbilitySnapshot[GrantOrder.Count];

		for (int i = 0; i < abilities.Length; i++)
		{
			Ability ability = GrantOrder[i].Ability!;
			abilities[i] = new GrantedAbilitySnapshot(ability, [.. _grantSources[ability]], ability.CaptureSnapshot());
		}

		return new EntityAbilitiesSnapshot(abilities, _removeAbility, _inhibitAbility);
	}

	// Puts the granted abilities back as the same objects, in grant order, without raising anything. An ability granted
	// since the snapshot is dropped with its handle freed.
	internal void RestoreSnapshot(EntityAbilitiesSnapshot snapshot)
	{
		foreach (AbilityHandle handle in GrantOrder)
		{
			Ability ability = handle.Ability!;

			if (!Array.Exists(snapshot.Abilities, x => x.Ability == ability))
			{
				ability.Drop();
			}
		}

		GrantOrder.Clear();
		_grantedAbilities.Clear();
		_grantSources.Clear();

		foreach (GrantedAbilitySnapshot granted in snapshot.Abilities)
		{
			granted.Ability.RestoreSnapshot(granted.State);

			// Only a run that ended since, which the snapshot left out, kept it from being removed.
			if (granted.GrantSources.Length == 0 && !granted.Ability.IsActive)
			{
				granted.Ability.Drop();
				continue;
			}

			GrantOrder.Add(granted.Ability.Handle);
			_grantedAbilities.Add(granted.Ability.Handle);
			_grantSources[granted.Ability] = [.. granted.GrantSources];
		}

		_removeAbility = snapshot.RemoveAbility;
		_inhibitAbility = snapshot.InhibitAbility;
		NotifyStateChanged();
	}

	internal void AddHolds(List<EntityHold> holds)
	{
		foreach (AbilityHandle handle in GrantOrder)
		{
			handle.Ability!.AddHolds(holds);
		}
	}

	// Has the sources be the ones the server says. What grants an ability there may not be here.
	private static void TakeServerGrants(List<IAbilityGrantSource> grantSources, in ServerGrants server)
	{
		grantSources.RemoveAll(x => x is ServerGrantSource);

		if (!server.IsPermanent)
		{
			grantSources.RemoveAll(x => x is PermanentGrantSource);
		}
		else if (!grantSources.Exists(x => x is PermanentGrantSource))
		{
			grantSources.Add(new PermanentGrantSource());
		}

		if (server.AreSharedInhibited is bool areSharedInhibited
			&& !grantSources.Exists(x => x is not (PermanentGrantSource or TransientGrantSource)))
		{
			grantSources.Add(new ServerGrantSource(areSharedInhibited, standsIn: true));
		}

		if (server.AreHiddenInhibited is bool areHiddenInhibited)
		{
			grantSources.Add(new ServerGrantSource(areHiddenInhibited, standsIn: false));
		}
	}

	private static bool AreInhibited(List<IAbilityGrantSource> grantSources)
	{
		return grantSources.TrueForAll(
			x => x.IsInhibited && x.InhibitionPolicy != AbilityDeactivationPolicy.Ignore);
	}

	private static bool MatchesTags(Ability ability, TagContainer tagsToActivate)
	{
		return ability.AbilityData.AbilityTags?.HasAny(tagsToActivate) == true;
	}

	// Snapshots the granted set before an update walks it. A behavior is free to grant, revoke or clear abilities from
	// inside its own update - a graph node granting one is the ordinary way to reach it - and adding to the set
	// invalidates any enumerator open over it.
	//
	// What it may not do is drive another update of this same entity, because the buffer is one list reused per call:
	// a nested pass would clear and refill the list the outer walk is still indexing, advancing some abilities twice
	// and skipping others. Refused rather than tolerated, so a validation-disabled build drops the nested pass instead
	// of miscounting time.
	private bool BufferGrantedAbilities()
	{
		if (_updating)
		{
			Validation.Fail(
				"An ability update was re-entered while one was already running on this entity, which would corrupt " +
				"the walk in progress. Drive UpdateAbilities and FixedUpdateAbilities from the game loop, never " +
				"from inside an ability behavior.");

			return false;
		}

		_updating = true;

		_updateBuffer.Clear();
		_updateBuffer.AddRange(GrantOrder);

		return true;
	}

	// Snapshots the granted abilities and seeds the per-ability failure flags for a tag-driven activation. The snapshot
	// keeps the indices stable while activations grant or remove other abilities.
	private bool TryBeginActivationByTag(
		TagContainer tagsToActivate,
		out AbilityHandle[] handles,
		out AbilityActivationFailures[] failureFlags)
	{
		if (tagsToActivate is null)
		{
			handles = [];
			failureFlags =
				[.. Enumerable.Repeat(AbilityActivationFailures.InvalidTagConfiguration, GrantedAbilities.Count)];
			return false;
		}

		handles = [.. GrantedAbilities];
		failureFlags = [.. Enumerable.Repeat(AbilityActivationFailures.TargetTagNotPresent, GrantedAbilities.Count)];
		return true;
	}

	private AbilityHandle GrantTransiently(
		AbilityData abilityData,
		int abilityLevel,
		LevelComparison levelOverridePolicy,
		IForgeEntity? sourceEntity,
		out TransientGrantSource grantSource,
		ref ExceptionDispatchInfo? failure)
	{
		grantSource = new TransientGrantSource();

		return GrantAbility(
			abilityData,
			abilityLevel,
			levelOverridePolicy,
			grantSource,
			new EffectOwnership(null, sourceEntity),
			ref failure);
	}

	private GrantKey? NextGrantKey(AbilityData abilityData)
	{
		bool isFromOutside = Owner.EffectsManager.FromOutside;

		if (isFromOutside && (IsPredicted || OnStateChanged is not null))
		{
			return null;
		}

		long tick = isFromOutside ? -1 : Owner.EffectsManager.Tick;
		Dictionary<AbilityData, int> granted = tick < 0 ? _grantedInSetup : _grantedInTick;
		int sequence = granted.GetValueOrDefault(abilityData);
		granted[abilityData] = sequence + 1;
		return new GrantKey(tick, sequence);
	}

	private Ability Add(
		AbilityData abilityData,
		int level,
		List<IAbilityGrantSource> grantSources,
		bool isInhibited,
		EffectOwnership grantedBy,
		GrantKey? grantKey,
		ref ExceptionDispatchInfo? failure,
		uint serverNumber = 0,
		long? grantTick = null)
	{
		var ability = new Ability(Owner, abilityData, level, grantedBy)
		{
			Number = ++_lastNumber,
			ServerNumber = serverNumber,
			GrantTick = grantTick,
			GrantKey = grantKey,

			// Set before announcing the grant, so the handle already reports its settled inhibition state and an
			// inhibited grant never reads as a change to an ability nobody has been told about yet.
			IsInhibited = isInhibited,
		};

		_grantedAbilities.Add(ability.Handle);
		GrantOrder.Add(ability.Handle);
		_grantSources[ability] = grantSources;
		NotifyStateChanged();
		Listeners.Raise(OnAbilityGranted, ability.Handle, static x => x.IsValid, ref failure);

		return ability;
	}

	private bool RemoveGrantSources(
		AbilityHandle abilityHandle,
		AbilityDeactivationPolicy removalPolicy,
		bool permanentOnly)
	{
		Validation.Assert(
			removalPolicy != AbilityDeactivationPolicy.Ignore,
			"AbilityDeactivationPolicy.Ignore is not a valid revocation policy: it would do nothing.");

		if (removalPolicy == AbilityDeactivationPolicy.Ignore)
		{
			return false;
		}

		Ability? ability = abilityHandle.Ability;

		// A handle from another entity's manager is not a key here, which is what keeps this scoped to our own grants.
		if (ability is null || !_grantSources.TryGetValue(ability, out List<IAbilityGrantSource>? grantSources))
		{
			return false;
		}

		// Snapshotted because removing the last source takes the ability, and this very list, out of the manager.
		IAbilityGrantSource[] sourcesToRemove = permanentOnly
			? [.. grantSources.FindAll(x => x is PermanentGrantSource)]
			: [.. grantSources];

		if (sourcesToRemove.Length == 0)
		{
			// An empty source list does not always mean "not granted": a removal pending RemoveOnEnd keeps the
			// ability registered with no sources left while its instances finish. A clear is an explicit teardown, so
			// it has to override that pending removal; a revoke genuinely has nothing of its own to take.
			if (permanentOnly)
			{
				return false;
			}

			ExceptionDispatchInfo? removing = null;
			ApplyRemovalPolicy(ability, removalPolicy, ref removing);
			removing?.Throw();
			return true;
		}

		ExceptionDispatchInfo? failure = null;

		foreach (IAbilityGrantSource grantSource in sourcesToRemove)
		{
			// The revocation's own policy drives inhibition too. Reading it off the departing source would be wrong
			// here: a PermanentGrantSource carries Ignore, so an ability left with nothing but inhibited effect
			// grants would silently stay enabled.
			RemoveGrantSource(ability, grantSource, removalPolicy, removalPolicy, ref failure);
		}

		failure?.Throw();

		return true;
	}

	private void RemoveGrantSource(
		Ability abilityToRemove,
		IAbilityGrantSource grantSource,
		AbilityDeactivationPolicy removalPolicy,
		AbilityDeactivationPolicy inhibitionPolicy,
		ref ExceptionDispatchInfo? failure)
	{
		if (removalPolicy == AbilityDeactivationPolicy.Ignore)
		{
			return;
		}

		if (!_grantSources.TryGetValue(abilityToRemove, out List<IAbilityGrantSource>? grantSources))
		{
			return;
		}

		grantSources.Remove(grantSource);

		if (grantSources.Count > 0)
		{
			NotifyStateChanged();

			if (CheckIsInhibited(abilityToRemove))
			{
				InhibitAbilityBasedOnPolicy(abilityToRemove, inhibitionPolicy, ref failure);
			}

			return;
		}

		NotifyStateChanged();
		ApplyRemovalPolicy(abilityToRemove, removalPolicy, ref failure);
	}

	// Settles an ability that has no grant sources left, per the policy that took the last one away.
	private void ApplyRemovalPolicy(
		Ability abilityToRemove,
		AbilityDeactivationPolicy removalPolicy,
		ref ExceptionDispatchInfo? failure)
	{
		switch (removalPolicy)
		{
			case AbilityDeactivationPolicy.CancelImmediately:
				try
				{
					// Every instance goes, not just the most recent one. The ability is about to leave the manager, so
					// a surviving instance would keep its activation owned and blocked tags on the entity with nothing
					// left to end it, and would stop being updated since UpdateAbilities iterates GrantedAbilities.
					abilityToRemove.CancelAllInstances();
				}
				catch (Exception exception)
				{
					failure ??= ExceptionDispatchInfo.Capture(exception);
				}

				// One that was already ending or starting goes once that's done, and so does one a listener granted and
				// started again, then left to finish.
				RemoveOnceEnded(abilityToRemove, ref failure);
				return;

			case AbilityDeactivationPolicy.RemoveOnEnd:
				RemoveOnceEnded(abilityToRemove, ref failure);
				return;
		}
	}

	private void RemoveOnceEnded(Ability abilityToRemove, ref ExceptionDispatchInfo? failure)
	{
		if (abilityToRemove.IsActive)
		{
			_removeAbility = RemoveAbility;
			abilityToRemove.OnAbilityDeactivated += _removeAbility;
			return;
		}

		try
		{
			RemoveAbility(abilityToRemove);
		}
		catch (Exception exception)
		{
			failure ??= ExceptionDispatchInfo.Capture(exception);
		}
	}

	private void InhibitAbilityBasedOnPolicy(
		Ability abilityToInhibit,
		AbilityDeactivationPolicy inhibitionPolicy,
		ref ExceptionDispatchInfo? failure)
	{
		switch (inhibitionPolicy)
		{
			case AbilityDeactivationPolicy.Ignore:
				return;

			case AbilityDeactivationPolicy.CancelImmediately:
				try
				{
					abilityToInhibit.CancelAllInstances();
				}
				catch (Exception exception)
				{
					failure ??= ExceptionDispatchInfo.Capture(exception);
				}

				InhibitAbility(abilityToInhibit, ref failure);
				return;

			case AbilityDeactivationPolicy.RemoveOnEnd:
				if (abilityToInhibit.IsActive)
				{
					_inhibitAbility = InhibitAbility;
					abilityToInhibit.OnAbilityDeactivated += _inhibitAbility;
				}

				return;
		}
	}

	private void RemoveAbility(Ability abilityToRemove)
	{
		if (_removeAbility is not null)
		{
			abilityToRemove.OnAbilityDeactivated -= _removeAbility;
			_removeAbility = null;
		}

		// Already removed. Cancelling the instances of an ability whose RemoveOnEnd removal was pending completes
		// that removal from inside this very call, so the teardown reaches here twice and OnAbilityRemoved must
		// still be raised exactly once.
		if (!_grantedAbilities.Contains(abilityToRemove.Handle))
		{
			return;
		}

		if (_grantSources.TryGetValue(abilityToRemove, out List<IAbilityGrantSource>? grantSources)
			&& grantSources?.Count > 0)
		{
			return;
		}

		_changeDepth++;

		try
		{
			abilityToRemove.Cleanup();
			_grantedAbilities.Remove(abilityToRemove.Handle);
			GrantOrder.Remove(abilityToRemove.Handle);
			NotifyStateChanged();

			// The ability is gone for good, so its now-empty entry goes too. Leaving it behind roots the dead Ability
			// as a dictionary key for the lifetime of the entity, and a revoke/re-grant cycle repeats that without
			// bound.
			_grantSources.Remove(abilityToRemove);

			// Raised once the ability is off the entity, so a handler that grants it again adds a new one, and before
			// the handle is freed, so handlers can still read what went away.
			Listeners.Raise(OnAbilityRemoved, abilityToRemove.Handle);
		}
		finally
		{
			abilityToRemove.Handle.Free();
			_changeDepth--;
		}
	}

	private void InhibitAbility(Ability abilityToInhibit)
	{
		ExceptionDispatchInfo? failure = null;
		InhibitAbility(abilityToInhibit, ref failure);
		failure?.Throw();
	}

	private void InhibitAbility(Ability abilityToInhibit, ref ExceptionDispatchInfo? failure)
	{
		if (_inhibitAbility is not null)
		{
			abilityToInhibit.OnAbilityDeactivated -= _inhibitAbility;
			_inhibitAbility = null;
		}

		bool wasInhibited = abilityToInhibit.IsInhibited;

		abilityToInhibit.IsInhibited = CheckIsInhibited(abilityToInhibit);

		NotifyStateChanged();
		NotifyAbilityChanged(abilityToInhibit, wasInhibited, abilityToInhibit.Level, ref failure);
	}

	private void NotifyAbilityChanged(
		Ability ability,
		bool wasInhibited,
		int previousLevel,
		ref ExceptionDispatchInfo? failure)
	{
		// Announces a change only when one of the two observable pieces of ability state actually moved: the grant
		// paths run unconditionally, and a repeat grant that overrides nothing must stay silent. A handler of the new
		// level can have taken the ability away.
		if (ability.Handle.IsValid && (ability.IsInhibited != wasInhibited || ability.Level != previousLevel))
		{
			Listeners.Raise(OnAbilityChanged, ability.Handle, static x => x.IsValid, ref failure);
		}
	}

	private bool CheckIsInhibited(Ability ability)
	{
		// Whether an ability is inhibited is decided by its own grant sources, never by the other abilities on the
		// entity. A source that is not inhibited keeps the ability enabled, and so does one whose InhibitionPolicy is
		// Ignore, since that policy means the grant does not react to its effect being inhibited at all.
		return _grantSources.TryGetValue(ability, out List<IAbilityGrantSource>? grantSources)
			&& grantSources.Count > 0
			&& AreInhibited(grantSources);
	}
}
