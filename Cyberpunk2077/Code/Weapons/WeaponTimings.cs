namespace Cyberpunk2077;

// Deploying and reloading last as long as the weapon's own clips, which the sandbox's timers follow; a weapon without
// them (or with unreadable ones) takes the game's stated times
internal readonly record struct WeaponTimings( float Deploy, float Reload, float EmptyReload )
{
	const float DefaultDeploy = 0.5f;
	const float DefaultReload = 2;

	public static WeaponTimings Read( AnimSet arms, in WeaponStats stats, string equipClip = "equip" )
	{
		var deploy = Clip( arms, equipClip ) ?? stats.EquipDuration ?? DefaultDeploy;
		var partial = Clip( arms, "reload", "reload_01" );
		var empty = Clip( arms, "empty_reload", "empty_reload_01" );
		var reload = partial ?? empty ?? stats.ReloadDuration ?? DefaultReload;
		return new WeaponTimings( deploy, reload, empty ?? partial ?? stats.EmptyReloadDuration ?? reload );
	}

	static float? Clip( AnimSet arms, params string[] names )
	{
		foreach ( var name in names )
		{
			if ( arms?.Duration( name ) is > 0 and var duration ) return duration;
		}

		return null;
	}
}
