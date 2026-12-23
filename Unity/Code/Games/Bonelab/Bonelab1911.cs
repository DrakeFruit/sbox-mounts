using Sandbox.Mounting;

namespace Unity.Bonelab;

/// <summary>
/// BONELAB's 1911 pistol: a semi-automatic hitscan handgun built on the sandbox weapon stack, using the
/// mounted 1911 model and its gunshot/reload sounds.
/// </summary>
[Title( "BONELAB 1911" )]
public sealed class Bonelab1911Weapon : BaseCombatWeapon
{
	static SoundEvent shotSound;
	static SoundEvent drySound;
	static SoundEvent grabSound;
	static SoundEvent magOutSound;
	static SoundEvent magInSound;
	static SoundEvent slideReleaseSound;

	static SoundEvent Sound( float volume, params string[] names )
	{
		var files = names.Select( n => SoundFile.Load( $"mount://bonelab/sounds/{n}.vsnd" ) ).Where( f => f is not null ).ToList();
		return files.Count == 0 ? null : new SoundEvent { Volume = volume, Sounds = files };
	}

	internal static SoundEvent MagOutSound => magOutSound ??= Sound( 0.6f, "1911_magazine_remove" );
	internal static SoundEvent MagInSound => magInSound ??= Sound( 0.6f, "1911_magazine_insert" );
	internal static SoundEvent SlideReleaseSound => slideReleaseSound ??= Sound( 0.6f, "1911_slide_release" );

	static SoundEvent ShotSound => shotSound ??= Sound( 0.85f, "1911_gunshot1", "1911_gunshot2", "1911_gunshot3" );
	static SoundEvent DrySound => drySound ??= Sound( 0.6f, "1911_clicks1", "1911_clicks2", "1911_clicks3" );
	static SoundEvent GrabSound => grabSound ??= Sound( 0.5f, "1911_grab" );

	void Play( SoundEvent sound, bool firstPerson = false )
	{
		if ( sound is null || Application.IsDedicatedServer ) return;
		var handle = GameObject.PlaySound( sound );
		if ( handle.IsValid() && firstPerson && Network.IsOwner )
			handle.SpacialBlend = 0;
	}

	protected override void OnAwake()
	{
		base.OnAwake();
		if ( DisplayIcon is null )
			DisplayIcon = Texture.Load( $"mount://bonelab/{BonelabWeaponIcons.Icon1911Path}.vtex" );
	}

	protected override bool WantsPrimaryAttack() => Input.Pressed( "attack1" );

	protected override void OnEquipped()
	{
		base.OnEquipped();
		SetStandaloneVisible( false );
		Play( GrabSound, true );
	}

	protected override void OnHolstered()
	{
		base.OnHolstered();
		SetStandaloneVisible( true );
	}

	/// <summary>The weapon root carries a standalone model for when it is unheld/dropped; hide it while equipped.</summary>
	void SetStandaloneVisible( bool visible )
	{
		var standalone = GameObject.Children.FirstOrDefault( c => c.Name == "standalone_wm" );
		if ( standalone is null ) return;
		foreach ( var renderer in standalone.GetComponentsInChildren<ModelRenderer>( true ) )
			renderer.Enabled = visible;
	}

	protected override void OnShootEffects( ShotEffect shot )
	{
		base.OnShootEffects( shot );
		if ( !shot.NoEvents ) Play( ShotSound, true );
	}

	public override void DryFire()
	{
		base.DryFire();
		Play( DrySound, true );
	}

	protected override void OnReloadStarted()
	{
		base.OnReloadStarted();
		// The local first-person rig schedules reload sounds on its procedural timeline.
		if ( !ViewModel.IsValid() ) Play( MagOutSound, true );
	}

	protected override void OnReloadFinished()
	{
		base.OnReloadFinished();
		if ( !ViewModel.IsValid() )
		{
			Play( MagInSound, true );
			Play( SlideReleaseSound, true );
		}
	}

	/// <summary>Basic four-tick crosshair with a centre dot, red while empty/reloading/on cooldown.</summary>
	public override void DrawCrosshair( Painter painter, Vector2 center )
	{
		using var scope = painter.Scope();
		painter.BlendMode = BlendMode.Lighten;
		painter.Stroke = Stroke.None;
		painter.Fill = CanPrimaryAttack() ? CrosshairCanShoot : CrosshairNoShoot;

		const float gap = 3f;
		const float length = 5f;
		const float thickness = 2f;
		float half = thickness * 0.5f;
		painter.Rect( new Rect( center.x - gap - length, center.y - half, length, thickness ) );
		painter.Rect( new Rect( center.x + gap, center.y - half, length, thickness ) );
		painter.Rect( new Rect( center.x - half, center.y - gap - length, thickness, length ) );
		painter.Rect( new Rect( center.x - half, center.y + gap, thickness, length ) );
		painter.Circle( center, 1.25f );
	}
}

/// <summary>Loads a mounted BONELAB weapon model into a renderer and optional model collider.</summary>
public sealed class BonelabWeaponLoader : Component
{
	[Property] public string BoundMount { get; set; } = "bonelab";
	[Property] public string ModelPath { get; set; } = "models/handgun_1911";
	[Property] public SkinnedModelRenderer Renderer { get; set; }
	[Property] public ModelCollider Collider { get; set; }
	/// <summary>False for the standalone world model on a weapon root, whose visibility is owned by equip/holster.</summary>
	[Property] public bool EnableRenderer { get; set; } = true;

	protected override void OnAwake() => LoadModel();

	async void LoadModel()
	{
		if ( string.IsNullOrEmpty( ModelPath ) ) return;
		if ( !Renderer.IsValid() && !Collider.IsValid() ) return;
		try
		{
			var model = await Model.LoadAsync( $"mount://{BoundMount}/{ModelPath}.vmdl" );
			if ( !IsValid || model is null || !model.IsValid() ) return;
			if ( Renderer.IsValid() )
			{
				Renderer.Model = model;
				if ( EnableRenderer ) Renderer.Enabled = true;
			}
			if ( Collider.IsValid() )
				Collider.Model = model;
		}
		catch ( Exception e )
		{
			Log.Warning( $"[BONELAB] Could not load weapon model {ModelPath}: {e.Message}" );
		}
	}
}

/// <summary>Builds one named subset (body, slide, hammer, trigger or full preview) of the original 1911 prefab.</summary>
internal sealed class Bonelab1911PartModelLoader( ObjectRef root, string part ) : ResourceLoader<GameMount>
{
	protected override object Load()
	{
		var source = new ModelSource( Host, SceneNode.Read( root ), ResourceIndex.Kind.Model );
		if ( part != "all" )
			source.Parts.RemoveAll( p => !Belongs( p.Node, part ) );

		var scale = source.Scale;
		return new PropBuilder( Host, source ).Build( Path, System.Numerics.Matrix4x4.CreateScale( scale.x, scale.y, scale.z ), 0 );
	}

	static bool Belongs( SceneNode node, string part )
	{
		var name = node.Name;
		bool slide = name.Equals( "Art", StringComparison.OrdinalIgnoreCase ) || name.Contains( "polySurface1", StringComparison.OrdinalIgnoreCase );
		bool hammer = name.Contains( "hammer", StringComparison.OrdinalIgnoreCase );
		bool trigger = name.Contains( "trigger", StringComparison.OrdinalIgnoreCase );
		return part switch
		{
			"slide" => slide,
			"hammer" => hammer,
			"trigger" => trigger,
			"body" => !slide && !hammer && !trigger,
			_ => true
		};
	}
}

/// <summary>
/// Shared math for seating a BONELAB weapon model in s&amp;box's first-person animation rig.
/// </summary>
public static class BonelabFirstPersonGrip
{
	public const float Scale = 39.37f;
	public const float HandScale = 1.3f;

	/// <summary>
	/// BONELAB hand-local coordinates are reflected into sbox hand_R space (Unity is left-handed;
	/// sbox hand_R has X=fingers, Y=index side, Z=normal) and scaled for the larger sbox hand mesh.
	/// </summary>
	public static Vector3 RightHandle( float x, float y, float z ) => new Vector3( x, -z, -y ) * (Scale * HandScale);

	/// <summary>Rotation of the sbox hand_R bone in a weapon grip point's local frame.</summary>
	public static readonly Rotation GripHandRotation = new Rotation( 0.5f, 0.5f, -0.5f, 0.5f ).Normal;

	/// <summary>
	/// Builds the gun-to-hand_R transform from the weapon's grip point (gun local), the reflected
	/// right-hand handle position (hand local) and a per-weapon alignment rotation around the grip.
	/// </summary>
	public static Transform GunInHand( Transform gripPoint, Vector3 rightHandle, Rotation gripAlignment )
	{
		var gripInHand = new Transform( rightHandle, GripHandRotation.Inverse );
		var unaligned = gripInHand.ToWorld( gripPoint.ToLocal( Transform.Zero ) );
		// Rotate around the grip point so the gun stays seated in the palm.
		var pivot = gripPoint.Position;
		var movedOrigin = pivot - gripAlignment * pivot;
		return new Transform( unaligned.PointToWorld( movedOrigin ), unaligned.Rotation * gripAlignment );
	}
}

/// <summary>
/// Runs s&amp;box's authored first-person hand animation graph without drawing the arms mesh, so any
/// BONELAB weapon parented to the animated hand_R bone keeps the authored sway, recoil and reload
/// motion without per-gun hand retargeting.
/// </summary>
public sealed class BonelabHiddenFirstPersonArms : Component
{
	[Property] public SkinnedModelRenderer Renderer { get; set; }
	[Property] public string ArmsModel { get; set; } = "weapons/shared/first_person/v_first_person_arms_human.vmdl";
	[Property] public string GraphPath { get; set; } = "weapons/colt1911/animations/colt1911.ag";

	public bool Ready { get; private set; }

	protected override void OnAwake() => Setup();

	/// <summary>Loads the hidden arms rig and authored graph. Idempotent and safe to call from weapon hooks.</summary>
	public bool Setup()
	{
		if ( Ready ) return true;
		if ( !Renderer.IsValid() ) return false;

		var model = Model.Load( ArmsModel );
		if ( model is null || !model.IsValid() )
		{
			Log.Warning( $"[BONELAB] Could not load hidden first-person arms model {ArmsModel}." );
			return false;
		}

		var useGraph = !string.IsNullOrEmpty( GraphPath );
		Sandbox.Animation.Graph graph = null;
		if ( useGraph )
		{
			graph = Sandbox.Animation.Graph.Load( GraphPath );
			if ( graph is null || !graph.IsValid() )
			{
				Log.Warning( $"[BONELAB] Could not load authored first-person animation graph {GraphPath}." );
				return false;
			}
		}

		Renderer.Model = model;
		Renderer.UseAnimGraph = graph is not null;
		Renderer.CreateBoneObjects = true;
		Renderer.Enabled = true;
		// Keep ticking for animation, but take the arms off every draw layer.
		Renderer.RenderOptions.Game = false;
		Renderer.RenderOptions.Overlay = false;
		Renderer.RenderOptions.Bloom = false;
		Renderer.RenderOptions.AfterUI = false;
		Renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		if ( graph is not null ) Renderer.Animation.Graph = graph;
		Ready = true;
		return true;
	}

	/// <summary>Parents the gun to the animated hand_R bone at the supplied gun-in-hand transform.</summary>
	public bool AttachGun( GameObject gunRoot, Transform gunInHand )
	{
		if ( !Setup() || !gunRoot.IsValid() ) return false;
		var hand = Renderer.GetBoneObject( "hand_R" );
		if ( !hand.IsValid() ) return false;
		gunRoot.Parent = hand;
		gunRoot.LocalTransform = gunInHand;
		return true;
	}
}

/// <summary>Constants decoded from the BONELAB 1911 prefab: grips, hand poses and the original 1911 slide clips.</summary>
internal static class Bonelab1911Data
{
	public const float Scale = BonelabFirstPersonGrip.Scale;

	static Vector3 Pos( float x, float y, float z ) => new Vector3( z, -x, y ) * Scale;
	static Rotation Rot( float x, float y, float z, float w ) => new Rotation( -z, x, -y, w ).Normal;
	static Transform Tx( float px, float py, float pz, float qx, float qy, float qz, float qw ) => new( Pos( px, py, pz ), Rot( qx, qy, qz, qw ) );

	public static readonly Vector3 Muzzle = new( 4.26f, 0f, 0.35f );
	public static readonly Vector3 Eject = new( -1.106f, 0f, 0.319f );

	// Eder22_gripPoint from the 1911 prefab.
	public static readonly Transform GripPoint = Tx( 0f, -0.0572f, -0.0485f, -0.7071068f, 0f, 0f, 0.7071068f );

	// Slide part offset in gun model space. Original 1911 clips animate lowPoly_grp/polySurface1.x.
	public static float SlidePullX( float s )
	{
		s = Math.Clamp( s, 0f, 1f );
		return 0.0133f - 0.1175f * s + 0.0783f * s * s * s;
	}

	public static float SlideReturnX( float s ) => -0.0259f + 0.0392f * Math.Clamp( s, 0f, 1f );
	public const float SlideLockedX = -0.0242f;

	public static float SlideOffset( float x ) => ( x - 0.0133f ) * Scale;

	// SlideFireCurve (0 -> 1, fast start) and SlideReturnCurve (delayed return) from deduped_assets_curvedata.
	public static float FireCurve( float u )
	{
		u = Math.Clamp( u, 0f, 1f );
		float m0 = 2.9380615f, m1 = 0.12257514f;
		float u2 = u * u, u3 = u2 * u;
		return ( u3 - 2f * u2 + u ) * m0 + ( -2f * u3 + 3f * u2 ) + ( u3 - u2 ) * m1;
	}

	public static float ReturnCurve( float u )
	{
		u = Math.Clamp( u, 0f, 1f );
		const float t0 = 0.0007209778f, t1 = 0.6f;
		if ( u <= t0 ) return 0f;
		if ( u >= t1 ) return 1f;
		float dt = t1 - t0;
		float t = ( u - t0 ) / dt;
		float m0 = 1.6686717f * dt;
		float m1 = 1.3947583f * dt;
		float t2 = t * t, t3 = t2 * t;
		return ( t3 - 2f * t2 + t ) * m0 + ( -2f * t3 + 3f * t2 ) + ( t3 - t2 ) * m1;
	}

	// Right-hand handle of BONELAB's Glock pose[0] (meters), reflected for sbox hand_R space.
	public static readonly Vector3 RightHandlePos = BonelabFirstPersonGrip.RightHandle( 0.056159183f, 0.034200344f, -0.02258204f );

	/// <summary>
	/// Removes the ~9 deg upward pitch and ~11 deg roll the BONELAB Glock hand-pose handle gives the
	/// 1911, so the barrel and sights line up with the authored s&amp;box 1911 first-person arm pose.
	/// </summary>
	public static readonly Rotation GripAlignment = new Rotation( 0.10052f, 0.07755f, 0.01957f, 0.99172f ).Normal;

	/// <summary>Gun model transform relative to the animated right hand_R bone from the BONELAB grip.</summary>
	public static readonly Transform GunInHand = BonelabFirstPersonGrip.GunInHand( GripPoint, RightHandlePos, GripAlignment );
}

/// <summary>
/// Runs s&amp;box's authored 1911 first-person arm animation graph on a hidden rig (the arms mesh is not
/// drawn), seats the BONELAB 1911 on its animated right hand using BONELAB's grip data, and drives the
/// original BONELAB 1911 slide/magazine parts with the real SlidePull / SlideReturn / SlideLocked timings.
/// </summary>
public sealed class BonelabWeaponViewModel : BaseWeaponModel
{
	[Property] public BonelabHiddenFirstPersonArms HiddenArms { get; set; }
	[Property] public GameObject GunRoot { get; set; }
	[Property] public GameObject SlidePart { get; set; }
	[Property] public GameObject MagazinePart { get; set; }
	[Property] public Vector3 GunLocalPosition { get; set; } = new( 9f, -3f, -1f );
	[Property] public Rotation GunLocalRotation { get; set; } = Rotation.Identity;
	[Property] public Vector3 MagazinePosition { get; set; } = new( -1.85f, 0f, -2.6f );
	[Property] public float MagazineYaw { get; set; } = 90f;
	[Property] public float MagazineTilt { get; set; } = 12f;

	Bonelab1911Weapon weapon;

	float fireStart = -100f;
	int fireStage; // 0 retract, 1 extend
	bool slideLocked;
	float slideReleaseStart = -100f;
	const float SlideReleaseDuration = 0.10f;

	float reloadStart = -100f;
	float reloadDuration = 1.4f;
	bool reloading;
	bool reloadWasEmpty;
	bool magOutPlayed, magInPlayed, slideReleasePlayed;
	float lastReloadPhase;

	static SoundEvent reloadMagOut, reloadMagIn, reloadSlideRelease;
	static SoundEvent LoadSound( string name, float volume = 0.6f )
	{
		var file = SoundFile.Load( $"mount://bonelab/sounds/{name}.vsnd" );
		return file is null ? null : new SoundEvent { Volume = volume, Sounds = [file] };
	}
	static SoundEvent ReloadMagOut => reloadMagOut ??= LoadSound( "1911_magazine_remove" );
	static SoundEvent ReloadMagIn => reloadMagIn ??= LoadSound( "1911_magazine_insert" );
	static SoundEvent ReloadSlideRelease => reloadSlideRelease ??= LoadSound( "1911_slide_release" );

	void PlayReloadSound( SoundEvent sound )
	{
		if ( sound is null || Application.IsDedicatedServer ) return;
		var handle = GameObject.PlaySound( sound );
		if ( handle.IsValid() ) handle.SpacialBlend = 0;
	}

	Transform MagInserted => new( MagazinePosition, Rotation.FromAxis( Vector3.Up, MagazineYaw ) * Rotation.FromAxis( Vector3.Left, MagazineTilt ) );
	Vector3 MagDropDirection => new Vector3( -0.32f, 0f, -1f ).Normal;
	const float MagDropDistance = 1.8f;

	float FireDuration => weapon is not null && weapon.PrimaryDelay > 0f ? weapon.PrimaryDelay : 60f / 1200f;

	protected override void OnAwake()
	{
		base.OnAwake();
		weapon = GetComponentInParent<Bonelab1911Weapon>();
		HiddenArms?.Setup();
		if ( MagazinePart.IsValid() )
			MagazinePart.LocalTransform = MagInserted;
	}

	bool gunAttached;

	public override void OnDeploy()
	{
		base.OnDeploy();
		if ( Renderer?.Animation.Graph is not null )
			Renderer.Animation.Parameters.TrySet( "b_empty", weapon is not null && weapon.Clip1 == 0 );
	}

	public override void OnAttack( Vector3? hitPoint = null, Vector3? origin = null )
	{
		Renderer?.Animation.Parameters.TrySet( "b_empty", weapon is not null && weapon.Clip1 == 0 );
		base.OnAttack( hitPoint, origin );
		fireStart = Time.Now;
		fireStage = 0;
		slideReleaseStart = -100f;

		if ( MuzzleGameObject.IsValid() )
		{
			foreach ( var effect in MuzzleGameObject.GetComponentsInChildren<ParticleEffect>( true ) )
				effect.LocalSpace = 1.0f;
		}
	}

	public override void OnReloadStart()
	{
		if ( Renderer?.Animation.Graph is not null )
		{
			var parameters = Renderer.Animation.Parameters;
			parameters.TrySet( "b_empty", weapon is not null && weapon.Clip1 == 0 );
			parameters.TrySet( "reload_duration", weapon?.ReloadTime > 0.01f ? weapon.ReloadTime : 1.4f );
		}
		base.OnReloadStart();
		reloading = true;
		reloadStart = Time.Now;
		reloadDuration = weapon?.ReloadTime > 0.01f ? weapon.ReloadTime : 1.4f;
		reloadWasEmpty = weapon is not null && weapon.Clip1 <= 0;
		magOutPlayed = magInPlayed = slideReleasePlayed = false;
		if ( reloadWasEmpty )
			slideLocked = true;
		lastReloadPhase = 0f;
	}

	public override void OnReloadFinish()
	{
		base.OnReloadFinish();
		// Slide release is triggered by the reload timeline; keep the state until it finishes.
	}

	protected override void OnPreRender()
	{
		if ( !HiddenArms.IsValid() || !HiddenArms.Setup() ) return;
		float now = Time.Now;
		if ( !gunAttached && GunRoot.IsValid() && HiddenArms.AttachGun( GunRoot, Bonelab1911Data.GunInHand ) )
			gunAttached = true;

		UpdateSlide( now );
		UpdateReload( now );
	}

	float CurrentSlideX( float now )
	{
		float neutral = Bonelab1911Data.SlidePullX( 0f );
		float fireDuration = FireDuration;

		if ( fireStage == 0 || fireStage == 1 )
		{
			float elapsed = now - fireStart;
			float u = elapsed / fireDuration;
			if ( fireStage == 0 )
			{
				if ( u >= 1f )
				{
					if ( weapon is not null && weapon.Clip1 <= 0 )
					{
						fireStage = 2;
						slideLocked = true;
					}
					else
					{
						fireStage = 1;
						fireStart = now;
					}
					return Bonelab1911Data.SlideReturnX( 1f - Bonelab1911Data.FireCurve( 1f ) );
				}
				float p = Bonelab1911Data.FireCurve( u );
				return Bonelab1911Data.SlideReturnX( 1f - p );
			}
			else
			{
				if ( u >= 1f )
				{
					fireStage = 2;
					return neutral;
				}
				float p = Bonelab1911Data.ReturnCurve( u );
				return Bonelab1911Data.SlidePullX( 1f - p );
			}
		}

		if ( slideReleaseStart > 0f )
		{
			float u = ( now - slideReleaseStart ) / SlideReleaseDuration;
			if ( u >= 1f )
			{
				slideReleaseStart = -100f;
				slideLocked = false;
				return neutral;
			}
			return Bonelab1911Data.SlideReturnX( Math.Clamp( u, 0f, 1f ) );
		}

		if ( slideLocked )
			return Bonelab1911Data.SlideLockedX;

		return neutral;
	}

	void UpdateSlide( float now )
	{
		if ( !SlidePart.IsValid() ) return;
		float x = CurrentSlideX( now );
		SlidePart.LocalPosition = new Vector3( Bonelab1911Data.SlideOffset( x ), 0f, 0f );
	}

	void UpdateReload( float now )
	{
		var mag = MagazinePart;
		if ( !reloading )
		{
			if ( mag.IsValid() )
			{
				mag.LocalTransform = MagInserted;
				SetEnabled( mag, true );
			}
			return;
		}

		float p = Math.Clamp( ( now - reloadStart ) / reloadDuration, 0f, 1.3f );
		if ( p >= 1f )
		{
			reloading = false;
			if ( mag.IsValid() ) mag.LocalTransform = MagInserted;
			return;
		}

		if ( p >= 0.28f && !magOutPlayed ) { PlayReloadSound( ReloadMagOut ); magOutPlayed = true; }
		if ( p >= 0.64f && !magInPlayed ) { PlayReloadSound( ReloadMagIn ); magInPlayed = true; }

		// Empty reload: release the locked slide near the end of the magazine insertion.
		if ( reloadWasEmpty && lastReloadPhase < 0.80f && p >= 0.80f && slideReleaseStart < 0f )
		{
			slideReleaseStart = now;
			if ( !slideReleasePlayed ) { PlayReloadSound( ReloadSlideRelease ); slideReleasePlayed = true; }
		}
		lastReloadPhase = p;

		if ( mag.IsValid() )
		{
			float drop = 0f;
			if ( p >= 0.28f && p < 0.44f )
				drop = Smooth( 0.28f, 0.44f, p );
			else if ( p >= 0.44f && p < 0.64f )
				drop = 1f - Smooth( 0.44f, 0.64f, p );
			var pos = MagazinePosition + MagDropDirection * ( drop * MagDropDistance );
			mag.LocalPosition = pos;
			mag.LocalRotation = MagInserted.Rotation;
			SetEnabled( mag, drop < 0.999f );
		}
	}

	static void SetEnabled( GameObject go, bool enabled )
	{
		var renderer = go.GetComponent<SkinnedModelRenderer>();
		if ( renderer.IsValid() && renderer.Enabled != enabled )
			renderer.Enabled = enabled;
	}

	static float Smooth( float a, float b, float x )
	{
		float t = Math.Clamp( ( x - a ) / ( b - a ), 0f, 1f );
		return t * t * ( 3f - 2f * t );
	}
}

internal enum BonelabWeaponPrefabKind
{
	Weapon,
	ViewModel,
	WorldModel
}

/// <summary>Builds the spawnable BONELAB 1911 weapon and its first/third person model prefabs.</summary>
internal sealed class Bonelab1911PrefabLoader( BonelabWeaponPrefabKind kind ) : ResourceLoader<GameMount>
{
	const string WeaponModel = "models/handgun_1911";
	const string PreviewModel = "mount://bonelab/models/1911_preview.vmdl";

	PrefabFile prefab;

	protected override object Load()
	{
		var builder = new PrefabBuilder().WithName( Path );
		if ( kind == BonelabWeaponPrefabKind.Weapon )
		{
			builder.WithMetadata( "Title", "1911" )
				.WithMetadata( "Description", "BONELAB 1911 pistol." )
				.WithMetadata( "Group", Host.Title )
				.WithMetadata( "PreviewModel", PreviewModel );
		}

		using ( builder.Scope() )
		{
			var root = new GameObject();
			root.Scene.Enabled = false;
			switch ( kind )
			{
				case BonelabWeaponPrefabKind.Weapon: BuildWeapon( root ); break;
				case BonelabWeaponPrefabKind.ViewModel: BuildViewModel( root ); break;
				case BonelabWeaponPrefabKind.WorldModel: BuildWorldModel( root ); break;
			}
		}

		prefab = builder.Create() ?? throw new InvalidOperationException( $"{Path}: could not create the prefab." );
		return prefab;
	}

	protected override void Shutdown()
	{
		PrefabBuilder.Destroy( prefab );
		prefab = null;
		base.Shutdown();
	}

	static void BuildWeapon( GameObject root )
	{
		root.Name = "1911";
		root.NetworkMode = NetworkMode.Object;

		var weapon = root.AddComponent<Bonelab1911Weapon>();
		weapon.DisplayName = "1911";
		weapon.Value = 2;
		weapon.PreferredSlot = 1;
		weapon.SlotOrder = 1;
		weapon.HoldType = "pistol_two_handed";
		weapon.HoldBone = "hold_r";
		weapon.Handedness = BaseCombatWeapon.WeaponHandedness.Both;
		weapon.UsesAmmo = true;
		weapon.UsesClips = true;
		weapon.ClipMaxSize = 7;
		weapon.StartingAmmo = 63;
		weapon.PrimaryAmmoType = BaseAmmoResource.Load<BaseAmmoResource>( "ammo/9mm.ammo" );
		weapon.PrimaryAutomatic = false;
		weapon.PrimaryDelay = 60f / 1200f;
		weapon.DeployTime = 0.2f;
		weapon.ReloadTime = 1.4f;
		weapon.AutoReload = true;
		weapon.CanCancelReload = false;
		weapon.IncrementalReloading = false;
		weapon.Ballistics = new()
		{
			Damage = 22f,
			Pellets = 1,
			Range = 6000f,
			Radius = 1f,
			Force = 350f,
			SpreadBase = new Vector2( 0.4f, 0.25f ),
			SpreadGrowth = new Vector2( 2.5f, 2.5f ),
			SpreadRecovery = 0.22f
		};

		var collider = root.AddComponent<ModelCollider>();
		var body = root.AddComponent<Rigidbody>();
		body.MassOverride = 1.25f;

		var standalone = new GameObject( root, true, "standalone_wm" );
		var model = new GameObject( standalone, true, "model" );
		var renderer = model.AddComponent<SkinnedModelRenderer>( false );
		renderer.UseAnimGraph = false;
		renderer.Enabled = false;
		var loader = model.AddComponent<BonelabWeaponLoader>();
		loader.BoundMount = "bonelab";
		loader.ModelPath = WeaponModel;
		loader.Renderer = renderer;
		loader.Collider = collider;
		loader.EnableRenderer = false;

		var weaponModel = standalone.AddComponent<BaseWeaponModel>();
		weaponModel.Renderer = renderer;
		AddAttachments( model, weaponModel );

		weapon.ViewModelPrefab = GameObject.GetPrefab( "mount://bonelab/entities/weapons/parts/1911_vm.prefab" );
		weapon.WorldModelPrefab = GameObject.GetPrefab( "mount://bonelab/entities/weapons/parts/1911_wm.prefab" );
	}

	static void BuildViewModel( GameObject root )
	{
		root.Name = "1911_vm";
		root.NetworkMode = NetworkMode.Never;

		var comp = root.AddComponent<BonelabWeaponViewModel>();

		var rig = new GameObject( root, true, "rig" );

		var handsGo = new GameObject( rig, true, "hands" );
		var arms = handsGo.AddComponent<SkinnedModelRenderer>( false );
		var hiddenArms = handsGo.AddComponent<BonelabHiddenFirstPersonArms>( false );
		hiddenArms.Renderer = arms;
		hiddenArms.ArmsModel = "weapons/shared/first_person/v_first_person_arms_human.vmdl";
		hiddenArms.GraphPath = "weapons/colt1911/animations/colt1911.ag";

		var gun = new GameObject( rig, true, "gun" );
		gun.LocalPosition = comp.GunLocalPosition;
		gun.LocalRotation = comp.GunLocalRotation;

		var body = AddPart( gun, "body", "models/1911_body" );
		var slide = AddPart( gun, "slide", "models/1911_slide" );
		AddPart( gun, "hammer", "models/1911_hammer" );
		AddPart( gun, "trigger", "models/1911_trigger" );
		var magazine = AddPart( gun, "magazine", "models/mag_1911" );

		comp.Renderer = arms;
		comp.HiddenArms = hiddenArms;
		comp.GunRoot = gun;
		comp.SlidePart = slide;
		comp.MagazinePart = magazine;
		AddAttachments( gun, comp );
	}

	static GameObject AddPart( GameObject parent, string name, string modelPath )
	{
		var go = new GameObject( parent, true, name );
		var renderer = go.AddComponent<SkinnedModelRenderer>( false );
		renderer.UseAnimGraph = false;
		renderer.Enabled = false;
		renderer.RenderOptions.Game = false;
		renderer.RenderOptions.Overlay = true;
		renderer.RenderOptions.Bloom = false;
		renderer.RenderOptions.AfterUI = false;
		renderer.RenderType = ModelRenderer.ShadowRenderType.Off;

		var loader = go.AddComponent<BonelabWeaponLoader>();
		loader.BoundMount = "bonelab";
		loader.ModelPath = modelPath;
		loader.Renderer = renderer;
		return go;
	}

	static void BuildWorldModel( GameObject root )
	{
		root.Name = "1911_wm";
		root.NetworkMode = NetworkMode.Never;

		var weaponModel = root.AddComponent<BaseWeaponModel>();
		var model = new GameObject( root, true, "model" );
		var renderer = model.AddComponent<SkinnedModelRenderer>( false );
		renderer.UseAnimGraph = false;
		renderer.Enabled = false;

		var loader = model.AddComponent<BonelabWeaponLoader>();
		loader.BoundMount = "bonelab";
		loader.ModelPath = WeaponModel;
		loader.Renderer = renderer;

		weaponModel.Renderer = renderer;
		AddAttachments( model, weaponModel );
	}

	static void AddAttachments( GameObject model, BaseWeaponModel weaponModel )
	{
		var muzzle = new GameObject( model, true, "muzzle" ) { LocalPosition = Bonelab1911Data.Muzzle };
		var eject = new GameObject( model, true, "eject" ) { LocalPosition = Bonelab1911Data.Eject };
		weaponModel.MuzzleGameObject = muzzle;
		weaponModel.ShellEjectGameObject = eject;
		weaponModel.MuzzleEffect = GameObject.GetPrefab( "prefabs/effects/default_muzzleflash.prefab" );
		weaponModel.EjectBrass = GameObject.GetPrefab( "prefabs/effects/default_brasseject.prefab" );
		weaponModel.TracerEffect = GameObject.GetPrefab( "prefabs/effects/default_tracer.prefab" );
	}
}
