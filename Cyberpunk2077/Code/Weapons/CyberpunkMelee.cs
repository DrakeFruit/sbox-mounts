namespace Cyberpunk2077;

// A melee weapon. Tapping attack swings the next blow of its combo; holding it charges a heavy one that lands on release;
// the other button blocks. A blow lands partway through its swing, and what it struck decides how the swing carries on.
[Hide]
public sealed class CyberpunkMelee : CyberpunkWeaponBase
{
	// A press released within this long is a light attack
	const float TapTime = 0.22f;

	// The combo starts over if the next blow doesn't begin this long after the last one's recovery
	const float ComboWindow = 0.6f;

	// Inches around the swing's line that still count as struck
	const float SwingRadius = 12;

	const float HeavyScale = 2;
	const float Force = 1000;

	const float DefaultCombo = 0.5f;
	const float DefaultReach = 2;

	MeleeMove[] _light;
	MeleeMove[] _heavy;

	bool _charging;
	bool _chargeShown;
	TimeSince _sinceDown;

	MeleeMove? _swing;
	MeleeMove? _queued;
	bool _queuedHeavy;
	bool _struck;
	bool _heavySwing;
	TimeSince _sinceSwing;
	float _lastDuration;
	int _combo;
	int _heavyCombo;

	// The moves are the weapon's clips with their timings (see MeleeMoves.Format)
	[Property, Hide] public string LightMoves { get; set; }
	[Property, Hide] public string HeavyMoves { get; set; }

	// Per light blow; a heavy one deals more. Range is in inches.
	[Property, Hide] public float Damage { get; set; }
	[Property, Hide] public float Range { get; set; }

	public bool IsBlocking { get; private set; }

	MeleeMove[] Light => _light ??= MeleeMoves.Parse( LightMoves );
	MeleeMove[] Heavy => _heavy ??= MeleeMoves.Parse( HeavyMoves );

	CyberpunkMeleeView View => ViewModel.IsValid() ? ViewModel.GetComponent<CyberpunkMeleeView>() : null;

	// The next blow may begin once the last has recovered, and the weapon is drawn
	bool Ready => NextPrimaryFire <= 0 && (_swing is not { } swing || _sinceSwing >= swing.Recover);

	internal void Setup( WeaponDefinition definition, in WeaponStats stats, in WeaponTimings timings, IEnumerable<MeleeMove> light, IEnumerable<MeleeMove> heavy )
	{
		var info = definition.ClassInfo;
		Identify( definition, timings );

		// The weapon strikes, not shoots: no magazine, and what it hits takes melee damage
		UsesAmmo = false;
		UsesClips = false;
		PrimaryAutomatic = false;
		AttackDamageTags = ["melee"];

		Range = (stats.Reach ?? DefaultReach) * RedSpace.MetersToInches;
		Damage = (stats.Dps ?? info.Dps) * (stats.ComboDuration ?? DefaultCombo) * CyberpunkWeapon.DamageScale;
		LightMoves = MeleeMoves.Format( light );
		HeavyMoves = MeleeMoves.Format( heavy );
	}

	protected override CyberpunkWeaponModel AddModel( GameObject go ) => go.AddComponent<CyberpunkMeleeView>();

	protected override void OnControl()
	{
		UpdateBlock();
		UpdateAttack();
	}

	void UpdateBlock()
	{
		var wants = Input.Down( "attack2" ) && View is not { CanBlock: false } && !_charging && _swing is null && _queued is null;
		if ( wants == IsBlocking ) return;

		IsBlocking = wants;
		View?.Block( wants );
	}

	void UpdateAttack()
	{
		if ( _swing is { } swing )
		{
			if ( !_struck && _sinceSwing >= swing.Strike ) Strike( swing );
			if ( _sinceSwing >= swing.Duration ) _swing = null;
		}

		if ( !IsBlocking && !_charging && Input.Pressed( "attack1" ) && Light.Length > 0 )
		{
			_charging = true;
			_chargeShown = false;
			_sinceDown = 0;
		}

		if ( _charging )
		{
			if ( !Input.Down( "attack1" ) )
			{
				_charging = false;
				var heavy = _sinceDown >= TapTime && Heavy.Length > 0;
				_queuedHeavy = heavy;
				_queued = heavy ? Heavy[_heavyCombo++ % Heavy.Length] : NextLight();
			}
			else if ( !_chargeShown && _sinceDown >= TapTime && Heavy.Length > 0 )
			{
				_chargeShown = true;
				View?.Charge( true );
			}
		}

		if ( _queued is { } next && Ready )
		{
			_queued = null;
			Begin( next, _queuedHeavy );
		}
	}

	// The combo's next blow, which starts over once the last has long passed
	MeleeMove NextLight()
	{
		if ( _sinceSwing > _lastDuration + ComboWindow ) _combo = 0;
		return Light[_combo++ % Light.Length];
	}

	void Begin( MeleeMove move, bool heavy )
	{
		_swing = move;
		_lastDuration = move.Duration;
		_heavySwing = heavy;
		_struck = false;
		_sinceSwing = 0;
		View?.Swing( move.Name );
	}

	// Traces from the eye, wider if the narrow ray finds nothing, as the sandbox's melee weapons do
	void Strike( MeleeMove swing )
	{
		_struck = true;

		var ray = AimRay;
		var trace = BulletTrace( ray, Range, 0 ).Run();
		if ( !trace.Hit ) trace = BulletTrace( ray, Range, SwingRadius ).Run();

		var scale = _heavySwing ? HeavyScale : 1;
		ShootBullet( trace, Damage * scale, Force * scale, hitboxTags: true );
		ShootEffects( new ShotEffect( trace.HitPosition, trace.Hit, trace.Normal, trace.GameObject, trace.Surface ) );

		View?.Struck( swing.Name, trace.Hit ? Classify( trace.GameObject ) : MeleeHit.Miss );
	}

	// What takes the blow or gets pushed by it is struck; anything else turns it aside
	static MeleeHit Classify( GameObject target ) =>
		target.IsValid() && (target.GetComponentInParent<IDamageable>() is not null || target.GetComponentInParent<Rigidbody>() is not null) ? MeleeHit.Hit : MeleeHit.Deflect;

	protected override void OnHolstered()
	{
		base.OnHolstered();

		View?.Block( false );
		IsBlocking = false;
		_charging = false;
		_swing = null;
		_queued = null;
	}

	protected override void OnShootEffects( ShotEffect shot )
	{
		base.OnShootEffects( shot );

		// The holder hears their own swing in the view model's clips
		if ( !shot.NoEvents && (IsProxy || Owner is { ThirdPerson: true }) ) WeaponSounds.Play( Definition, "whoosh", SoundPosition );
	}

	// A bullet's ricochet would sound wrong: the weapon sounds its own blow
	protected override void OnShootImpact( in ShotEffect shot )
	{
		if ( !shot.Hit || !shot.HitObject.IsValid() ) return;

		var sound = Classify( shot.HitObject ) == MeleeHit.Hit ? Definition.HitSound : Definition.DeflectSound;
		WeaponSounds.Play( sound, shot.HitPosition );
		ImpactPrefab( shot.HitObject, shot.Surface, shot.HitPosition, shot.Normal, GetShotDirection( shot ) );
	}

	public override void DrawCrosshair( Painter painter, Vector2 center ) => WeaponCrosshair.Draw( painter, center, IsBlocking ? 0 : 1, dotOnly: true );
}
