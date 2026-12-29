// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Abilities;
using Gamesmiths.Forge.Networking;

namespace Gamesmiths.Forge.Core;

// A stretch of work done for one entity, counted in the UnpredictedDepth of each entity whose predicting client doesn't
// run it: that entity, and the one whose tick it happens in. What it does to them reaches that client from the server.
internal readonly struct UnpredictedWork
{
	private readonly EntityAbilities? _actor;

	private readonly EntityAbilities? _advancing;

	private UnpredictedWork(EntityAbilities? actor, EntityAbilities? advancing)
	{
		_actor = actor;
		_advancing = advancing;

		if (actor is not null)
		{
			actor.UnpredictedDepth++;
		}

		if (advancing is not null)
		{
			advancing.UnpredictedDepth++;
		}
	}

	// What starting an ability of the entity does. The client predicting the entity starts none from outside its ticks.
	public static UnpredictedWork EnterStart(EntityAbilities actor, Ability ability)
	{
		return Enter(actor, IsPredicted(actor, ability), actor.Owner.EffectsManager.FromOutside);
	}

	// What a run of an ability of the entity does, which the client predicting the entity does too unless the ability
	// or this part of it is the server's alone.
	public static UnpredictedWork EnterRun(EntityAbilities actor, Ability? ability, bool isServerOnly = false)
	{
		return Enter(actor, !isServerOnly && IsPredicted(actor, ability), isFromOutside: false);
	}

	// What an effect landing on the entity sets off. No client lands one from another entity's tick.
	public static UnpredictedWork EnterEffect(EntityAbilities target)
	{
		return new UnpredictedWork(null, AdvancingWithout(target, PeerId.None));
	}

	public void Exit()
	{
		if (_actor is not null)
		{
			_actor.UnpredictedDepth--;
		}

		if (_advancing is not null)
		{
			_advancing.UnpredictedDepth--;
		}
	}

	private static UnpredictedWork Enter(EntityAbilities actor, bool isPredicted, bool isFromOutside)
	{
		return new UnpredictedWork(
			actor.TracksPrediction && !isPredicted ? actor : null,
			AdvancingWithout(actor, isPredicted && !isFromOutside ? actor.Predictor : PeerId.None));
	}

	private static bool IsPredicted(EntityAbilities actor, Ability? ability)
	{
		return actor.TracksPrediction && ability?.IsPredictable() != false;
	}

	// The other entity whose tick this is, unless its client runs the work as well. One that isn't networked can be on
	// that client too, doing the same there.
	private static EntityAbilities? AdvancingWithout(EntityAbilities actor, PeerId runner)
	{
		return EntitySimulation.Advancing is EntityAbilities advancing
			&& advancing != actor
			&& advancing.TracksPrediction
			&& advancing.Predictor != runner
			&& actor.Owner.NetworkId.IsValid
				? advancing
				: null;
	}
}
