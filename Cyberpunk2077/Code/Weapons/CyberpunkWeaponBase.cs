namespace Cyberpunk2077;

// What the mount's weapons share: which weapon they are, and how its models are made and placed
[Hide]
public abstract class CyberpunkWeaponBase : BaseCombatWeapon
{
	WeaponDefinition _definition;
	readonly ViewModelMotion _motion = new();

	[Property, Hide] public string WeaponId { get; set; }

	internal WeaponDefinition Definition => _definition ??= WeaponCatalog.Find( WeaponId );

	internal bool FirstDeploy { get; set; } = true;

	// How far the holder has the weapon raised to their eye, which calms the view's sway
	protected virtual float RaisedBlend => 0;

	protected Vector3? SoundPosition => !IsProxy && Owner is { ThirdPerson: false } ? null : GetMuzzleTransform().Position;

	private protected void Identify( WeaponDefinition definition, in WeaponTimings timings )
	{
		_definition = definition;
		WeaponId = definition.Id;
		DisplayName = definition.Title;
		HoldType = definition.HoldType ?? definition.ClassInfo.HoldType;
		DeployTime = timings.Deploy / CyberpunkWeapon.ActionSpeed;
	}

	protected abstract CyberpunkWeaponModel AddModel( GameObject go );

	protected override async Task OnLoad()
	{
		await base.OnLoad();

		if ( !Networking.IsHost ) await Sandbox.Mounting.Directory.Mount( GameMount.MountIdent );
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();

		if ( GetComponent<SkinnedModelRenderer>( true ) is { } loose ) loose.Enabled = !IsHeld;
	}

	protected override void PlaceViewModel( CameraComponent camera, in CameraView view )
	{
		base.PlaceViewModel( camera, in view );

		if ( ViewModel.IsValid() && Owner is { } owner )
			ViewModel.WorldTransform = ViewModel.WorldTransform.ToWorld( _motion.Offset( owner, view.Rotation, RaisedBlend ) );
	}

	protected override void CreateViewModel()
	{
		if ( ViewModel.IsValid() || IsProxy || Holder is not PlayerController || Definition is null ) return;
		if ( Model.Load( WeaponDefinition.MountPath( Definition.ViewModelPath, "vmdl" ) ) is not { IsError: false } model ) return;

		var go = new GameObject( GameObject, false, DisplayName );
		go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved | GameObjectFlags.Absolute;
		go.Tags.Add( "firstperson", "viewmodel" );

		var renderer = go.AddComponent<SkinnedModelRenderer>();
		renderer.Model = model;
		renderer.UseAnimGraph = false;
		renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		renderer.RenderOptions.Game = false;
		renderer.RenderOptions.Overlay = true;

		var view = AddModel( go );
		view.Renderer = renderer;
		view.Weapon = this;

		go.Enabled = true;
		ViewModel = go;
	}

	// The engine hands the weapon's attack, reload and deploy events to the view model while it's drawn, else to this one:
	// what other players see, and what the holder sees in third person
	protected override void CreateWorldModel()
	{
		DestroyWorldModel();
		if ( !HolderRenderer.IsValid() || Definition is null ) return;
		if ( Model.Load( WeaponDefinition.MountPath( Definition.WorldModelPath, "vmdl" ) ) is not { IsError: false } model ) return;

		// The model has its grip at the origin and points down +X, as hold bones expect
		var go = new GameObject( HolderRenderer.GetBoneObject( HoldBone ) ?? GameObject, false, DisplayName );
		go.Flags |= GameObjectFlags.NotNetworked | GameObjectFlags.NotSaved;

		var renderer = go.AddComponent<SkinnedModelRenderer>();
		renderer.Model = model;
		renderer.UseAnimGraph = false;

		var view = AddModel( go );
		view.Renderer = renderer;
		view.Weapon = this;
		view.IsWorldModel = true;

		go.Enabled = true;
		WorldModel = go;
	}
}
