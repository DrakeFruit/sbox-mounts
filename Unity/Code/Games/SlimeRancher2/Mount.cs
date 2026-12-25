namespace Unity.SR2;

public sealed class Mount : GameMount
{
	public override string Ident => "slimerancher2";
	public override string Title => "Slime Rancher 2";
	public override long? SteamAppId => 1657630;
	protected override string DataFolder => "SlimeRancher2_Data";

	uint? solidLayers;

	internal override bool IsPassable( SceneNode node )
	{
		// Trigger, UI, interaction and trace-only layers are not physical shapes.
		solidLayers ??= Data.CollisionMask( "Player", "Actor", "ActorStatic" );
		return (solidLayers.Value & (1u << node.Layer)) == 0;
	}

	internal override bool IsHidden( int layer ) => layer is 2 or 6 or 12 or 14 or 16 or 17 or 22 or 23 or 24 or 25 or 26;

	internal override IEnumerable<string> BundleFiles( BaseFileSystem files )
	{
		solidLayers = null;
		var folder = $"{DataFolder}/StreamingAssets/aa/StandaloneWindows64";
		foreach ( var name in files.FindFile( folder, "*.bundle" ).Order( StringComparer.OrdinalIgnoreCase ) )
		{
			if ( !IsAssetBundle( name ) ) continue;
			foreach ( var file in Data.AddBundle( files, $"{folder}/{name}" ) )
				yield return file;
		}
	}

	static bool IsAssetBundle( string name ) =>
		!name.StartsWith( "fullarticons_", StringComparison.OrdinalIgnoreCase ) &&
		!name.StartsWith( "tutorials_", StringComparison.OrdinalIgnoreCase ) &&
		!name.StartsWith( "music_assets_", StringComparison.OrdinalIgnoreCase ) &&
		!name.StartsWith( "sfx_assets_", StringComparison.OrdinalIgnoreCase ) &&
		!name.StartsWith( "fonts(", StringComparison.OrdinalIgnoreCase ) &&
		!name.StartsWith( "localization-", StringComparison.OrdinalIgnoreCase ) &&
		!name.StartsWith( "shop_assets_", StringComparison.OrdinalIgnoreCase ) &&
		!name.Contains( "_scenes_", StringComparison.OrdinalIgnoreCase );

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

		// SR2 stores most albedo, normal and mask maps in shader-specific properties
		// rather than the legacy Unity Standard shader slots.
		bool hasColor = FindTexture( data, out var color, "_BaseColorMap", "_UnlitColorMap", "_Albedo", "_BaseTexture", "_Diffuse", "_FaceAtlas", "_PrimaryTex", "_MainTexture", "_MainTex", "_BaseMap" );
		if ( hasColor )
		{
			if ( color is not ("_MainTex" or "_BaseMap") )
			{
				material.SetTexture( this, "g_tColor", data, color );
				material.SetTransform( data, color );
			}
		}
		else if ( data.Colors.TryGetValue( "_MiddleColor", out var slimeColor ) )
		{
			// The game's slime and plort shaders blend their top/middle/bottom colors procedurally.
			material.Set( "g_vMainColor", slimeColor.ToLinear() );
		}

		// SR2 custom shaders store their tint in _Color and leave HDRP's _BaseColor white.
		if ( data.Colors.TryGetValue( "_Color", out var tint ) && data.Colors.ContainsKey( "_BaseColor" ) )
			material.Set( "g_vMainColor", tint.ToLinear() );

		if ( FindTexture( data, out var normal, "_NormalMap", "_BumpMap", "_Normal", "_Normal1", "_normal", "_CrystalNormalMap" )
			&& material.SetTexture( this, "g_tNormal", data, normal ) )
			material.Set( "g_flNormalStrength", data.Float( "_NormalScale", data.Float( "_BumpScale", 1 ) ) );

		if ( FindTexture( data, out var gloss, "_MetallicGlossMap", "_SpecGlossMap", "_MaskMap" ) )
		{
			if ( gloss == "_SpecGlossMap" ) material.Set( "g_flMetalness", 0f );
			if ( material.SetTexture( this, "g_tGlossMap", data, gloss ) )
				material.Set( "g_bUseGlossMap", true );
		}

		if ( FindTexture( data, out var occlusion, "_OcclusionMap", "_MaskMap" )
			&& material.SetTexture( this, "g_tOcclusionMap", data, occlusion ) )
			material.Set( "g_flOcclusionStrength", data.Float( "_OcclusionStrength", 1 ) );

		if ( data.Float( "_DoubleSided" ) != 0 || data.Float( "_DoubleSidedEnable" ) != 0
			|| data.Keywords.Contains( "_DOUBLESIDED_ON" ) )
			material.SetFeature( "F_RENDER_BACKFACES", 1 );

		return material;
	}

	static bool FindTexture( MaterialData data, out string slot, params string[] candidates )
	{
		foreach ( var candidate in candidates )
		{
			if ( data.Textures.TryGetValue( candidate, out var texture ) && !texture.Texture.IsNull )
			{
				slot = candidate;
				return true;
			}
		}
		slot = null;
		return false;
	}

	internal override bool IsMap( string scene ) => false;
}
