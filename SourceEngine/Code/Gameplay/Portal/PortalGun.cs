using System;

namespace Source1.Portals;

/// <summary>
/// weapon_portalgun: primary fire places the blue portal and secondary fire the orange one on the static surface
/// it's aimed at, fitted onto the surface the way Portal nudges a shot that overlaps an edge. Reload fizzles both.
/// </summary>
[Title( "Portal Gun" )]
[Category( "Portal" )]
public sealed class PortalGun : Weapon
{
	public PortalGun()
	{
		AttackDamageTags = [];
	}

	const float Range = 56755.84f;

	/// <summary>Which mount the portal sounds, textures and particles come from.</summary>
	[Property] public string MountName { get; set; } = "portal";

	[Sync( SyncFlags.FromHost )] public bool BluePlaced { get; private set; }
	[Sync( SyncFlags.FromHost )] public Vector3 BluePosition { get; private set; }
	[Sync( SyncFlags.FromHost )] public Rotation BlueRotation { get; private set; }
	[Sync( SyncFlags.FromHost )] public int BlueSerial { get; private set; }
	[Sync( SyncFlags.FromHost )] public bool OrangePlaced { get; private set; }
	[Sync( SyncFlags.FromHost )] public Vector3 OrangePosition { get; private set; }
	[Sync( SyncFlags.FromHost )] public Rotation OrangeRotation { get; private set; }
	[Sync( SyncFlags.FromHost )] public int OrangeSerial { get; private set; }

	PortalSurface _blue, _orange;
	int _blueSeen, _orangeSeen;

	protected override void OnStart()
	{
		base.OnStart();
		_ = WeaponSetup.ConfigureWeapon( this );
	}

	protected override void OnDestroy()
	{
		if ( _blue.IsValid() ) _blue.GameObject.Destroy();
		if ( _orange.IsValid() ) _orange.GameObject.Destroy();
		base.OnDestroy();
	}

	public override bool CanReload() => false;

	protected override void OnControl()
	{
		base.OnControl();
		if ( Input.Pressed( "reload" ) && (BluePlaced || OrangePlaced) ) Fizzle();
	}

	public override void PrimaryAttack()
	{
		SetNextFire( PrimaryDelay );
		Shoot( false );
	}

	public override void SecondaryAttack()
	{
		SetNextFire( PrimaryDelay );
		Shoot( true );
	}

	[Rpc.Host( NetFlags.OwnerOnly )]
	void Shoot( bool orange )
	{
		var aim = AimRay;
		var end = aim.Position + aim.Forward * Range;
		var hit = Trace( aim.Position, end ).Run();
		// Portal's shot carries on through pass-through surfaces (the orange light strips).
		for ( var i = 0; i < 4 && hit.Hit && (PortalSurfaceFlags.At( Scene, hit.HitPosition, hit.Normal ) & PortalSurfaceFlags.PassThrough) != 0; i++ )
			hit = Trace( hit.HitPosition + aim.Forward * 2, end ).Run();

		// A fizzler in the way eats the shot.
		var shotEnd = hit.Hit ? hit.HitPosition : end;
		foreach ( var cleanser in PortalVolume.All( Scene, PortalVolume.Kinds.Cleanser ) )
		{
			if ( !cleanser.Intersect( aim.Position, shotEnd, out var fraction, out var normal, out var inside ) || inside ) continue;
			var at = aim.Position + (shotEnd - aim.Position) * fraction;
			ShotEffects( orange, false, at, normal.IsNearZeroLength ? -aim.Forward : normal, Game.Random.Next(), true );
			return;
		}

		var position = hit.HitPosition;
		var rotation = PortalPlacement.Orientation( hit.Normal, aim.Forward );
		var placed = hit.Hit && Portalable( hit ) && Placement( orange ).Verify( ref position, rotation, h => Portalable( h ) );
		if ( placed && orange )
		{
			OrangePosition = position;
			OrangeRotation = rotation;
			OrangePlaced = true;
			OrangeSerial++;
		}
		else if ( placed )
		{
			BluePosition = position;
			BlueRotation = rotation;
			BluePlaced = true;
			BlueSerial++;
		}
		ShotEffects( orange, placed, shotEnd, hit.Hit ? hit.Normal : -aim.Forward, Game.Random.Next(), false );
	}

	[Rpc.Host( NetFlags.OwnerOnly )]
	void Fizzle()
	{
		if ( !BluePlaced && !OrangePlaced ) return;
		BluePlaced = OrangePlaced = false;
		BlueSerial++;
		OrangeSerial++;
		FizzleEffects();
	}

	/// <summary>CTriggerPortalCleanser touching a player: both of this gun's portals fizzle. Host only.</summary>
	public bool FizzleFromCleanser()
	{
		if ( !Networking.IsHost || (!BluePlaced && !OrangePlaced) ) return false;
		BluePlaced = OrangePlaced = false;
		BlueSerial++;
		OrangeSerial++;
		FizzleEffects();
		return true;
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void ShotEffects( bool orange, bool placed, Vector3 end, Vector3 normal, int seed, bool cleanser )
	{
		Sounds.PlayWeaponSound( this, orange ? "double_shot" : "single_shot", seed );
		(WeaponModel as ViewModel)?.OnThrow( "fire1" );
		if ( Owner is { IsProxy: false, ThirdPerson: false } && !Application.IsDedicatedServer )
			ViewPunch.Apply( Owner, new Angles( Game.Random.Float( -1, -0.5f ), Game.Random.Float( -0.5f, 0.5f ), 0 ), reset: false );
		if ( placed || Application.IsDedicatedServer ) return;

		var transform = new Transform( end + normal, Rotation.LookAt( normal ) );
		var effect = orange ? "portal_2" : "portal_1";
		MountedEffects.Spawn( cleanser ? $"{effect}_cleanser" : $"{effect}_badsurface", transform, MountName );
		if ( Sounds.Sound( "Portal.fizzle_invalid_surface", MountName ) is { } sound ) Sound.Play( sound, end );
	}

	[Rpc.Broadcast( NetFlags.HostOnly )]
	void FizzleEffects()
	{
		(WeaponModel as ViewModel)?.OnThrow( "fizzle" );
	}

	protected override void OnUpdate()
	{
		base.OnUpdate();
		UpdatePortal( ref _blue, ref _blueSeen, false, BluePlaced, BluePosition, BlueRotation, BlueSerial );
		UpdatePortal( ref _orange, ref _orangeSeen, true, OrangePlaced, OrangePosition, OrangeRotation, OrangeSerial );
		if ( _blue.IsValid() ) _blue.Linked = _orange.IsValid() && _orange.Active ? _orange : null;
		if ( _orange.IsValid() ) _orange.Linked = _blue.IsValid() && _blue.Active ? _blue : null;
	}

	/// <summary>Builds this client's copy of a portal from the host's placement, with its open and close effects.</summary>
	void UpdatePortal( ref PortalSurface surface, ref int seen, bool orange, bool placed, Vector3 position, Rotation rotation, int serial )
	{
		if ( seen == serial && (surface.IsValid() && surface.Active) == placed ) return;
		var changed = seen != serial;
		seen = serial;
		var color = orange ? "red" : "blue";
		var effects = orange ? "portal_2" : "portal_1";

		if ( surface.IsValid() && surface.Active && changed )
		{
			// The old spot closes whether the portal moved or was fizzled.
			var old = surface.WorldTransform;
			if ( !Application.IsDedicatedServer )
			{
				MountedEffects.Spawn( $"{effects}_close", old, MountName );
				if ( Sounds.Sound( $"Portal.close_{color}", MountName ) is { } close ) Sound.Play( close, old.Position );
			}
		}

		if ( !placed )
		{
			if ( surface.IsValid() ) surface.GameObject.Enabled = false;
			return;
		}

		if ( !surface.IsValid() )
		{
			var go = new GameObject( false, orange ? "Orange portal" : "Blue portal" );
			go.Flags |= GameObjectFlags.NotSaved;
			go.NetworkMode = NetworkMode.Never;
			surface = go.AddComponent<PortalSurface>();
			surface.IsSecondary = orange;
			surface.MountName = MountName;
		}

		surface.WorldTransform = new Transform( position, rotation );
		surface.GameObject.Enabled = true;
		surface.Reopen();
		var other = orange ? _blue : _orange;
		if ( other.IsValid() && other.Active ) other.Disturb();
		if ( Application.IsDedicatedServer ) return;
		MountedEffects.Spawn( $"{effects}_success", surface.WorldTransform, MountName );
		if ( Sounds.Sound( $"Portal.open_{color}", MountName ) is { } open ) Sound.Play( open, position );
	}

	SceneTrace Trace( Vector3 from, Vector3 to ) => Scene.Trace.Ray( from, to )
		.IgnoreGameObjectHierarchy( AimIgnoreRoot )
		.WithoutTags( "trigger", "player", "playercontroller", PortalSurface.Tag );

	/// <summary>
	/// Only the static world takes portals: not props (static ones included), movers, glass, water, sky,
	/// or brush sides with %noportal materials.
	/// </summary>
	bool Portalable( in SceneTraceResult hit ) =>
		hit.Body is { IsValid: true, BodyType: PhysicsBodyType.Static }
		&& !hit.HasTag( "source1_window" ) && !hit.HasTag( "source1_sky" ) && !hit.HasTag( "source1_water" )
		&& !hit.StartedSolid
		&& !IsStudioModel( hit.GameObject )
		&& !(hit.Surface?.ResourceName?.Contains( "glass", StringComparison.OrdinalIgnoreCase ) ?? false)
		&& PortalSurfaceFlags.At( Scene, hit.HitPosition, hit.Normal ) == 0;

	/// <summary>Portal never puts portals on models, which includes the map's static props.</summary>
	static bool IsStudioModel( GameObject go ) =>
		go.IsValid() && go.GetComponent<ModelRenderer>()?.Model?.ResourcePath is { } path && path.Contains( ".mdl", StringComparison.OrdinalIgnoreCase );

	/// <summary>The other open portals, every one but the portal this shot replaces.</summary>
	PortalPlacement Placement( bool orange )
	{
		var replacing = orange ? _orange : _blue;
		var others = Scene.GetAllComponents<PortalSurface>()
			.Where( p => p.Active && p != replacing )
			.Select( p => p.WorldTransform )
			.ToList();
		return new PortalPlacement( Scene, Trace, others );
	}
}
