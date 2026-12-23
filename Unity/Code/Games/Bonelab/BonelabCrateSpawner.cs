namespace Unity.Bonelab;

/// <summary>Builds the spawnable content referenced by BONELAB map CrateSpawner components.</summary>
internal static class BonelabCrateSpawner
{
	public static void Build( Mount mount, SerializedFile[] levels )
	{
		int spawned = 0, missing = 0, skipped = 0;
		foreach ( var level in levels )
		{
			using var scan = level.Scan();
			foreach ( var root in SceneNode.Roots( level ) )
			foreach ( var node in root.Active() )
			foreach ( var component in node.Components )
			{
				if ( component.Class != ClassId.MonoBehaviour ) continue;
				try
				{
					var script = ScriptData.Read( component );
					if ( !IsCrateSpawner( script.Name ) ) continue;
					var data = Read( script.Fields );
					if ( data.ManualMode || (!data.UseQuery && string.IsNullOrWhiteSpace( data.Barcode )) )
					{
						skipped++;
						continue;
					}

					var barcode = data.UseQuery
						? mount.ResolveSpawnableQuery( data.QueryTag, data.QueryTitle, data.TempBarcode, data.Barcode )
						: data.Barcode;
					var source = mount.ResolveSpawnable( barcode );
					if ( source is null || Model.Load( source.Path ) is not { IsError: false } model )
					{
						missing++;
						Log.Warning( $"[BONELAB] Could not resolve CrateSpawner '{node.Name}' ({barcode})." );
						continue;
					}

					if ( !node.World.TryDecompose( out var transform ) )
					{
						missing++;
						continue;
					}

					if ( mount.WeaponPrefabPath( source ) is { } prefabPath
						&& GameObject.GetPrefab( prefabPath ) is { IsValid: true } prefab )
					{
						prefab.Clone( transform, name: SpawnName( node.Name ) );
						spawned++;
						continue;
					}

					transform.Scale /= source.Scale;
					Spawn( node.Name, transform, model );
					spawned++;
				}
				catch ( Exception e ) when ( e is InvalidDataException or IndexOutOfRangeException or ArgumentOutOfRangeException )
				{
					missing++;
					Log.Warning( $"[BONELAB] Could not read CrateSpawner on {level.Name}: {e.Message}" );
				}
			}
		}

		Log.Info( $"[BONELAB] CrateSpawners: spawned {spawned}, unresolved {missing}, skipped {skipped}." );
	}

	static bool IsCrateSpawner( string name ) =>
		name.Equals( "CrateSpawner", StringComparison.OrdinalIgnoreCase )
		|| name.EndsWith( ".CrateSpawner", StringComparison.OrdinalIgnoreCase );

	readonly record struct SpawnerData( string Barcode, string QueryTag, string QueryTitle, string TempBarcode, bool UseQuery, bool ManualMode );

	static SpawnerData Read( ObjectReader reader )
	{
		string barcode = reader.String();
		reader.Reference(); // policyData
		string queryTag = reader.String();
		string queryTitle = reader.String();
		reader.Bool(); // crateQuery.queryRan
		reader.Align();
		string tempBarcode = reader.String();
		bool useQuery = reader.Bool();
		reader.Align();
		bool manualMode = reader.Bool();
		return new( barcode, queryTag, queryTitle, tempBarcode, useQuery, manualMode );
	}

	static void Spawn( string sourceName, Transform transform, Model model )
	{
		var name = SpawnName( sourceName );
		var go = new GameObject( false, name ) { WorldTransform = transform };

		if ( model.BoneCount > 0 )
		{
			var renderer = go.AddComponent<SkinnedModelRenderer>();
			renderer.Model = model;
			renderer.UseAnimGraph = false;
			if ( model.AnimationCount > 0 )
			{
				renderer.Sequence.Name = model.GetAnimationName( 0 );
				renderer.Sequence.Looping = true;
			}
			go.AddComponent<ModelCollider>().Model = model;
			go.AddComponent<Rigidbody>();
		}
		else if ( model.Data.Health > 0 )
		{
			go.AddComponent<Prop>().Model = model;
		}
		else
		{
			go.AddComponent<ModelRenderer>().Model = model;
			go.AddComponent<ModelCollider>().Model = model;
			go.AddComponent<Rigidbody>();
		}

		go.Enabled = true;
	}

	static string SpawnName( string sourceName )
	{
		var name = sourceName;
		if ( sourceName.StartsWith( "CrateSpawner (", StringComparison.OrdinalIgnoreCase ) )
		{
			int close = sourceName.LastIndexOf( ')' );
			if ( close > "CrateSpawner (".Length )
				name = sourceName["CrateSpawner (".Length..close] + sourceName[(close + 1)..];
		}
		return name.Trim();
	}
}
