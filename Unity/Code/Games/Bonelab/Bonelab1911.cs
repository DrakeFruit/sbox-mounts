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

	static SoundEvent Sound( float volume, params string[] names )
	{
		var files = names.Select( n => SoundFile.Load( $"mount://bonelab/sounds/{n}.vsnd" ) ).Where( f => f is not null ).ToList();
		return files.Count == 0 ? null : new SoundEvent { Volume = volume, Sounds = files };
	}

	static SoundEvent ShotSound => shotSound ??= Sound( 0.85f, "1911_gunshot1", "1911_gunshot2", "1911_gunshot3" );
	static SoundEvent DrySound => drySound ??= Sound( 0.6f, "1911_clicks1", "1911_clicks2", "1911_clicks3" );
	static SoundEvent GrabSound => grabSound ??= Sound( 0.5f, "1911_grab" );
	static SoundEvent MagOutSound => magOutSound ??= Sound( 0.6f, "1911_magazine_remove" );
	static SoundEvent MagInSound => magInSound ??= Sound( 0.6f, "1911_magazine_insert", "1911_slide_release" );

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
		Play( MagOutSound, true );
	}

	protected override void OnReloadFinished()
	{
		base.OnReloadFinished();
		Play( MagInSound, true );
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

/// <summary>
/// First-person rig shared with sandbox's own 1911: loads the first-person arms model, drives it with
/// the 1911 arm/reload/deploy animation graph and anchors the BONELAB gun to the animated weapon root
/// using the BONELAB prefab's Eder22_gripPoint offset.
/// </summary>
public sealed class BonelabFirstPersonArms : Component
{
	[Property] public SkinnedModelRenderer Renderer { get; set; }
	[Property] public GameObject GunRoot { get; set; }
	[Property] public string ArmsModel { get; set; } = "weapons/shared/first_person/v_first_person_arms_human.vmdl";
	[Property] public string AnimGraph { get; set; } = "weapons/colt1911/animations/colt1911.ag";
	// Gun offset in weapon-root bone space: puts the BONELAB Eder22_gripPoint (converted from Unity
	// prefab metres to s&box model inches) at the animated weapon root, with the gun facing forward.
	[Property] public Vector3 GunAnchorPosition { get; set; } = new( 1.9094f, 0f, 2.252f );
	[Property] public Rotation GunAnchorRotation { get; set; } = Rotation.Identity;

	bool attached;

	protected override void OnAwake()
	{
		if ( !Renderer.IsValid() ) return;

		if ( !string.IsNullOrEmpty( ArmsModel ) )
		{
			var model = Model.Load( ArmsModel );
			if ( model is not null && model.IsValid() )
				Renderer.Model = model;
			else
				Log.Warning( $"[BONELAB] Could not load first-person arms {ArmsModel}." );
		}

		if ( !string.IsNullOrEmpty( AnimGraph ) )
		{
			var graph = Sandbox.Animation.Graph.Load( AnimGraph );
			if ( graph is not null && graph.IsValid() )
			{
				Renderer.UseAnimGraph = true;
				Renderer.Animation.Graph = graph;
			}
			else
			{
				Log.Warning( $"[BONELAB] Could not load weapon animation graph {AnimGraph}." );
			}
		}
	}

	protected override void OnUpdate() => TryAttach();

	protected override void OnPreRender() => TryAttach();

	void TryAttach()
	{
		if ( attached || !Renderer.IsValid() || !GunRoot.IsValid() ) return;
		var weaponRoot = Renderer.GetBoneObject( "weapon_root" );
		if ( !weaponRoot.IsValid() ) return;

		GunRoot.Parent = weaponRoot;
		GunRoot.LocalPosition = GunAnchorPosition;
		GunRoot.LocalRotation = GunAnchorRotation;
		attached = true;
	}
}

/// <summary>Drives the first-person 1911 arm graph from the weapon model's standard animation hooks.</summary>
public sealed class BonelabWeaponViewModel : BaseWeaponModel
{
	public override void OnDeploy()
	{
		base.OnDeploy();
		if ( Renderer?.Animation.Graph is not null )
			Renderer.Animation.Parameters.TrySet( "b_empty", GetComponentInParent<BaseCombatWeapon>()?.Clip1 == 0 );
	}

	public override void OnAttack( Vector3? hitPoint = null, Vector3? origin = null )
	{
		base.OnAttack( hitPoint, origin );

		// Muzzle flash particles default to world space; keep first-person flashes attached through recoil and sway.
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
			var weapon = GetComponentInParent<BaseCombatWeapon>();
			parameters.TrySet( "b_empty", weapon?.Clip1 == 0 );
			if ( weapon is not null )
			{
				var duration = weapon.IncrementalReloading && weapon.ReloadStartTime > 0f ? weapon.ReloadStartTime : weapon.ReloadTime;
				parameters.TrySet( "reload_duration", duration );
			}
			parameters.TryTrigger( "b_reload" );
		}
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
	// Model-space attachment points converted from the 1911 prefab's FirePoint / EjectPoint transforms.
	static readonly Vector3 Muzzle = new( 4.26f, 0f, 0.35f );
	static readonly Vector3 Eject = new( -1.106f, 0f, 0.319f );

	PrefabFile prefab;

	protected override object Load()
	{
		var builder = new PrefabBuilder().WithName( Path );
		if ( kind == BonelabWeaponPrefabKind.Weapon )
		{
			builder.WithMetadata( "Title", "1911" )
				.WithMetadata( "Description", "BONELAB 1911 pistol." )
				.WithMetadata( "Group", Host.Title )
				.WithMetadata( "PreviewModel", "mount://bonelab/models/handgun_1911.vmdl" );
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

		// First-person arms driven by the 1911 animation graph (deploy, fire, dry fire, reload).
		var hands = new GameObject( root, true, "hands" );
		var handsRenderer = hands.AddComponent<SkinnedModelRenderer>( false );
		handsRenderer.Enabled = true;
		handsRenderer.UseAnimGraph = true;
		handsRenderer.CreateBoneObjects = true;
		handsRenderer.RenderOptions.Game = false;
		handsRenderer.RenderOptions.Overlay = true;
		handsRenderer.RenderOptions.Bloom = false;
		handsRenderer.RenderOptions.AfterUI = false;
		handsRenderer.RenderType = ModelRenderer.ShadowRenderType.Off;

		var model = new GameObject( root, true, "model" );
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
		loader.ModelPath = WeaponModel;
		loader.Renderer = renderer;

		var weaponModel = root.AddComponent<BonelabWeaponViewModel>();
		weaponModel.Renderer = handsRenderer;
		AddAttachments( model, weaponModel );

		var arms = root.AddComponent<BonelabFirstPersonArms>();
		arms.Renderer = handsRenderer;
		arms.GunRoot = model;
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
		var muzzle = new GameObject( model, true, "muzzle" ) { LocalPosition = Muzzle };
		var eject = new GameObject( model, true, "eject" ) { LocalPosition = Eject };
		weaponModel.MuzzleGameObject = muzzle;
		weaponModel.ShellEjectGameObject = eject;
		weaponModel.MuzzleEffect = GameObject.GetPrefab( "prefabs/effects/default_muzzleflash.prefab" );
		weaponModel.EjectBrass = GameObject.GetPrefab( "prefabs/effects/default_brasseject.prefab" );
		weaponModel.TracerEffect = GameObject.GetPrefab( "prefabs/effects/default_tracer.prefab" );
	}
}
