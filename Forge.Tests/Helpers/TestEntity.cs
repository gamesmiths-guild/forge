// Copyright © Gamesmiths Guild.

using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Cues;
using Gamesmiths.Forge.Effects;
using Gamesmiths.Forge.Events;
using Gamesmiths.Forge.Statescript;
using Gamesmiths.Forge.Tags;

namespace Gamesmiths.Forge.Tests.Helpers;

public class TestEntity : IForgeEntity
{
	public TestAttributeSet PlayerAttributeSet { get; }

	public EntityAttributes Attributes { get; }

	public EntityTags Tags { get; }

	public EffectsManager EffectsManager { get; }

	public CuesManager CuesManager { get; }

	public EntityAbilities Abilities { get; }

	public EventManager Events { get; }

	public Variables SharedVariables { get; } = new Variables();

	public DeterministicRandom? Random { get; set; }

	public EntityInput? Input { get; set; }

	public IEntityMover? Mover { get; set; }

	public IEntityStateHook? StateHook { get; set; }

	public TestEntity(TagsManager tagsManager, CuesManager cuesManager)
	{
		PlayerAttributeSet = new TestAttributeSet();
		var originalTags = new TagContainer(
			tagsManager,
			[
				Tag.RequestTag(tagsManager, "enemy.undead.zombie"),
				Tag.RequestTag(tagsManager, "color.green"),
			]);

		EffectsManager = new(this, cuesManager);
		CuesManager = cuesManager;
		Attributes = new(this, PlayerAttributeSet);
		Tags = new(originalTags);
		Abilities = new(this);
		Events = new();
	}
}
