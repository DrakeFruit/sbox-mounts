namespace Cyberpunk2077;

internal static class WeaponSounds
{
	static readonly List<ResourceLoader> Picked = [];

	// The weapons' events name the same action differently, and each has only some of them
	static readonly Dictionary<string, string[]> Actions = new( StringComparer.Ordinal )
	{
		["fire"] = ["fire_single", "fire", "fire_auto"],
		["dry_fire"] = ["dry_fire", "trigger"],
		["whoosh"] = ["whoosh", "whoosh_normal", "whoosh_fast"],
	};

	// A null position plays at the listener, unspatialized: in first person the weapon is too close to the camera to
	// place, and its muzzle can poke into walls
	public static void Play( string eventName, Vector3? position, float volume = 1 )
	{
		if ( Application.IsDedicatedServer || eventName is null ) return;
		if ( Sandbox.Mounting.Directory.Get( GameMount.MountIdent ) is not GameMount mount || !mount.SoundEvents.TryGetValue( eventName, out var cue ) ) return;

		Picked.Clear();
		cue.Pick( Picked );

		foreach ( var sound in Picked )
		{
			if ( SoundFile.Load( sound.Path ) is not { } file ) continue;

			var handle = Sound.PlayFile( file, volume );
			if ( !handle.IsValid() ) continue;

			if ( position is { } at ) handle.Position = at;
			else handle.ListenLocal = true;
		}
	}

	// Silent for a weapon without an event for the action
	public static void Play( WeaponDefinition weapon, string action, Vector3? position, float volume = 1 )
	{
		if ( weapon is null || Sandbox.Mounting.Directory.Get( GameMount.MountIdent ) is not GameMount mount ) return;

		foreach ( var alias in Actions.GetValueOrDefault( action ) ?? [action] )
		{
			var name = weapon.Sound( alias );
			if ( !mount.SoundEvents.ContainsKey( name ) ) continue;

			Play( name, position, volume );
			return;
		}
	}
}
