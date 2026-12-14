using Cyberpunk2077.Red;

namespace Cyberpunk2077;

internal sealed record WeaponChunk( SkinnedVertex[] Vertices, int[] Indices, BBox Bounds, MeshConverter.MaterialSlot Material );

internal sealed record WeaponAnimation( string Name, float FrameRate, bool Looping, Transform[][] Frames );

// Everything a weapon model is made of; only Create needs the engine. WeaponBounds covers the weapon's own meshes, without the arms.
internal sealed record WeaponModelData( WeaponSkeleton Skeleton, Transform[] Rest, IReadOnlyList<WeaponChunk> Chunks, IReadOnlyList<WeaponAnimation> Animations, BBox WeaponBounds );

// The arms are the player skeleton plus the helper joints of its deformation rig that the arms mesh is skinned to.
// The game drives those at runtime; here only the forearms' and hands' are (DeformationGraph) and the rest follow their
// parents. The game's arm IK isn't reproduced: the hands follow the clips' arm bones, not the IK targets.
// The view model's origin is the first-person camera, looking down +X; the weapon alone has its grip at the origin.
// The world model is the weapon's parts alone, animated from the same clips.
internal static class WeaponModelBuilder
{
	public const string MuzzleAttachment = "muzzle";

	// Melee grips are all alike: a root, the "base" bone their meshes are skinned to (or ride on, with no skin), and two slots.
	// Meshes with no rig of their own hang from this one.
	internal const string GripRig = @"base\weapons\melee\katana\katana_lvl1\rig\w_katana__grip1.rig";
	const string GripBone = "base";

	const string PlayerSkeleton = @"base\characters\entities\player\player_woman_skeleton.rig";
	const string ArmsDeformations = @"base\characters\entities\player\deformations_rigs_wa\player_woman_base_deformations.rig";
	const string ArmsDeformationGraph = @"base\characters\entities\player\deformations_rigs_wa\player_woman_base_deformations.animgraph";
	const string ArmsMesh = @"base\characters\common\player_base_bodies\player_female_average\arms_hq\a0_000_pwa_base_hq__full.mesh";

	// Bind-pose bounds wouldn't cover the arms and weapon through every clip
	const float ViewBoundsSize = 4 * RedSpace.MetersToInches;

	public static Model BuildViewModel( GameMount mount, string name, WeaponDefinition weapon ) =>
		Create( mount, name, DescribeViewModel( mount, weapon ), BBox.FromPositionAndSize( 0, ViewBoundsSize ) );

	// Its bounds are the weapon's own, which is what previews of it frame. Null for a weapon with nothing to show out of the arms.
	public static Model BuildWorldModel( GameMount mount, string name, WeaponDefinition weapon )
	{
		var data = DescribeWorldModel( mount, weapon );
		return data.Chunks.Count == 0 ? null : Create( mount, name, data, data.WeaponBounds, data.WeaponBounds );
	}

	public static WeaponModelData DescribeViewModel( GameMount mount, WeaponDefinition weapon )
	{
		var arms = Arms( mount, weapon.Assets.ArmsClips );
		var skeleton = new WeaponSkeleton( arms, Parts( mount, weapon ), WeaponSkeleton.CameraOrigin( arms, WeaponSequence.RestFor( weapon.Kind ) ), Deformations( mount, arms.Rig ) );
		return Describe( mount, skeleton, arms, Sequences( mount, weapon, arms ) );
	}

	public static WeaponModelData DescribeWorldModel( GameMount mount, WeaponDefinition weapon )
	{
		var arms = Arms( mount, weapon.Assets.ArmsClips );
		var parts = Parts( mount, weapon );
		var origin = WeaponSkeleton.HeldOrigin( arms, WeaponSequence.RestFor( weapon.Kind ) );
		var sequences = Sequences( mount, weapon, arms ).Where( s => s.World ).ToList();

		var data = Describe( mount, new WeaponSkeleton( null, parts, origin ), arms, sequences );

		// Hold bones expect the weapon to point down +X. A firearm held at rest does; a blade or club is held at an angle to its
		// arms, so it is turned the rest of the way.
		if ( weapon.Kind == WeaponKind.Melee && TipTurn( data ) is { } turn )
			data = Describe( mount, new WeaponSkeleton( null, parts, new Transform( Vector3.Zero, turn ).ToWorld( origin ) ), arms, sequences );

		return data;
	}

	public static AnimSet ReadArmsClips( GameMount mount, WeaponDefinition weapon ) => ReadClips( mount, RedResourceRef.FromPath( weapon.Assets.ArmsClips ) );

	// The weapon's tip is taken to be the point of it farthest from the grip. The turn that brings it to +X is of engine space,
	// and returned in the game's, as the skeleton's origin is: RedSpace.Rotation, the other way around.
	static Rotation? TipTurn( WeaponModelData data )
	{
		var tip = data.Chunks.SelectMany( c => c.Vertices ).Select( v => v.Position ).DefaultIfEmpty().MaxBy( p => p.LengthSquared );
		if ( tip.Length <= 1 || Vector3.Dot( tip.Normal, Vector3.Forward ) >= 0.995f ) return null;

		var turn = Rotation.FromToRotation( tip.Normal, Vector3.Forward );
		return new Rotation( -turn.y, turn.x, turn.z, turn.w );
	}

	public static Dictionary<string, (float Time, string Event)[]> SequenceSounds( GameMount mount, WeaponDefinition weapon )
	{
		var sets = Descriptors( mount, weapon.Assets ).Where( p => p.Clips is not null ).Select( p => ReadClips( mount, p.Clips ) ).ToList();
		var arms = ReadArmsClips( mount, weapon );

		// A transition's clips are poses, and its events would land outside its own length
		var sounds = new Dictionary<string, (float Time, string Event)[]>( StringComparer.Ordinal );
		foreach ( var sequence in WeaponSequence.For( weapon.Kind, arms, Attacks( mount, weapon ) ) )
		{
			var clip = Pick( arms, sequence.Clip, sequence.Fallback );
			if ( sequence.From is not null || clip is null )
			{
				sounds[sequence.Name] = [];
				continue;
			}

			var events = arms.Sounds( clip ).ToList();
			foreach ( var set in sets )
				events.AddRange( set.Sounds( sequence.PartClip ?? clip ) );

			sounds[sequence.Name] = events.OrderBy( e => e.Time ).ToArray();
		}

		return sounds;
	}

	static string Pick( AnimSet clips, string clip, string fallback ) => clips.Contains( clip ) ? clip : clips.Contains( fallback ) ? fallback : null;

	static IReadOnlyList<WeaponSequence> Sequences( GameMount mount, WeaponDefinition weapon, WeaponRigPart arms ) =>
		WeaponSequence.For( weapon.Kind, arms.Clips, Attacks( mount, weapon ) );

	static int Attacks( GameMount mount, WeaponDefinition weapon ) =>
		mount.GetTweakDb() is { } db ? WeaponTweakStats.Read( db, weapon ).Attacks ?? MeleeMoves.DefaultAttacks : MeleeMoves.DefaultAttacks;

	static WeaponRigPart Arms( GameMount mount, string clips )
	{
		var skeleton = ReadRig( mount, RedResourceRef.FromPath( PlayerSkeleton ) );
		var rig = skeleton.WithBonesOf( ReadRig( mount, RedResourceRef.FromPath( ArmsDeformations ) ) );
		var set = ReadClips( mount, RedResourceRef.FromPath( clips ) );
		var mesh = RedResourceRef.FromPath( ArmsMesh );
		var bones = MeshConverter.Open( mount, mesh )?.Array( "boneNames" ).OfType<string>().ToHashSet() ?? [];
		return new WeaponRigPart( null, rig, set, TryReadRig( mount, set.Rig ) ?? skeleton, [mesh], bones );
	}

	// Null if unreadable, which leaves the helpers following their parents. Only the forearms and hands take the
	// constraints: the shoulders' and chest's orbit and spline setups aren't reproduced and would throw them out by centimeters.
	static DeformationGraph Deformations( GameMount mount, AnimRig rig )
	{
		try
		{
			return mount.OpenResource( RedResourceRef.FromPath( ArmsDeformationGraph ) ) is { } graph
				? DeformationGraph.Read( graph, rig, new HashSet<string> { "LeftForeArm", "RightForeArm" } )
				: null;
		}
		catch ( Exception e )
		{
			Log.Warning( e, $"Couldn't read {ArmsDeformationGraph}" );
			return null;
		}
	}

	static IReadOnlyList<WeaponPart> Descriptors( GameMount mount, WeaponAssets assets ) =>
		assets.Appearance is not null ? WeaponAppearance.Read( mount, assets.Appearance, assets.AppearanceName, RedResourceRef.FromPath( GripRig ) )
		: assets.Grip is { } grip ? [new WeaponPart( "Grip", RedResourceRef.FromPath( grip.Rig ), RedResourceRef.FromPath( grip.Clips ), grip.Meshes.Select( RedResourceRef.FromPath ).ToList() )]
		: [];

	static List<WeaponRigPart> Parts( GameMount mount, WeaponDefinition weapon ) => Descriptors( mount, weapon.Assets ).Select( part =>
	{
		var set = part.Clips is null ? null : ReadClips( mount, part.Clips );
		var skinned = part.Meshes.SelectMany( mesh => MeshConverter.Open( mount, mesh )?.Array( "boneNames" ).OfType<string>() ?? [] ).ToHashSet();
		var attach = weapon.Kind == WeaponKind.Melee ? part.AttachBone ?? GripBone : part.AttachBone;
		return new WeaponRigPart( part.Name, ReadRig( mount, part.Rig ), set, TryReadRig( mount, set?.Rig ), part.Meshes, skinned, attach );
	} ).ToList();

	static WeaponModelData Describe( GameMount mount, WeaponSkeleton skeleton, WeaponRigPart arms, IEnumerable<WeaponSequence> sequences )
	{
		var reference = skeleton.Locals( p => p.Rig.Reference.ToArray() );
		var modelGame = skeleton.ToModel( reference );
		var rest = skeleton.ToModel( reference.Select( RedSpace.ToEngine ).ToArray() );

		var chunks = new List<WeaponChunk>();
		var weaponBounds = new List<BBox>();
		foreach ( var part in skeleton.Parts )
		{
			foreach ( var resource in part.Meshes )
			{
				foreach ( var chunk in Chunks( mount, skeleton, part, resource, modelGame ) )
				{
					chunks.Add( chunk );
					if ( !part.IsArms ) weaponBounds.Add( chunk.Bounds );
				}
			}
		}

		var animations = new List<WeaponAnimation>();
		foreach ( var sequence in sequences )
		{
			if ( skeleton.Bake( arms, sequence ) is { } baked )
				animations.Add( new WeaponAnimation( sequence.Name, baked.FrameRate, sequence.Looping, baked.Frames ) );
		}

		return new WeaponModelData( skeleton, rest, chunks, animations, weaponBounds.Count > 0 ? BBox.FromBoxes( weaponBounds ) : default );
	}

	static Model Create( GameMount mount, string name, WeaponModelData data, BBox viewBounds, BBox? hullBounds = null )
	{
		var skeleton = data.Skeleton;
		var builder = Model.Builder.WithName( name );
		builder.AddBones( skeleton.Bones.Select( ( _, i ) => new ModelBuilder.Bone(
			skeleton.Name( i ), skeleton.Parents[i] >= 0 ? skeleton.Name( skeleton.Parents[i] ) : null, data.Rest[i].Position, data.Rest[i].Rotation ) ).ToArray() );

		if ( skeleton.Muzzle is { } muzzle ) builder.AddAttachment( MuzzleAttachment, Vector3.Zero, Rotation.Identity, muzzle );

		foreach ( var chunk in data.Chunks )
		{
			var mesh = new Mesh( BuildMaterial( mount, chunk.Material ) );
			mesh.CreateVertexBuffer( chunk.Vertices.Length, chunk.Vertices );
			mesh.CreateIndexBuffer( chunk.Indices.Length, chunk.Indices );
			mesh.Bounds = chunk.Bounds;
			builder.AddMesh( mesh );
		}

		builder.WithViewBounds( viewBounds );
		if ( hullBounds is { } hull ) builder.WithHullBounds( hull );

		foreach ( var animation in data.Animations )
		{
			var added = builder.AddAnimation( animation.Name, animation.FrameRate ).WithLooping( animation.Looping );
			foreach ( var frame in animation.Frames )
				added.AddFrame( frame.AsSpan() );
		}

		var model = builder.Create();
		if ( model is null || model.IsError )
			Log.Warning( $"The engine rejected {name}: {skeleton.Bones.Count} bones, {data.Chunks.Count} meshes, {data.Animations.Count} animations" );

		return model;
	}

	// Only the most detailed chunks; vertices move from the pose the mesh was bound in to the skeleton's rest pose
	static IEnumerable<WeaponChunk> Chunks( GameMount mount, WeaponSkeleton skeleton, WeaponRigPart part, RedResourceRef resource, Transform[] modelGame )
	{
		var mesh = MeshConverter.Open( mount, resource );
		if ( mesh is null )
		{
			Log.Warning( $"Weapon mesh {resource} isn't in the archives." );
			yield break;
		}

		var names = mesh.Array( "boneNames" ).Select( n => n as string ).ToArray();
		var inverseBinds = mesh.Objects( "boneRigMatrices" ).Select( RedMatrix.From ).ToArray();

		// A mesh without a skin rides on one bone, in that bone's space
		var rigid = names.Length == 0 && part.AttachBone is not null;
		if ( rigid ) (names, inverseBinds) = ([part.AttachBone], [RedMatrix.Identity]);

		if ( names.Length == 0 || inverseBinds.Length != names.Length )
		{
			Log.Warning( $"Weapon mesh {resource} isn't skinned." );
			yield break;
		}

		var bones = names.Select( n => skeleton.IndexOf( part, part.Rig.IndexOf( n ) ) ).ToArray();
		if ( bones.Contains( -1 ) && part.AttachBone is null )
			Log.Warning( $"Weapon mesh {resource} is skinned to bones its part lacks: {string.Join( ", ", names.Where( ( _, i ) => bones[i] < 0 ) )}" );

		var root = skeleton.IndexOf( part, part.AttachBone is not null ? part.Rig.IndexOf( part.AttachBone ) : -1 );
		if ( root < 0 ) root = skeleton.IndexOf( part, 0 );

		for ( var i = 0; i < bones.Length; i++ )
			if ( bones[i] < 0 ) bones[i] = root;

		var skin = bones.Select( ( b, i ) => inverseBinds[i].Then( RedMatrix.From( modelGame[b] ) ) ).ToArray();
		var description = MeshConverter.Prepare( mount, mesh, ResourcePath.ToMountPath( resource.Path ?? resource.ToString() ), skin, null, weights: true );

		// An empty mesh can't be added to a model, and fails the whole of it
		foreach ( var chunk in description.Parts.Where( p => (p.Lods == 0 || (p.Lods & 1) != 0) && p.Vertices.Length > 0 && p.Indices.Length >= 3 && p.Weights is not null ) )
		{
			// The decoder has nothing to skin a rigid mesh by, so it is carried to its bone's rest pose here
			var place = rigid ? RedSpace.ToEngine( modelGame[bones[0]] ) : (Transform?)null;
			var (mins, maxs) = (new Vector3( float.MaxValue ), new Vector3( float.MinValue ));

			var vertices = new SkinnedVertex[chunk.Vertices.Length];
			for ( var v = 0; v < vertices.Length; v++ )
			{
				var vertex = chunk.Vertices[v];
				if ( place is { } at )
				{
					vertex.Position = at.PointToWorld( vertex.Position );
					vertex.Normal = at.Rotation * vertex.Normal;
					vertex.Tangent = new Vector4( at.Rotation * new Vector3( vertex.Tangent.x, vertex.Tangent.y, vertex.Tangent.z ), vertex.Tangent.w );
				}

				mins = Vector3.Min( mins, vertex.Position );
				maxs = Vector3.Max( maxs, vertex.Position );

				var (meshBones, weights) = (chunk.Weights[v].Bones, chunk.Weights[v].Weights);
				vertices[v] = new SkinnedVertex( vertex, new Color32( Bone( meshBones.r ), Bone( meshBones.g ), Bone( meshBones.b ), Bone( meshBones.a ) ), weights );
			}

			yield return new WeaponChunk( vertices, chunk.Indices, place is null ? chunk.Bounds : new BBox( mins, maxs ), description.Materials[chunk.MaterialSlot] );
		}

		byte Bone( byte meshBone ) => (byte)(meshBone < bones.Length ? bones[meshBone] : root);
	}

	static Material BuildMaterial( GameMount mount, MeshConverter.MaterialSlot slot )
	{
		if ( slot?.Description is not { } description ) return MaterialConverter.Fallback;

		try
		{
			return mount.KeepMaterial( description ) ?? MaterialConverter.Fallback;
		}
		catch ( Exception e )
		{
			Log.Warning( e, $"Couldn't build material {slot.Name}" );
			return MaterialConverter.Fallback;
		}
	}

	static AnimRig ReadRig( GameMount mount, RedResourceRef resource ) =>
		TryReadRig( mount, resource ) ?? throw new FileNotFoundException( $"Rig {resource} isn't in the archives." );

	static AnimRig TryReadRig( GameMount mount, RedResourceRef resource ) =>
		resource is null ? null : mount.OpenResource( resource ) is { } rig ? AnimRig.Read( rig ) : null;

	static AnimSet ReadClips( GameMount mount, RedResourceRef resource ) =>
		AnimSet.Read( mount.OpenResource( resource ) ?? throw new FileNotFoundException( $"Clips {resource} aren't in the archives." ) );
}
