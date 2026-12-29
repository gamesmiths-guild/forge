// Copyright © Gamesmiths Guild.

using System.Numerics;
using System.Runtime.ExceptionServices;
using Gamesmiths.Forge.Abilities;
using Gamesmiths.Forge.Attributes;
using Gamesmiths.Forge.Effects;
using Gamesmiths.Forge.Shots;
using Gamesmiths.Forge.Statescript;
using Gamesmiths.Forge.Tags;

namespace Gamesmiths.Forge.Core;

/// <summary>
/// An entity's simulation at one moment, taken by <see cref="EntitySimulation.CaptureSnapshot"/> to be put back by
/// <see cref="EntitySimulation.RestoreSnapshot"/>.
/// </summary>
/// <remarks>
/// <para>It holds the entity's attributes, tags, active effects, granted abilities with their running instances and
/// graphs, shared variables, input, random source, body, projectiles in flight and the state its
/// <see cref="IForgeEntity.StateHook"/> keeps outside Forge. Active effects, abilities and instances are kept as the
/// objects they are, with copies of their state, so a restore brings back the very handles that point at them.</para>
/// <para>A snapshot never changes, so it can be restored any number of times.</para>
/// </remarks>
public sealed class EntitySnapshot
{
	internal IForgeEntity Entity { get; }

	internal AttributeSet[] AttributeSets { get; }

	internal KeyValuePair<EntityAttribute, AttributeSnapshot>[] Attributes { get; }

	internal EntityTagsSnapshot Tags { get; }

	internal EntityTagsSnapshot BlockedAbilityTags { get; }

	internal KeyValuePair<ActiveEffect, ActiveEffectSnapshot>[] Effects { get; }

	internal EntityAbilitiesSnapshot Abilities { get; }

	internal Variables SharedVariables { get; } = new();

	internal EntityInputSnapshot? Input { get; }

	internal DeterministicRandom.Snapshot? Random { get; }

	internal BodyState? Body { get; }

	internal Variant128? ExternalState { get; }

	internal ProjectileFlight[]? Flights { get; }

	internal long EffectsTick { get; }

	internal EntitySnapshot(IForgeEntity entity)
	{
		Entity = entity;
		AttributeSets = [.. entity.Attributes.AttributeSets];
		Attributes = entity.Attributes.CaptureSnapshot();
		Tags = entity.Tags.CaptureSnapshot();
		BlockedAbilityTags = entity.Abilities.BlockedAbilityTags.CaptureSnapshot();
		Effects = entity.EffectsManager.CaptureSnapshot();
		Abilities = entity.Abilities.CaptureSnapshot();
		entity.SharedVariables.CopyTo(SharedVariables);
		Input = entity.Input?.CaptureSnapshot();
		Random = entity.Random?.CaptureSnapshot();
		Body = entity.Mover?.CaptureState();
		ExternalState = entity.StateHook?.CaptureState();
		Flights = entity.Shots?.Capture();
		EffectsTick = entity.EffectsManager.Tick;
	}

	// Writes the state a checksum covers, value by value. Node contexts and the state of effect components are covered
	// through what they change, since their shape is their node's or component's own. The body is written at the
	// network's precision, a thousandth, so float noise below it isn't a difference. With a prediction scope, only what
	// it covers is written, and effects and abilities as sets, since a predicting client takes the server's effects in
	// at the ticks it hears of them.
	internal void Write(IStateWriter writer, PredictionScope? scope = null)
	{
		writer.Open("Attributes");

		foreach (KeyValuePair<EntityAttribute, AttributeSnapshot> attribute in Attributes)
		{
			AttributeSnapshot value = attribute.Value;
			writer.Open(attribute.Key.Key.ToString());
			writer.Write("Base", value.BaseValue);
			writer.Write("Current", value.CurrentValue);
			writer.Write("Min", value.Min);
			writer.Write("Max", value.Max);

			// How a predicting client's value came to be the server's can differ.
			if (scope is null)
			{
				writer.Write("Modifier", value.Modifier);
				writer.Write("Overflow", value.Overflow);
			}

			writer.Close();
		}

		writer.Close();

		if (scope is not null)
		{
			WritePredictedTags(writer, "Tags", Tags);
			WritePredictedTags(writer, "Blocked ability tags", BlockedAbilityTags);
			WritePredicted(writer, scope);
			return;
		}

		WriteTags(writer, "Tags", Tags);
		WriteTags(writer, "Blocked ability tags", BlockedAbilityTags);

		for (int i = 0; i < Effects.Length; i++)
		{
			ActiveEffectSnapshot effect = Effects[i].Value;
			EffectOwnership ownership = effect.EffectEvaluatedData.Effect.Ownership;
			writer.Open("Effects", i);
			writer.Write("Effect", Effects[i].Key.EffectData.Name);
			writer.Write("Level", effect.EffectEvaluatedData.Level);
			writer.Write("Effect level", effect.EffectLevel);
			writer.Write("Stacks", effect.StackCount);
			writer.Write("Remaining duration", effect.RemainingDuration);
			writer.Write("Next periodic tick", effect.NextPeriodicTick);
			writer.Write("Internal time", effect.InternalTime);
			writer.Write("Executions", effect.ExecutionCount);
			writer.Write("Inhibited", effect.IsInhibited ? 1 : 0);
			writer.WriteEntity("Owner", ownership.Owner);
			writer.WriteEntity("Source", ownership.Source);
			writer.Write("Handovers", effect.Handovers);
			writer.OpenSet("Set by caller");

			foreach (KeyValuePair<Tag, float> value in effect.EffectDataTags)
			{
				writer.Write(value.Key.ToString(), value.Value);
			}

			writer.Close();
			writer.OpenSet("Kept set by caller");

			foreach (KeyValuePair<Tag, float> value in effect.EffectEvaluatedData.SnapshotSetByCallers)
			{
				writer.Write(value.Key.ToString(), value.Value);
			}

			writer.Close();
			WriteKeptAttributes(writer, Effects[i].Key, effect);
			writer.Close();
		}

		for (int i = 0; i < Abilities.Abilities.Length; i++)
		{
			GrantedAbilitySnapshot ability = Abilities.Abilities[i];
			writer.Open("Abilities", i);
			writer.Write("Ability", ability.Ability.AbilityData.Name);
			writer.Write("Level", ability.State.Level);
			writer.Write("Inhibited", ability.State.IsInhibited ? 1 : 0);
			writer.Write("Grants", ability.GrantSources.Length);
			writer.Write("Trigger tag", (int)TriggerTag(ability.State));
			writer.Write("Instances", ability.State.ActiveInstances.Length);

			for (int j = 0; j < ability.State.ActiveInstances.Length; j++)
			{
				writer.Open("Runs", j);
				writer.Write("Trigger tag", (int)ability.State.ActiveInstances[j].TagLink);
				writer.Close();
			}

			WriteGraphs(writer, ability, predicted: false);
			writer.Close();
		}

		SharedVariables.Write(writer, "Shared variables");

		if (Input is EntityInputSnapshot input)
		{
			writer.Open("Input");
			input.Current.Write(writer);
			writer.Write("Frame number", unchecked((long)input.FrameNumber));
			writer.Close();
		}

		if (Random is DeterministicRandom.Snapshot random)
		{
			WriteRandom(writer, "Random", random.State);
			WriteRandom(writer, "Outside random", random.Outside);
		}

		if (Body is BodyState body)
		{
			writer.Open("Body");
			WriteQuantized(writer, "Position", body.Position);
			writer.Open("Rotation");
			writer.Write("x", Quantized(body.Rotation.X));
			writer.Write("y", Quantized(body.Rotation.Y));
			writer.Write("z", Quantized(body.Rotation.Z));
			writer.Write("w", Quantized(body.Rotation.W));
			writer.Close();
			WriteQuantized(writer, "Velocity", body.Velocity);
			writer.Write("Grounded", body.Grounded ? 1 : 0);
			writer.Close();
		}

		if (ExternalState is Variant128 externalState)
		{
			writer.Write("Outside state", externalState);
		}

		for (int i = 0; i < (Flights?.Length ?? 0); i++)
		{
			ProjectileFlight flight = Flights![i];
			writer.Open("Flights", i);
			writer.Write("Tick", flight.Tick);
			writer.Write("Sequence", flight.Id.Sequence);
			writer.Write("Projectile", flight.Projectile.Name);
			WriteExact(writer, "Origin", flight.Origin);
			WriteExact(writer, "Velocity", flight.Velocity);
			writer.Write("End", (long)flight.End);
			writer.Write("End tick", flight.EndTick);
			WriteExact(writer, "End point", flight.EndPoint);
			WriteExact(writer, "End normal", flight.EndNormal);
			writer.Write("Pierces", flight.Pierces);
			writer.Write("Strength", flight.Strength);
			writer.Close();
		}
	}

	// Puts the entity's state back, silently, between the restore's letting go and taking hold again. An effect
	// component, a mover or a state hook that throws doesn't keep the rest from coming back, and the first exception is
	// handed back.
	internal ExceptionDispatchInfo? RestoreState()
	{
		Entity.Attributes.RestoreSnapshot(AttributeSets, Attributes);
		Entity.Tags.RestoreSnapshot(Tags);
		Entity.Abilities.BlockedAbilityTags.RestoreSnapshot(BlockedAbilityTags);
		ExceptionDispatchInfo? failure = Entity.EffectsManager.RestoreSnapshot(Effects);
		Entity.Abilities.RestoreSnapshot(Abilities);
		Entity.EffectsManager.RestoreTick(EffectsTick);
		SharedVariables.CopyTo(Entity.SharedVariables);

		if (Input is EntityInputSnapshot input)
		{
			Entity.Input?.RestoreSnapshot(input);
		}

		if (Random is { } random)
		{
			Entity.Random?.RestoreSnapshot(random);
		}

		if (Body is BodyState body)
		{
			try
			{
				Entity.Mover?.RestoreState(body);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		if (Flights is not null)
		{
			Entity.Shots?.Restore(Flights);
		}

		if (ExternalState is Variant128 externalState)
		{
			try
			{
				Entity.StateHook?.RestoreState(externalState);
			}
			catch (Exception exception)
			{
				failure ??= ExceptionDispatchInfo.Capture(exception);
			}
		}

		return failure;
	}

	// A run a snapshot can't reach isn't covered, and neither is that it's missing.
	private static Ability.TriggerTagState TriggerTag(Ability.Snapshot ability)
	{
		return ability.TriggerTagState == Ability.TriggerTagState.AnswerLost
			? Ability.TriggerTagState.Answered
			: ability.TriggerTagState;
	}

	private static void WriteGraphs(IStateWriter writer, GrantedAbilitySnapshot ability, bool predicted)
	{
		int index = 0;

		foreach (Ability.BehaviorSnapshot behavior in ability.State.Behaviors)
		{
			if (behavior.State is GraphSnapshot graph)
			{
				writer.Open("Graphs", index);
				graph.Write(writer, predicted);
				writer.Close();
			}

			index++;
		}
	}

	private static void WriteTags(IStateWriter writer, string name, EntityTagsSnapshot tags)
	{
		writer.Open(name);
		writer.OpenSet("Base");

		foreach (Tag tag in tags.BaseTags)
		{
			writer.Write(tag.ToString(), 1);
		}

		writer.Close();
		writer.OpenSet("From effects");

		// A tag whose count came back to zero keeps its entry, which an entity that never had the tag lacks.
		foreach (KeyValuePair<Tag, int> tag in tags.ModifierTagCounts)
		{
			if (tag.Value > 0)
			{
				writer.Write(tag.Key.ToString(), tag.Value);
			}
		}

		writer.Close();
		writer.Close();
	}

	private static void WriteExact(IStateWriter writer, string name, Vector3 value)
	{
		writer.Open(name);
		writer.Write("x", value.X);
		writer.Write("y", value.Y);
		writer.Write("z", value.Z);
		writer.Close();
	}

	private static void WriteQuantized(IStateWriter writer, string name, Vector3 value)
	{
		writer.Open(name);
		writer.Write("x", Quantized(value.X));
		writer.Write("y", Quantized(value.Y));
		writer.Write("z", Quantized(value.Z));
		writer.Close();
	}

	// Adding zero turns the negative zero a small negative value rounds to into positive zero, which has other bits.
	private static double Quantized(float value)
	{
		return (Math.Round(value * 1000.0, MidpointRounding.AwayFromZero) / 1000.0) + 0.0;
	}

	// The tags the entity has, whatever gives them: a predicting client holds as a base tag one the server's entity
	// has from what the client doesn't run.
	private static void WritePredictedTags(IStateWriter writer, string name, EntityTagsSnapshot tags)
	{
		writer.OpenSet(name);

		foreach (Tag tag in tags.BaseTags)
		{
			writer.Write(tag.ToString(), 1);
		}

		foreach (KeyValuePair<Tag, int> tag in tags.ModifierTagCounts)
		{
			if (tag.Value > 0 && Array.IndexOf(tags.BaseTags, tag.Key) < 0)
			{
				writer.Write(tag.Key.ToString(), 1);
			}
		}

		writer.Close();
	}

	private static void WriteRandom(IStateWriter writer, string name, DeterministicRandom.State state)
	{
		writer.Open(name);
		writer.Write("S0", unchecked((long)state.S0));
		writer.Write("S1", unchecked((long)state.S1));
		writer.Write("S2", unchecked((long)state.S2));
		writer.Write("S3", unchecked((long)state.S3));
		writer.Close();
	}

	// Without one a custom calculator read and didn't declare, which the server can't name to a client.
	private static void WriteKeptAttributes(IStateWriter writer, ActiveEffect active, ActiveEffectSnapshot effect)
	{
		writer.OpenSet("Kept attributes");

		foreach (KeyValuePair<AttributeSnapshotKey, int> kept in effect.EffectEvaluatedData.SnapshotAttributes)
		{
			if (active.SnapshotCaptures.Contains(kept.Key.Capture))
			{
				writer.Write(kept.Key.ToString(), kept.Value);
			}
		}

		writer.Close();
	}

	private void WritePredicted(IStateWriter writer, PredictionScope scope)
	{
		writer.OpenSet("Effects");

		foreach (KeyValuePair<ActiveEffect, ActiveEffectSnapshot> entry in Effects)
		{
			if (!scope.HeardByOwner(entry.Key))
			{
				continue;
			}

			ActiveEffectSnapshot effect = entry.Value;
			EffectOwnership ownership = effect.EffectEvaluatedData.Effect.Ownership;
			writer.Open(entry.Key.EffectData.Name);
			writer.Write("Level", effect.EffectEvaluatedData.Level);
			writer.Write("Effect level", effect.EffectLevel);
			writer.Write("Stacks", effect.StackCount);
			writer.Write("Remaining ticks", scope.Ticks(effect.RemainingDuration));
			writer.Write("Executions", effect.ExecutionCount);
			writer.Write("Inhibited", effect.IsInhibited ? 1 : 0);
			writer.Write("Owner", ownership.OwnerId.Value);
			writer.Write("Source", ownership.SourceId.Value);
			writer.Write("Handovers", effect.Handovers);

			if (entry.Key.EffectData.PeriodicData.HasValue)
			{
				writer.Write("Next execution", scope.Ticks(effect.NextPeriodicTick - effect.InternalTime));
			}

			writer.OpenSet("Set by caller");

			foreach (KeyValuePair<Tag, float> value in effect.EffectDataTags)
			{
				writer.Write(value.Key.ToString(), value.Value);
			}

			writer.Close();
			writer.OpenSet("Kept set by caller");

			foreach (KeyValuePair<Tag, float> value in effect.EffectEvaluatedData.SnapshotSetByCallers)
			{
				writer.Write(value.Key.ToString(), value.Value);
			}

			writer.Close();
			WriteKeptAttributes(writer, entry.Key, effect);
			writer.Close();
		}

		writer.Close();
		writer.OpenSet("Abilities");

		foreach (GrantedAbilitySnapshot ability in Abilities.Abilities)
		{
			if (!scope.Lists(ability.Ability))
			{
				continue;
			}

			writer.Open(ability.Ability.AbilityData.Name);
			writer.Write("Level", ability.State.Level);
			writer.Write("Inhibited", ability.State.IsInhibited ? 1 : 0);
			writer.Write("Permanent", Array.Exists(ability.GrantSources, x => x is PermanentGrantSource) ? 1 : 0);

			if (ability.Ability.IsPredictable())
			{
				bool waits = ability.Ability.FollowsTag
					&& ability.State.TriggerTagState == Ability.TriggerTagState.Appeared;
				writer.Write("Instances", ability.State.ActiveInstances.Length);
				writer.Write("Waits for its tag", waits ? 1 : 0);
				WriteGraphs(writer, ability, predicted: true);
			}

			writer.Close();
		}

		writer.Close();

		// Only the server draws from the other sequence.
		if (Random is DeterministicRandom.Snapshot random)
		{
			WriteRandom(writer, "Random", random.State);
		}
	}
}
