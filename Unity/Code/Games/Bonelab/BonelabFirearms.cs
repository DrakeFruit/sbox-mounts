using Sandbox.Mounting;

namespace Unity.Bonelab;

/// <summary>Grip, muzzle and eject transforms read from an original BONELAB weapon prefab, in gun model space.</summary>
internal readonly record struct BonelabGunRig( Transform Grip, Transform Muzzle, Transform Eject, Transform InsertTarget );

/// <summary>Reads the named grip/FirePoint/EjectPoint child transforms from a BONELAB weapon prefab hierarchy.</summary>
internal static class BonelabGunRigReader
{
	// Ordered by preference; first match wins.
	static readonly string[] GripNames =
	[
		"Eder22_gripPoint", "handle_gripPoint", "MK18_gripPoint", "M16_gripPoint",
		"MP5K_gripPoint", "MP5_gripPoint", "M4_gripPoint", "PT8Alaris_gripPoint",
		"Gruber_gripPoint", "TriggerGrip", "triggerGripPoint", "GripPoint", "angled_gripPoint"
	];

	static readonly string[] GripExclude = [ "secondary", "barrel", "charging", "mag", "forward", "front", "under", "stock", "band", "handle", "slide" ];

	// SceneNode transforms are already converted to sbox space (inches, X forward, Y left, Z up).
	static Transform ToTransform( System.Numerics.Matrix4x4 m )
	{
		if ( !m.TryDecompose( out var t ) ) return Transform.Zero;
		return new Transform( t.Position, t.Rotation );
	}

	static IEnumerable<SceneNode> Walk( SceneNode node )
	{
		yield return node;
		foreach ( var child in node.Children )
			foreach ( var descendant in Walk( child ) )
				yield return descendant;
	}

	static Transform Relative( SceneNode node, SceneNode root ) => ToTransform( node.RelativeTo( root ) );

	public static BonelabGunRig Read( ObjectRef rootRef )
	{
		if ( rootRef.IsNull ) return new BonelabGunRig( Transform.Zero, new Transform( new Vector3( 4f, 0f, 0.35f ), Rotation.Identity ), Transform.Zero, new Transform( Vector3.Zero, Rotation.Identity ) );
		var root = SceneNode.Read( rootRef );
		var nodes = Walk( root ).ToList();

		Transform grip = default;
		bool foundGrip = false;
		foreach ( var wanted in GripNames )
		{
			var match = nodes.FirstOrDefault( n => string.Equals( n.Name, wanted, StringComparison.OrdinalIgnoreCase ) );
			if ( match is null ) continue;
			grip = Relative( match, root );
			foundGrip = true;
			break;
		}
		if ( !foundGrip )
		{
			var match = nodes.FirstOrDefault( n =>
			{
				var name = n.Name;
				return name.Contains( "grip", StringComparison.OrdinalIgnoreCase )
					&& name.Contains( "point", StringComparison.OrdinalIgnoreCase )
					&& !GripExclude.Any( x => name.Contains( x, StringComparison.OrdinalIgnoreCase ) );
			} );
			if ( match is not null )
			{
				grip = Relative( match, root );
				foundGrip = true;
			}
		}
		if ( !foundGrip ) grip = new Transform( Vector3.Zero, Rotation.Identity );

		var fireNodes = nodes.Where( n => string.Equals( n.Name, "FirePoint", StringComparison.OrdinalIgnoreCase ) ).ToList();
		Transform muzzle = default;
		if ( fireNodes.Count > 0 )
		{
			var best = fireNodes.OrderByDescending( n => Relative( n, root ).Position.LengthSquared ).First();
			muzzle = Relative( best, root );
		}
		else
		{
			muzzle = new Transform( new Vector3( 4f, 0f, 0.35f ), Rotation.Identity );
		}

		var ejectNode = nodes.FirstOrDefault( n => string.Equals( n.Name, "EjectPoint", StringComparison.OrdinalIgnoreCase ) )
			?? nodes.FirstOrDefault( n => string.Equals( n.Name, "EjectPointR", StringComparison.OrdinalIgnoreCase ) )
			?? nodes.FirstOrDefault( n => string.Equals( n.Name, "EjectPointL", StringComparison.OrdinalIgnoreCase ) );
		var eject = ejectNode is null ? new Transform( muzzle.Position * 0.4f, Rotation.Identity ) : Relative( ejectNode, root );

		var insertNode = nodes.FirstOrDefault( n => string.Equals( n.Name, "InsertTarget", StringComparison.OrdinalIgnoreCase ) )
			?? nodes.FirstOrDefault( n => string.Equals( n.Name, "InsertPoint", StringComparison.OrdinalIgnoreCase ) );
		var insertTarget = insertNode is null ? new Transform( Vector3.Zero, Rotation.Identity ) : Relative( insertNode, root );

		return new BonelabGunRig( grip, muzzle, eject, insertTarget );
	}
}

/// <summary>Loads and caches BONELAB SoundEvents from a list of original clip names.</summary>
internal static class BonelabSoundSet
{
	static readonly Dictionary<string, SoundEvent> cache = new();

	public static SoundEvent Get( string[] clips, float volume )
	{
		if ( clips is null || clips.Length == 0 ) return null;
		var key = $"{volume:F2}|{string.Join( '|', clips )}";
		if ( cache.TryGetValue( key, out var existing ) ) return existing;

		var files = new List<SoundFile>();
		foreach ( var name in clips )
		{
			if ( string.IsNullOrWhiteSpace( name ) ) continue;
			var file = SoundFile.Load( $"mount://bonelab/sounds/{name}.vsnd" );
			if ( file is not null ) files.Add( file );
		}

		var sound = files.Count == 0 ? null : new SoundEvent { Volume = volume, Sounds = files };
		cache[key] = sound;
		return sound;
	}
}

/// <summary>Generic BONELAB firearm driven by a baked <see cref="BonelabFirearmDef"/>.</summary>
public sealed class BonelabFirearmWeapon : BaseCombatWeapon
{
	[Property] public string DefinitionKey { get; set; }

	public BonelabFirearmDef Def => BonelabFirearmDatabase.Get( DefinitionKey );

	protected override void OnAwake()
	{
		base.OnAwake();
		var def = Def;
		if ( def is null ) return;
		if ( DisplayIcon is null && !string.IsNullOrEmpty( def.IconPath ) )
			DisplayIcon = Texture.Load( $"mount://bonelab/{def.IconPath}.vtex" );
	}

	void PlayClips( string[] clips, float volume, bool firstPerson = false )
	{
		var sound = BonelabSoundSet.Get( clips, volume );
		if ( sound is null || Application.IsDedicatedServer ) return;
		var handle = GameObject.PlaySound( sound );
		if ( handle.IsValid() && firstPerson && Network.IsOwner )
			handle.SpacialBlend = 0;
	}

	internal void PlayReloadClips( string[] clips ) => PlayClips( clips, 0.6f, true );

	protected override void OnEquipped()
	{
		base.OnEquipped();
		SetStandaloneVisible( false );
		if ( Def is not null ) PlayClips( Def.GrabSounds, 0.5f, true );
	}

	protected override void OnHolstered()
	{
		base.OnHolstered();
		SetStandaloneVisible( true );
	}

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
		if ( !shot.NoEvents && Def is not null )
			PlayClips( Def.FireSounds, Def.Silenced ? 0.7f : 0.85f, true );
	}

	public override void DryFire()
	{
		base.DryFire();
		if ( Def is not null ) PlayClips( Def.DrySounds, 0.6f, true );
	}

	protected override void OnReloadStarted()
	{
		base.OnReloadStarted();
		var def = Def;
		if ( !ViewModel.IsValid() && def is not null )
			PlayClips( def.MagOutSounds.Length > 0 ? def.MagOutSounds : def.MagInSounds, 0.6f, true );
	}

	protected override void OnReloadFinished()
	{
		base.OnReloadFinished();
		var def = Def;
		if ( !ViewModel.IsValid() && def is not null )
		{
			PlayClips( def.MagInSounds, 0.6f, true );
			PlayClips( def.SlideSounds, 0.6f, true );
		}
	}

	/// <summary>Same basic four-tick crosshair with centre dot as the 1911.</summary>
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

/// <summary>
/// First-person model for a generic BONELAB firearm: hidden authored arm rig drives the mounted gun model
/// attached to its hand_R bone, with reload clip sounds timed to the authored reload animation.
/// </summary>
public sealed class BonelabFirearmViewModel : BaseWeaponModel
{
	[Property] public BonelabHiddenFirstPersonArms HiddenArms { get; set; }
	[Property] public GameObject GunRoot { get; set; }
	[Property] public Transform GunLocalTransform { get; set; }

	BonelabFirearmWeapon weapon;
	bool gunAttached;
	float reloadStart = -100f;
	float reloadDuration = 1.4f;
	bool reloading;
	bool magOutPlayed, magInPlayed, slidePlayed;

	protected override void OnAwake()
	{
		base.OnAwake();
		weapon = GetComponentInParent<BonelabFirearmWeapon>();
		HiddenArms?.Setup();
	}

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
		magOutPlayed = magInPlayed = slidePlayed = false;
	}

	// Camera-local hip placement offsets: closer to the camera and further right/down so the stock
	// drops off the bottom-right of the screen instead of blocking the view.
	static Vector3 HipOffset( string category ) => category switch
	{
		"smg" => new Vector3( -4f, -2f, -0.7f ),
		"rifle" => new Vector3( -5f, -2.3f, -0.4f ),
		"shotgun" => new Vector3( -5f, -2.3f, -0.4f ),
		_ => Vector3.Zero
	};

	protected override void OnPreRender()
	{
		if ( !HiddenArms.IsValid() || !HiddenArms.Setup() ) return;
		if ( !gunAttached && GunRoot.IsValid() && HiddenArms.AttachGun( GunRoot, GunLocalTransform ) )
			gunAttached = true;

		var cam = Scene.Camera;
		if ( GunRoot.IsValid() && GunRoot.Parent.IsValid() && cam.IsValid() )
		{
			var camWorld = cam.WorldTransform;
			var baseWorld = GunRoot.Parent.WorldTransform.ToWorld( GunLocalTransform );
			var viewLocal = camWorld.ToLocal( baseWorld );
			viewLocal.Position += HipOffset( weapon?.Def?.Category );
			GunRoot.WorldTransform = camWorld.ToWorld( viewLocal );
		}

		if ( !reloading ) return;
		float p = Math.Clamp( ( Time.Now - reloadStart ) / reloadDuration, 0f, 1f );
		if ( p >= 1f )
		{
			reloading = false;
			return;
		}

		var def = weapon?.Def;
		if ( def is null || weapon is null ) return;

		if ( p >= 0.28f && !magOutPlayed )
		{
			magOutPlayed = true;
			weapon.PlayReloadClips( def.MagOutSounds.Length > 0 ? def.MagOutSounds : def.MagInSounds );
		}
		if ( p >= 0.64f && !magInPlayed )
		{
			magInPlayed = true;
			weapon.PlayReloadClips( def.MagInSounds );
		}
		if ( p >= 0.80f && !slidePlayed )
		{
			slidePlayed = true;
			weapon.PlayReloadClips( def.SlideSounds );
		}
	}
}

/// <summary>Builds weapon, first-person and world-model prefabs for one catalog firearm.</summary>
internal sealed class BonelabFirearmPrefabLoader( BonelabFirearmDef def, BonelabWeaponPrefabKind kind, ObjectRef rootRef ) : ResourceLoader<GameMount>
{
	PrefabFile prefab;

	protected override object Load()
	{
		var rig = BonelabGunRigReader.Read( rootRef );
		var gunInHand = ComputeGunInHand( rig );
		var builder = new PrefabBuilder().WithName( Path );

		if ( kind == BonelabWeaponPrefabKind.Weapon )
		{
			builder.WithMetadata( "Title", def.Title )
				.WithMetadata( "Description", $"{def.Title} {def.Category} from BONELAB." )
				.WithMetadata( "Group", Host.Title )
				.WithMetadata( "PreviewModel", $"mount://bonelab/{def.ModelPath}.vmdl" );
		}

		using ( builder.Scope() )
		{
			var root = new GameObject();
			root.Scene.Enabled = false;
			switch ( kind )
			{
				case BonelabWeaponPrefabKind.Weapon: BuildWeapon( root, rig ); break;
				case BonelabWeaponPrefabKind.ViewModel: BuildViewModel( root, rig, gunInHand ); break;
				case BonelabWeaponPrefabKind.WorldModel: BuildWorldModel( root, rig ); break;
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

	// Rotations from magazine model space to the InsertTarget frame (mag top -> -Y, width -> lateral, depth -> forward).
	static Rotation MagFixLongZ => new Rotation( 0.5f, -0.5f, 0.5f, 0.5f ).Normal;
	static Rotation MagFixLongX => new Rotation( 0.70710678f, -0.70710678f, 0f, 0f ).Normal;

	/// <summary>
	/// Places the magazine model in the gun's InsertTarget frame (local +Y points down the magazine),
	/// anchored at the magwell top (long guns) or with the base just below the grip (pistols/SMG grips).
	/// </summary>
	static Transform ComputeMagazine( BonelabFirearmDef def, BonelabGunRig rig )
	{
		var it = rig.InsertTarget;
		var fix = def.MagLongAxisX ? MagFixLongX : MagFixLongZ;
		float rootY = def.MagAnchorTop ? def.MagTopExtent - 1.0f : 0.5f - def.MagBottomExtent;
		var pos = it.Position + it.Rotation * new Vector3( 0f, rootY, 0f );
		return new Transform( pos, it.Rotation * fix );
	}

	/// <summary>
	/// Maps the gun's grip point into the hidden hand_R bone with the same calibration as the 1911, shifted by
	/// each grip's own rotation so guns with a tilted grip still line up with the camera.
	/// </summary>
	static Transform ComputeGunInHand( BonelabGunRig rig )
	{
		var delta = rig.Grip.Rotation * Bonelab1911Data.GripPoint.Rotation.Inverse * Bonelab1911Data.GripAlignment;
		// A few prefabs (M1 Garand) face -X in model space; flip them to face camera-forward in idle.
		if ( rig.Muzzle.Position.x < 0f )
			delta *= Rotation.FromAxis( Vector3.Up, 180f );
		return BonelabFirstPersonGrip.GunInHand( rig.Grip, Bonelab1911Data.RightHandlePos, delta );
	}

	void BuildWeapon( GameObject root, BonelabGunRig rig )
	{
		root.Name = def.Key;
		root.NetworkMode = NetworkMode.Object;

		var weapon = root.AddComponent<BonelabFirearmWeapon>();
		weapon.DefinitionKey = def.Key;
		weapon.DisplayName = def.Title;
		weapon.Value = def.Value;
		weapon.PreferredSlot = def.PreferredSlot;
		weapon.SlotOrder = def.SlotOrder;
		weapon.HoldType = def.HoldType;
		weapon.HoldBone = "hold_r";
		weapon.Handedness = BaseCombatWeapon.WeaponHandedness.Both;
		weapon.UsesAmmo = true;
		weapon.UsesClips = true;
		weapon.ClipMaxSize = def.ClipSize;
		weapon.StartingAmmo = def.StartingAmmo;
		weapon.PrimaryAmmoType = BaseAmmoResource.Load<BaseAmmoResource>( def.AmmoPath );
		weapon.PrimaryAutomatic = def.Automatic;
		weapon.PrimaryDelay = 60f / MathF.Max( 1f, def.Rpm );
		weapon.DeployTime = def.DeployTime;
		weapon.ReloadTime = def.ReloadTime;
		weapon.AutoReload = true;
		weapon.CanCancelReload = false;
		weapon.IncrementalReloading = false;
		weapon.Ballistics = new()
		{
			Damage = def.Damage,
			Pellets = def.Pellets,
			Range = def.Range,
			Radius = 1f,
			Force = def.Force,
			SpreadBase = new Vector2( def.SpreadBaseX, def.SpreadBaseY ),
			SpreadGrowth = new Vector2( def.SpreadGrowthX, def.SpreadGrowthY ),
			SpreadRecovery = def.SpreadRecovery
		};

		var collider = root.AddComponent<ModelCollider>();
		var body = root.AddComponent<Rigidbody>();
		body.MassOverride = def.Category == "shotgun" ? 3.5f : def.Category == "pistol" ? 1.25f : 2.6f;

		var standalone = new GameObject( root, true, "standalone_wm" );
		var model = new GameObject( standalone, true, "model" );
		var renderer = model.AddComponent<SkinnedModelRenderer>( false );
		renderer.UseAnimGraph = false;
		renderer.Enabled = false;
		var loader = model.AddComponent<BonelabWeaponLoader>();
		loader.BoundMount = "bonelab";
		loader.ModelPath = def.ModelPath;
		loader.Renderer = renderer;
		loader.Collider = collider;
		loader.EnableRenderer = false;

		var standaloneModel = standalone.AddComponent<BaseWeaponModel>();
		standaloneModel.Renderer = renderer;
		AddAttachments( model, standaloneModel, rig );
		AddMagazine( model, def, rig, false );

		weapon.ViewModelPrefab = GameObject.GetPrefab( $"mount://bonelab/entities/weapons/parts/{def.Key}_vm.prefab" );
		weapon.WorldModelPrefab = GameObject.GetPrefab( $"mount://bonelab/entities/weapons/parts/{def.Key}_wm.prefab" );
	}

	void BuildViewModel( GameObject root, BonelabGunRig rig, Transform gunInHand )
	{
		root.Name = def.Key + "_vm";
		root.NetworkMode = NetworkMode.Never;

		var comp = root.AddComponent<BonelabFirearmViewModel>();
		var rigGo = new GameObject( root, true, "rig" );
		var handsGo = new GameObject( rigGo, true, "hands" );
		var arms = handsGo.AddComponent<SkinnedModelRenderer>( false );
		var hiddenArms = handsGo.AddComponent<BonelabHiddenFirstPersonArms>( false );
		hiddenArms.Renderer = arms;
		hiddenArms.ArmsModel = "weapons/shared/first_person/v_first_person_arms_human.vmdl";
		hiddenArms.GraphPath = "weapons/colt1911/animations/colt1911.ag";

		var gun = new GameObject( rigGo, true, "gun" );
		gun.LocalTransform = gunInHand;

		var model = new GameObject( gun, true, "model" );
		var renderer = model.AddComponent<SkinnedModelRenderer>( false );
		renderer.UseAnimGraph = false;
		renderer.Enabled = false;
		renderer.RenderOptions.Game = false;
		renderer.RenderOptions.Overlay = true;
		renderer.RenderOptions.Bloom = false;
		renderer.RenderOptions.AfterUI = false;
		renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		var loader = model.AddComponent<BonelabWeaponLoader>();
		loader.BoundMount = "bonelab";
		loader.ModelPath = def.ModelPath;
		loader.Renderer = renderer;

		comp.Renderer = arms;
		comp.HiddenArms = hiddenArms;
		comp.GunRoot = gun;
		comp.GunLocalTransform = gunInHand;
		AddAttachments( model, comp, rig );
		AddMagazine( model, def, rig, true );
	}

	void BuildWorldModel( GameObject root, BonelabGunRig rig )
	{
		root.Name = def.Key + "_wm";
		root.NetworkMode = NetworkMode.Never;

		var weaponModel = root.AddComponent<BaseWeaponModel>();
		var model = new GameObject( root, true, "model" );
		var renderer = model.AddComponent<SkinnedModelRenderer>( false );
		renderer.UseAnimGraph = false;
		renderer.Enabled = false;
		var loader = model.AddComponent<BonelabWeaponLoader>();
		loader.BoundMount = "bonelab";
		loader.ModelPath = def.ModelPath;
		loader.Renderer = renderer;

		weaponModel.Renderer = renderer;
		AddAttachments( model, weaponModel, rig );
		AddMagazine( model, def, rig, false );
	}

	static void AddMagazine( GameObject model, BonelabFirearmDef def, BonelabGunRig rig, bool overlay )
	{
		if ( string.IsNullOrEmpty( def.MagModelPath ) ) return;
		var magTx = ComputeMagazine( def, rig );
		var mag = new GameObject( model, true, "magazine" )
		{
			LocalPosition = magTx.Position,
			LocalRotation = magTx.Rotation
		};
		var renderer = mag.AddComponent<SkinnedModelRenderer>( false );
		renderer.UseAnimGraph = false;
		renderer.Enabled = false;
		if ( overlay )
		{
			renderer.RenderOptions.Game = false;
			renderer.RenderOptions.Overlay = true;
			renderer.RenderOptions.Bloom = false;
			renderer.RenderOptions.AfterUI = false;
			renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		}
		var loader = mag.AddComponent<BonelabWeaponLoader>();
		loader.BoundMount = "bonelab";
		loader.ModelPath = def.MagModelPath;
		loader.Renderer = renderer;
	}

	static void AddAttachments( GameObject model, BaseWeaponModel weaponModel, BonelabGunRig rig )
	{
		var muzzle = new GameObject( model, true, "muzzle" )
		{
			LocalPosition = rig.Muzzle.Position,
			LocalRotation = rig.Muzzle.Rotation
		};
		var eject = new GameObject( model, true, "eject" )
		{
			LocalPosition = rig.Eject.Position,
			LocalRotation = rig.Eject.Rotation
		};
		weaponModel.MuzzleGameObject = muzzle;
		weaponModel.ShellEjectGameObject = eject;
		weaponModel.MuzzleEffect = GameObject.GetPrefab( "prefabs/effects/default_muzzleflash.prefab" );
		weaponModel.EjectBrass = GameObject.GetPrefab( "prefabs/effects/default_brasseject.prefab" );
		weaponModel.TracerEffect = GameObject.GetPrefab( "prefabs/effects/default_tracer.prefab" );
	}
}
