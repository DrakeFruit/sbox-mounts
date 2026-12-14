namespace Cyberpunk2077;

// Which meshes are listed as models: props and items. Characters, vehicles and weapons are consumed directly by their
// catalogs, and the rest of the game's meshes (world sector proxies, effects, LODs, shadow and destruction variants,
// decals) aren't things anyone places.
internal static class PropFilter
{
	static readonly string[] ExcludedFolders =
	[
		@"base\worlds\", @"base\characters\", @"base\vehicles\", @"base\weapons\", @"base\fx\", @"base\lighting\",
		@"base\dependencies\", @"base\environment\terrain\", @"engine\", @"dlc\",
	];

	static readonly string[] ExcludedNames =
	[
		"_lod", "proxy", "shadow", "collision", "helper", "_dst", "destruct", @"\decals\", "_decal", @"\_src\",
	];

	// path is a normalized depot path
	public static bool IsProp( string path )
	{
		foreach ( var folder in ExcludedFolders )
		{
			if ( path.StartsWith( folder, StringComparison.Ordinal ) ) return false;
		}

		foreach ( var name in ExcludedNames )
		{
			if ( path.Contains( name, StringComparison.Ordinal ) ) return false;
		}

		return true;
	}
}
