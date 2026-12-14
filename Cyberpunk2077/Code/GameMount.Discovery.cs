namespace Cyberpunk2077;

public sealed partial class GameMount
{
	void RegisterResources( MountContext context )
	{
		try
		{
			RegisterAssets( context, DepotNames.Discover( this ) );
		}
		catch ( Exception e )
		{
			Log.Warning( e, "Couldn't discover Cyberpunk 2077 resource names" );
			context.AddError( $"Couldn't discover resource names: {e.Message}" );
		}

		try
		{
			SoundCatalog.Register( this, context );
		}
		catch ( Exception e )
		{
			Log.Warning( e, "Couldn't register Cyberpunk 2077 sounds" );
			context.AddError( $"Couldn't register sounds: {e.Message}" );
		}

		WeaponCatalog.Register( context );
		VehicleCatalog.Register( this, context );
	}

	void RegisterAssets( MountContext context, DepotNames.Result names )
	{
		if ( names.Failures > 0 )
			Log.Warning( $"Couldn't read {names.Failures} files while discovering resource names, e.g. {names.FirstFailure}" );

		int models = 0, skippedMeshes = 0, materials = 0, textures = 0;
		var registered = names.Paths.Where( p => DepotNames.Extension( p ) is ".mesh" or ".mi" or ".xbm" ).Order( StringComparer.Ordinal );
		foreach ( var path in registered )
		{
			var mountPath = ResourcePath.ToMountPath( path );
			switch ( DepotNames.Extension( path ) )
			{
				case ".mesh":
					if ( !PropFilter.IsProp( path ) )
					{
						skippedMeshes++;
						break;
					}

					context.Add( ResourceType.Model, mountPath, new ModelLoader( path ) );
					models++;
					break;
				case ".mi":
					context.Add( ResourceType.Material, mountPath, new MaterialLoader( path ) );
					materials++;
					break;
				case ".xbm":
					context.Add( ResourceType.Texture, mountPath, new TextureLoader( path ) );
					textures++;
					break;
			}
		}

		Log.Info( $"Cyberpunk 2077: named {names.Paths.Count} resources; registered {models} models (not {skippedMeshes} other meshes), {materials} materials, {textures} textures" );
	}
}
