using System.Text.Json;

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
	readonly Dictionary<string, string> spawnableBundles = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, string> spawnableTitles = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, string[]> spawnableTags = new( StringComparer.OrdinalIgnoreCase );

	internal override IEnumerable<string> BundleFiles( BaseFileSystem files )
	{
		levelBundles.Clear();
		levelExtras.Clear();
		spawnableBundles.Clear();
		spawnableTitles.Clear();
		spawnableTags.Clear();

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

		IndexSpawnables( files, root );
	}

	void IndexSpawnables( BaseFileSystem files, string root )
	{
		var bundlesByStem = files.FindFile( root, "*.bundle", true )
			.Where( relative => relative.Count( c => c == '/' ) == 1
				&& relative[..relative.IndexOf( '/' )].EndsWith( "_spawnables_assets_spawnable", StringComparison.OrdinalIgnoreCase ) )
			.GroupBy( relative => Normalize( Path.GetFileNameWithoutExtension( relative ) ), StringComparer.OrdinalIgnoreCase )
			.ToDictionary( group => group.Key, group => group.Select( relative => $"{root}/{relative}" ).ToArray(),
				StringComparer.OrdinalIgnoreCase );

		foreach ( var relative in files.FindFile( root, "*.pallet.json", true ) )
		{
			using var stream = files.OpenRead( $"{root}/{relative}" );
			using var document = JsonDocument.Parse( stream );
			if ( !document.RootElement.TryGetProperty( "objects", out var objects ) ) continue;

			foreach ( var item in objects.EnumerateObject() )
			{
				var value = item.Value;
				if ( !value.TryGetProperty( "isa", out var isa )
					|| !isa.TryGetProperty( "type", out var type )
					|| !type.GetString().StartsWith( "crate-spawnable", StringComparison.OrdinalIgnoreCase ) ) continue;
				if ( !value.TryGetProperty( "barcode", out var barcodeValue )
					|| !value.TryGetProperty( "title", out var titleValue ) ) continue;

				var barcode = barcodeValue.GetString();
				var title = titleValue.GetString();
				if ( string.IsNullOrWhiteSpace( barcode ) || string.IsNullOrWhiteSpace( title ) ) continue;

				string stem = Normalize( title );
				bundlesByStem.TryGetValue( stem, out var options );
				if ( options is null )
				{
					// A few pallet titles do not match their source bundle name.
					var shortBarcode = barcode[(barcode.LastIndexOf( '.' ) + 1)..];
					bundlesByStem.TryGetValue( Normalize( shortBarcode ), out options );
				}
				if ( options is null ) continue;

				bool core = barcode.StartsWith( "SLZ.BONELAB.CORE.", StringComparison.OrdinalIgnoreCase );
				var bundle = options.FirstOrDefault( path => path.Contains( core ? "bonelabcore_" : "bonelabcontent_", StringComparison.OrdinalIgnoreCase ) )
					?? options[0];
				spawnableBundles[barcode] = bundle;
				spawnableTitles[barcode] = title;
				spawnableTags[barcode] = value.TryGetProperty( "tags", out var tags )
					? tags.EnumerateArray().Select( tag => tag.GetString() ?? "" ).ToArray()
					: [];
			}
		}
	}

	static string Normalize( string value ) =>
		string.Concat( value.Where( char.IsLetterOrDigit ) ).ToLowerInvariant();

	internal ModelLoader ResolveSpawnable( string barcode )
	{
		if ( !spawnableBundles.TryGetValue( barcode, out var bundle ) ) return null;
		var candidates = Models().Where( model => string.Equals( model.SourceBundle, bundle, StringComparison.OrdinalIgnoreCase ) ).ToArray();
		if ( candidates.Length == 0 ) return null;

		var title = spawnableTitles.GetValueOrDefault( barcode, "" );
		var normalizedTitle = Normalize( title );
		return candidates
			.OrderByDescending( model => Normalize( model.RootName ) == normalizedTitle )
			.ThenByDescending( model => Normalize( Path.GetFileNameWithoutExtension( model.Path ) ) == normalizedTitle )
			.ThenBy( model => model.Path, StringComparer.OrdinalIgnoreCase )
			.First();
	}

	internal string ResolveSpawnableQuery( string tagFilter, string titleFilter, string tempBarcode, string fallback )
	{
		static bool EmptyFilter( string value ) => string.IsNullOrWhiteSpace( value )
			|| value.Equals( "null.empty.barcode", StringComparison.OrdinalIgnoreCase );

		if ( !string.IsNullOrWhiteSpace( tempBarcode ) && spawnableBundles.ContainsKey( tempBarcode ) )
			return tempBarcode;
		if ( EmptyFilter( tagFilter ) && EmptyFilter( titleFilter ) ) return fallback;

		var matches = spawnableBundles.Keys
			.Where( barcode => EmptyFilter( titleFilter )
				|| spawnableTitles.GetValueOrDefault( barcode, "" ).Contains( titleFilter, StringComparison.OrdinalIgnoreCase ) )
			.Where( barcode => EmptyFilter( tagFilter )
				|| spawnableTags.GetValueOrDefault( barcode, [] ).Any( tag => tag.Equals( tagFilter, StringComparison.OrdinalIgnoreCase ) ) )
			.OrderBy( barcode => barcode, StringComparer.OrdinalIgnoreCase );
		return matches.FirstOrDefault() ?? fallback;
	}

	internal string WeaponPrefabPath( ModelLoader model )
	{
		if ( string.Equals( model.Path, "mount://bonelab/models/handgun_1911.vmdl", StringComparison.OrdinalIgnoreCase ) )
			return "mount://bonelab/entities/weapons/1911.prefab";

		var definition = BonelabFirearmDatabase.All.FirstOrDefault( def =>
			string.Equals( model.Path, $"mount://bonelab/{def.ModelPath}.vmdl", StringComparison.OrdinalIgnoreCase ) );
		return definition is null ? null : $"mount://bonelab/entities/weapons/{definition.Key}.prefab";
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

	static bool HasHideOnAwake( SceneNode node ) =>
		node.Components.Any( c => c.Class == ClassId.MonoBehaviour && ScriptData.Read( c ).Name is "HideOnAwake" or "SLZ.Bonelab.HideOnAwake" );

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

	/// <summary>Maps bake their lighting, so the ambient probe they ship is black.</summary>
	internal override Vector3 MapAmbient( RenderSettingsData settings ) =>
		settings.Ambient.Length < 0.001f ? new Vector3( 0.06f, 0.065f, 0.07f ) : settings.Ambient;

	internal override float MapLightScale => 0.2f;
	internal override float MapRealtimeLightScale => 1f;

	internal override int IndexRevision => 9;

	/// <summary>BONELAB guns draw large yellow VR hint blocks with this material; never include them in models.</summary>
	internal override bool IsMarker( string material ) =>
		base.IsMarker( material ) || string.Equals( material, "mat_highlight_gun_helper", StringComparison.OrdinalIgnoreCase );

	ObjectRef handgun1911Root;
	readonly Dictionary<string, ObjectRef> firearmRoots = new( StringComparer.OrdinalIgnoreCase );

	static string ModelRoot( string modelPath ) => modelPath.StartsWith( "models/", StringComparison.OrdinalIgnoreCase ) ? modelPath[7..] : modelPath;

	static readonly HashSet<string> FirearmModelRoots = new(
		BonelabFirearmDatabase.All.Select( d => ModelRoot( d.ModelPath ) ), StringComparer.OrdinalIgnoreCase );

	internal override void OnModel( MountContext context, ObjectRef obj, string name, string parent, ModelLoader loader )
	{
		if ( string.Equals( name, "handgun_1911", StringComparison.OrdinalIgnoreCase ) )
			handgun1911Root = obj;
		if ( FirearmModelRoots.Contains( name ) )
			firearmRoots[name] = obj;
	}

	internal override void OnMapBuilt( SerializedFile[] levels, IReadOnlyDictionary<ObjectRef, GameObject> bodies )
	{
		MapLogic.Build( levels, bodies );
		BonelabCrateSpawner.Build( this, levels );
	}

	internal override void AddExtraResources( MountContext context )
	{
		if ( !handgun1911Root.IsNull )
		{
			// Split the 1911 into independently animatable parts and a fresh preview path so old
			// cached thumbnails (which still contained the yellow VR helper mesh) are regenerated.
			foreach ( var part in new[] { "body", "slide", "hammer", "trigger", "all" } )
			{
				var path = part == "all" ? "models/1911_preview" : $"models/1911_{part}";
				context.Add( ResourceType.Model, path, new Bonelab1911PartModelLoader( handgun1911Root, part ) );
			}
		}

		var world = new Bonelab1911PrefabLoader( BonelabWeaponPrefabKind.WorldModel );
		context.Add( ResourceType.PrefabFile, "entities/weapons/parts/1911_wm.prefab", world );

		var view = new Bonelab1911PrefabLoader( BonelabWeaponPrefabKind.ViewModel );
		context.Add( ResourceType.PrefabFile, "entities/weapons/parts/1911_vm.prefab", view );

		context.Add( ResourceType.Texture, BonelabWeaponIcons.Icon1911Path, new BonelabIconLoader( BonelabWeaponIcons.Icon1911Png ) );
		context.Add( ResourceType.Texture, BonelabWeaponIcons.IconRiflePath, new BonelabIconLoader( BonelabWeaponIcons.IconRiflePng ) );
		context.Add( ResourceType.Texture, BonelabWeaponIcons.IconSmgPath, new BonelabIconLoader( BonelabWeaponIcons.IconSmgPng ) );
		context.Add( ResourceType.Texture, BonelabWeaponIcons.IconShotgunPath, new BonelabIconLoader( BonelabWeaponIcons.IconShotgunPng ) );
		foreach ( var (key, png) in BonelabWeaponIcons.PerWeaponPng )
			context.Add( ResourceType.Texture, BonelabWeaponIcons.PathFor( key ), new BonelabIconLoader( png ) );

		var weapon = new Bonelab1911PrefabLoader( BonelabWeaponPrefabKind.Weapon );
		weapon.Tags.Add( "weapon" );
		context.Add( ResourceType.PrefabFile, "entities/weapons/1911.prefab", weapon );

		// The spawn menu's `thumb:` cache is keyed by prefab path (and preview model) and may hold
		// an icon rendered before the clean preview model existed (with the yellow BONELAB helper
		// blocks). Drop those entries so the icon regenerates from PreviewModel.
		ForgetSpawnThumbnail( "mount://bonelab/entities/weapons/1911.prefab",
			"mount://bonelab/models/handgun_1911.vmdl", "mount://bonelab/models/1911_preview.vmdl" );

		foreach ( var def in BonelabFirearmDatabase.All )
		{
			var rootName = ModelRoot( def.ModelPath );
			firearmRoots.TryGetValue( rootName, out var rootRef );
			if ( rootRef.IsNull )
				Log.Warning( $"[BONELAB] Could not find prefab root '{rootName}' for firearm '{def.Key}'." );

			var vmPath = $"entities/weapons/parts/{def.Key}_vm.prefab";
			context.Add( ResourceType.PrefabFile, vmPath, new BonelabFirearmPrefabLoader( def, BonelabWeaponPrefabKind.ViewModel, rootRef ) );

			var wmPath = $"entities/weapons/parts/{def.Key}_wm.prefab";
			context.Add( ResourceType.PrefabFile, wmPath, new BonelabFirearmPrefabLoader( def, BonelabWeaponPrefabKind.WorldModel, rootRef ) );

			var firearm = new BonelabFirearmPrefabLoader( def, BonelabWeaponPrefabKind.Weapon, rootRef );
			firearm.Tags.Add( "weapon" );
			var prefabPath = $"entities/weapons/{def.Key}.prefab";
			context.Add( ResourceType.PrefabFile, prefabPath, firearm );

			ForgetSpawnThumbnail( $"mount://bonelab/{prefabPath}", $"mount://bonelab/{def.ModelPath}.vmdl" );
		}
	}

	static void ForgetSpawnThumbnail( string prefabPath, params string[] previewModels )
	{
		FileSystem.Cache.Remove( $"preview/icons/{prefabPath.Md5()}.png" );
		foreach ( var preview in previewModels )
		{
			var identity = $"{prefabPath}\nprefab/{preview}/";
			FileSystem.Cache.Remove( $"preview/icons/{identity.Md5()}.png" );
		}
	}

	internal override Material CreateMaterial( string path, MaterialData data ) =>
		BonelabMaterial.Create( this, path, data, ShaderKey( data.Shader ) );

	internal override async Task<Material> CreateMaterialAsync( string path, MaterialData data )
	{
		var key = ShaderKey( data.Shader );
		if ( key.StartsWith( "holographicwall", StringComparison.Ordinal ) )
		{
			var shader = await BonelabRuntimeShader.CompileAsync( data.Shader, data );
			if ( shader is not null )
				return BonelabMaterial.CreateRuntimeHoloWall( this, path, data, shader );
			Log.Warning( $"[BONELAB] Holo shader family '{key}' failed for material '{path}'; using the standard fallback." );
		}

		return BonelabMaterial.Create( this, path, data, key );
	}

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
