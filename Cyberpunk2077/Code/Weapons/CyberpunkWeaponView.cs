namespace Cyberpunk2077;

// A firearm's model: besides the shared motion, it fires, dry fires, reloads and raises its sights with its holder
[Hide]
public sealed class CyberpunkWeaponView : CyberpunkWeaponModel
{
	bool _aiming;
	bool _hasSights;

	CyberpunkWeapon Gun => (CyberpunkWeapon)Weapon;

	protected override bool Sighted => _aiming && _hasSights;

	protected override bool IsBusy => Weapon.IsReloading;

	protected override void OnModelStart()
	{
		_hasSights = !IsWorldModel && Has( "aim_idle" );

		// The weapons have no bone for their ejection port, so brass would come out of the model's origin
		EjectBrass = null;
		Renderer.CreateAttachments = true;
		MuzzleGameObject = Renderer.GetAttachmentObject( WeaponModelBuilder.MuzzleAttachment );
	}

	public override void OnAttack( Vector3? hitPoint = null, Vector3? origin = null )
	{
		base.OnAttack( hitPoint, origin );

		// The flash is parented to the muzzle, but its particles are simulated in world space: keep them on the
		// muzzle as the weapon recoils and sways
		if ( MuzzleGameObject.IsValid() )
		{
			foreach ( var effect in MuzzleGameObject.GetComponentsInChildren<ParticleEffect>( true ) )
				effect.LocalSpace = 1;
		}

		Play( Sighted ? Pick( "aim_fire", "fire" ) : "fire", blend: IsTransition( CurrentSequence ) );
	}

	public override void OnDryFire()
	{
		base.OnDryFire();
		if ( !Weapon.IsReloading && !Sighted ) Play( "dry_fire", blend: true );
	}

	public override void OnReloadStart() => Play( Weapon.Clip1 == 0 ? Pick( "reload_empty", "reload" ) : Pick( "reload", "reload_empty" ), blend: true );

	protected override void UpdateView()
	{
		if ( Gun.IsAiming == _aiming ) return;

		_aiming = Gun.IsAiming;
		if ( HeardByHolder ) WeaponSounds.Play( Weapon.Definition, _aiming ? "aim_enter" : "aim_exit", null, 0.6f );

		if ( IsLooping && _hasSights ) Settle();
		else if ( IsInterruptible( CurrentSequence ) && _hasSights ) Play( Sighted ? "aim_in" : "aim_out", blend: true );
		else if ( IsTransition( CurrentSequence ) ) Play( Sighted ? "aim_in" : "aim_out", blend: true, from: 1 - Renderer.Sequence.TimeNormalized );
	}

	static bool IsTransition( string sequence ) => sequence is "aim_in" or "aim_out";

	protected override bool IsInterruptible( string sequence ) => sequence is "fire" or "aim_fire" or "dry_fire" or "jump" or "land";

	protected override float OneShotRate( string sequence ) => IsTransition( sequence ) ? 1 : CyberpunkWeapon.ActionSpeed;

	protected override void Resume()
	{
		var endsSighted = CurrentSequence is "aim_in" or "aim_idle" or "aim_walk" or "aim_fire";
		if ( !_hasSights || Sighted == endsSighted ) PlayLoop();
		else Play( Sighted ? "aim_in" : "aim_out", blend: true );
	}
}
