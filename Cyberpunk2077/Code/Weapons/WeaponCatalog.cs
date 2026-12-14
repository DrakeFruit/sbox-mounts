namespace Cyberpunk2077;

internal static class WeaponCatalog
{
	public static IReadOnlyList<WeaponDefinition> All => WeaponTable.All;

	public static WeaponDefinition Find( string id ) => All.FirstOrDefault( w => w.Id == id );

	public static void Register( MountContext context )
	{
		foreach ( var weapon in All )
		{
			context.Add( ResourceType.Model, weapon.ViewModelPath, new WeaponModelLoader( weapon, firstPerson: true ) );
			context.Add( ResourceType.Model, weapon.WorldModelPath, new WeaponModelLoader( weapon, firstPerson: false ) );

			var prefab = new WeaponPrefabLoader( weapon );
			prefab.Tags.Add( "weapon" );
			context.Add( ResourceType.PrefabFile, weapon.PrefabPath, prefab );
		}
	}

	static readonly Dictionary<string, Dictionary<string, (float Time, string Event)[]>> Sounds = new( StringComparer.Ordinal );

	public static IReadOnlyDictionary<string, (float Time, string Event)[]> SequenceSounds( WeaponDefinition weapon )
	{
		if ( Sounds.TryGetValue( weapon.Id, out var sounds ) ) return sounds;
		if ( Sandbox.Mounting.Directory.Get( GameMount.MountIdent ) is not GameMount { IsMounted: true } mount ) return new Dictionary<string, (float, string)[]>();

		try
		{
			sounds = WeaponModelBuilder.SequenceSounds( mount, weapon );
		}
		catch ( Exception e )
		{
			Log.Warning( e, $"Couldn't read the sounds of {weapon.Title}" );
			sounds = [];
		}

		return Sounds[weapon.Id] = sounds;
	}
}

internal sealed class WeaponModelLoader( WeaponDefinition weapon, bool firstPerson ) : ResourceLoader<GameMount>
{
	protected override object Load()
	{
		try
		{
			return (firstPerson
				? WeaponModelBuilder.BuildViewModel( Host, Path, weapon )
				: WeaponModelBuilder.BuildWorldModel( Host, Path, weapon )) ?? Model.Error;
		}
		catch ( Exception e )
		{
			Log.Warning( e, $"Couldn't build {Path}" );
			return Model.Error;
		}
	}
}

internal sealed class WeaponPrefabLoader : ResourceLoader<GameMount>
{
	readonly WeaponDefinition _weapon;
	PrefabFile _prefab;

	public WeaponPrefabLoader( WeaponDefinition weapon ) => _weapon = weapon;

	protected override object Load()
	{
		var path = WeaponDefinition.MountPath( _weapon.WorldModelPath, "vmdl" );
		var model = Model.Load( path );
		var stats = Host.GetTweakDb() is { } db ? WeaponTweakStats.Read( db, _weapon ) : default;
		var arms = ReadArms();

		var builder = new PrefabBuilder().WithName( Path ).WithMetadata( "Title", _weapon.Title );

		// An error model would be the preview, and the prefab's hull
		var hasModel = model is { IsError: false };
		if ( hasModel ) builder.WithMetadata( "PreviewModel", path );

		using ( builder.Scope() )
		{
			Game.ActiveScene.Enabled = false;

			var root = new GameObject( true, _weapon.Title ) { NetworkMode = NetworkMode.Object };
			root.Tags.Add( "removable" );

			var renderer = root.AddComponent<SkinnedModelRenderer>();
			if ( hasModel ) renderer.Model = model;

			AddWeapon( root, stats, arms );

			var bounds = hasModel ? model.Bounds : BBox.FromPositionAndSize( 0, 8 );
			var hull = root.AddComponent<BoxCollider>();
			hull.Scale = bounds.Size;
			hull.Center = bounds.Center;
			root.AddComponent<Rigidbody>();

			// Side on, from the front and a little above; the barrel points right
			ThumbnailFraming.Add( root, new Angles( 12, 115, 0 ) );
		}

		return _prefab = builder.Create();
	}

	// Null if unreadable, which leaves the weapon to the game's stated times
	AnimSet ReadArms()
	{
		try
		{
			return WeaponModelBuilder.ReadArmsClips( Host, _weapon );
		}
		catch ( Exception e )
		{
			Log.Warning( e, $"Couldn't read the animations of {_weapon.Title}" );
			return null;
		}
	}

	void AddWeapon( GameObject root, in WeaponStats stats, AnimSet arms )
	{
		if ( _weapon.Kind == WeaponKind.Melee )
		{
			List<MeleeMove> light = [], heavy = [];
			if ( arms is not null )
			{
				light.AddRange( MeleeMoves.Combo( arms, stats.Attacks ?? MeleeMoves.DefaultAttacks ).Select( clip => MeleeMoves.Read( arms, clip ) ) );
				heavy.AddRange( MeleeMoves.Heavy( arms ).Select( clip => MeleeMoves.Read( arms, clip ) ) );
			}

			root.AddComponent<CyberpunkMelee>().Setup( _weapon, stats, WeaponTimings.Read( arms, stats, "melee_equip" ), light, heavy );
			return;
		}

		if ( _weapon.Kind == WeaponKind.Throwable )
		{
			root.AddComponent<CyberpunkThrowable>().Setup( _weapon, stats, WeaponTimings.Read( arms, stats, "grenade_equip" ), arms?.Duration( WeaponSequence.ThrowClip ) ?? 0 );
			return;
		}

		root.AddComponent<CyberpunkWeapon>().Setup( _weapon, stats, WeaponTimings.Read( arms, stats ) );
	}

	protected override void Shutdown()
	{
		PrefabBuilder.Destroy( _prefab );
		_prefab = null;
		base.Shutdown();
	}
}
