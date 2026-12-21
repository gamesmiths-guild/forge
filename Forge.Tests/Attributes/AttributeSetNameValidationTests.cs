// Copyright © Gamesmiths Guild.

using FluentAssertions;
using Gamesmiths.Forge.Attributes;
using Gamesmiths.Forge.Core;

namespace Gamesmiths.Forge.Tests.Attributes;

public sealed class AttributeSetNameValidationTests : IDisposable
{
	public AttributeSetNameValidationTests()
	{
		Validation.Enabled = true;
	}

	public void Dispose()
	{
		Validation.Enabled = false;
		GC.SuppressFinalize(this);
	}

	[Theory]
	[Trait("Initialization", null)]
	[InlineData("Vital.Stats", "Health")]
	[InlineData("Vital", "Max.Health")]
	public void A_name_with_the_key_separator_is_rejected(string name, string attribute)
	{
		Action act = () => _ = new NamedAttributeSet(name, attribute);

		act.Should().Throw<ValidationException>();
	}

	[Fact]
	[Trait("Initialization", null)]
	public void A_name_without_the_key_separator_is_accepted()
	{
		Action act = () => _ = new NamedAttributeSet("Vital", "Health");

		act.Should().NotThrow();
	}

	private sealed class NamedAttributeSet : AttributeSet
	{
		public NamedAttributeSet(string name, string attribute)
			: base(name)
		{
			InitializeAttribute(attribute, 0);
		}
	}
}
