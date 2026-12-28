// Copyright © Gamesmiths Guild.

using System.Runtime.CompilerServices;
using Gamesmiths.Forge.Abilities;
using Gamesmiths.Forge.Effects;

namespace Gamesmiths.Forge.Core;

// What a predicting client and the server compare of an entity, its prediction checksum: what the server sends the
// entity's owner and the client can be put right on. The effects the owner hears of, the abilities the registry lists
// with the runs the owner predicts, and times in whole ticks, since an effect the client made from the server's word
// counts its time from a tick rather than from the same sums of fixed steps. Shared variables, input and outside state
// aren't sent, and the body is compared on its own, within a quantum.
internal sealed class PredictionScope(
	Func<EffectData, bool> isListed,
	Func<AbilityData, int> abilityIndex,
	int tickRate)
{
	// A time this close above a whole number of ticks is that number: a time is a sum of fixed steps with their
	// rounding errors.
	private const double TickTolerance = 1e-6;

	// Looked up once for each ability: every check asks for all of them.
	private readonly ConditionalWeakTable<Ability, object> _abilityIndices = [];

	public bool HeardByOwner(ActiveEffect effect)
	{
		return effect.Visibility != EffectVisibility.ServerOnly && isListed(effect.EffectData);
	}

	// The ability's index in the asset registry, or -1 for one it doesn't list, which each machine has by itself.
	public int IndexOf(Ability ability)
	{
		if (!_abilityIndices.TryGetValue(ability, out object? index))
		{
			index = abilityIndex(ability.AbilityData);
			_abilityIndices.Add(ability, index);
		}

		return (int)index;
	}

	public bool Lists(Ability ability)
	{
		return IndexOf(ability) >= 0;
	}

	public long Ticks(double seconds)
	{
		return (long)Math.Ceiling((seconds * tickRate) - TickTolerance);
	}
}
