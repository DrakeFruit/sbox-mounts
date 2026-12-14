namespace Cyberpunk2077;

internal sealed record VehicleDefinition( string Id, string Title, string Entity, string TweakRecord, string Appearance = null )
{
	public string ModelPath => $"vehicles/{Id}/model";
	public string PrefabPath => $"vehicles/{Id}";
	public string AppearanceModelPath( string appearance ) =>
		appearance == Appearance ? ModelPath : $"vehicles/{Id}/appearances/{Convert.ToHexString( System.Text.Encoding.UTF8.GetBytes( appearance ) ).ToLowerInvariant()}";
}

internal static class VehicleCatalog
{
	// A property rather than a field: hotloading keeps static fields' old values, so cars added since wouldn't register
	public static IReadOnlyList<VehicleDefinition> All =>
	[
		new( "archer_hella", "Archer Hella", @"base\vehicles\standard\v_standard2_archer_hella__basic_01.ent", "Vehicle.v_standard2_archer_hella", "player_01" ),
		new( "thorton_galena", "Thorton Galena", @"base\vehicles\standard\v_standard2_thorton_galena_01__basic_01.ent", "Vehicle.v_standard2_thorton_galena", "thorton_galena__basic_player_01" ),
		new( "villefort_cortes", "Villefort Cortes", @"base\vehicles\standard\v_standard2_villefort_cortes_01__basic_01.ent", "Vehicle.v_standard2_villefort_cortes", "villefort_cortes__basic_player_01" ),
		new( "chevalier_thrax", "Chevalier Thrax", @"base\vehicles\standard\v_standard2_chevalier_thrax__basic_01.ent", "Vehicle.v_standard2_chevalier_thrax", "player_01" ),
		new( "makigai_maimai", "Makigai MaiMai", @"base\vehicles\standard\v_standard2_makigai_maimai_01_basic_01.ent", "Vehicle.v_standard2_makigai_maimai", "makigai_maimai__basic_player_01" ),
		new( "thorton_mackinaw", "Thorton Mackinaw", @"base\vehicles\standard\v_standard3_thorton_mackinaw_01__basic_01.ent", "Vehicle.v_standard3_thorton_mackinaw", "thorton_mackinaw__basic_player_01" ),
		new( "quadra_type66", "Quadra Type-66", @"base\vehicles\sport\v_sport2_quadra_type66__basic_01.ent", "Vehicle.v_sport2_quadra_type66", "quadra_type66__basic_jen_rowley" ),
		new( "mizutani_shion", "Mizutani Shion", @"base\vehicles\sport\v_sport2_mizutani_shion__basic_01.ent", "Vehicle.v_sport2_mizutani_shion", "mizutani_shion__basic_player_01" ),
		new( "rayfield_caliburn", "Rayfield Caliburn", @"base\vehicles\sport\v_sport1_rayfield_caliburn__basic_01.ent", "Vehicle.v_sport1_rayfield_caliburn", "rayfield_caliburn__basic_player_01" ),
		new( "porsche_911", "Porsche 911 Turbo", @"base\vehicles\sport\v_sport2_porsche_911turbo__basic_01.ent", "Vehicle.v_sport2_porsche_911turbo", "porsche_911turbo__basic_johnny" ),
	];

	static readonly Dictionary<string, VehicleLayout> Layouts = new( StringComparer.Ordinal );
	static readonly Dictionary<string, string[]> Appearances = new( StringComparer.Ordinal );

	public static IReadOnlyList<string> GetAppearances( string id ) => Appearances.GetValueOrDefault( id ) ?? [];
	static string LayoutKey( VehicleDefinition vehicle ) => $"{vehicle.Id}\0{vehicle.Appearance}";

	public static void Register( GameMount mount, MountContext context )
	{
		lock ( Layouts ) Layouts.Clear();
		Appearances.Clear();
		foreach ( var vehicle in All )
		{
			context.Add( ResourceType.Model, vehicle.ModelPath, new VehicleModelLoader( vehicle ) );
			try
			{
				var template = mount.OpenResource( Cyberpunk2077.Red.RedResourceRef.FromPath( vehicle.Entity ) );
				var names = template?.Objects( "appearances" ).Select( a => a.String( "name" ) ?? a.String( "appearanceName" ) )
					.Where( name => !string.IsNullOrEmpty( name ) ).Distinct( StringComparer.Ordinal ).ToArray() ?? [];
				Appearances[vehicle.Id] = names;
				foreach ( var appearance in names.Where( name => name != vehicle.Appearance ) )
					context.Add( ResourceType.Model, vehicle.AppearanceModelPath( appearance ), new VehicleModelLoader( vehicle with { Appearance = appearance } ) );
			}
			catch ( Exception e )
			{
				Log.Warning( e, $"Couldn't enumerate appearances for {vehicle.Title}" );
				Appearances[vehicle.Id] = [];
			}

			var prefab = new VehiclePrefabLoader( vehicle );
			prefab.Tags.Add( "item" );
			prefab.Tags.Add( "vehicle" );
			context.Add( ResourceType.PrefabFile, vehicle.PrefabPath, prefab );
		}
	}

	public static Model Build( GameMount mount, VehicleDefinition vehicle, string name )
	{
		var (model, layout) = VehicleModelBuilder.Build( mount, name, vehicle.Entity, vehicle.Appearance );
		lock ( Layouts ) Layouts[LayoutKey( vehicle )] = layout;
		return model;
	}

	public static VehicleLayout Layout( VehicleDefinition vehicle )
	{
		lock ( Layouts ) return Layouts.GetValueOrDefault( LayoutKey( vehicle ) );
	}
}

internal sealed class VehicleModelLoader : ResourceLoader<GameMount>
{
	readonly VehicleDefinition _vehicle;

	public VehicleModelLoader( VehicleDefinition vehicle ) => _vehicle = vehicle;

	protected override object Load()
	{
		try
		{
			return VehicleCatalog.Build( Host, _vehicle, Path );
		}
		catch ( Exception e )
		{
			Log.Warning( e, $"Couldn't build {Path}" );
			return Model.Error;
		}
	}
}

internal sealed class VehiclePrefabLoader : ResourceLoader<GameMount>
{
	readonly VehicleDefinition _vehicle;
	PrefabFile _prefab;

	public VehiclePrefabLoader( VehicleDefinition vehicle ) => _vehicle = vehicle;

	protected override object Load()
	{
		var modelPath = WeaponDefinition.MountPath( _vehicle.ModelPath, "vmdl" );
		var model = Model.Load( modelPath );
		if ( model is null || model.IsError || VehicleCatalog.Layout( _vehicle ) is not { } layout )
		{
			Log.Warning( $"Couldn't build {Path}: its model didn't build" );
			return null;
		}

		var builder = new PrefabBuilder().WithName( Path ).WithMetadata( "Title", _vehicle.Title ).WithMetadata( "PreviewModel", modelPath );
		using ( builder.Scope() )
		{
			Game.ActiveScene.Enabled = false;

			var root = VehicleFitter.Create( _vehicle.Title, model, layout, Host.GetTweakDb(), _vehicle.TweakRecord );
			if ( root is null )
			{
				Log.Warning( $"Couldn't build {Path}: the sandbox's buggy ({VehicleFitter.BuggyPrefab}) couldn't be copied" );
				return null;
			}
			var appearance = root.AddComponent<VehicleAppearance>();
			appearance.VehicleId = _vehicle.Id;
			appearance.CaptureControls();

			// From the front left and a little above
			ThumbnailFraming.Add( root, new Angles( 12, 215, 0 ) );

			const string galenaHorn = "v_car_thorton_galena_horn";
			if ( _vehicle.Id == "thorton_galena" && Host.SoundEvents.ContainsKey( galenaHorn ) )
			{
				var sounds = root.Components.GetAll( FindMode.EverythingInSelf ).FirstOrDefault( c => c.GetType().Name == "VehicleSounds" );
				var horn = sounds is null ? null : TypeLibrary.GetType( sounds.GetType() )?.GetProperty( "HornSound" );
				if ( horn is { CanWrite: true, PropertyType: var type } && type == typeof( SoundEvent ) )
				{
					horn.SetValue( sounds, null );
					root.AddComponent<VehicleHorn>().EventName = galenaHorn;
				}
			}
		}

		return _prefab = builder.Create();
	}

	protected override void Shutdown()
	{
		PrefabBuilder.Destroy( _prefab );
		_prefab = null;
		base.Shutdown();
	}
}
