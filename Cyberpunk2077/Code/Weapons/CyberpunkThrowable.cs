namespace Cyberpunk2077;

// A grenade: attack throws it, and a new one comes up. It explodes a few seconds after leaving the hand.
[Hide]
public sealed class CyberpunkThrowable : CyberpunkWeaponBase
{
	// Inches a second
	const float ThrowSpeed = 900;

	// Where the grenade leaves the hand, from the eye
	static readonly Vector3 Muzzle = new( 24, -8, -6 );

	const float DefaultDamage = 135;
	const float DefaultRadius = 4;

	TimeUntil _release;
	bool _releasing;

	[Property, Hide] public float Damage { get; set; }
	[Property, Hide] public float Radius { get; set; }

	// How long the throw animation lasts
	[Property, Hide] public float ThrowTime { get; set; }

	internal void Setup( WeaponDefinition definition, in WeaponStats stats, in WeaponTimings timings, float throwTime )
	{
		Identify( definition, timings );

		// Grenades are endless: the weapon is the item, not a stack of them
		UsesAmmo = false;
		UsesClips = false;
		PrimaryAutomatic = false;

		ThrowTime = throwTime;
		Damage = stats.BlastDamage ?? DefaultDamage;
		Radius = (stats.BlastRadius ?? DefaultRadius) * RedSpace.MetersToInches;
	}

	protected override CyberpunkWeaponModel AddModel( GameObject go ) => go.AddComponent<CyberpunkThrowableView>();

	protected override void OnControl()
	{
		if ( _releasing && _release )
		{
			_releasing = false;
			Release();
		}

		if ( Input.Pressed( "attack1" ) && CanPrimaryAttack() ) Throw();
	}

	void Throw()
	{
		_releasing = true;
		_release = WeaponSequence.ThrowRelease;
		SetNextFire( ThrowTime + DeployTime );

		// Plays the throw on the view model, and the holder's attack gesture for everyone
		ShootEffects();
	}

	void Release()
	{
		var aim = AimRay;
		var position = aim.Position + Rotation.LookAt( aim.Forward ) * Muzzle;
		SpawnGrenade( position, aim.Forward * ThrowSpeed + (Owner?.Velocity ?? Vector3.Zero) );
	}

	[Rpc.Host]
	void SpawnGrenade( Vector3 position, Vector3 velocity )
	{
		if ( !Rpc.Caller.IsHost && Rpc.Caller != Network.Owner ) return;

		var go = new GameObject( true, Definition.Title ) { WorldPosition = position };
		go.Tags.Add( "projectile" );

		go.AddComponent<ModelRenderer>().Model = Model.Load( WeaponDefinition.MountPath( Definition.WorldModelPath, "vmdl" ) );
		go.AddComponent<SphereCollider>().Radius = 3;

		var body = go.AddComponent<Rigidbody>();
		body.Velocity = velocity;
		body.AngularVelocity = Vector3.Random * 8;

		var grenade = go.AddComponent<GrenadeProjectile>();
		grenade.Damage = Damage;
		grenade.Radius = Radius;
		grenade.Attacker = Attacker;

		go.NetworkSpawn();
	}

	// The throw has its own effects, and no bullet to mark where it lands
	protected override void OnShootImpact( in ShotEffect shot )
	{
	}

	protected override void OnHolstered()
	{
		base.OnHolstered();
		_releasing = false;
	}

	public override void DrawCrosshair( Painter painter, Vector2 center ) => WeaponCrosshair.Draw( painter, center, 1, dotOnly: true );
}

// Explodes where it is when its fuse runs out, whatever it has landed on. Host only: the explosion is networked.
[Hide]
public sealed class GrenadeProjectile : Component
{
	const string ExplosionPrefab = "/prefabs/engine/explosion_med.prefab";

	const float Fuse = 3;
	const float ForceScale = 1;

	[Sync] TimeSince SinceThrown { get; set; }
	bool _exploded;

	[Property] public float Damage { get; set; }
	[Property] public float Radius { get; set; }

	// Credited with the damage
	public GameObject Attacker { get; set; }

	protected override void OnEnabled() => SinceThrown = 0;

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost || _exploded || SinceThrown < Fuse ) return;

		_exploded = true;
		Explode();
		GameObject.Destroy();
	}

	// The sandbox's explosion prefab carries the effects and sound, and a RadiusDamage the blast is configured on
	void Explode()
	{
		var prefab = ResourceLibrary.Get<PrefabFile>( ExplosionPrefab );
		if ( prefab is null ) return;

		var explosion = GameObject.Clone( prefab, new CloneConfig { Transform = WorldTransform, StartEnabled = false } );
		if ( !explosion.IsValid() ) return;

		explosion.RunEvent<RadiusDamage>( blast =>
		{
			blast.Radius = Radius;
			blast.PhysicsForceScale = ForceScale;
			blast.DamageAmount = Damage;
			blast.Attacker = Attacker.IsValid() ? Attacker : explosion;
			blast.Ignore = GameObject;
			blast.DamageTags ??= new();
			blast.DamageTags.Add( "explosion" );
		}, FindMode.EverythingInSelfAndDescendants );

		explosion.Enabled = true;
		explosion.NetworkSpawn( true, null );
	}
}
