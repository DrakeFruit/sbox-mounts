namespace Unity.Rust;

public sealed class Mount : GameMount
{
	public override string Ident => "rust";
	public override string Title => "Rust";
	public override long? SteamAppId => 252490;
	protected override string DataFolder => "RustClient_Data";

	internal override IEnumerable<string> BundleFiles( BaseFileSystem files )
	{
		foreach ( var folder in new[] { "Bundles/shared", "Bundles/textures" } )
		{
			foreach ( var name in files.FindFile( folder, "*.bundle" ).Order( StringComparer.OrdinalIgnoreCase ) )
			{
				if ( name == "audio.bundle" ) continue;
				foreach ( var file in Data.AddBundle( files, $"{folder}/{name}" ) )
				{
					// Rust packs inactive prefab roots into scenes alongside the world and monuments.
					if ( name == "assetscenes.bundle" && !IsPrefabScene( file ) ) continue;
					yield return file;
				}
			}
		}
	}

	static bool IsPrefabScene( string file ) =>
		file.StartsWith( "BuildPlayer-AssetScene-prefabs", StringComparison.OrdinalIgnoreCase ) ||
		file.StartsWith( "BuildPlayer-AssetScene-props.", StringComparison.OrdinalIgnoreCase ) ||
		file.StartsWith( "BuildPlayer-AssetScene-bootstrap", StringComparison.OrdinalIgnoreCase );

	// Match CollisionMeshImportSettings.IsDedicatedCollisionModel. Leave these meshes
	// available to colliders without listing them as props in the spawn menu.
	internal override bool IsModel( string name )
	{
		var file = Path.GetFileName( name.AsSpan() );
		foreach ( var range in file.SplitAny( "._- " ) )
		{
			var part = file[range].TrimEnd( "0123456789" );
			if ( part.EndsWith( "col", StringComparison.OrdinalIgnoreCase ) ||
				part.Contains( "collision", StringComparison.OrdinalIgnoreCase ) ||
				part.Contains( "collider", StringComparison.OrdinalIgnoreCase ) ) return false;
		}
		return true;
	}

	internal override Material CreateMaterial( string path, MaterialData data )
	{
		var material = base.CreateMaterial( path, data );
		if ( !data.Texture( "_BaseColorMap" ).IsNull && data.Texture( "_MainTex" ).IsNull )
		{
			material.SetTexture( this, "g_tColor", data, "_BaseColorMap" );
			material.SetTransform( data, "_BaseColorMap" );
			if ( material.SetTexture( this, "g_tNormal", data, "_NormalMap" ) )
				material.Set( "g_flNormalStrength", data.Float( "_NormalScale", 1 ) );
			return material;
		}
		if ( !data.Textures.ContainsKey( "_MainTex" ) ) return material;

		// Rust's Standard shader selects the workflow with _MaterialType. The older specular
		// shader only declares the specular map, but a material can retain unused metal properties.
		bool specular = data.Keywords.Contains( "_MATERIALTYPE_SPECULAR_COLOR" )
			|| data.Float( "_MaterialType", data.Textures.ContainsKey( "_SpecGlossMap" ) ? 1 : 0 ) == 1;
		if ( specular ) material.Set( "g_flMetalness", 0f );
		if ( material.SetTexture( this, "g_tGlossMap", data, specular ? "_SpecGlossMap" : "_MetallicGlossMap" ) )
			material.Set( "g_bUseGlossMap", true );
		if ( material.SetTexture( this, "g_tOcclusionMap", data, "_OcclusionMap" ) )
			material.Set( "g_flOcclusionStrength", data.Float( "_OcclusionStrength", 1 ) );
		if ( data.Float( "_DoubleSided" ) != 0 ) material.SetFeature( "F_RENDER_BACKFACES", 1 );
		return material;
	}

	internal override bool IsMap( string scene ) => false;
}
