// Copyright © Gamesmiths Guild.
namespace Gamesmiths.Forge.Abilities;

// What grants an ability on the server, as the client predicting its owner hears it: whether a permanent grant does,
// and whether what else does is inhibited, or null for nothing, first what the client has too and then what it doesn't.
internal readonly record struct ServerGrants(bool IsPermanent, bool? AreSharedInhibited, bool? AreHiddenInhibited)
{
	// Whether the ability goes once its run ends.
	public bool IsLeaving => !IsPermanent && AreSharedInhibited is null && AreHiddenInhibited is null;
}
