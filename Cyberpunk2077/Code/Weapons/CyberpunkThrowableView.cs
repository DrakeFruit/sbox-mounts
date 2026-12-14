namespace Cyberpunk2077;

// A grenade's model: the throw plays when the weapon attacks, and a new grenade is brought up after it
[Hide]
public sealed class CyberpunkThrowableView : CyberpunkWeaponModel
{
	public override void OnAttack( Vector3? hitPoint = null, Vector3? origin = null ) => Play( "throw", blend: true );

	protected override float OneShotRate( string sequence ) => sequence == "deploy" ? CyberpunkWeapon.ActionSpeed : 1;

	protected override void Resume()
	{
		if ( CurrentSequence == "throw" && Play( "deploy", blend: true ) ) return;

		PlayLoop();
	}
}
