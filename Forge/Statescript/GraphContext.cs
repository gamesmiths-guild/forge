// Copyright © Gamesmiths Guild.

using System.Diagnostics.CodeAnalysis;
using System.Runtime.ExceptionServices;
using Gamesmiths.Forge.Abilities;
using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Networking.Replication;

namespace Gamesmiths.Forge.Statescript;

/// <summary>
/// Holds all mutable runtime state for a single graph execution instance. Each <see cref="GraphProcessor"/> owns one
/// <see cref="GraphContext"/>, providing independent state (variables, node contexts, activation flags) so that
/// multiple processors can share the same immutable <see cref="Graph"/> definition (Flyweight pattern).
/// </summary>
public sealed class GraphContext
{
	private readonly Dictionary<Guid, INodeContext> _nodeContexts = [];

	private readonly List<ElementFrame> _elementFrames = [];

	// Whether the presentation action executing now shows, in a run the client predicts.
	private bool _showsAction;

	/// <summary>
	/// Gets a value indicating whether the graph is currently active. A graph is considered active if it has at least
	/// one active state node.
	/// </summary>
	public bool IsActive => ActiveStateNodes.Count > 0;

	/// <summary>
	/// Gets or sets the optional shared variables for this graph execution. When the graph is driven by an ability,
	/// this is set to the owner entity's <see cref="IForgeEntity.SharedVariables"/>, allowing property resolvers and
	/// nodes to access entity-level shared state. For standalone graphs this may be <see langword="null"/> or set to
	/// a custom <see cref="Variables"/> instance.
	/// </summary>
	public Variables? SharedVariables { get; set; }

	/// <summary>
	/// Gets or sets optional activation context data for this graph execution. This provides a generic extensibility
	/// point that allows external systems to pass contextual data into the graph without coupling
	/// <see cref="GraphContext"/> to specific subsystems. For example, when a graph is driven by an ability,
	/// <see cref="AbilityBehaviorContext"/> is stored here so that ability-aware nodes can access the ability
	/// handle for operations like committing cooldowns or costs.
	/// </summary>
	public object? ActivationContext { get; set; }

	/// <summary>
	/// Gets the runtime variables for this graph execution instance. These are initialized from the graph's variable
	/// definitions when the graph starts, providing each execution with independent state.
	/// </summary>
	public Variables GraphVariables { get; } = new Variables();

	/// <summary>
	/// Gets the number of update passes this execution has run, counting frame and fixed updates alike.
	/// </summary>
	/// <remarks>
	/// <para>A monotonic stamp for "the same pass as last time I looked", which is what a value worth computing once
	/// per pass needs and what neither delta time nor a host frame counter gives: delta time says how long the pass
	/// was rather than which one it is, and a host counter cannot distinguish a frame update from the fixed update
	/// beside it.</para>
	/// <para>It counts both rails deliberately, because they are separate passes over separate world state - a value
	/// computed on the frame and reused on the fixed step would be reused across exactly the boundary the two hooks
	/// exist to keep apart. One counter rather than one per rail for the same reason: a resolver cannot tell which
	/// rail it is being evaluated on, since nodes also run in cascades that begin on either or on neither, so a
	/// per-rail counter would be read unchanged across passes that are not the same pass.</para>
	/// <para><b>It counts up for the whole life of this context and is never reset</b>, including when a reusable
	/// <see cref="GraphProcessor"/> is started again - the processor keeps its context, so the count carries across
	/// restarts. That is deliberate rather than an oversight: resetting to zero would let a resolver holding a cache
	/// entry from the previous execution match a stamp from the new one and serve a value computed before the
	/// restart. For the same reason a restored snapshot (<see cref="GraphProcessor.RestoreSnapshot"/>) does not take it
	/// back: the restore counts as a pass of its own, so nothing cached before it is served after.</para>
	/// <para><b>It is a cache epoch, not a clock, and in particular it is not a network tick.</b> It is local to one
	/// context and only ever counts up. A simulation tick shared between peers is neither - it has to mean the same
	/// number on every machine and has to be settable, because reconciliation rewinds it. A stamp that could go
	/// backwards would serve a value cached before the rewind as though it were current, which is the same reason it
	/// is not reset.</para>
	/// <para>Because the counter is per context and resolver instances belong to the shared <see cref="Graph"/>, a
	/// resolver caching against it must key on the context as well: two processors over one graph reach the same
	/// numeric stamp at different moments.</para>
	/// <para><b>It is also not a licence to memoize a property definition on.</b> Every resolver bound to a node input
	/// is defined as a property, and nodes run in cascades <em>between</em> passes - an event listener firing, an
	/// ability activating - so a value held for a whole pass would be read after a Set Variable or a Set Position that
	/// changed it. What this is for is a resolver that knows its own answer cannot change within a pass, and that is a
	/// judgement only that resolver can make.</para>
	/// </remarks>
	public ulong UpdateStamp { get; internal set; }

	/// <summary>
	/// Gets or sets the random source the graph's random nodes and resolvers draw from. When <see langword="null"/>,
	/// each falls back to the provider it was built with.
	/// </summary>
	/// <remarks>
	/// <see cref="GraphAbilityBehavior"/> sets it to the owner's <see cref="IForgeEntity.Random"/> when the graph
	/// starts, which makes the graph's rolls repeat on every machine that simulates the owner on the same tick.
	/// </remarks>
	public IRandom? Random { get; set; }

	/// <summary>
	/// Gets a value indicating whether the client predicting the graph's entity is correcting it: it rolled the entity
	/// back to the server's word for a tick and runs the ticks since again. They ran once and showed what they did, so
	/// a presentation action that shows something as it executes, such as a sound played once, shows nothing while this
	/// is <see langword="true"/>. It's <see langword="false"/> for one that those ticks execute only now, as in a run
	/// the client hears of later.
	/// </summary>
	public bool IsCorrecting => !_showsAction
		&& ActivationContext is AbilityBehaviorContext context
		&& context.Owner.Abilities.IsReplaying;

	// A client's copy of a graph the server runs: nothing travels along links but into client-only regions, the nodes
	// the server runs start and end as it says, and the run ends only when it does.
	internal bool IsRemote { get; set; }

	// The graph runs on a client: a copy of the server's run, or the run of an entity the client predicts.
	internal bool IsOnClient => IsRemote
		|| (ActivationContext is AbilityBehaviorContext context && context.Owner.Abilities.IsPredicted);

	internal Dictionary<Guid, bool> InternalNodeActivationStatus { get; } = [];

	internal HashSet<Node> ActiveStateNodes { get; } = [];

	internal GraphProcessor? Processor { get; set; }

	internal bool HasStarted { get; set; }

	internal bool IsStopping { get; set; }

	// The state node code running in this context - an activation, an update, an emission, a cleanup - counted across
	// runs, since a run that has ended can still have code on its way back.
	internal int RunningFrames { get; set; }

	// A start that waits for the graph to finish stopping and for the node code still running to return.
	internal Action? PendingStart { get; set; }

	// Counts every start and end of a run, so a message still being delivered can tell that the graph it set out in
	// has since stopped or started over.
	internal ulong RunStamp { get; set; }

	internal int FinalizationDeferralCount { get; set; }

	// Counts every state node activation and restart in this context, never reset, so each one gets its own id.
	internal ulong ActivationCount { get; set; }

	internal int NodeContextCount => _nodeContexts.Count;

	// Started while the graph stops, a run would be torn down by the rest of the stop, and started while node code is
	// still running, it would have what that code has left to do - removing the cue it was applying - land on it.
	internal bool StartMustWait => IsStopping || RunningFrames > 0;

	/// <summary>
	/// Attempts to retrieve the <see cref="ActivationContext"/> as a specific type. This is the recommended way for
	/// nodes to access activation context data, providing a safe pattern that gracefully handles both missing and
	/// mismatched data.
	/// </summary>
	/// <typeparam name="T">The expected type of the activation context.</typeparam>
	/// <param name="data">When this method returns <see langword="true"/>, contains the activation context cast to
	/// <typeparamref name="T"/>; otherwise, <see langword="null"/>.</param>
	/// <returns><see langword="true"/> if <see cref="ActivationContext"/> is not <see langword="null"/> and is of type
	/// <typeparamref name="T"/>; otherwise, <see langword="false"/>.</returns>
	public bool TryGetActivationContext<T>([NotNullWhen(true)] out T? data)
		where T : class
	{
		if (ActivationContext is T typed)
		{
			data = typed;
			return true;
		}

		data = null;
		return false;
	}

	/// <summary>
	/// Attempts to retrieve the array element currently being iterated by an enclosing array resolver. Iterating
	/// resolvers (filter, sort, projection, etc.) push one <see cref="ElementFrame"/> per element while evaluating
	/// their nested "lambda" resolvers; element resolvers use this method to read the current element back. The nodes
	/// that apply effects push one per target while resolving its context data. Frames form a stack, so nested array
	/// operations always observe the innermost element.
	/// </summary>
	/// <param name="frame">When this method returns <see langword="true"/>, contains the innermost element frame.
	/// </param>
	/// <returns><see langword="true"/> if an array element is currently being iterated; otherwise,
	/// <see langword="false"/>.</returns>
	public bool TryGetCurrentElement(out ElementFrame frame)
	{
		if (_elementFrames.Count == 0)
		{
			frame = default;
			return false;
		}

		frame = _elementFrames[^1];
		return true;
	}

	/// <summary>
	/// Resolves a named value by first checking graph variables and then falling back to read-only property definitions
	/// on the graph. This is the primary way for nodes to read a named value at runtime without caring whether it is a
	/// mutable variable or a computed property.
	/// </summary>
	/// <typeparam name="T">The type to interpret the value as. Must be supported by <see cref="Variant128"/>.
	/// </typeparam>
	/// <param name="name">The name of the variable or property.</param>
	/// <param name="value">The resolved value if found.</param>
	/// <returns><see langword="true"/> if the name was resolved, <see langword="false"/> otherwise.</returns>
	public bool TryResolve<T>(StringKey name, out T value)
		where T : unmanaged
	{
		if (GraphVariables.TryGetVar(name, out value))
		{
			return true;
		}

		if (Processor is null)
		{
			return false;
		}

		if (Processor.Graph.VariableDefinitions.PropertiesByName.TryGetValue(name, out PropertyDefinition definition))
		{
			Variant128 resolved = definition.Resolver.Resolve(this);
			value = resolved.Get<T>();
			return true;
		}

		return false;
	}

	/// <summary>
	/// Resolves a named value as a raw <see cref="Variant128"/> by first checking graph variables and then falling back
	/// to read-only property definitions.
	/// </summary>
	/// <param name="name">The name of the variable or property.</param>
	/// <param name="value">The resolved value if found.</param>
	/// <returns><see langword="true"/> if the name was resolved, <see langword="false"/> otherwise.</returns>
	public bool TryResolveVariant(StringKey name, out Variant128 value)
	{
		if (GraphVariables.TryGetVariant(name, out value))
		{
			return true;
		}

		if (Processor is null)
		{
			return false;
		}

		if (Processor.Graph.VariableDefinitions.PropertiesByName.TryGetValue(name, out PropertyDefinition definition))
		{
			value = definition.Resolver.Resolve(this);
			return true;
		}

		return false;
	}

	/// <summary>
	/// Resolves a named array value by first checking array variables in <see cref="GraphVariables"/> and then falling
	/// back to read-only array property definitions on the graph. This is the primary way for nodes to read a named
	/// array at runtime without caring whether it is a mutable array variable or a computed array property.
	/// </summary>
	/// <param name="name">The name of the array variable or array property.</param>
	/// <param name="values">The resolved array if found; otherwise, <see langword="null"/>.</param>
	/// <returns><see langword="true"/> if the name was resolved, <see langword="false"/> otherwise.</returns>
	public bool TryResolveArray(StringKey name, [NotNullWhen(true)] out Variant128[]? values)
	{
		int length = GraphVariables.GetArrayLength(name);
		if (length >= 0)
		{
			values = new Variant128[length];
			for (int i = 0; i < length; i++)
			{
				GraphVariables.TryGetArrayVariant(name, i, out values[i]);
			}

			return true;
		}

		if (Processor is not null
			&& Processor.Graph.VariableDefinitions.ArrayPropertiesByName.TryGetValue(
				name,
				out ArrayPropertyDefinition definition))
		{
			values = definition.Resolver.ResolveArray(this);
			return true;
		}

		values = null;
		return false;
	}

	/// <summary>
	/// Resolves a named object-backed value by first checking object-backed variables and then falling back to
	/// read-only object-backed property definitions on the graph.
	/// </summary>
	/// <typeparam name="T">The type to interpret the value as.</typeparam>
	/// <param name="name">The name of the variable or property.</param>
	/// <param name="value">The resolved value if found.</param>
	/// <returns><see langword="true"/> if the name was resolved and type-compatible; <see langword="false"/> otherwise.
	/// </returns>
	public bool TryResolveObject<T>(StringKey name, [MaybeNullWhen(false)] out T value)
	{
		if (GraphVariables.TryGetObject(name, out value))
		{
			return true;
		}

		if (Processor is null)
		{
			value = default!;
			return false;
		}

		if (Processor.Graph.VariableDefinitions.ObjectPropertiesByName.TryGetValue(
			name,
			out ObjectPropertyDefinition definition))
		{
			if (!typeof(T).IsAssignableFrom(definition.Resolver.ValueType))
			{
				value = default!;
				return false;
			}

			value = (T)definition.Resolver.Resolve(this)!;
			return true;
		}

		value = default!;
		return false;
	}

	/// <summary>
	/// Resolves a named object-backed value using a runtime type by first checking object-backed variables and then
	/// falling back to read-only object-backed property definitions on the graph.
	/// </summary>
	/// <param name="name">The name of the variable or property.</param>
	/// <param name="expectedType">The expected object-backed type.</param>
	/// <param name="value">The resolved value if found.</param>
	/// <returns><see langword="true"/> if the name was resolved and type-compatible; <see langword="false"/> otherwise.
	/// </returns>
	public bool TryResolveObject(StringKey name, Type expectedType, out object? value)
	{
		if (GraphVariables.TryGetObject(name, expectedType, out value))
		{
			return true;
		}

		if (Processor is null)
		{
			value = null;
			return false;
		}

		if (Processor.Graph.VariableDefinitions.ObjectPropertiesByName.TryGetValue(
			name,
			out ObjectPropertyDefinition definition))
		{
			if (!expectedType.IsAssignableFrom(definition.Resolver.ValueType))
			{
				value = null;
				return false;
			}

			value = definition.Resolver.Resolve(this);
			return true;
		}

		value = null;
		return false;
	}

	/// <summary>
	/// Resolves a named object-backed array by first checking object-backed array variables and then falling back to
	/// read-only object-backed array property definitions on the graph.
	/// </summary>
	/// <typeparam name="T">The element type to interpret the array as.</typeparam>
	/// <param name="name">The name of the array variable or property.</param>
	/// <param name="values">The resolved array if found.</param>
	/// <returns><see langword="true"/> if the name was resolved and type-compatible; <see langword="false"/> otherwise.
	/// </returns>
	public bool TryResolveObjectArray<T>(StringKey name, [NotNullWhen(true)] out T[]? values)
	{
		if (GraphVariables.TryGetObjectArray(name, out values))
		{
			return true;
		}

		if (Processor is not null
			&& Processor.Graph.VariableDefinitions.ObjectArrayPropertiesByName.TryGetValue(
				name,
				out ObjectArrayPropertyDefinition definition))
		{
			if (!typeof(T).IsAssignableFrom(definition.Resolver.ElementType))
			{
				values = null;
				return false;
			}

			object?[] resolved = definition.Resolver.ResolveArray(this);
			values = new T[resolved.Length];
			for (int i = 0; i < resolved.Length; i++)
			{
				values[i] = (T)resolved[i]!;
			}

			return true;
		}

		values = null;
		return false;
	}

	/// <summary>
	/// Resolves a named object-backed array using a runtime element type by first checking object-backed array
	/// variables and then falling back to read-only object-backed array property definitions on the graph.
	/// </summary>
	/// <param name="name">The name of the array variable or property.</param>
	/// <param name="expectedElementType">The expected element type.</param>
	/// <param name="values">The resolved array if found.</param>
	/// <returns><see langword="true"/> if the name was resolved and type-compatible; <see langword="false"/> otherwise.
	/// </returns>
	public bool TryResolveObjectArray(
		StringKey name,
		Type expectedElementType,
		[NotNullWhen(true)] out object?[]? values)
	{
		if (GraphVariables.TryGetObjectArray(name, expectedElementType, out values))
		{
			return true;
		}

		if (Processor is not null
			&& Processor.Graph.VariableDefinitions.ObjectArrayPropertiesByName.TryGetValue(
				name,
				out ObjectArrayPropertyDefinition definition))
		{
			if (!expectedElementType.IsAssignableFrom(definition.Resolver.ElementType))
			{
				values = null;
				return false;
			}

			values = definition.Resolver.ResolveArray(this);
			return true;
		}

		values = null;
		return false;
	}

	/// <summary>
	/// Gets the node context of type T for the specified node ID. The context is guaranteed to exist because the
	/// framework creates it automatically when the node first receives a message, before any user code runs.
	/// </summary>
	/// <typeparam name="T">The type of the node context to get. Must implement <see cref="INodeContext"/> and have a
	/// parameterless constructor.</typeparam>
	/// <param name="nodeID">The unique identifier of the node for which to get the context.</param>
	/// <returns>The node context associated with the specified node ID.</returns>
	/// <exception cref="InvalidOperationException">Thrown if no context exists for the given node ID. This indicates
	/// a framework bug, as contexts are created automatically during node activation.</exception>
	public T GetNodeContext<T>(Guid nodeID)
		where T : class, INodeContext, new()
	{
		if (_nodeContexts.TryGetValue(nodeID, out INodeContext? context))
		{
			return (T)context;
		}

		throw new InvalidOperationException(
			$"Node context of type {typeof(T).Name} not found for node ID {nodeID}. " +
			"This should never happen as contexts are created automatically by the framework.");
	}

	internal T GetOrCreateNodeContext<T>(Guid nodeID)
		where T : INodeContext, new()
	{
		if (_nodeContexts.TryGetValue(nodeID, out INodeContext? context))
		{
			return (T)context;
		}

		var newContext = new T();
		_nodeContexts[nodeID] = newContext;
		return newContext;
	}

	// Notes that an action that shows something executes in a run the client predicts, unless the server sends it: it
	// sends the presentation actions a run the client started itself executes outside the entity's ticks. Returns what
	// to put back after it.
	internal bool EnterAction(Node node)
	{
		bool outer = _showsAction;
		_showsAction = !IsRemote
			&& ActivationContext is AbilityBehaviorContext context
			&& context.Owner.Abilities is { Shown: ShownLog shown } abilities
			&& (node.Region == NodeRegion.ClientOnly
				|| (Processor?.Graph.NetworkTable.KindOf(node) == NodeNetworkKind.Presentation
					&& (context.InstanceHandle.AbilityInstance?.IsFromOutside == true || abilities.ShowsOwnTick)))
			&& shown.Shows(
				context.AbilityHandle.Ability!.AbilityData.Name,
				node.Index,
				context.Owner,
				abilities.IsReplaying);
		return outer;
	}

	internal void ExitAction(bool outer)
	{
		_showsAction = outer;
	}

	internal void NotifyActionExecuted(Node node)
	{
		if (!IsRemote && ActivationContext is AbilityBehaviorContext ability)
		{
			ability.Owner.Abilities.GraphObserver?.ActionExecuted(this, node);
		}
	}

	internal void PushElement(in ElementFrame frame)
	{
		_elementFrames.Add(frame);
	}

	internal void PopElement()
	{
		_elementFrames.RemoveAt(_elementFrames.Count - 1);
	}

	internal bool HasNodeContext(Guid nodeID)
	{
		return _nodeContexts.ContainsKey(nodeID);
	}

	internal bool TryGetNodeContext(Guid nodeID, [NotNullWhen(true)] out INodeContext? context)
	{
		return _nodeContexts.TryGetValue(nodeID, out context);
	}

	internal void SetNodeContext(Guid nodeID, INodeContext context)
	{
		_nodeContexts[nodeID] = context;
	}

	internal void RemoveAllNodeContext()
	{
		_nodeContexts.Clear();
	}

	// A run is over once no state node is left active, but not while a message is still on its way to a connection that
	// can start one, or while node code that can start one again is still running. This and the start below run outside
	// code, and hand back what it threw for the caller to rethrow once it has finished up, unless it failed first.
	internal ExceptionDispatchInfo? FinalizeIfIdle()
	{
		if (IsRemote
			|| !HasStarted
			|| FinalizationDeferralCount != 0
			|| RunningFrames != 0
			|| ActiveStateNodes.Count != 0)
		{
			return null;
		}

		try
		{
			Processor?.FinalizeGraph();
			return null;
		}
		catch (Exception exception)
		{
			return ExceptionDispatchInfo.Capture(exception);
		}
	}

	// Leaves a frame of node code: a run whose nodes all ended while it was running completes once it has returned,
	// and a start that waited for it follows. The first failure is handed back, as above.
	internal ExceptionDispatchInfo? LeaveFrame()
	{
		RunningFrames--;
		ExceptionDispatchInfo? completion = FinalizeIfIdle();
		ExceptionDispatchInfo? start = RunPendingStart();
		return completion ?? start;
	}

	internal ExceptionDispatchInfo? RunPendingStart()
	{
		if (StartMustWait || PendingStart is not Action start)
		{
			return null;
		}

		PendingStart = null;

		try
		{
			start();
			return null;
		}
		catch (Exception exception)
		{
			return ExceptionDispatchInfo.Capture(exception);
		}
	}
}
