using Cyberpunk2077.Red;

namespace Cyberpunk2077;

// PartClip defaults to Clip; parts without it stay at rest. Fallback and LayerFallback stand in for clips a weapon lacks;
// a sequence without its clip is skipped. A transition (From set) moves the arms from the first pose of From to the first
// pose of Clip over Duration seconds along Ease, pushing them away from the camera by PushDistance * Push.
// World sequences are also baked into the world model, where only the weapon's parts move, and NeedsPartClip skips the
// sequence on weapons whose parts have no PartClip. From HideWeaponAt seconds on, the weapon's parts shrink away (a thrown grenade).
internal readonly record struct WeaponSequence( string Name, string Clip, string Layer = null, string PartClip = null, bool Looping = false,
	string From = null, float Duration = 0, Func<float, float> Ease = null, Func<float, float> Push = null,
	string Fallback = null, string LayerFallback = null, bool World = false, bool NeedsPartClip = false, float HideWeaponAt = 0 )
{
	public const string RestClip = "idlepose_shoulder";
	public const string MeleeRestClip = "melee_idlepose";
	public const string GrenadeRestClip = "grenade_idlepose_shoulder";

	// The grenade's throw clip doesn't mark where the grenade is let go: this far into the arm's swing, in seconds
	public const string ThrowClip = "throw_RH";
	public const float ThrowRelease = 0.3f;

	public const string AimClip = "idlepose_ironsight";

	// The slide held back, as the part clips pose an empty weapon
	public const string EmptyClip = "weapon_empty";

	// Raising the sights pushes the weapon out, then pulls it back to the eye, settling just past it; lowering pushes it
	// out first, then drops it back to the shoulder. The second move starts a little before the first ends.
	const float RaiseTime = 0.25f;
	const float LowerTime = 0.18f;

	// Meters
	public const float PushDistance = 0.05f;

	const float FirstMoveEnds = 0.6f;

	static Func<float, float> First( Func<float, float> ease ) => t => ease( Math.Min( t / FirstMoveEnds, 1 ) );
	static Func<float, float> Second( Func<float, float> ease ) => t => ease( Math.Max( (t - (1 - FirstMoveEnds)) / FirstMoveEnds, 0 ) );

	static Func<float, float> OutAndBack( Func<float, float> outward, Func<float, float> back ) => t => First( outward )( t ) - Second( back )( t );

	// Ease out back: overshoots by about 5% two thirds of the way through
	static float Settle( float t )
	{
		const float overshoot = 1.2f;
		var u = t - 1;
		return 1 + (overshoot + 1) * u * u * u + overshoot * u * u;
	}

	// Properties rather than fields: hotloading keeps static fields' old values, so models built after a code reload
	// would miss new sequences
	public static IReadOnlyList<WeaponSequence> For( WeaponKind kind, AnimSet arms, int attacks ) => kind switch
	{
		WeaponKind.Melee => Melee( arms, attacks ),
		WeaponKind.Throwable => Throwable,
		_ => Firearm,
	};

	// The clip the arms hold their weapon at rest in; weapons are turned and the camera placed by it
	public static string RestFor( WeaponKind kind ) => kind switch
	{
		WeaponKind.Melee => MeleeRestClip,
		WeaponKind.Throwable => GrenadeRestClip,
		_ => RestClip,
	};

	static IReadOnlyList<WeaponSequence> Throwable =>
	[
		new( "idle", GrenadeRestClip, Layer: "grenade_add_idle_shoulder", Looping: true ),
		new( "deploy", "grenade_equip" ),
		new( "walk", GrenadeRestClip, Layer: "grenade_add_jog_weapon_0", Looping: true ),
		new( "jog", GrenadeRestClip, Layer: "grenade_add_jog_weapon_0", Looping: true ),
		new( "throw", ThrowClip, HideWeaponAt: ThrowRelease ),
	];

	public static IReadOnlyList<WeaponSequence> Firearm =>
	[
		new( "idle", RestClip, Layer: "add_idle_shoulder", Looping: true, World: true ),
		new( "deploy", "equip", World: true ),
		new( "deploy_first", "first_equip", Fallback: "equip" ),
		new( "fire", RestClip, Layer: "add_recoil_single_shot_shoulder", PartClip: "recoil_shoulder", World: true ),
		new( "dry_fire", RestClip, PartClip: EmptyClip, World: true, NeedsPartClip: true ),
		new( "aim_idle", AimClip, Layer: "add_idle_ironsight", PartClip: RestClip, Looping: true ),
		new( "aim_fire", AimClip, Layer: "add_recoil_single_shot_ironsight", PartClip: "recoil_shoulder", LayerFallback: "add_recoil_single_shot_shoulder" ),
		new( "aim_in", AimClip, PartClip: RestClip, From: RestClip, Duration: RaiseTime,
			Ease: First( Sandbox.Utility.Easing.CubicOut ), Push: OutAndBack( Sandbox.Utility.Easing.CubicOut, Settle ) ),
		new( "aim_out", RestClip, PartClip: RestClip, From: AimClip, Duration: LowerTime,
			Ease: Second( Sandbox.Utility.Easing.EaseInOut ), Push: OutAndBack( Sandbox.Utility.Easing.EaseInOut, Sandbox.Utility.Easing.EaseInOut ) ),
		new( "reload", "reload", Fallback: "reload_01", World: true ),
		new( "reload_empty", "empty_reload", Fallback: "empty_reload_01", World: true ),

		// Walking is the sandbox's crouch, jogging its walk
		new( "walk", RestClip, Layer: "add_walk_weapon_0", Looping: true ),
		new( "jog", RestClip, Layer: "add_jog_weapon_0", Looping: true ),
		new( "aim_walk", AimClip, Layer: "add_walk_weapon_ironsight_0", PartClip: RestClip, Looping: true ),

		new( "jump", RestClip, Layer: "add_jump_up_weapon" ),
		new( "fall", RestClip, Layer: "add_jump_down_loop", Looping: true ),
		new( "land", RestClip, Layer: "add_landing_normal_0" ),
	];

	// Attacks are named for their clips. The swing plays as its own clip until the blow lands, then as the clip for what it
	// struck. Only the weapon's own parts move in the world model, and a melee weapon's are static.
	static List<WeaponSequence> Melee( AnimSet arms, int attacks )
	{
		List<WeaponSequence> sequences =
		[
			new( "idle", MeleeRestClip, Layer: "add_melee_idle", Looping: true ),
			new( "deploy", "melee_equip" ),
			new( "deploy_first", "melee_first_equip", Fallback: "melee_equip" ),
			new( "walk", MeleeRestClip, Layer: "add_walk_melee_0", Looping: true ),
			new( "jog", MeleeRestClip, Layer: "add_jog_melee_0", Looping: true ),
			new( "jump", MeleeRestClip, Layer: "add_jump_up_weapon" ),
			new( "fall", MeleeRestClip, Layer: "add_jump_down_loop", Looping: true ),
			new( "land", MeleeRestClip, Layer: "add_landing_normal_0" ),
			new( "block_start", "block_start" ),
			new( "block", "block", Looping: true ),
			new( "block_end", "block_end" ),
			new( "hold_start", "hold_start_01" ),
			new( "hold", "hold_loop_01", Looping: true ),
		];

		foreach ( var attack in MeleeMoves.Combo( arms, attacks ).Concat( MeleeMoves.Heavy( arms ) ) )
		{
			sequences.Add( new( attack, attack ) );
			sequences.Add( new( MeleeMoves.Hit( attack ), MeleeMoves.Hit( attack ) ) );
			sequences.Add( new( MeleeMoves.Deflect( attack ), MeleeMoves.Deflect( attack ) ) );
		}

		return sequences;
	}
}

internal sealed class WeaponRigPart
{
	readonly AnimSet _clips;
	readonly AnimRig _clipRig;
	readonly int[] _fromClip;
	readonly Dictionary<string, AnimClip> _decoded = new( StringComparer.Ordinal );

	public WeaponRigPart( string name, AnimRig rig, AnimSet clips, AnimRig clipRig, IReadOnlyList<RedResourceRef> meshes, IReadOnlyCollection<string> skinnedBones = null, string attachBone = null )
	{
		Name = name;
		Rig = rig;
		Meshes = meshes;
		AttachBone = attachBone;
		SkinnedBones = skinnedBones ?? [];
		_clips = clips;
		_clipRig = clipRig ?? rig;
		_fromClip = Enumerable.Range( 0, rig.Count ).Select( b => _clipRig.IndexOf( rig.BoneNames[b] ) ).ToArray();
	}

	public string Name { get; }

	public AnimSet Clips => _clips;

	public AnimRig Rig { get; }

	public IReadOnlyList<RedResourceRef> Meshes { get; }

	public IReadOnlyCollection<string> SkinnedBones { get; }

	// Where meshes without a skin of their own ride, and meshes skinned to bones the rig lacks are put instead
	public string AttachBone { get; }

	public bool IsArms => Name is null;

	public bool Has( string clip ) => _clips?.Contains( clip ) == true;

	public float Duration( string clip ) => _clips?.Duration( clip ) ?? 0;

	// The first of the two clips this part has
	public string Pick( string clip, string fallback ) => Has( clip ) ? clip : Has( fallback ) ? fallback : null;

	public string BoneName( int bone ) => IsArms ? Rig.BoneNames[bone] : $"{Name}/{Rig.BoneNames[bone]}";

	public AnimClip Clip( string name )
	{
		if ( _clips is null || !_clips.Contains( name ) ) return null;
		if ( !_decoded.TryGetValue( name, out var clip ) )
			_decoded[name] = clip = _clips.Decode( name, _clipRig );

		return clip;
	}

	public Transform[] Pose( string clip, float time )
	{
		var source = Clip( clip );
		if ( source is null ) return Rig.Reference.ToArray();

		var sampled = source.Sample( time );
		var pose = new Transform[Rig.Count];
		for ( var b = 0; b < pose.Length; b++ )
			pose[b] = _fromClip[b] >= 0 ? sampled[_fromClip[b]] : source.IsAdditive ? AnimClip.Identity : Rig.Reference[b];

		return pose;
	}
}

// Weapon parts hang from each other by bone name: a part whose root is "x_plug" attaches to another part's "x_slot",
// and the receiver, which has no plug, to the arms' weapon slot (or, without arms, to a root bone standing where it is).
// Bones nothing is skinned to and nothing hangs from are left out: weapons have a few hundred, and a model holds 256.
internal sealed class WeaponSkeleton
{
	public const string WeaponSlot = "WeaponRight";
	public const string CameraBone = "Torso_fppCamera_Aim_JNT";
	public const string SightBone = "pos_ironsight";
	public const string MuzzleBone = "fx_muzzle";

	public const int MaxBones = 256;

	const float FrameRate = 30;

	readonly Dictionary<(WeaponRigPart Part, int Bone), int> _indices = [];
	readonly Dictionary<WeaponRigPart, int> _attachments = [];
	readonly Transform _origin;
	readonly DeformationGraph _deformations;

	public WeaponSkeleton( WeaponRigPart arms, IReadOnlyList<WeaponRigPart> weapon, Transform origin, DeformationGraph deformations = null )
	{
		_origin = origin;
		_deformations = deformations;

		var parts = new List<WeaponRigPart>();
		if ( arms is not null )
		{
			parts.Add( arms );
			AddBones( arms, UsedBones( arms, [WeaponSlot] ) );
		}
		else
		{
			Bones.Add( (null, -1) );
			Parents.Add( -1 );
		}

		var pending = weapon.ToList();
		while ( pending.Count > 0 )
		{
			var next = pending.FirstOrDefault( p => Slot( p, weapon ) is not { } slot || parts.Contains( slot.Part ) ) ?? pending[0];
			pending.Remove( next );

			var parent = Slot( next, weapon ) is { } at && parts.Contains( at.Part ) ? IndexOf( at.Part, at.Bone )
				: arms is not null ? IndexOf( arms, arms.Rig.IndexOf( WeaponSlot ) ) : 0;

			var plugged = weapon.Select( p => Slot( p, weapon ) ).Where( s => s?.Part == next ).Select( s => next.Rig.BoneNames[s.Value.Bone] );
			parts.Add( next );
			_attachments[next] = parent;
			AddBones( next, UsedBones( next, plugged.Append( next.Rig.BoneNames[0] ).Append( MuzzleOf( next ) ).Append( SightBone ).Append( next.AttachBone ) ) );
		}

		Parts = parts;
		Muzzle = parts.Where( p => p != arms ).Select( p => MuzzleOf( p ) is { } bone ? p.BoneName( p.Rig.IndexOf( bone ) ) : null ).FirstOrDefault( n => n is not null );
		if ( Bones.Count > MaxBones ) throw new InvalidDataException( $"Weapon model has {Bones.Count} bones, over {MaxBones}." );
	}

	public IReadOnlyList<WeaponRigPart> Parts { get; }

	// The bone the weapon fires from, if it has one
	public string Muzzle { get; }

	public List<(WeaponRigPart Part, int Bone)> Bones { get; } = [];

	public List<int> Parents { get; } = [];

	public int IndexOf( WeaponRigPart part, int bone ) => _indices.GetValueOrDefault( (part, bone), -1 );

	public string Name( int bone ) => Bones[bone].Part?.BoneName( Bones[bone].Bone ) ?? "root";

	public static Transform CameraOrigin( WeaponRigPart arms, string restClip )
	{
		var rest = arms.Rig.ToModel( arms.Pose( restClip, 0 ) );
		var camera = arms.Rig.IndexOf( CameraBone ) is >= 0 and var bone ? rest[bone].Position : new Vector3( 0, 0, 1.6f );
		return new Transform( -camera );
	}

	// Turned as the arms hold it at rest, so it points forward and upright
	public static Transform HeldOrigin( WeaponRigPart arms, string restClip )
	{
		var rest = arms.Rig.ToModel( arms.Pose( restClip, 0 ) );
		return new Transform( Vector3.Zero, arms.Rig.IndexOf( WeaponSlot ) is >= 0 and var slot ? rest[slot].Rotation : Rotation.Identity );
	}

	public Transform[] Locals( Func<WeaponRigPart, Transform[]> pose )
	{
		var poses = Parts.ToDictionary( p => p, pose );
		var locals = new Transform[Bones.Count];
		for ( var i = 0; i < locals.Length; i++ )
		{
			var (part, bone) = Bones[i];
			if ( part is null )
			{
				locals[i] = _origin;
				continue;
			}

			var local = poses[part][bone];

			if ( part.Rig.Parents[bone] < 0 && Parents[i] < 0 )
				local = _origin.ToWorld( local );

			locals[i] = local;
		}

		return locals;
	}

	public Transform[] ToModel( Transform[] locals )
	{
		var model = new Transform[locals.Length];
		for ( var i = 0; i < model.Length; i++ )
			model[i] = Parents[i] < 0 ? locals[i] : model[Parents[i]].ToWorld( locals[i] );

		return model;
	}

	// The arms give the clips. A skeleton without them (the world model) moves only its weapon parts.
	public (float FrameRate, Transform[][] Frames)? Bake( WeaponRigPart arms, WeaponSequence sequence )
	{
		var clipName = arms.Pick( sequence.Clip, sequence.Fallback );
		if ( clipName is null || (sequence.From is not null && !arms.Has( sequence.From )) ) return null;

		var partClip = sequence.PartClip ?? clipName;
		if ( sequence.NeedsPartClip && !Parts.Any( p => p != arms && p.Has( partClip ) ) ) return null;

		// Layers move the arms alone, so a skeleton without them lasts only as long as the clip and its parts
		var clip = arms.Clip( clipName );
		var layer = Parts.Contains( arms ) ? arms.Clip( arms.Pick( sequence.Layer, sequence.LayerFallback ) ) : null;
		var duration = sequence.From is not null ? sequence.Duration : Math.Max( clip.Duration, layer?.Duration ?? 0 );
		if ( sequence.From is null )
		{
			foreach ( var part in Parts )
				if ( part != arms ) duration = Math.Max( duration, part.Duration( partClip ) );
		}

		if ( duration <= 0 ) duration = 1 / FrameRate;

		var sightOffset = SightOffset( arms );
		float Aim( string armClip ) => armClip == WeaponSequence.AimClip ? 1 : 0;

		var frames = new Transform[Math.Max( 2, (int)MathF.Round( duration * FrameRate ) + 1 )][];
		for ( var f = 0; f < frames.Length; f++ )
		{
			var time = duration * f / (frames.Length - 1);
			frames[f] = Locals( part =>
			{
				if ( part != arms ) return part.Pose( partClip, time );

				var weight = sequence.From is null ? 1 : sequence.Ease( time / duration );
				var pose = sequence.From is null
					? part.Pose( clipName, time )
					: AnimClip.Blend( part.Pose( sequence.From, 0 ), part.Pose( sequence.Clip, 0 ), weight );

				var aim = sequence.From is null ? Aim( sequence.Clip ) : Aim( sequence.From ) + (Aim( sequence.Clip ) - Aim( sequence.From )) * weight;
				var push = sequence.Push is null ? 0 : sequence.Push( time / duration ) * WeaponSequence.PushDistance;
				var shift = sightOffset * aim + new Vector3( 0, push, 0 );
				for ( var b = 0; b < pose.Length; b++ )
					if ( part.Rig.Parents[b] < 0 ) pose[b] = pose[b].WithPosition( pose[b].Position + shift );

				var posed = layer is null ? pose : AnimClip.Add( pose, part.Pose( layer.Name, time ) );
				_deformations?.Apply( posed );
				return posed;
			} ).Select( RedSpace.ToEngine ).ToArray();

			if ( sequence.HideWeaponAt > 0 && time >= sequence.HideWeaponAt ) HideWeapon( frames[f], arms );
		}

		return ((frames.Length - 1) / duration, frames);
	}

	// Shrinks the roots of the weapon's parts to nothing, taking their bones with them
	void HideWeapon( Transform[] frame, WeaponRigPart arms )
	{
		for ( var i = 0; i < frame.Length; i++ )
		{
			if ( Bones[i].Part is { } part && part != arms && part.Rig.Parents[Bones[i].Bone] < 0 )
				frame[i] = new Transform( frame[i].Position, frame[i].Rotation, 0 );
		}
	}

	// Moves the arms so pos_ironsight lies on the camera's axis (+Y from the origin) in the aim pose; the game's poses
	// hold some weapons off it, such as the Overture an inch to the right
	Vector3 SightOffset( WeaponRigPart arms )
	{
		var sight = Enumerable.Range( 0, Bones.Count ).FirstOrDefault( i => Bones[i].Part is { } part && part != arms && part.Rig.BoneNames[Bones[i].Bone] == SightBone, -1 );
		if ( sight < 0 || arms.Clip( WeaponSequence.AimClip ) is null ) return Vector3.Zero;

		var at = ToModel( Locals( p => p.Pose( p == arms ? WeaponSequence.AimClip : WeaponSequence.RestClip, 0 ) ) )[sight].Position;
		return new Vector3( -at.x, 0, -at.z );
	}

	void AddBones( WeaponRigPart part, HashSet<int> keep )
	{
		for ( var b = 0; b < part.Rig.Count; b++ )
		{
			if ( !keep.Contains( b ) ) continue;

			var parent = part.Rig.Parents[b] >= 0 ? IndexOf( part, part.Rig.Parents[b] ) : _attachments.GetValueOrDefault( part, -1 );
			_indices[(part, b)] = Bones.Count;
			Bones.Add( (part, b) );
			Parents.Add( parent );
		}
	}

	// Dual-barrel weapons have an fx_muzzle_left and an fx_muzzle_right
	static string MuzzleOf( WeaponRigPart part ) =>
		part.Rig.BoneNames.FirstOrDefault( n => n == MuzzleBone ) ?? part.Rig.BoneNames.FirstOrDefault( n => n == $"{MuzzleBone}_right" )
		?? part.Rig.BoneNames.FirstOrDefault( n => n.StartsWith( MuzzleBone, StringComparison.Ordinal ) );

	static (WeaponRigPart Part, int Bone)? Slot( WeaponRigPart part, IReadOnlyList<WeaponRigPart> weapon )
	{
		var root = part.Rig.BoneNames[0];
		if ( !root.EndsWith( "_plug", StringComparison.Ordinal ) ) return null;

		var slot = $"{root[..^"_plug".Length]}_slot";
		foreach ( var other in weapon )
			if ( other != part && other.Rig.IndexOf( slot ) is >= 0 and var bone ) return (other, bone);

		return null;
	}

	// The bones the part's meshes are skinned to and the named ones, with their ancestors
	static HashSet<int> UsedBones( WeaponRigPart part, IEnumerable<string> named )
	{
		var used = new HashSet<int>();
		foreach ( var name in part.SkinnedBones.Concat( named ).Where( n => n is not null ) )
			for ( var b = part.Rig.IndexOf( name ); b >= 0 && used.Add( b ); b = part.Rig.Parents[b] ) { }

		return used;
	}
}
