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
	// First-person placement relative to the camera (forward, right, down).
	static readonly Vector3 ViewOffset = new( 16f, -5.0f, -3.5f );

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
				case BonelabWeaponPrefabKind.ViewModel: BuildModel( root, true ); break;
				case BonelabWeaponPrefabKind.WorldModel: BuildModel( root, false ); break;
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

	static void BuildModel( GameObject root, bool viewModel )
	{
		root.Name = viewModel ? "1911_vm" : "1911_wm";
		root.NetworkMode = viewModel ? NetworkMode.Never : NetworkMode.Never;

		var weaponModel = root.AddComponent<BaseWeaponModel>();
		var model = new GameObject( root, true, "model" ) { LocalPosition = viewModel ? ViewOffset : Vector3.Zero };
		var renderer = model.AddComponent<SkinnedModelRenderer>( false );
		renderer.UseAnimGraph = false;
		renderer.Enabled = false;
		if ( viewModel )
		{
			renderer.RenderOptions.Game = false;
			renderer.RenderOptions.Overlay = true;
			renderer.RenderOptions.Bloom = false;
			renderer.RenderOptions.AfterUI = false;
			renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		}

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
