using Sandbox;
using Sandbox.Animation;
using System;
using System.Collections.Generic;

namespace SourceEngine2.Base;

abstract partial class GameMount
{
	// The scene loader owns the referenced world. Keep only its authored camera
	// and sky path here, so a cached SceneFile can be placed again.
	readonly Dictionary<Guid, (Vector3 Position, float Scale, string Sky)> skyCameras = new();

	protected virtual Vector3 SkyboxOrigin( MapLoader.ObjectEntry reference ) => reference.Position;

	protected virtual string ResolveMapEntity( string name ) => name;

	internal virtual void CreateMapEntities( GameObject world, IReadOnlyList<MapLoader.ObjectEntry> entities, List<MapLoader.ObjectEntry> starts )
	{
		Dictionary<string, Transform> targets = null;
		bool hasSun = false, hasGradient = false;
		SkyBox2D sky = null;
		MapLoader.ObjectEntry? cubemapFog = null, camera = null;
		string skyboxMaterial = null;
		foreach ( var entity in entities )
		{
			var type = ResolveMapEntity( entity.TypeName );
			var disabled = entity.GetValue<bool>( "startdisabled" );
			if ( disabled && type != "func_brush" ) continue;

			switch ( type )
			{
				case "env_particle_glow" or "info_particle_system" when SupportsParticles:
					if ( !entity.GetValue<bool>( "start_active" ) || entity.GetString( "effect_name" ) is not { } path ) break;
					if ( PrefabFile.Load( path ) is not { IsError: false } effect ) break;
					var instance = GameObject.Clone( effect, world.WorldTransform.ToWorld( entity.Transform ), world,
						name: string.IsNullOrEmpty( entity.TargetName ) ? null : entity.TargetName );
					if ( type == "env_particle_glow" ) ConfigureGlow( instance, entity );
					BindTargets( instance, entity );
					break;
				case "info_player_start":
					starts.Add( entity );
					break;
				case "prop_dynamic":
				case "prop_dynamic_clientside":
				case "prop_dynamic_override":
				case "prop_animated":
				case "prop_physics":
				case "func_brush":
					CreateProp( world, entity, type, disabled );
					break;
				case "env_cubemap":
				case "env_cubemap_box":
				case "env_light_probe_volume":
				case "env_combined_light_probe_volume":
					CreateProbes( world, entity );
					break;
				case "post_processing_entity":
				case "post_processing_volume":
					if ( entity.GetValue( "enabled", true ) ) CreatePostProcessVolume( world, entity );
					break;
				case "env_gradient_fog":
					hasGradient |= CreateGradientFog( world, entity );
					break;
				case "env_cubemap_fog":
					cubemapFog = entity;
					break;
				case "sky_camera":
					camera = entity;
					break;
				case "skybox_reference":
					skyboxMaterial = CreateSkybox( world, entity );
					break;
				case "env_sky":
					if ( sky is not null ) break;
					if ( entity.GetResource<Material>( "skyname" ) is not { IsError: false } material ) break;
					sky = Create( world, entity ).AddComponent<SkyBox2D>();
					sky.SkyMaterial = material;
					sky.Tint = entity.GetValue( "tint_color", Color.White );
					sky.SkyIndirectLighting = entity.GetValue( "ibl", true );
					break;
				case "env_global_light":
					if ( hasSun ) break;
					var global = Create( world, entity ).AddComponent<DirectionalLight>();
					global.LightColor = LinearColor( entity, "color" ).WithAlpha( 1 );
					global.Intensity = entity.GetValue( "lightscale", 1f );
					global.Shadows = entity.GetValue( "enableshadows", true );
					// A uniform ambient light represents the average of the two hemispheres.
					var upper = LinearColor( entity, "ambientcolor1" ) * entity.GetValue( "ambientscale1", 1f );
					var lower = LinearColor( entity, "ambientcolor2" ) * entity.GetValue( "ambientscale2", 1f );
					world.AddComponent<AmbientLight>().Color = ((upper + lower) * 0.5f).WithAlpha( 1 );
					hasSun = true;
					break;
				case "light_environment":
				case "light_directional":
					if ( !entity.GetValue( "enabled", true ) || hasSun ) break;
					var sun = Create( world, entity ).AddComponent<DirectionalLight>();
					sun.LightColor = LightColor( entity );
					sun.SkyColor = entity.GetValue( "skycolor", Color.White ) * entity.GetValue( "skyintensity", 1f );
					sun.Shadows = entity.GetValue( "castshadows", 1 ) == 1;
					sun.ShadowHardness = 0.5f;
					if ( world.Scene.Lightmap?.Textures is not null )
					{
						sun.BakeLightIndex = entity.GetValue( "bakelightindex", entity.GetValue( "bakedshadowindex", -1 ) );
						sun.MixedShadows = sun.BakeLightIndex >= 0;
						sun.IncludeStaticShadowCasters = entity.GetValue<int>( "directlight" ) == 3;
						sun.ContactShadows = !sun.IncludeStaticShadowCasters;
					}
					hasSun = true;
					break;
				case "light_barn":
					if ( entity.GetValue( "enabled", true ) && entity.GetValue( "directlight", 2 ) is 2 or 3 )
						CreateBarnLight( world, entity );
					break;
				case "light_omni":
				case "light_omni2":
				case "light_spot":
					if ( !entity.GetValue( "enabled", true ) ) break;
					// Baked-only omni lights can number in the thousands on a single map.
					if ( type == "light_omni2" && entity.GetValue( "directlight", 2 ) is 0 or 1 ) break;
					Light light;
					var range = entity.GetValue( "range", 1024f );
					if ( type == "light_spot" )
					{
						var spot = Create( world, entity ).AddComponent<SpotLight>();
						spot.ConeInner = entity.GetValue( "innerconeangle", 45f );
						spot.ConeOuter = entity.GetValue( "outerconeangle", 60f );
						spot.Radius = range;
						light = spot;
					}
					else
					{
						var point = Create( world, entity ).AddComponent<PointLight>();
						point.Radius = range;
						light = point;
					}
					light.LightColor = LightColor( entity );
					light.Shadows = entity.GetValue( "castshadows", 0 ) == 1;
					break;
			}
		}

		if ( camera is { } anchor )
			skyCameras[world.Scene.Id] = (anchor.Position, anchor.GetValue( "scale", 16f ), sky?.SkyMaterial?.ResourcePath);
		if ( cubemapFog is { } fog ) CreateCubemapFog( world, fog, entities, sky, skyboxMaterial, hasGradient );
		if ( !hasSun ) world.AddComponent<AmbientLight>().Color = Color.White;

		void BindTargets( GameObject instance, MapLoader.ObjectEntry owner )
		{
			foreach ( var point in instance.GetAllObjects( false ) )
			{
				if ( !point.Name.StartsWith( "cpoint", StringComparison.Ordinal ) || owner.GetString( point.Name ) is not { Length: > 0 } target ) continue;
				if ( targets is null )
				{
					targets = new( StringComparer.OrdinalIgnoreCase );
					foreach ( var entry in entities )
						if ( !string.IsNullOrEmpty( entry.TargetName ) ) targets.TryAdd( entry.TargetName, entry.Transform );
				}
				if ( targets.TryGetValue( target, out var transform ) ) point.WorldTransform = world.WorldTransform.ToWorld( transform );
			}
		}
	}

	static void ConfigureGlow( GameObject instance, MapLoader.ObjectEntry entity )
	{
		if ( instance.GetComponent<ParticleEffect>( true ) is not { } effect ) return;
		effect.Gradient = entity.GetValue( "colortint", Color.White );
		effect.Tint = effect.Tint.WithAlpha( entity.GetValue( "alphascale", 1f ) );
		effect.Brightness = 1 + entity.GetValue<float>( "selfillumscale" );
		foreach ( var sprite in instance.GetComponents<ParticleSpriteRenderer>( true ) )
			sprite.Scale = entity.GetValue( "scale", 1f );
	}

	string CreateSkybox( GameObject world, MapLoader.ObjectEntry reference )
	{
		var path = reference.GetString( "targetmapname" );
		if ( string.IsNullOrEmpty( path ) || SceneFile.Load( path ) is not { } scene ) return null;
		if ( !skyCameras.TryGetValue( scene.Id, out var camera ) || !float.IsFinite( camera.Scale ) || camera.Scale <= 0 ) return null;

		var go = Create( world, reference );
		go.LocalTransform = new Transform( SkyboxOrigin( reference ) - reference.Rotation * camera.Position * camera.Scale, reference.Rotation, camera.Scale );
		go.AddComponent<Skybox3D>().SkyboxScene = scene;
		return camera.Sky;
	}

	internal static void CreateSpawnPoints( GameObject world, List<MapLoader.ObjectEntry> starts )
	{
		// Some scripted starts depend on platforms that only exist in the original game.
		foreach ( var entity in starts )
		{
			var start = entity.Position;
			if ( world.Scene.Trace.Ray( start + Vector3.Up * 24, start + Vector3.Down * 16384 ).WithTag( "world" ).Run().Hit )
				Create( world, entity ).AddComponent<SpawnPoint>();
		}
	}

	static GameObject Create( GameObject world, MapLoader.ObjectEntry entity ) =>
		new( true, string.IsNullOrWhiteSpace( entity.TargetName ) ? entity.TypeName : entity.TargetName )
		{
			Parent = world,
			LocalTransform = entity.Transform
		};

	void CreateProp( GameObject world, MapLoader.ObjectEntry entity, string type, bool disabled )
	{
		var tint = entity.GetValue( "rendercolor", Color.White );
		var mode = entity.GetString( "rendermode" );
		tint = tint.WithAlpha( Math.Clamp( entity.GetValue( "renderamt", tint.a * 255f ) / 255f, 0f, 1f ) );
		var visible = !disabled && tint.a > 0 && mode is not ("10" or "kRenderNone");
		var shape = entity.GetString( "solid" );
		var useBounds = shape is "2" or "SOLID_BBOX";
		var solid = useBounds || shape is "6" or "SOLID_VPHYSICS";
		if ( type == "func_brush" )
		{
			// Brush solidity is independent of rendering. Toggle follows the enabled state.
			solid = entity.GetValue( "solidity", -1 ) switch
			{
				0 => !disabled,
				1 => false,
				2 => true,
				_ => solid
			};
		}

		if ( !visible && !solid ) return;
		if ( entity.GetResource<Model>( "model" ) is not { IsError: false } model ) return;
		if ( !visible && !useBounds && model.Physics is null ) return;

		var go = Create( world, entity );
		var skin = entity.GetString( "skin", "default" );
		if ( model.MaterialGroupCount > 0 && model.GetMaterialGroupIndex( skin ) < 0 )
			skin = model.GetMaterialGroupName( 0 );
		if ( visible && type == "prop_physics" && !entity.GetValue<bool>( "static" ) && model.Physics is not null )
		{
			var prop = go.AddComponent<Prop>();
			prop.Model = model;
			prop.Tint = tint;
			prop.MaterialGroup = skin;
			return;
		}

		go.IsStatic = true;
		go.Tags.Add( "world" );
		if ( visible )
		{
			var renderer = CreateRenderer( go, model, entity.GetString( "defaultanim" ) );
			renderer.Model = model;
			renderer.Tint = tint;
			renderer.MaterialGroup = skin;

			if ( model.Parts.Count > 0 ) ApplyBodyGroups( renderer, entity );
			if ( entity.GetValue<bool>( "disableshadows" ) ) renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		}
		if ( !solid ) return;
		if ( useBounds )
		{
			var box = go.AddComponent<BoxCollider>();
			box.Center = model.Bounds.Center;
			box.Scale = model.Bounds.Size;
			box.Static = true;
		}
		else if ( model.Physics is not null )
		{
			var collider = go.AddComponent<ModelCollider>();
			collider.Static = true;
			collider.Model = model;
		}
	}

	ModelRenderer CreateRenderer( GameObject go, Model model, string sequence )
	{
		if ( model.BoneCount > 0 && !string.IsNullOrWhiteSpace( sequence ) )
		{
			var path = $"{model.ResourcePath}/{sequence}.ag";
			if ( GetByPath( path ) is not null && Graph.Load( path ) is { IsError: false } graph )
			{
				go.IsStatic = false;
				var renderer = go.AddComponent<SkinnedModelRenderer>();
				renderer.Animation.Graph = graph;
				return renderer;
			}
		}

		return go.AddComponent<ModelRenderer>();
	}

	protected virtual void ApplyBodyGroups( ModelRenderer renderer, MapLoader.ObjectEntry entity )
	{
		// Hammer serializes the selected groups as a flat block of name = index pairs.
		var groups = entity.GetString( "bodygroups" );
		if ( string.IsNullOrWhiteSpace( groups ) ) return;

		foreach ( var line in groups.Split( ['{', '}', '\n', '\r', ','], StringSplitOptions.RemoveEmptyEntries ) )
		{
			int equals = line.IndexOf( '=' );
			if ( equals <= 0 || !int.TryParse( line.AsSpan( equals + 1 ).Trim().Trim( '"' ), out var choice ) ) continue;
			var part = renderer.Model.Parts.Get( line[..equals].Trim().Trim( '"' ) );
			if ( part is not null && (uint)choice < part.Choices.Count ) renderer.SetBodyGroup( part.Index, choice );
		}
	}

	// Approximate the barn doors with a cone covering the aperture. The authored
	// origin is on the near plane and exposure is measured 100 units beyond it.
	static void CreateBarnLight( GameObject world, MapLoader.ObjectEntry entity )
	{
		var size = entity.GetValue<Vector3>( "size_params" );
		var range = entity.GetValue( "range", 512f );
		if ( size.x <= 0 || size.y <= 0 || size.z <= 0 || range <= 0 ) return;

		float near = 1 / size.z;
		var offset = entity.GetValue<Vector2>( "shear" ) * (near / range);
		float halfWidth = offset == Vector2.Zero && entity.GetValue<float>( "shape" ) == 1
			? MathF.Max( size.x, size.y )
			: new Vector2( size.x + MathF.Abs( offset.x ), size.y + MathF.Abs( offset.y ) ).Length;
		float tangent = halfWidth * size.z;
		float outer = MathF.Atan( tangent );
		float softness = Math.Clamp( entity.GetValue( "soft_x", 0.25f ), 0, 1 );

		var go = new GameObject( false, entity.TypeName ) { Parent = world, LocalTransform = entity.Transform };
		go.LocalPosition = entity.Transform.PointToWorld( new Vector3( -near, -offset.x, -offset.y ) );
		var light = go.AddComponent<SpotLight>();
		light.ConeOuter = outer.RadianToDegree();
		light.ConeInner = MathF.Atan( tangent * (1 - softness) ).RadianToDegree();
		light.Radius = (near + range) / MathF.Cos( outer );
		light.Attenuation = 10000 / (near * near);
		light.LightColor = LightColor( entity );
		light.Intensity = MathF.Pow( (near + 100) / near, 2 );
		light.Shadows = entity.GetValue( "castshadows", 1 ) == 1;
		light.Cookie = entity.GetResource<Texture>( "lightcookie" );
		go.Enabled = true;
	}

	static void CreateProbes( GameObject world, MapLoader.ObjectEntry entity )
	{
		var cube = entity.GetResource<Texture>( "cubemaptexture" );
		var texture = entity.GetResource<Texture>( "lightprobetexture" );
		if ( cube is not { IsError: false } && texture is not { IsError: false } ) return;

		var go = Create( world, entity );
		var bounds = new BBox( entity.GetValue( "box_mins", new Vector3( -72 ) ), entity.GetValue( "box_maxs", new Vector3( 72 ) ) );
		var priority = entity.GetValue<int>( "indoor_outdoor_level" );
		if ( cube is { IsError: false } )
		{
			var probe = go.AddComponent<EnvmapProbe>( false );
			probe.Mode = EnvmapProbe.EnvmapProbeMode.CustomTexture;
			probe.Texture = cube;
			probe.Bounds = bounds;
			probe.Projection = SceneCubemap.ProjectionMode.Box;
			probe.Priority = priority;
			probe.Feathering = entity.GetValue( "cubemap_feathering", 0.25f ) * 8;
			probe.Enabled = true;
		}

		if ( texture is not { IsError: false } ) return;
		var volume = go.AddComponent<LightProbeVolume>( false );
		volume.Bounds = bounds;
		volume.Priority = priority;
		volume.Handshake = entity.GetValue<int>( "handshake" );
		volume.Texture = texture;
		volume.IndicesTexture = entity.GetResource<Texture>( "lightprobetexture_dli" );
		volume.ScalarsTexture = entity.GetResource<Texture>( "lightprobetexture_dls" );
		var offset = ProbeCells( entity, "light_probe_atlas" );
		var size = ProbeCells( entity, "light_probe_size" );
		if ( size.x > 0 && size.y > 0 && size.z > 0 )
			volume.AtlasRegion = new BBox( offset, offset + size );
		volume.Enabled = true;
	}

	static Vector3 ProbeCells( MapLoader.ObjectEntry entity, string name ) => new(
		entity.GetValue<int>( $"{name}_x" ), entity.GetValue<int>( $"{name}_y" ), entity.GetValue<int>( $"{name}_z" ) );

	static Color LinearColor( MapLoader.ObjectEntry entity, string key ) =>
		((Color32)entity.GetValue( key, Color.White )).ToColor( srgb: true );

	static Color LightColor( MapLoader.ObjectEntry entity )
	{
		var brightness = entity.GetValue( "brightness", 1f );
		if ( entity.TypeName is "light_omni2" or "light_barn" )
			brightness = MathF.Pow( 2, brightness ) * entity.GetValue( "brightnessscale", 1f );

		return (LinearColor( entity, "color" ) * brightness).WithAlpha( 1 );
	}
}
