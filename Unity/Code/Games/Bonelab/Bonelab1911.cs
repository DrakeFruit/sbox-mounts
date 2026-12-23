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

	protected override bool WantsPrimaryAttack() => Input.Pressed( "attack1" );

	protected override void OnEquipped()
	{
		base.OnEquipped();
		Play( GrabSound, true );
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
				Renderer.Enabled = true;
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

/// <summary>Constants decoded from the BONELAB 1911 prefab: grips, hand poses and the original 1911 slide clips.</summary>
internal static class Bonelab1911Data
{
	public const float Scale = 39.37f;

	static Vector3 Pos( float x, float y, float z ) => new Vector3( z, -x, y ) * Scale;
	static Rotation Rot( float x, float y, float z, float w ) => new Rotation( -z, x, -y, w ).Normal;
	static Transform Tx( float px, float py, float pz, float qx, float qy, float qz, float qw ) => new( Pos( px, py, pz ), Rot( qx, qy, qz, qw ) );

	public static readonly Vector3 Muzzle = new( 4.26f, 0f, 0.35f );
	public static readonly Vector3 Eject = new( -1.106f, 0f, 0.319f );

	// Eder22_gripPoint and Eder22_secondaryGripPoint from the 1911 prefab.
	public static readonly Transform GripPoint = Tx( 0f, -0.0572f, -0.0485f, -0.7071068f, 0f, 0f, 0.7071068f );
	public static readonly Transform SecondaryGripPoint = Tx( 0f, -0.0601f, -0.0485f, -0.7071068f, 0f, 0f, 0.7071068f );

	// SlideGrip sits at the gun origin in the 1911 prefab. The magazine grip target is on its own prefab.
	public static readonly Transform SlideGrip = new( Vector3.Zero, Rotation.Identity );
	public static readonly Transform MagazineGrip = new(
		new Vector3( 0.020f, 0.396f, -1.286f ),
		new Rotation( 0.524f, 0.5354f, 0.4733f, -0.4635f ).Normal );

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

	/// <summary>
	/// BONELAB hand-local coordinates must be reflected into the sbox arm rig: the Unity rig is
	/// left-handed and the sbox hand_R/hand_L bones use X=fingers, Y=index side, Z normal.
	/// The right grip is also scaled to the larger s&box first-person hand mesh.
	/// </summary>
	public const float HandScale = 1.3f;
	static Vector3 ReflectRight( Vector3 v ) => new( v.x, -v.z, -v.y );
	static Vector3 ReflectLeft( Vector3 v ) => new( -v.x, v.z, -v.y );
	static Vector3 HandlePosRight( float x, float y, float z ) => ReflectRight( new Vector3( x, y, z ) ) * (Scale * HandScale);
	static Vector3 HandlePosLeft( float x, float y, float z ) => ReflectLeft( new Vector3( x, y, z ) ) * (Scale * HandScale);

	// Rotation of the sbox hand bones in the grip point's local frame: fingers forward (-Z_grip),
	// index side along the grip (+X_grip) and palm normal/inward (-Y_grip for right, mirrored by rig).
	public static readonly Rotation GripHandRotation = new Rotation( 0.5f, 0.5f, -0.5f, 0.5f ).Normal;

	public static Rotation MapLocal( Rotation q, bool left )
	{
		var v = new Vector3( q.x, q.y, q.z );
		float sin = v.Length;
		if ( sin < 1e-6f ) return Rotation.Identity;
		var axis = v / sin;
		float angle = MathF.Atan2( sin, q.w ) * 2f * ( 180f / MathF.PI );
		var mapped = left ? ReflectLeft( axis ) : ReflectRight( axis );
		return Rotation.FromAxis( -mapped, angle );
	}

	public static Rotation Curl( float degrees, bool left ) =>
		MapLocal( Rotation.FromAxis( Vector3.Up, degrees ), left );

	static Rotation QR( float x, float y, float z, float w ) => MapLocal( new Rotation( x, y, z, w ).Normal, false );
	static Rotation QL( float x, float y, float z, float w ) => MapLocal( new Rotation( x, y, z, w ).Normal, true );

	internal readonly struct PoseSpec
	{
		public readonly Vector3 HandleLocalPos;
		public readonly bool Left;
		public readonly Rotation Thumb, Index, Middle, Ring, Pinky;
		public readonly float Thumb2, Thumb3, Index2, Index3, Middle2, Middle3, Ring2, Ring3, Pinky2, Pinky3;

		public PoseSpec( Vector3 handleLocalPos, bool left,
			Rotation thumb, Rotation index, Rotation middle, Rotation ring, Rotation pinky,
			float thumb2, float thumb3, float index2, float index3,
			float middle2, float middle3, float ring2, float ring3, float pinky2, float pinky3 )
		{
			HandleLocalPos = handleLocalPos;
			Left = left;
			Thumb = thumb; Index = index; Middle = middle; Ring = ring; Pinky = pinky;
			Thumb2 = thumb2; Thumb3 = thumb3; Index2 = index2; Index3 = index3;
			Middle2 = middle2; Middle3 = middle3; Ring2 = ring2; Ring3 = ring3; Pinky2 = pinky2; Pinky3 = pinky3;
		}
	}

	// Glock pose[0], rightArtHandle.
	public static readonly PoseSpec Glock = new(
		HandlePosRight( 0.056159183f, 0.034200344f, -0.02258204f ), false,
		QR( 0.6659412f, 0.4610265f, -0.0837939f, 0.5804787f ),
		QR( -0.14245985f, -0.00594381f, 0.22143188f, 0.9646957f ),
		QR( -0.099523894f, 0.019471342f, 0.40885013f, 0.9069495f ),
		QR( -0.16203308f, 0.022885637f, 0.44621116f, 0.87983924f ),
		QR( -0.16792177f, 0.010646943f, 0.41859573f, 0.89244974f ),
		30.246424f, 30.988504f, 16.176447f, 35.469154f, 71.348885f, 73.19296f, 62.291367f, 70.72964f, 54.77168f, 63.537632f );

	// OffGlock pose[0], leftArtHandle.
	public static readonly PoseSpec OffGlock = new(
		HandlePosLeft( -0.019755423f, -0.046509888f, 0.038818434f ), true,
		QL( 0.508f, 0.308f, -0.102f, 0.798f ),
		QL( -0.007f, 0.038f, 0.430f, 0.902f ),
		QL( -0.057f, 0.061f, 0.537f, 0.839f ),
		QL( -0.115f, 0.090f, 0.533f, 0.834f ),
		QL( -0.216f, 0.086f, 0.519f, 0.823f ),
		33.6431f, -8.9617f, 47.8420f, 27.8310f, 59.4033f, 20.4948f, 47.7239f, 26.2039f, 53.9821f, 27.2583f );

	// GlockMagPalmed pose[0], leftArtHandle.
	public static readonly PoseSpec MagPalmed = new(
		HandlePosLeft( -0.045612577f, -0.03242779f, 0.0246772f ), true,
		QL( 0.785f, 0.514f, -0.072f, 0.338f ),
		QL( 0.088f, -0.019f, 0.297f, 0.951f ),
		QL( -0.018f, -0.046f, 0.491f, 0.870f ),
		QL( -0.118f, -0.063f, 0.501f, 0.855f ),
		QL( -0.173f, -0.059f, 0.547f, 0.817f ),
		37.0579f, 50.2775f, 82.2212f, 55.5058f, 94.6272f, 51.2474f, 92.4403f, 43.1913f, 80.8241f, 47.9790f );

	// GlockSlidePar pose[0], leftArtHandle.
	public static readonly PoseSpec SlidePar = new(
		HandlePosLeft( -0.0711959f, -0.02975986f, 0.05154477f ), true,
		QL( 0.369f, 0.256f, -0.222f, 0.866f ),
		QL( -0.001f, -0.096f, 0.133f, 0.987f ),
		QL( -0.172f, -0.140f, 0.381f, 0.897f ),
		QL( -0.207f, -0.020f, 0.523f, 0.826f ),
		QL( -0.278f, -0.054f, 0.601f, 0.748f ),
		16.2005f, 50.5135f, 86.8671f, 65.4956f, 106.8362f, 44.7511f, 100.0000f, 90.0000f, 100.0000f, 81.1363f );

	internal readonly struct HandFrame
	{
		public readonly Transform Hand;
		public readonly bool Left;
		public readonly Rotation Thumb, Index, Middle, Ring, Pinky;
		public readonly float Thumb2, Thumb3, Index2, Index3, Middle2, Middle3, Ring2, Ring3, Pinky2, Pinky3;

		public HandFrame( PoseSpec spec, Transform grip )
		{
			Left = spec.Left;
			var handPosInGrip = -(GripHandRotation * spec.HandleLocalPos);
			Hand = grip.ToWorld( new Transform( handPosInGrip, GripHandRotation ) );
			Thumb = spec.Thumb; Index = spec.Index; Middle = spec.Middle; Ring = spec.Ring; Pinky = spec.Pinky;
			Thumb2 = spec.Thumb2; Thumb3 = spec.Thumb3; Index2 = spec.Index2; Index3 = spec.Index3;
			Middle2 = spec.Middle2; Middle3 = spec.Middle3; Ring2 = spec.Ring2; Ring3 = spec.Ring3; Pinky2 = spec.Pinky2; Pinky3 = spec.Pinky3;
		}

		HandFrame( Transform hand, bool left, Rotation thumb, Rotation index, Rotation middle, Rotation ring, Rotation pinky,
			float thumb2, float thumb3, float index2, float index3, float middle2, float middle3, float ring2, float ring3, float pinky2, float pinky3 )
		{
			Hand = hand; Left = left; Thumb = thumb; Index = index; Middle = middle; Ring = ring; Pinky = pinky;
			Thumb2 = thumb2; Thumb3 = thumb3; Index2 = index2; Index3 = index3;
			Middle2 = middle2; Middle3 = middle3; Ring2 = ring2; Ring3 = ring3; Pinky2 = pinky2; Pinky3 = pinky3;
		}

		public HandFrame InModelSpace( Transform gunLocal )
		{
			var pos = gunLocal.PointToWorld( Hand.Position );
			var rot = gunLocal.Rotation * Hand.Rotation;
			return new HandFrame( new Transform( pos, rot ), Left, Thumb, Index, Middle, Ring, Pinky,
				Thumb2, Thumb3, Index2, Index3, Middle2, Middle3, Ring2, Ring3, Pinky2, Pinky3 );
		}

		public static HandFrame Lerp( HandFrame a, HandFrame b, float t )
		{
			t = Math.Clamp( t, 0f, 1f );
			float L( float x, float y ) => x + ( y - x ) * t;
			Rotation R( Rotation x, Rotation y ) => Rotation.Slerp( x, y, t );
			var hand = new Transform( Vector3.Lerp( a.Hand.Position, b.Hand.Position, t ), R( a.Hand.Rotation, b.Hand.Rotation ) );
			return new HandFrame( hand, a.Left, R( a.Thumb, b.Thumb ), R( a.Index, b.Index ), R( a.Middle, b.Middle ), R( a.Ring, b.Ring ), R( a.Pinky, b.Pinky ),
				L( a.Thumb2, b.Thumb2 ), L( a.Thumb3, b.Thumb3 ), L( a.Index2, b.Index2 ), L( a.Index3, b.Index3 ),
				L( a.Middle2, b.Middle2 ), L( a.Middle3, b.Middle3 ), L( a.Ring2, b.Ring2 ), L( a.Ring3, b.Ring3 ), L( a.Pinky2, b.Pinky2 ), L( a.Pinky3, b.Pinky3 ) );
		}
	}
}

/// <summary>
/// Procedurally poses the first-person arms from BONELAB's grip points and hand-pose assets, and plays the
/// original BONELAB 1911 slide clips (SlidePull / SlideReturn / SlideLocked) at the weapon's real timings.
/// </summary>
public sealed class BonelabWeaponViewModel : BaseWeaponModel
{
	[Property] public SkinnedModelRenderer ArmsRenderer { get; set; }
	[Property] public GameObject Rig { get; set; }
	[Property] public GameObject GunRoot { get; set; }
	[Property] public GameObject SlidePart { get; set; }
	[Property] public GameObject MagazinePart { get; set; }
	[Property] public Vector3 GunLocalPosition { get; set; } = new( 9f, -3f, -1f );
	[Property] public Rotation GunLocalRotation { get; set; } = Rotation.Identity;
	[Property] public Vector3 MagazinePosition { get; set; } = new( -1.85f, 0f, -2.6f );
	[Property] public float MagazineYaw { get; set; } = 90f;
	[Property] public float MagazineTilt { get; set; } = 12f;

	Bonelab1911Weapon weapon;
	BoneCollection.Bone handR, handL;
	BoneCollection.Bone armUpperR, armUpperL, armLowerR, armLowerL;
	readonly Dictionary<string, BoneCollection.Bone> bones = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<BoneCollection.Bone, Transform> restLocal = new();
	readonly Dictionary<BoneCollection.Bone, Transform> followCache = new();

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

	float deployStart = -100f;
	const float DeployDuration = 0.2f;

	bool ready;
	float lastTime;

	Transform MagInserted => new( MagazinePosition, Rotation.FromAxis( Vector3.Up, MagazineYaw ) * Rotation.FromAxis( Vector3.Left, MagazineTilt ) );
	Vector3 MagDropDirection => new Vector3( -0.32f, 0f, -1f ).Normal;
	const float MagDropDistance = 1.8f;

	float FireDuration => weapon is not null && weapon.PrimaryDelay > 0f ? weapon.PrimaryDelay : 60f / 1200f;

	protected override void OnAwake()
	{
		base.OnAwake();
		weapon = GetComponentInParent<Bonelab1911Weapon>();
		if ( !ArmsRenderer.IsValid() ) return;

		var armsModel = Model.Load( "weapons/shared/first_person/v_first_person_arms_human.vmdl" );
		if ( armsModel is null || !armsModel.IsValid() )
		{
			Log.Warning( "[BONELAB] Could not load first-person arms model." );
			return;
		}

		ArmsRenderer.Model = armsModel;
		ArmsRenderer.UseAnimGraph = false;
		ArmsRenderer.Enabled = true;
		foreach ( var bone in armsModel.Bones.AllBones )
		{
			bones[bone.Name] = bone;
			restLocal[bone] = bone.Parent is null ? bone.LocalTransform : bone.Parent.LocalTransform.ToLocal( bone.LocalTransform );
		}

		handR = Bone( "hand_R" );
		handL = Bone( "hand_L" );
		armUpperR = Bone( "arm_upper_R" );
		armUpperL = Bone( "arm_upper_L" );
		armLowerR = Bone( "arm_lower_R" );
		armLowerL = Bone( "arm_lower_L" );
		ready = handR is not null && handL is not null && armUpperR is not null && armLowerR is not null;

		if ( GunRoot.IsValid() )
		{
			GunRoot.LocalPosition = GunLocalPosition;
			GunRoot.LocalRotation = GunLocalRotation;
		}
		if ( MagazinePart.IsValid() )
			MagazinePart.LocalTransform = MagInserted;
	}

	BoneCollection.Bone Bone( string name ) => bones.TryGetValue( name, out var b ) ? b : null;

	public override void OnDeploy()
	{
		base.OnDeploy();
		deployStart = Time.Now;
	}

	public override void OnAttack( Vector3? hitPoint = null, Vector3? origin = null )
	{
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
		if ( !ready ) return;
		float now = Time.Now;
		float dt = Math.Max( 0f, now - lastTime );
		lastTime = now;

		UpdateSlide( now );
		UpdateReload( now );
		UpdateRig( now );

		var gunLocal = new Transform( GunLocalPosition, GunLocalRotation );
		var right = new Bonelab1911Data.HandFrame( Bonelab1911Data.Glock, Bonelab1911Data.GripPoint ).InModelSpace( gunLocal );
		var leftInGun = LeftHandFrame( now );
		var left = leftInGun.InModelSpace( gunLocal );

		ApplyHand( right, true );
		ApplyHand( left, false );
		ApplyArm( true, right.Hand );
		ApplyArm( false, left.Hand );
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

	float MagazineProgress( float p )
	{
		if ( p < 0.28f ) return 0f;
		if ( p < 0.44f ) return Smooth( 0.28f, 0.44f, p );
		if ( p < 0.64f ) return 1f - Smooth( 0.44f, 0.64f, p );
		return 0f;
	}

	Bonelab1911Data.HandFrame LeftHandFrame( float now )
	{
		var secondary = new Bonelab1911Data.HandFrame( Bonelab1911Data.OffGlock, Bonelab1911Data.SecondaryGripPoint );
		if ( !reloading )
			return secondary;

		float p = Math.Clamp( ( now - reloadStart ) / reloadDuration, 0f, 1f );
		var magTx = MagCurrentTransform( p );
		var magGrip = magTx.ToWorld( Bonelab1911Data.MagazineGrip );
		var onMag = new Bonelab1911Data.HandFrame( Bonelab1911Data.MagPalmed, magGrip );
		var slideOffset = new Vector3( Bonelab1911Data.SlideOffset( CurrentSlideX( now ) ), 0f, 0f );
		var slideGrip = new Transform( Bonelab1911Data.SlideGrip.Position + slideOffset, Bonelab1911Data.SlideGrip.Rotation );
		var onSlide = new Bonelab1911Data.HandFrame( Bonelab1911Data.SlidePar, slideGrip );

		if ( p < 0.02f ) return secondary;
		if ( p < 0.16f ) return Bonelab1911Data.HandFrame.Lerp( secondary, onMag, Smooth( 0.02f, 0.16f, p ) );
		if ( p < 0.64f ) return onMag;
		if ( !reloadWasEmpty )
		{
			if ( p < 0.86f ) return Bonelab1911Data.HandFrame.Lerp( onMag, secondary, Smooth( 0.64f, 0.86f, p ) );
			return secondary;
		}
		if ( p < 0.74f ) return Bonelab1911Data.HandFrame.Lerp( onMag, onSlide, Smooth( 0.64f, 0.74f, p ) );
		if ( p < 0.80f ) return onSlide;
		if ( p < 0.96f ) return Bonelab1911Data.HandFrame.Lerp( onSlide, secondary, Smooth( 0.80f, 0.96f, p ) );
		return secondary;
	}

	Transform MagCurrentTransform( float p )
	{
		var drop = MagazineProgress( p );
		return new Transform( MagazinePosition + MagDropDirection * ( drop * MagDropDistance ), MagInserted.Rotation );
	}

	void UpdateRig( float now )
	{
		if ( !Rig.IsValid() ) return;
		var pos = Vector3.Zero;
		var rot = Rotation.Identity;

		// Deploy raise.
		float deployElapsed = now - deployStart;
		if ( deployElapsed >= 0f && deployElapsed < DeployDuration )
		{
			float s = 1f - Smooth( 0f, DeployDuration, deployElapsed );
			pos += new Vector3( -0.5f, -0.4f, -4.5f ) * s;
			rot *= Rotation.FromAxis( Vector3.Left, -18f * s );
		}

		// Raise and roll the pistol during reload so the magazine and support hand stay in view.
		if ( reloading )
		{
			float p = Math.Clamp( ( now - reloadStart ) / reloadDuration, 0f, 1f );
			float tilt = Smooth( 0.04f, 0.18f, p ) * ( 1f - Smooth( 0.80f, 0.96f, p ) );
			if ( tilt > 0f )
			{
				pos += new Vector3( -0.5f, 0.4f, 3.2f ) * tilt;
				rot *= Rotation.FromAxis( Vector3.Forward, 16f * tilt ) * Rotation.FromAxis( Vector3.Left, -8f * tilt );
			}
		}

		// Recoil from the original fire/return curves.
		float recoil = 0f;
		if ( fireStage == 0 && now >= fireStart )
			recoil = Bonelab1911Data.FireCurve( ( now - fireStart ) / FireDuration );
		else if ( fireStage == 1 && now >= fireStart )
			recoil = 1f - Bonelab1911Data.ReturnCurve( ( now - fireStart ) / FireDuration );
		if ( recoil > 0f )
		{
			pos += new Vector3( -0.30f, 0f, 0.05f ) * recoil;
			rot *= Rotation.FromAxis( Vector3.Left, -1.6f * recoil );
		}

		Rig.LocalPosition = pos;
		Rig.LocalRotation = rot;
	}

	void ApplyHand( Bonelab1911Data.HandFrame frame, bool right )
	{
		var hand = right ? handR : handL;
		var suffix = right ? "R" : "L";
		ArmsRenderer.SetBoneTransform( hand, frame.Hand );

		ApplyFingerChain( frame, "finger_index_meta_" + suffix,
			"finger_index_0_" + suffix, "finger_index_1_" + suffix, "finger_index_2_" + suffix,
			frame.Index, frame.Index2, frame.Index3 );
		ApplyFingerChain( frame, "finger_middle_meta_" + suffix,
			"finger_middle_0_" + suffix, "finger_middle_1_" + suffix, "finger_middle_2_" + suffix,
			frame.Middle, frame.Middle2, frame.Middle3 );
		ApplyFingerChain( frame, "finger_ring_meta_" + suffix,
			"finger_ring_0_" + suffix, "finger_ring_1_" + suffix, "finger_ring_2_" + suffix,
			frame.Ring, frame.Ring2, frame.Ring3 );
		ApplyFingerChain( frame, "finger_pinky_meta_" + suffix,
			"finger_pinky_0_" + suffix, "finger_pinky_1_" + suffix, "finger_pinky_2_" + suffix,
			frame.Pinky, frame.Pinky2, frame.Pinky3 );

		var t0 = Bone( "finger_thumb_0_" + suffix );
		var t1 = Bone( "finger_thumb_1_" + suffix );
		var t2 = Bone( "finger_thumb_2_" + suffix );
		if ( t0 is null || t1 is null || t2 is null ) return;
		var t0Tx = frame.Hand.ToWorld( new Transform( restLocal[t0].Position, frame.Thumb ) );
		var t1Tx = t0Tx.ToWorld( new Transform( restLocal[t1].Position, Bonelab1911Data.Curl( frame.Thumb2, frame.Left ) ) );
		var t2Tx = t1Tx.ToWorld( new Transform( restLocal[t2].Position, Bonelab1911Data.Curl( frame.Thumb3, frame.Left ) ) );
		ArmsRenderer.SetBoneTransform( t0, t0Tx );
		ArmsRenderer.SetBoneTransform( t1, t1Tx );
		ArmsRenderer.SetBoneTransform( t2, t2Tx );
	}

	void ApplyFingerChain( Bonelab1911Data.HandFrame frame, string metaName, string b0, string b1, string b2,
		Rotation baseRot, float c2, float c3 )
	{
		var meta = Bone( metaName );
		var f0 = Bone( b0 );
		var f1 = Bone( b1 );
		var f2 = Bone( b2 );
		if ( meta is null || f0 is null || f1 is null || f2 is null ) return;

		var metaTx = frame.Hand.ToWorld( restLocal[meta] );
		var f0Tx = metaTx.ToWorld( new Transform( restLocal[f0].Position, baseRot ) );
		var f1Tx = f0Tx.ToWorld( new Transform( restLocal[f1].Position, Bonelab1911Data.Curl( c2, frame.Left ) ) );
		var f2Tx = f1Tx.ToWorld( new Transform( restLocal[f2].Position, Bonelab1911Data.Curl( c3, frame.Left ) ) );

		ArmsRenderer.SetBoneTransform( meta, metaTx );
		ArmsRenderer.SetBoneTransform( f0, f0Tx );
		ArmsRenderer.SetBoneTransform( f1, f1Tx );
		ArmsRenderer.SetBoneTransform( f2, f2Tx );
	}

	void ApplyArm( bool right, Transform hand )
	{
		var upper = right ? armUpperR : armUpperL;
		var lower = right ? armLowerR : armLowerL;
		if ( upper is null || lower is null ) return;

		Vector3 shoulder = new Vector3( -1.43f, right ? -6.25f : 6.25f, -5.28f );
		Vector3 wrist = hand.Position;
		float l1 = restLocal[lower].Position.Length;
		float l2 = restLocal[right ? handR : handL].Position.Length;
		Vector3 toWrist = wrist - shoulder;
		float dist = Math.Clamp( toWrist.Length, MathF.Abs( l1 - l2 ) + 0.05f, l1 + l2 - 0.05f );
		Vector3 dir = toWrist.Normal;
		float a = ( l1 * l1 - l2 * l2 + dist * dist ) / ( 2f * dist );
		float h = MathF.Sqrt( MathF.Max( 0f, l1 * l1 - a * a ) );
		Vector3 pole = new Vector3( 0.1f, right ? -0.8f : 0.8f, -1f );
		Vector3 perp = ( pole - dir * pole.Dot( dir ) ).Normal;
		Vector3 elbow = shoulder + dir * a + perp * h;

		Rotation r1 = Look( ( elbow - shoulder ).Normal );
		Rotation r2 = Look( ( wrist - elbow ).Normal );
		var upTx = new Transform( shoulder, r1 );
		var loTx = new Transform( elbow, r2 );
		ArmsRenderer.SetBoneTransform( upper, upTx );
		ArmsRenderer.SetBoneTransform( lower, loTx );
		FollowArmChildren( upper, upTx, lower );
		FollowArmChildren( lower, loTx, right ? handR : handL );
	}

	static Rotation Look( Vector3 forward )
	{
		var up = MathF.Abs( forward.Dot( Vector3.Up ) ) > 0.97f ? Vector3.Left : Vector3.Up;
		return Rotation.LookAt( forward, up );
	}

	void FollowArmChildren( BoneCollection.Bone parent, Transform parentTx, BoneCollection.Bone skip )
	{
		foreach ( var child in parent.Children )
		{
			if ( child == skip ) continue;
			var name = child.Name;
			if ( name.StartsWith( "hand_", StringComparison.OrdinalIgnoreCase ) || name.StartsWith( "finger_", StringComparison.OrdinalIgnoreCase ) ) continue;
			if ( restLocal.TryGetValue( child, out var local ) )
			{
				var tx = parentTx.ToWorld( local );
				ArmsRenderer.SetBoneTransform( child, tx );
				FollowArmChildren( child, tx, skip );
			}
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
		arms.Enabled = true;
		arms.UseAnimGraph = false;
		arms.RenderOptions.Game = false;
		arms.RenderOptions.Overlay = true;
		arms.RenderOptions.Bloom = false;
		arms.RenderOptions.AfterUI = false;
		arms.RenderType = ModelRenderer.ShadowRenderType.Off;

		var gun = new GameObject( rig, true, "gun" );
		gun.LocalPosition = comp.GunLocalPosition;
		gun.LocalRotation = comp.GunLocalRotation;

		var body = AddPart( gun, "body", "models/1911_body" );
		var slide = AddPart( gun, "slide", "models/1911_slide" );
		AddPart( gun, "hammer", "models/1911_hammer" );
		AddPart( gun, "trigger", "models/1911_trigger" );
		var magazine = AddPart( gun, "magazine", "models/mag_1911" );

		comp.Renderer = arms;
		comp.ArmsRenderer = arms;
		comp.Rig = rig;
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
