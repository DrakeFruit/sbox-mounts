namespace Unity.Bonelab;

public sealed class Mount : GameMount
{
	public override string Ident => "bonelab";
	public override string Title => "BONELAB";
	public override long? SteamAppId => 1592190;
	protected override string DataFolder => "BONELAB_Steam_Windows64_Data";

	const string BundlesRoot = "StreamingAssets/aa/StandaloneWindows64";

	/// <summary>Levels that are mounted as maps. Null mounts all of them.</summary>
	static readonly HashSet<string> MapFilter = null;

	readonly Dictionary<string, string> levelBundles = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, List<string>> levelExtras = new( StringComparer.OrdinalIgnoreCase );

	internal override IEnumerable<string> BundleFiles( BaseFileSystem files )
	{
		levelBundles.Clear();
		levelExtras.Clear();

		var root = $"{DataFolder}/{BundlesRoot}";

		foreach ( var name in new[] { "BONELAB_monoscripts.bundle", "BONELAB_unitybuiltinshaders.bundle" } )
		{
			if ( !files.FileExists( $"{root}/{name}" ) ) continue;
			foreach ( var file in Data.AddBundle( files, $"{root}/{name}" ) ) yield return file;
		}

		foreach ( var relative in files.FindFile( root, "*.bundle", true ).Order( StringComparer.OrdinalIgnoreCase ) )
		{
			int split = relative.IndexOf( '/' );
			if ( split <= 0 ) continue;
			var group = relative[..split];
			var rest = relative[(split + 1)..];
			if ( !Include( group, rest ) ) continue;

			var path = $"{root}/{relative}";
			var added = Data.AddBundle( files, path );
			Remember( group, rest, path );
			foreach ( var file in added ) yield return file;
		}
	}

	static bool Include( string group, string relative )
	{
		if ( group.StartsWith( "deduped_assets_", StringComparison.Ordinal ) ) return true;
		if ( !group.StartsWith( "bonelabcontent_", StringComparison.Ordinal ) && !group.StartsWith( "bonelabcore_", StringComparison.Ordinal ) ) return false;

		if ( group.EndsWith( "_spawnables_assets_spawnable", StringComparison.Ordinal ) || group.EndsWith( "_avatars_assets_avatar", StringComparison.Ordinal ) )
			return !relative.Contains( '/' );

		if ( group == "bonelabcontent_levels_scenes_level" )
			return !relative.Contains( '/' ) && Wanted( Path.GetFileNameWithoutExtension( relative ) );

		if ( group is "bonelabcontent_levels_scenes_persistentscenes" or "bonelabcontent_levels_scenes_chunkscenes" )
		{
			int slash = relative.IndexOf( '/' );
			return slash > 0 && Wanted( relative[..slash] );
		}
		return false;
	}

	static bool Wanted( string level ) => MapFilter is null || MapFilter.Contains( level );

	void Remember( string group, string rest, string path )
	{
		if ( group == "bonelabcontent_levels_scenes_level" )
		{
			levelBundles[Path.GetFileNameWithoutExtension( rest )] = path;
			return;
		}

		int slash = rest.IndexOf( '/' );
		if ( slash <= 0 ) return;
		var level = rest[..slash];
		if ( !levelExtras.TryGetValue( level, out var bundles ) ) levelExtras[level] = bundles = [];
		bundles.Add( path );
	}

	internal override IEnumerable<(string File, string Name)> ExtraMaps()
	{
		foreach ( var (level, bundle) in levelBundles )
		{
			if ( SceneFile( bundle ) is { } file ) yield return (file, level);
		}
	}

	/// <summary>The main scene serialized file of a scene bundle, without its shared assets file.</summary>
	string SceneFile( string bundle ) => Data.FilesInBundle( bundle ).FirstOrDefault( f => !f.EndsWith( "sharedAssets", StringComparison.OrdinalIgnoreCase ) );

	internal override ResourceLoader CreateMap( string name, ObjectRef asset )
	{
		var levels = new List<SerializedFile> { asset.File };
		if ( levelExtras.TryGetValue( name, out var bundles ) )
		{
			foreach ( var bundle in bundles )
				if ( SceneFile( bundle ) is { } file && Data.File( file ) is { } level )
					levels.Add( level );
		}
		return new MapLoader( [.. levels], MapTitle( name ) );
	}

	static readonly Dictionary<string, string> LevelTitles = new( StringComparer.OrdinalIgnoreCase )
	{
		["01descent"] = "Descent",
		["02bonelabhub"] = "BONELAB Hub",
		["03longrun"] = "Long Run",
		["04minedive"] = "Mine Dive",
		["05biganomaly"] = "Big Anomaly",
		["06streetpuncher"] = "Street Puncher",
		["07sprintbridge04"] = "Sprint Bridge",
		["08magmagate"] = "Magma Gate",
		["09moonbase"] = "Moon Base",
		["10monogonmotorway"] = "Monogon Motorway",
		["11pillarclimb"] = "Pillar Climb",
		["12biganomalyb"] = "Big Anomaly B",
		["13ascent"] = "Ascent",
		["14home"] = "Home",
		["15voidg114"] = "Void G114",
		["bigbonebowling"] = "Big Bone Bowling",
		["containeryard"] = "Container Yard",
		["droppit"] = "Drop Pit",
		["dungeonwarrior"] = "Dungeon Warrior",
		["fantasyarena"] = "Fantasy Arena",
		["gunrange"] = "Gun Range",
		["halfwaypark"] = "Halfway Park",
		["holochamber"] = "Holo Chamber",
		["mirror"] = "Mirror",
		["museumbasement"] = "Museum Basement",
		["neondistrictparkour"] = "Neon District Parkour",
		["neondistricttactrial"] = "Neon District Tactical Trial",
		["rooftops"] = "Rooftops",
		["tuscany"] = "Tuscany"
	};

	internal override string MapTitle( string scene ) => LevelTitles.GetValueOrDefault( scene, scene );

	internal override bool IsModelSource( string file ) =>
		file is not null && (file.Contains( "_spawnables_assets_spawnable/", StringComparison.OrdinalIgnoreCase )
			|| file.Contains( "_avatars_assets_avatar/", StringComparison.OrdinalIgnoreCase ));

	// Only layers with solid level geometry collide with the player. FeetOnly (23) ramps and NoFootBall (25) steps
	// together make stairs walkable; trackers, triggers, sockets, UI and player-only layers pass through.
	internal override bool IsPassable( SceneNode node ) => node.Layer is not (0 or 6 or 7 or 10 or 12 or 13 or 15 or 21 or 23 or 25);

	/// <summary>Authoring helpers such as navmesh blocker capsules hide themselves on Awake.</summary>
	internal override bool IsHidden( SceneNode node ) => base.IsHidden( node ) || HasHideOnAwake( node );

	internal override bool IsNavBlocker( SceneNode node ) =>
		node.Name.Contains( "NavBlocker", StringComparison.OrdinalIgnoreCase ) && HasHideOnAwake( node );

	static bool HasHideOnAwake( SceneNode node ) => HasScript( node, "HideOnAwake" );

	static bool HasScript( SceneNode node, string shortName )
	{
		foreach ( var c in node.Components )
		{
			if ( c.Class != ClassId.MonoBehaviour ) continue;
			var name = ScriptData.Read( c ).Name;
			int dot = name.LastIndexOf( '.' );
			if ( dot >= 0 ) name = name[(dot + 1)..];
			if ( name == shortName ) return true;
		}
		return false;
	}

	/// <summary>
	/// BONELAB physics trees store their bodies and joints directly in the scene. The kinematic dirt base anchors
	/// a spring-driven trunk and leaves, instead of being baked into static geometry.
	/// </summary>
	internal override bool IsMapPhysicsBody( SceneNode node )
	{
		if ( node.Body is null ) return false;
		for ( var root = node.Parent; root is not null; root = root.Parent )
		{
			if ( root.Component( ClassId.LODGroup ).IsNull ) continue;
			bool baseBody = false, springBody = false;
			foreach ( var child in root.Children )
			{
				if ( child.Body is { IsKinematic: true } ) baseBody = true;
				if ( child.DynamicBody is not null && child.Components.Any( c => c.Class == ClassId.ConfigurableJoint ) ) springBody = true;
			}
			if ( baseBody && springBody ) return true;
		}
		return false;
	}

	internal override bool IsPlayerStart( SceneNode node ) => node.Name.Trim().ToLowerInvariant() is "playermarker" or "player marker" or "info_player_start";

	internal override bool UseBakedLights => true;

	internal override bool GenerateRagdolls => true;

	/// <summary>
	/// BONELAB's humanoid enemies store one AnimatorController on the puppeted "brettEnemy@neutral" rig. A model
	/// without a controller borrows its sibling rig's controller so its humanoid clips can be retargeted to its avatar.
	/// </summary>
	internal override SceneNode FindAnimationController( SceneNode character )
	{
		for ( var ancestor = character.Parent; ancestor is not null; ancestor = ancestor.Parent )
		{
			foreach ( var sibling in ancestor.Children )
			{
				if ( sibling == character ) continue;
				var animator = sibling.Component( ClassId.Animator );
				if ( animator.IsNull ) continue;
				var (_, controller) = AnimatorData.Read( animator );
				if ( !controller.IsNull && controller.Class == ClassId.AnimatorController ) return sibling;
			}
		}
		return null;
	}

	/// <summary>Maps bake their lighting, so the ambient probe they ship is black.</summary>
	internal override Vector3 MapAmbient( RenderSettingsData settings ) =>
		settings.Ambient.Length < 0.001f ? new Vector3( 0.06f, 0.065f, 0.07f ) : settings.Ambient;

	internal override float MapLightScale => 0.2f;

	/// <summary>BONELAB's physic materials map to the closest stock s&amp;box surface for impact sounds, effects and friction.</summary>
	internal override string SurfaceName( string material ) => material?.ToLowerInvariant() switch
	{
		"static_steel" or "dynamic_gun" or "dynamic_body" => "metal",
		"static_woodfloor" or "dynamic_woodcrate" => "wood",
		"static_carpet" => "fabric",
		"static_dirt" => "dirt",
		"static_slipnslide" => "slippy_wheels",
		"dynamic_glass" => "glass",
		"dynamic_cardboardbox" => "cardboard",
		_ => "default"
	};

	internal override int IndexRevision => 7;

	internal override void OnMapBuilt( SerializedFile[] levels, IReadOnlyDictionary<ObjectRef, GameObject> bodies ) =>
		MapLogic.Build( levels, bodies );

	internal override void AddExtraResources( MountContext context )
	{
		var loader = new NullBodyNpcPrefabLoader();
		loader.Tags.Add( "npc" );
		context.Add( ResourceType.PrefabFile, "entities/npcs/nullbody.prefab", loader );
	}

	internal override Material CreateMaterial( string path, MaterialData data ) =>
		BonelabMaterial.Create( this, path, data, ShaderKey( data.Shader ) );

	/// <summary>BONELAB keeps each shader in a bundle named after it.</summary>
	string ShaderKey( ObjectRef shader )
	{
		if ( shader.IsNull ) return "";
		var source = Data.SourceOf( shader.File?.Name );
		if ( source is null ) return ShaderName( shader );
		var name = Path.GetFileNameWithoutExtension( source );
		int hash = name.LastIndexOf( '_' );
		if ( hash > 0 && name.Length - hash - 1 == 32 && name.AsSpan( hash + 1 ).IndexOfAnyExcept( "0123456789abcdefABCDEF" ) < 0 )
			name = name[..hash];
		return name;
	}
}
