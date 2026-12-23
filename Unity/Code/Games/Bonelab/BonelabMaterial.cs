namespace Unity.Bonelab;

/// <summary>Fills in s&amp;box materials for BONELAB's shaders. The key is the shader bundle's name without its hash.</summary>
internal static class BonelabMaterial
{
	public static Material Create( GameMount mount, string path, MaterialData data, string key )
	{
		if ( key == "skycubemap" ) return CreateSkyCubemap( mount, path, data );
		if ( key == "nullshader" ) return CreateNullMan( mount, path, data );
		if ( key.StartsWith( "holographicwall", StringComparison.Ordinal ) ) return CreateHoloWall( mount, path, data );

		var material = Material.Create( path, "shaders/unity/standard.shader" );

		bool Has( string keyword ) => data.Keywords.Contains( keyword );
		// LitMAS maps pack metallic (R), occlusion (G) and smoothness (B); the alpha channel is unused.
		bool litmas = key.StartsWith( "litmas", StringComparison.Ordinal );
		// Only these shaders actually declare smoothness/metallic. Other SLZ materials keep stale values in
		// those slots (for example the fuzzy grass shader), which used to make them mirror-like.
		bool pbr = litmas || key.Contains( "Universal Render Pipeline", StringComparison.Ordinal )
			|| key is "lit" or "simplelit" or "litdecalsplatter" or "litsubsurfaceparallax" or "panningnormalpbr"
				or "parallax" or "parallaxadd" or "parallaxcubemap" or "parallaxcubemapdepthfade" or "parallaxscope"
				or "slz_terrainpbr" or "m3_surface_textured";
		bool skybox = key.Contains( "sky", StringComparison.Ordinal );
		bool unlit = skybox || key.Contains( "unlit", StringComparison.Ordinal ) || key.Contains( "particles", StringComparison.Ordinal );

		bool additive = key.Contains( "additive", StringComparison.Ordinal ) || data.Float( "_DstBlend" ) == 1;
		bool translucent = additive || data.RenderQueue >= 3000 || Has( "_SURFACE_TYPE_TRANSPARENT" ) || Has( "_ALPHABLEND_ON" )
			|| Has( "_ALPHAPREMULTIPLY_ON" ) || key == "mod2x" || litmas && data.Float( "_Surface" ) != 0;

		material.Set( "g_bUnlit", unlit );
		material.SetFeature( "F_TRANSLUCENT", translucent ? 1 : 0 );
		material.SetFeature( "F_ADDITIVE", additive ? 1 : 0 );
		material.SetFeature( "F_ALPHA_TEST", !translucent && ( Has( "_ALPHATEST_ON" ) || litmas && data.Float( "_AlphaClip" ) != 0 ) ? 1 : 0 );
		// Only particles are inherently double sided. Inverted meshes such as the void sphere rely on backface culling.
		material.SetFeature( "F_RENDER_BACKFACES", key.Contains( "particle", StringComparison.Ordinal ) || data.Float( "_Cull", 2 ) == 0 ? 1 : 0 );

		var slot = data.Textures.ContainsKey( "_BaseMap" ) ? "_BaseMap" : "_MainTex";
		material.SetTexture( mount, "g_tColor", data, slot );
		material.SetTransform( data, slot );
		var color = data.Color( "_BaseColor", data.Color( "_Color", Color.White ) );
		material.Set( "g_vMainColor", color.ToLinear() );
		material.Set( "g_flAlphaTestReference", data.Float( "_Cutoff", data.Float( "_AlphaCutoff", 0.5f ) ) );
		material.Set( "g_flMetalness", pbr ? data.Float( "_Metallic" ) : 0f );
		// s&box uses roughness; BONELAB stores smoothness, so invert it. LitMAS takes smoothness from the
		// blue channel of the MAS map, so its scalar starts at full smoothness.
		material.Set( "g_flRoughness", litmas ? 0f : pbr ? 1 - data.Float( "_Smoothness", data.Float( "_Glossiness", 0.5f ) ) : 0.9f );

		if ( material.SetTexture( mount, "g_tNormal", data, "_BumpMap" ) )
			material.Set( "g_flNormalStrength", data.Float( "_BumpScale", 1 ) );
		if ( pbr && material.SetTexture( mount, "g_tGlossMap", data, "_MetallicGlossMap" ) )
		{
			material.Set( "g_bUseGlossMap", true );
			if ( litmas )
			{
				material.Set( "g_bGlossMapIsMAS", true );
				material.Set( "g_flOcclusionStrength", data.Float( "_OcclusionStrength", 1 ) );
			}
		}
		else if ( pbr && material.SetTexture( mount, "g_tOcclusionMap", data, "_OcclusionMap" ) )
			material.Set( "g_flOcclusionStrength", data.Float( "_OcclusionStrength", 1 ) );

		bool emission = Has( "_EMISSION" ) || Has( "_EMISSION_ON" ) || data.Float( "_Emission" ) != 0;
		if ( emission && !skybox )
		{
			material.SetTexture( mount, "g_tEmission", data, "_EmissionMap" );
			var emissionColor = data.Color( "_EmissionColor", Color.Black ).ToVector() * data.Float( "_Emission", 1 );
			material.Set( "g_vEmissionColor", emissionColor );
		}
		return material;
	}

	/// <summary>BONELAB's "Null Man" shader used by the Null Body: orange base texture plus the tiled triangle wire overlay.</summary>
	static Material CreateNullMan( GameMount mount, string path, MaterialData data )
	{
		var material = Material.Create( path, "shaders/bonelab/nullman.shader" );
		material.SetTexture( mount, "g_tColor", data, "_BaseMap" );
		material.SetTransform( data, "_BaseMap" );
		material.Set( "g_vMainColor", data.Color( "_BaseColor", Color.White ).ToLinear() );
		material.Set( "g_tWire", mount.LoadTexture( data.Texture( "_WireColor" ) ) ?? Texture.White );
		material.Set( "g_tHitRamp", mount.LoadTexture( data.Texture( "_HitRamp" ) ) ?? Texture.White );
		material.Set( "g_flWireScale", data.Float( "_WireScale", 3f ) );
		material.Set( "g_flWireBoost", 1.35f );
		material.Set( "g_flWireOpacity", 1f );
		material.Set( "g_flMetalness", data.Float( "_Metallic", 0.567f ) );
		material.Set( "g_flRoughness", 1f - data.Float( "_Smoothness", 0.251f ) );
		return material;
	}

	static Material CreateSkyCubemap( GameMount mount, string path, MaterialData data )
	{
		// SkyBox2D only takes materials whose shader name contains "sky".
		var material = Material.Create( path, "shaders/unity/sky.shader" );
		material.SetTexture( mount, "g_tSkyTexture", data, "_Tex" );
		// A tint of middle grey leaves the sky as it is.
		var tint = data.Color( "_Tint", new Color( 0.5f, 0.5f, 0.5f ) ).ToLinear();
		var skyColor = data.Color( "_SkyColor", Color.White ).ToLinear();
		var exposure = new Vector3( tint.x * skyColor.x, tint.y * skyColor.y, tint.z * skyColor.z ) * 4.59479f * data.Float( "_Exposure", 1 );
		material.Set( "g_vExposure", exposure );
		return material;
	}

	static Material CreateHoloWall( GameMount mount, string path, MaterialData data )
	{
		var material = Material.Create( path, "shaders/bonelab/holowall.shader" );
		material.SetFeature( "F_RENDER_BACKFACES", data.Float( "_Cull", 2 ) == 0 ? 1 : 0 );

		// These correspond to the UnityPerMaterial constants read by the compiled shader.
		material.Set( "g_vScreenColor", data.Color( "_ScreenColor", Color.White ) );
		material.Set( "g_vEmissionNoiseColor", data.Color( "_EmissionNoiseColor", new Color( 0, 0, 0, 0 ) ) );
		material.Set( "g_vBoxScale", data.Color( "_Boxscale", new Color( 1, 1, 1, 0 ) ).ToVector() );
		material.Set( "g_vPos", data.Color( "_Pos", new Color( 0, 0, 0, 0 ) ).ToVector() );
		material.Set( "g_vPos2", data.Color( "_Pos2", new Color( 0, 0, 0, 0 ) ).ToVector() );
		material.Set( "g_flNormalScale", data.Float( "_NormalScale", 1 ) );
		material.Set( "g_flNoiseScale", data.Float( "_NoiseScale", 1 ) );
		material.Set( "g_flNoiseSpeed", data.Float( "_NoiseSpeed", 0 ) );
		material.Set( "g_flThreshold", data.Float( "_Threshold", 0 ) );
		material.Set( "g_flMetallic", data.Float( "_Metallic", 0 ) );
		material.Set( "g_flSmoothness", data.Float( "_Smoothness", 0 ) );

		if ( data.Textures.TryGetValue( "_EmissionMask", out var maskSlot ) )
			material.Set( "g_vEmissionMaskST", new Vector4( maskSlot.Scale.x, maskSlot.Scale.y, maskSlot.Offset.x, maskSlot.Offset.y ) );

		var cube = mount.LoadTexture( data.Texture( "_CubeBG" ) );
		material.Set( "g_bUseCube", cube is not null );
		if ( cube is not null ) material.Set( "g_tCubeBG", cube );

		// Missing mask and noise textures default to white, as the shader properties do.
		material.Set( "g_tEmissionMask", mount.LoadTexture( data.Texture( "_EmissionMask" ) ) ?? Texture.White );
		material.Set( "g_tEmissionNoisePattern", mount.LoadTexture( data.Texture( "_EmissionNoisePattern" ) ) ?? Texture.White );
		return material;
	}
}
