namespace Cyberpunk2077;

internal enum MeleeHit { Miss, Hit, Deflect }

// A melee weapon's model. Its holder's swings, charging and blocking start sequences here; the world model, which only
// others see, holds still.
[Hide]
public sealed class CyberpunkMeleeView : CyberpunkWeaponModel
{
	bool _charging;
	bool _blocking;

	// Blocking is for the weapons whose clips have it
	internal bool CanBlock => Has( "block" );

	protected override bool HoldsPose => (_blocking && CanBlock) || (_charging && Has( "hold" ));

	protected override float OneShotRate( string sequence ) => sequence is "deploy" or "deploy_first" ? CyberpunkWeapon.ActionSpeed : 1;

	internal void Swing( string attack )
	{
		_charging = false;
		Play( attack, blend: true );
	}

	// The blow has landed: the swing carries on as the clip for what it struck, which starts from the pose the swing is in
	internal void Struck( string attack, MeleeHit hit )
	{
		var follow = hit switch { MeleeHit.Hit => MeleeMoves.Hit( attack ), MeleeHit.Deflect => MeleeMoves.Deflect( attack ), _ => null };
		if ( follow is not null && CurrentSequence == attack ) Play( follow, blend: true );
	}

	internal void Charge( bool charging )
	{
		if ( _charging == charging ) return;

		_charging = charging;
		if ( charging ) Play( "hold_start", blend: true );
		else Settle();
	}

	internal void Block( bool blocking )
	{
		if ( _blocking == blocking ) return;

		_blocking = blocking;
		if ( !Play( blocking ? "block_start" : "block_end", blend: true ) ) Settle();
	}

	protected override void Resume()
	{
		if ( _blocking && Play( "block", loop: true, blend: true ) ) return;
		if ( _charging && Play( "hold", loop: true, blend: true ) ) return;

		PlayLoop();
	}

	// The weapon's blows play as sequences of their own, started by its holder
	public override void OnAttack( Vector3? hitPoint = null, Vector3? origin = null )
	{
	}
}
