// Copyright © Gamesmiths Guild.

using System.Runtime.ExceptionServices;
using Gamesmiths.Forge.Core;
using Gamesmiths.Forge.Effects;
using Gamesmiths.Forge.Networking.Replication;
using Gamesmiths.Forge.Tags;

namespace Gamesmiths.Forge.Abilities;

/// <summary>
/// Represents a single activation/execution of an Ability.
/// Responsible for per-activation state (activation-owned tags, blocking tags).
/// </summary>
internal sealed class AbilityInstance
{
	internal enum TriggerTagLink : byte
	{
		// The trigger's tag hasn't been there since the instance runs.
		None = 0,

		// The tag is there. Where a restore took it, the next tag change ends the instance if it isn't back.
		Held = 1,

		// The tag went, which ends the instance. It may be back already.
		Lost = 2,
	}

	private readonly Ability _ability;

	private bool _isCanceled;

	private bool _isEnding;

	// What wrote the data it keeps, which a session's end leaves behind.
	private RunDataWriter? _dataWriter;

	internal bool IsActive { get; private set; } = true;

	// Whether the instance is still getting its tags. Its behavior starts after.
	internal bool IsStarting { get; private set; } = true;

	// Whether the instance is giving its tags back or was canceled as it started, still active.
	internal bool IsEnding => _isEnding || _isCanceled;

	internal TriggerTagLink TagLink { get; set; }

	internal IForgeEntity? Target { get; }

	// The id the target had as the instance began, or has got since: none for one that isn't networked.
	internal uint TargetId
	{
		get => field > 0 ? field : Target?.NetworkId.Value ?? 0;
		private init;
	}

	internal AbilityInstanceHandle Handle { get; }

	// Whether the activation came from outside the owner's own tick: from another entity, the host between ticks or
	// what the owner doesn't predict. The client predicting the owner takes such a run in from the server.
	internal bool IsFromOutside { get; }

	// The tick before the first that updates the run: the last one done as it started, or the one it started in once
	// that tick's update of its ability was over.
	internal long AfterTick { get; private set; }

	// The ability's level when the instance began.
	internal int Level { get; }

	// The tick that left the owner without the instance, or that it ended after, or null while it runs or where a
	// restore took it.
	internal long? EndedAfterTick { get; private set; }

	// Whether the client predicting the owner has the run too.
	internal bool RunsOnOwner => _ability.RunsOnOwner;

	internal uint AbilityNumber => _ability.Number;

	// The server's number for the ability, on the client predicting the owner.
	internal uint ServerAbilityNumber => _ability.ServerNumber;

	// What the instance was started with.
	internal float Magnitude { get; }

	// What its behavior was started with, or null when it has none.
	internal AbilityBehaviorContext? Context { get; set; }

	// The data in its context as it travels, once KeepData kept it, or null when it has none.
	internal RunData? Data { get; set; }

	internal AbilityInstance(Ability ability, IForgeEntity? target, float magnitude)
	{
		_ability = ability;
		Target = target;
		TargetId = target?.NetworkId.Value ?? 0;
		Handle = new AbilityInstanceHandle(this);
		IsFromOutside = ability.Owner.EffectsManager.FromOutside && !ability.Owner.Abilities.IsStartingOwnRun;
		AfterTick = ability.Owner.EffectsManager.ChangeTick;
		Level = ability.Level;
		Magnitude = magnitude;
	}

	// Keeps the activation data as it is now, once for each session, for a run the client predicting the owner has too.
	// Called before the behavior starts, which can change the data's object.
	internal void KeepData()
	{
		if (RunsOnOwner && Context is not null
			&& _ability.Owner.Abilities.DataWriter is RunDataWriter writer && writer != _dataWriter)
		{
			_dataWriter = writer;
			Data = writer.Write(Context, Data?.First);
		}
	}

	internal void BeginUpdate()
	{
		AfterTick = Math.Min(AfterTick, _ability.Owner.EffectsManager.LastTick);
	}

	// Ends the start. A cancel that came during it ends the run now, as its tags were still being given, and so does a
	// listener that threw.
	internal void TakeTags()
	{
		bool takesTags = !_isCanceled;

		try
		{
			if (takesTags)
			{
				ApplyActivationState();
			}
		}
		catch
		{
			Abort(takesTags);
			throw;
		}

		IsStarting = false;

		if (_isCanceled)
		{
			EndInstance(wasCanceled: true, takesTags);
		}
	}

	// Ends the instance as its start threw. The caller hears of that, not of what its end throws.
	internal void Abort(bool hasTags)
	{
		IsStarting = false;

		try
		{
			EndInstance(wasCanceled: true, hasTags);
		}
		catch (Exception ex)
		{
			Console.WriteLine($"Ability threw on end after its start did: {ex}");
		}
	}

	internal void End()
	{
		EndInstance(wasCanceled: false);
	}

	internal void Cancel()
	{
		if (IsStarting)
		{
			_isCanceled = true;
			return;
		}

		EndInstance(wasCanceled: true);
	}

	// An entity restore brings the instance back running. The tags it owns come back with the entity's tags.
	internal void Restore(TriggerTagLink tagLink)
	{
		IsActive = true;
		EndedAfterTick = null;
		TagLink = tagLink;
		Handle.Restore(this);
	}

	// An entity restore takes the instance away without ending it: nothing is notified, and the tags it owned go with
	// the entity's tags.
	internal void Drop()
	{
		IsActive = false;
		Handle.Free();
	}

	private void EndInstance(bool wasCanceled, bool hasTags = true)
	{
		// Losing its tags may cancel the instance again while it ends.
		if (!IsActive || _isEnding)
		{
			return;
		}

		_isEnding = true;
		EntityAbilities abilities = _ability.Owner.Abilities;
		abilities.BeginChange();
		int? outer = abilities.EnterRunChange(RunsOnOwner);

		ExceptionDispatchInfo? failure = null;

		try
		{
			if (hasTags)
			{
				RemoveActivationState(ref failure);
			}

			IsActive = false;
			EffectsManager effects = _ability.Owner.EffectsManager;
			EndedAfterTick = effects.ChangeTick;
			_ability.OnInstanceEnded(this, wasCanceled, ref failure);
		}
		finally
		{
			_isEnding = false;
			abilities.SharedRunDepth = outer;
			abilities.EndChange();
		}

		failure?.Throw();
	}

	private void ApplyActivationState()
	{
		ExceptionDispatchInfo? failure = null;

		try
		{
			// Apply activation-owned tags.
			if (_ability.AbilityData.ActivationOwnedTags is not null)
			{
				_ability.Owner.Tags.AddModifierTags(_ability.AbilityData.ActivationOwnedTags);
			}
		}
		catch (Exception exception)
		{
			failure = ExceptionDispatchInfo.Capture(exception);
		}

		try
		{
			// Block abilities with tags while this instance is active.
			TagContainer? blockTags = _ability.AbilityData.BlockAbilitiesWithTag;
			if (blockTags is not null)
			{
				_ability.Owner.Abilities.BlockedAbilityTags.AddModifierTags(blockTags);
			}
		}
		catch (Exception exception)
		{
			failure ??= ExceptionDispatchInfo.Capture(exception);
		}

		failure?.Throw();
	}

	private void RemoveActivationState(ref ExceptionDispatchInfo? failure)
	{
		try
		{
			// Remove activation-owned tags.
			if (_ability.AbilityData.ActivationOwnedTags is not null)
			{
				_ability.Owner.Tags.RemoveModifierTags(_ability.AbilityData.ActivationOwnedTags);
			}
		}
		catch (Exception exception)
		{
			failure ??= ExceptionDispatchInfo.Capture(exception);
		}

		try
		{
			// Unblock abilities with tags for this instance.
			TagContainer? blockTags = _ability.AbilityData.BlockAbilitiesWithTag;
			if (blockTags is not null)
			{
				_ability.Owner.Abilities.BlockedAbilityTags.RemoveModifierTags(blockTags);
			}
		}
		catch (Exception exception)
		{
			failure ??= ExceptionDispatchInfo.Capture(exception);
		}
	}
}
