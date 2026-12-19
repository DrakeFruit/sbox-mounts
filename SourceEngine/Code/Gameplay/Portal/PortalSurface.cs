using System;
using Sandbox.Rendering;

namespace Source1.Portals;

/// <summary>
/// One end of a portal pair. Draws what is beyond its linked portal into its oval, and carries the local player and
/// locally simulated props through to the linked portal with their momentum. The local frame faces out of the
/// surface: forward is the surface normal, up is the top of the oval.
/// </summary>
[Hide]
public sealed partial class PortalSurface : Component
{
	/// <summary>Portal's PORTAL_HALF_WIDTH and PORTAL_HALF_HEIGHT.</summary>
	public const float HalfWidth = 32, HalfHeight = 54;

	/// <summary>Excluded from portal views, which would otherwise draw the oval at their own clip plane.</summary>
	public const string Tag = "source1_portal";

	/// <summary>How far in front of the wall the oval is drawn.</summary>
	const float SurfaceOffset = 0.25f;

	/// <summary>C_Prop_Portal opens a portal at twice the frame time a frame, and fades its static out at once.</summary>
	const float OpenTime = 0.5f;
	const float StaticFadeTime = 1f;

	/// <summary>$PortalColorScale in models/portals/portalstaticoverlay_{1,2}.vmt.</summary>
	const float ColorScale = 4f;

	public PortalSurface Linked { get; set; }
	public bool IsSecondary { get; set; }
	public string MountName { get; set; } = "portal";

	ModelRenderer _renderer;
	CommandList[] _captures;
	TimeSince _opened;
	float _static;
	GameObject _rig;

	static Model _quad;
	static Material _material;

	bool IsLinked => Linked.IsValid() && Linked.Active;

	protected override void OnEnabled()
	{
		GameObject.Tags.Add( Tag );
		InstallCollisionRules( Scene );
		_opened = 0;
		if ( Application.IsDedicatedServer ) return;
		_renderer = GameObject.GetOrAddComponent<ModelRenderer>();
		_renderer.Model = Quad();
		_renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		_captures = [new( "Portal view" ), new( "Portal view" )];
		_levels.Add( new Level { Renderer = _renderer, Captures = _captures } );
		StartAmbientEffects();
	}

	protected override void OnDisabled()
	{
		ReleaseTravellers();
		ClearRemoteClones();
		DestroyEnvironments();
		if ( _rig.IsValid() ) _rig.Destroy();
		_rig = null;
		SetLevelCount( 0 );
		if ( _renderer.IsValid() ) _renderer.ExecuteBefore = null;
		_captures = null;
	}

	/// <summary>
	/// The other end of this portal moved: what's seen through this one turns to static, then clears,
	/// as C_Prop_Portal sets the remote portal's m_fStaticAmount.
	/// </summary>
	public void Disturb() => _static = 1;

	/// <summary>The portal was shot onto a new spot: open it again there.</summary>
	public void Reopen()
	{
		_opened = 0;
		ReleaseTravellers();
		ClearRemoteClones();
		DestroyEnvironments();
	}

	/// <summary>
	/// CProp_Portal's ambient effects: models/portals/portal{1,2}.mdl plays its idle, and portal_{1,2}_particles and
	/// portal_{1,2}_edge follow its particles_2 and particlespin attachments. The model itself isn't drawn.
	/// </summary>
	void StartAmbientEffects()
	{
		var number = IsSecondary ? 2 : 1;
		var model = Model.Load( $"mount://{MountName}/models/portals/portal{number}.mdl.vmdl" );
		if ( model is not { IsValid: true, IsError: false } ) return;

		_rig = new GameObject( GameObject, false, "Portal effects" );
		_rig.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
		_rig.NetworkMode = NetworkMode.Never;
		var renderer = _rig.AddComponent<SkinnedModelRenderer>();
		renderer.Model = model;
		renderer.CreateAttachments = true;
		renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		renderer.Tint = Color.Transparent;
		_rig.AddComponent<PropAnimation>().Sequence = "idle";
		_rig.Enabled = true;

		Attach( renderer, $"portal_{number}_particles", "particles_2" );
		Attach( renderer, $"portal_{number}_edge", "particlespin" );
	}

	void Attach( SkinnedModelRenderer renderer, string effect, string attachment )
	{
		var prefab = MountedEffects.Prefab( effect, MountName );
		var parent = renderer.GetAttachmentObject( attachment ) ?? renderer.GameObject;
		if ( !prefab.IsValid() ) return;
		var clone = prefab.Clone( new CloneConfig { Parent = parent, Transform = global::Transform.Zero, StartEnabled = false } );
		clone.NetworkMode = NetworkMode.Never;
		clone.Flags |= GameObjectFlags.NotSaved;
		// They play for as long as the portal is open.
		foreach ( var temporary in clone.GetComponentsInChildren<TemporaryEffect>( true ) ) temporary.Destroy();
		clone.Enabled = true;
	}

	static Model Quad()
	{
		if ( _quad is { IsValid: true } ) return _quad;
		_material ??= Material.Create( "source1_portal_surface", "shaders/source1/portal.shader" );
		var mesh = new Mesh( _material );
		const float w = HalfWidth, h = HalfHeight;
		// Forward is the normal, so the oval spans left (y) and up (z), drawn just off the wall.
		Vertex Corner( float u, float v ) => new( new Vector3( SurfaceOffset, (0.5f - u) * w * 2, (0.5f - v) * h * 2 ),
			Vector3.Forward, Vector3.Right, new Vector2( u, v ) );
		var corners = new[] { Corner( 0, 0 ), Corner( 1, 0 ), Corner( 1, 1 ), Corner( 0, 0 ), Corner( 1, 1 ), Corner( 0, 1 ) };
		var bounds = new BBox( new Vector3( 0, -w, -h ), new Vector3( SurfaceOffset * 2, w, h ) );
		mesh.CreateVertexBuffer( corners.Length, corners );
		mesh.Bounds = bounds;
		return _quad = Model.Builder.AddMesh( mesh ).WithViewBounds( bounds ).Create();
	}

	/// <summary>Through this portal and out of the linked one: turned half way around the portal's up axis.</summary>
	public Transform Through( Transform world )
	{
		var local = WorldTransform.ToLocal( world );
		var flip = Rotation.FromYaw( 180 );
		return Linked.WorldTransform.ToWorld( new Transform( flip * local.Position, flip * local.Rotation, local.Scale ) );
	}

	public Vector3 ThroughDirection( Vector3 direction ) =>
		Linked.WorldRotation * (Rotation.FromYaw( 180 ) * (WorldRotation.Inverse * direction));

	protected override void OnPreRender()
	{
		if ( _captures is null || !_renderer.IsValid() ) return;

		UpdateClones();

		_static = Math.Max( 0, _static - Time.Delta / StaticFadeTime );
		var camera = Scene.Camera;
		// Nested levels only show inside portal views.
		if ( camera.IsValid() && !camera.RenderExcludeTags.Has( NestedTag ) ) camera.RenderExcludeTags.Add( NestedTag );

		SetLevelCount( IsLinked ? Math.Clamp( RecursionDepth, 1, 8 ) + 1 : 1 );
		var last = _levels.Count - 1;
		var eye = camera.IsValid() ? camera.WorldTransform.WithScale( 1 ) : default;
		for ( var level = 0; level < _levels.Count; level++ )
		{
			var current = _levels[level];
			if ( level > 0 ) current.Renderer.WorldTransform = WorldTransform;
			// The deepest level has no view of its own: it's the portal's static, as when it has nothing linked.
			SetSurfaceAttributes( current.Renderer.Attributes, !IsLinked || (level == last && level > 0) ? 1f : _static );

			var commands = current.Captures[current.Index ^= 1];
			commands.Reset();
			commands.Attributes.Set( "PortalHasView", false );
			current.Renderer.ExecuteBefore = commands;

			// PortalRefract stage 0 bends what's already behind the portal while it opens.
			if ( level == 0 && _opened < OpenTime )
			{
				var behind = commands.GrabFrameTexture( "PortalRefraction" );
				commands.Attributes.Set( "PortalRefraction", behind.ColorTexture );
			}

			if ( level == last || !IsLinked || !camera.IsValid() || camera.Orthographic ) continue;
			// Seen through this portal: the viewer's eye moved through it once more for each level.
			eye = Through( eye ).WithScale( 1 );
			// Deeper levels only run when their quad is drawn in the view above, so only the outermost needs culling.
			if ( level == 0 )
			{
				if ( !camera.GetFrustum().IsInside( _renderer.Bounds, partially: true ) ) return;
				if ( Vector3.Dot( camera.WorldPosition - WorldPosition, WorldRotation.Forward ) < 0 ) return;
			}
			DrawLevelView( current, commands, camera, eye, _levels[level + 1].Tag );
		}
	}

	/// <summary>Renders the view through this portal from <paramref name="eye"/>, showing the next level's quad of this portal.</summary>
	void DrawLevelView( Level current, CommandList commands, CameraComponent camera, Transform eye, string nextTag )
	{
		if ( !current.Camera.IsValid() )
		{
			var go = new GameObject( GameObject, true, "Portal view camera" );
			go.Flags |= GameObjectFlags.NotSaved | GameObjectFlags.NotNetworked;
			current.Camera = go.AddComponent<CameraComponent>( false );
			current.Camera.IsMainCamera = false;
		}

		var view = current.Camera;
		view.WorldTransform = eye;
		view.FieldOfView = camera.FieldOfView;
		view.FovAxis = camera.FovAxis;
		view.ZNear = camera.ZNear;
		view.ZFar = camera.ZFar;
		view.RenderTags.SetFrom( camera.RenderTags );

		// The first-person camera hides its own player's body; seen through a portal, it's someone else's view.
		// Portal quads are left out but for this portal's next level down.
		var exclusions = current.Exclusions;
		exclusions.SetFrom( camera.RenderExcludeTags );
		exclusions.Remove( "viewer" );
		exclusions.Remove( NestedTag );
		exclusions.Add( Tag );
		foreach ( var tag in NestedTags )
			if ( tag != nextTag ) exclusions.Add( tag );

		// Nothing between the eye and the exit, such as the wall the exit is on, can be seen through it.
		var exitNormal = Linked.WorldRotation.Forward;
		var clip = new Plane( Linked.WorldPosition - exitNormal * 0.5f, exitNormal );
		var projection = view.CalculateObliqueMatrix( clip );

		var target = commands.GetRenderTarget( "Portal view", 1, ImageFormat.RGBA16161616F, ImageFormat.None );
		var handle = commands.DrawView( view, target, new ViewSetup
		{
			Transform = eye,
			ProjectionMatrix = projection,
			FieldOfView = camera.FieldOfView,
			ZNear = camera.ZNear,
			ZFar = camera.ZFar,
			EnablePostprocessing = false,
			EnableUI = false,
			EnableDebugOverlays = false,
			ExcludeTags = exclusions,
			ClearColor = Color.Black,
			ViewHash = HashCode.Combine( Id, nextTag )
		} );
		commands.Attributes.Set( "PortalView", target.ColorTexture );
		commands.Attributes.Set( "PortalViewport", handle.Viewport );
		commands.Attributes.Set( "PortalHasView", handle.IsValid );
	}

	void SetSurfaceAttributes( RenderAttributes attributes, float staticAmount )
	{
		attributes.Set( "PortalOpen", Math.Clamp( _opened / OpenTime, 0, 1 ) );
		// CPortalStaticProxy: an unlinked portal is all static.
		attributes.Set( "PortalStatic", staticAmount );
		attributes.Set( "PortalColorScale", ColorScale );
		attributes.Set( "PortalLeft", WorldRotation.Left );
		attributes.Set( "PortalUp", WorldRotation.Up );
		if ( PortalTexture( IsSecondary ? "portal-orange-color" : "portal-blue-color" ) is { } color ) attributes.Set( "PortalColor", color );
		if ( PortalTexture( "noise-blur-256x256" ) is { } noise ) attributes.Set( "PortalNoise", noise );
	}

	Texture PortalTexture( string name ) =>
		Sandbox.Mounting.Directory.Get( MountName ) is { IsMounted: true }
			? Texture.Load( $"mount://{MountName}/materials/models/portals/{name}.vtf.vtex" ) : null;
}
