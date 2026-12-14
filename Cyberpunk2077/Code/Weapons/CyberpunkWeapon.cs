namespace Cyberpunk2077;

[Hide]
public sealed class CyberpunkWeapon : CyberpunkWeaponBase
{
	const float AimFieldOfViewScale = 0.8f;
	const float AimSpreadScale = 0.2f;

	const float AimTime = 0.15f;

	// Deploy, reload and the other one-shot animations play this much faster than the game's, and their timers follow
	internal const float ActionSpeed = 1.4f;

	// A shot's damage is the game's damage per second over the time it takes, scaled to the sandbox's health pools
	internal const float DamageScale = 1.5f;

	const float DefaultCycleTime = 0.2f;
	const int DefaultMagazineCapacity = 12;
	const float DefaultRange = 8192;

	float _aimBlend;

	// Reload clips' lengths; the sandbox's timer follows the one for the magazine's state
	[Property, Hide] public float PartialReloadTime { get; set; }
	[Property, Hide] public float EmptyReloadTime { get; set; }

	public bool IsAiming { get; private set; }

	public override Vector2 CurrentSpread => base.CurrentSpread * (IsAiming ? AimSpreadScale : 1);

	protected override float RaisedBlend => _aimBlend;

	internal void Setup( WeaponDefinition definition, in WeaponStats stats, in WeaponTimings timings )
	{
		var info = definition.ClassInfo;
		Identify( definition, timings );

		UsesAmmo = true;
		UsesClips = true;
		PrimaryAutomatic = definition.Automatic;
		PrimaryDelay = stats.CycleTime ?? DefaultCycleTime;
		ClipMaxSize = stats.MagazineCapacity ?? DefaultMagazineCapacity;

		var pellets = info.Pellets ? stats.Pellets ?? 1 : 1;
		var spread = info.Pellets ? stats.Spread ?? info.Spread : info.Spread;
		Ballistics = new()
		{
			Damage = (stats.Dps ?? info.Dps) * PrimaryDelay * DamageScale / pellets,
			Pellets = pellets,
			Range = stats.Range is { } meters ? meters * RedSpace.MetersToInches : DefaultRange,
			Radius = 0,
			SpreadBase = Vector2.One * spread,
			SpreadGrowth = Vector2.One * info.SpreadGrowth,
		};

		PartialReloadTime = timings.Reload;
		EmptyReloadTime = timings.EmptyReload;
		ReloadTime = PartialReloadTime / ActionSpeed;
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();

		if ( !IsReloading ) ReloadTime = (Clip1 == 0 ? EmptyReloadTime : PartialReloadTime) / ActionSpeed;
	}

	protected override bool WantsSecondaryAttack() => false;

	protected override void Think()
	{
		base.Think();
		IsAiming = Input.Down( "attack2" ) && !IsReloading;
	}

	protected override void OnHolstered()
	{
		base.OnHolstered();
		IsAiming = false;
		_aimBlend = 0;
	}

	protected override void ModifyCamera( CameraComponent camera, ref CameraView view )
	{
		base.ModifyCamera( camera, ref view );

		_aimBlend = _aimBlend.Approach( IsAiming && Owner is { ThirdPerson: false } ? 1 : 0, Time.Delta / AimTime );
		view.FieldOfView *= MathX.Lerp( 1, AimFieldOfViewScale, Sandbox.Utility.Easing.EaseInOut( _aimBlend ) );
	}

	// Gone by the time the sights are halfway up
	public override void DrawCrosshair( Painter painter, Vector2 center ) =>
		WeaponCrosshair.Draw( painter, center, 1 - Math.Clamp( _aimBlend * 2, 0, 1 ) );

	public override void DryFire()
	{
		base.DryFire();
		WeaponSounds.Play( Definition, "dry_fire", SoundPosition );
	}

	protected override CyberpunkWeaponModel AddModel( GameObject go ) => go.AddComponent<CyberpunkWeaponView>();

	protected override void OnShootEffects( ShotEffect shot )
	{
		base.OnShootEffects( shot );
		if ( !shot.NoEvents ) WeaponSounds.Play( Definition, "fire", SoundPosition );
	}
}
