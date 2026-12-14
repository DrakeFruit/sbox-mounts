using Cyberpunk2077.Red;

namespace Cyberpunk2077;

// Positions in model space
internal sealed record VehicleLayout(
	float FrontRadius, float RearRadius, float FrontWidth, float RearWidth, BBox Bounds,
	Transform Seat, Transform SteeringWheel, Vector3 SteeringAxis, Vector3 LeftHand, Vector3 RightHand,
	Transform GasPedal, Transform BrakePedal, Transform ClutchPedal, Transform LeftHeadlight, Transform RightHeadlight, Transform Exhaust );

// Bones, where {c} is fl, fr, rl or rr: root, wheel_{c} at the wheel's centre (with wheel_{c}_steer under it at the front, then wheel_{c}_spin),
// steering_wheel, pedal_gas, pedal_brake and pedal_clutch. The deformation rig's bones go onto these: wheels onto the spin bones, brakes onto the steer
// bones (the wheel bones at the back), swing arms onto the wheel bones, and everything else, doors and hood included, onto the body.
// The origin is on the ground between the wheels.
internal static class VehicleModelBuilder
{
	static readonly (string Corner, string Side, bool Front)[] Corners =
	[
		("fl", "front_left", true), ("fr", "front_right", true), ("rl", "back_left", false), ("rr", "back_right", false),
	];

	const int Root = 0;

	// Front to back, so the bonnet and boot sit lower than the roof
	const int HullSlices = 5;

	// Share of the tyres' radius
	const float HullFloor = 0.4f;

	// The engine builds no hull at all from much more than 40 points
	const int HullDirections = 40;

	// Inches, where the rig doesn't say
	const float PedalSpacing = 4;

	sealed record Bone( string Name, int Parent, Transform Rest );

	// Model space, before the origin goes down to the ground. Body: part of the hull. Wheel: a wheel's own rigid mesh on its spin bone, which sizes the tyres.
	sealed record Chunk( SkinnedVertex[] Vertices, int[] Indices, Material Material, bool Body, bool Wheel );

	public static (Model Model, VehicleLayout Layout) Build( GameMount mount, string name, string entity, string appearance )
	{
		var template = VehicleTemplate.Read( mount, entity, appearance );
		var bones = Skeleton( template );
		var mapping = Mapping( template, bones );

		var chunks = new List<Chunk>();
		foreach ( var mesh in template.Meshes )
			chunks.AddRange( BuildChunks( mount, template, mesh, mapping ) );

		if ( chunks.Count == 0 ) throw new InvalidDataException( $"{entity} has no meshes to draw." );

		// Each wheel's bones go to the middle of its tyre, which the rig can have a little in from its outer face. They
		// only move along the axle, which the wheel turns about anyway.
		foreach ( var (corner, _, _) in Corners )
		{
			var spin = BoneIndex( bones, $"wheel_{corner}_spin" );
			var across = Spun( chunks, bones, spin ).Select( p => p.y ).ToList();
			if ( across.Count == 0 ) continue;

			var middle = (across.Max() + across.Min()) / 2;
			for ( var b = 0; b < bones.Count; b++ )
				if ( bones[b].Name.StartsWith( $"wheel_{corner}", StringComparison.Ordinal ) ) bones[b] = bones[b] with { Rest = bones[b].Rest.WithPosition( bones[b].Rest.Position + Vector3.Left * middle ) };
		}

		IEnumerable<int> Axle( bool front ) => Corners.Where( c => c.Front == front ).Select( c => BoneIndex( bones, $"wheel_{c.Corner}_spin" ) );
		float Radius( bool front ) => Axle( front ).SelectMany( b => Spun( chunks, bones, b ) ).Select( p => p.WithY( 0 ).Length ).DefaultIfEmpty( 13 ).Max();
		float Width( bool front ) => Axle( front ).Select( b => Spun( chunks, bones, b ).Select( p => p.y ).ToList() )
			.Where( across => across.Count > 0 ).Select( across => across.Max() - across.Min() ).DefaultIfEmpty( 8 ).Max();

		var (frontRadius, rearRadius) = (Radius( true ), Radius( false ));
		var ground = new Vector3( 0, 0, Corners.Select( c => bones[BoneIndex( bones, $"wheel_{c.Corner}" )].Rest.Position.z - (c.Front ? frontRadius : rearRadius) ).Average() );

		var builder = Model.Builder.WithName( name ).WithSurface( "metal" );
		builder.AddBones( bones.Select( b => new ModelBuilder.Bone( b.Name, b.Parent >= 0 ? bones[b.Parent].Name : null, b.Rest.Position - ground, b.Rest.Rotation ) ).ToArray() );

		// Low-hanging bits such as mud flaps would drag along the ground: the hull stays clear of it, and the wheels hold
		// the car up
		var floor = MathF.Min( frontRadius, rearRadius ) * HullFloor;
		var hull = new List<Vector3>();
		var mins = new Vector3( float.MaxValue );
		var maxs = new Vector3( float.MinValue );

		foreach ( var chunk in chunks )
		{
			for ( var v = 0; v < chunk.Vertices.Length; v++ )
			{
				chunk.Vertices[v].Position -= ground;
				mins = Vector3.Min( mins, chunk.Vertices[v].Position );
				maxs = Vector3.Max( maxs, chunk.Vertices[v].Position );

				if ( chunk.Body && chunk.Vertices[v].BlendIndices.r == Root && chunk.Vertices[v].Position.z > floor ) hull.Add( chunk.Vertices[v].Position );
			}

			var built = new Mesh( chunk.Material );
			built.CreateVertexBuffer( chunk.Vertices.Length, chunk.Vertices );
			built.CreateIndexBuffer( chunk.Indices.Length, chunk.Indices );
			built.Bounds = BBox.FromPoints( chunk.Vertices.Select( x => x.Position ) );
			builder.AddMesh( built );
		}

		var bounds = new BBox( mins, maxs );
		builder.WithViewBounds( bounds );
		foreach ( var slice in Slices( hull ) )
			if ( HullCorners( slice ) is { Count: >= 4 } corners ) builder.AddCollisionHull( corners );

		Transform Rest( string bone ) => bones[BoneIndex( bones, bone )].Rest.WithPosition( bones[BoneIndex( bones, bone )].Rest.Position - ground );
		Transform At( Transform? placement, Transform fallback ) => placement is { } p ? RedSpace.ToEngine( p ).WithPosition( RedSpace.ToEngine( p ).Position - ground ) : fallback;

		var steering = Rest( "steering_wheel" );
		var seat = At( template.Bone( "seat_front_left" ), steering.WithPosition( steering.Position + new Vector3( -16, 0, -16 ) ) );
		var front = bounds.Maxs.x;
		var layout = new VehicleLayout(
			frontRadius, rearRadius, Width( true ), Width( false ), bounds,
			seat, steering, SteeringAxis( template ),
			At( template.Bone( "steering_left" ), steering ).Position, At( template.Bone( "steering_right" ), steering ).Position,
			Rest( "pedal_gas" ), Rest( "pedal_brake" ), Rest( "pedal_clutch" ),
			Headlight( template, "left", ground, new Vector3( front, bounds.Maxs.y * 0.7f, bounds.Center.z ) ),
			Headlight( template, "right", ground, new Vector3( front, bounds.Mins.y * 0.7f, bounds.Center.z ) ),
			At( template.Exhaust, new Transform( new Vector3( bounds.Mins.x, 0, bounds.Mins.z + 10 ) ) ).WithRotation( Rotation.LookAt( Vector3.Backward ) ) );

		return (builder.Create(), layout);
	}

	static List<Bone> Skeleton( VehicleTemplate template )
	{
		Transform At( string bone, Transform fallback ) => template.Bone( bone ) is { } rest ? RedSpace.ToEngine( rest ) : fallback;

		var bones = new List<Bone> { new( "root", -1, Transform.Zero ) };
		foreach ( var (corner, side, front) in Corners )
		{
			var centre = new Transform( At( $"wheel_{side}", Transform.Zero ).Position );
			bones.Add( new Bone( $"wheel_{corner}", Root, centre ) );
			if ( front ) bones.Add( new Bone( $"wheel_{corner}_steer", bones.Count - 1, centre ) );
			bones.Add( new Bone( $"wheel_{corner}_spin", bones.Count - 1, centre ) );
		}

		var steering = At( "steering_wheel_turn", At( "steering_wheel", new Transform( new Vector3( 20, 18, 25 ) ) ) );
		bones.Add( new Bone( "steering_wheel", Root, steering ) );

		// The pedals swing about the car's left axis, so their rotations don't matter. Rigs that keep them all in one
		// place get them spread out under the driver's feet.
		var brake = At( "break_pedal", At( "pedals", steering.WithPosition( steering.Position + new Vector3( 15, 0, -22 ) ) ) ).Position;
		var gas = At( "throttle_pedal", new Transform( brake ) ).Position;
		if ( gas.Distance( brake ) < 1 ) gas = brake + Vector3.Right * PedalSpacing;

		bones.Add( new Bone( "pedal_gas", Root, new Transform( gas ) ) );
		bones.Add( new Bone( "pedal_brake", Root, new Transform( brake ) ) );
		bones.Add( new Bone( "pedal_clutch", Root, new Transform( brake + Vector3.Left * PedalSpacing ) ) );
		return bones;
	}

	static int BoneIndex( List<Bone> bones, string name ) => bones.FindIndex( b => b.Name == name );

	static int[] Mapping( VehicleTemplate template, List<Bone> bones )
	{
		var own = new Dictionary<string, string>( StringComparer.Ordinal )
		{
			["steering_wheel_turn"] = "steering_wheel",
			["steering_wheel"] = "steering_wheel",
			["throttle_pedal"] = "pedal_gas",
			["break_pedal"] = "pedal_brake",
		};

		foreach ( var (corner, side, front) in Corners )
		{
			own[$"wheel_{side}"] = $"wheel_{corner}_spin";
			own[$"break_{side}"] = front ? $"wheel_{corner}_steer" : $"wheel_{corner}";
			own[$"swingarm_{side}"] = $"wheel_{corner}";
		}

		var rig = template.Rig;
		var mapping = new int[rig.Count];
		for ( var bone = 0; bone < rig.Count; bone++ )
		{
			mapping[bone] = own.TryGetValue( rig.BoneNames[bone], out var name ) ? BoneIndex( bones, name )
				: rig.Parents[bone] >= 0 ? mapping[rig.Parents[bone]]
				: Root;
		}

		return mapping;
	}

	static IEnumerable<Chunk> BuildChunks( GameMount mount, VehicleTemplate template, VehicleMesh mesh, int[] mapping )
	{
		var file = MeshConverter.Open( mount, mesh.Mesh );
		if ( file is null )
		{
			Log.Warning( $"Vehicle mesh {mesh.Mesh} ({mesh.Name}) isn't in the archives." );
			yield break;
		}

		MeshConverter.MeshDescription description;
		int[] bones;
		Transform placement = default;
		Vector3 scale = default;

		try
		{
			if ( mesh.Skinned )
			{
				var names = file.Array( "boneNames" ).Select( n => n as string ).ToArray();
				var inverseBinds = file.Objects( "boneRigMatrices" ).Select( RedMatrix.From ).ToArray();
				var rigBones = names.Select( template.Rig.IndexOf ).ToArray();
				if ( inverseBinds.Length != names.Length ) throw new InvalidDataException( "its bind matrices don't match its bones" );

				var skin = rigBones.Select( ( b, i ) => inverseBinds[i].Then( b >= 0 ? RedMatrix.From( template.Rest[b] ) : RedMatrix.Identity ) ).ToArray();
				bones = rigBones.Select( b => b >= 0 ? mapping[b] : Root ).ToArray();
				description = MeshConverter.Prepare( mount, file, mesh.Mesh.ToString(), skin, null, weights: true, appearance: mesh.Appearance );
			}
			else
			{
				bones = [mesh.Bone is not null && template.Rig.IndexOf( mesh.Bone ) is >= 0 and var bone ? mapping[bone] : Root];
				placement = RedSpace.ToEngine( mesh.Placement );
				scale = RedSpace.Scale( mesh.Scale.x, mesh.Scale.y, mesh.Scale.z );
				description = MeshConverter.Prepare( mount, file, mesh.Mesh.ToString(), null, null, appearance: mesh.Appearance );
			}
		}
		catch ( Exception e )
		{
			Log.Warning( e, $"Couldn't read vehicle mesh {mesh.Mesh} ({mesh.Name})" );
			yield break;
		}

		// Chunks without a LOD of their own beside ones with, such as a tyre's flat and torn variants, aren't drawn
		var hasLods = description.Parts.Any( p => p.Lods != 0 );
		var seen = new List<MeshConverter.Part>();
		foreach ( var part in description.Parts )
		{
			if ( hasLods ? (part.Lods & 1) == 0 : part.Lods != 0 && (part.Lods & 1) == 0 ) continue;
			if ( part.Chunk < 64 && (mesh.ChunkMask >> part.Chunk & 1) == 0 ) continue;

			var alternative = seen.Any( earlier => IsAlternative( description, earlier, part ) );
			seen.Add( part );
			if ( alternative ) continue;

			var vertices = new SkinnedVertex[part.Vertices.Length];
			for ( var v = 0; v < vertices.Length; v++ )
			{
				if ( mesh.Skinned )
				{
					var (meshBones, weights) = (part.Weights[v].Bones, part.Weights[v].Weights);
					vertices[v] = new SkinnedVertex( part.Vertices[v], new Color32( Map( meshBones.r ), Map( meshBones.g ), Map( meshBones.b ), Map( meshBones.a ) ), weights );
				}
				else
				{
					vertices[v] = new SkinnedVertex( Place( part.Vertices[v], placement, scale ), new Color32( (byte)bones[0], 0, 0, 0 ), new Color32( 255, 0, 0, 0 ) );
				}
			}

			var slot = description.Materials[part.MaterialSlot];
			var wheel = !mesh.Skinned && mesh.Bone?.StartsWith( "wheel_", StringComparison.Ordinal ) == true;
			yield return new Chunk( vertices, part.Indices, Material( mount, slot, part.TwoSided ), IsBody( mesh ), wheel );
		}

		byte Map( byte meshBone ) => (byte)(meshBone < bones.Length ? bones[meshBone] : Root);
	}

	// A bumper's options, a wheel in two levels of detail, an interior with its "_lod" stand-in, all at the most detailed LOD.
	// The game shows one at a time; drawn together they fight over the same pixels.
	static bool IsAlternative( MeshConverter.MeshDescription description, MeshConverter.Part earlier, MeshConverter.Part part )
	{
		var (a, b) = (earlier.Bounds, part.Bounds);
		var mins = Vector3.Max( a.Mins, b.Mins );
		var maxs = Vector3.Min( a.Maxs, b.Maxs );
		if ( mins.x > maxs.x || mins.y > maxs.y || mins.z > maxs.z ) return false;

		// Flat pieces have no volume, so the overlap is measured with each side at least a tenth of an inch
		static float Volume( Vector3 size ) => Math.Max( size.x, 0.1f ) * Math.Max( size.y, 0.1f ) * Math.Max( size.z, 0.1f );
		var shared = Volume( maxs - mins );
		var overlap = shared / (Volume( a.Size ) + Volume( b.Size ) - shared);
		var apart = (a.Center - b.Center).Length;
		if ( overlap < 0.9f || apart > 0.05f * Math.Max( a.Size.Length, b.Size.Length ) ) return false;

		return earlier.MaterialSlot == part.MaterialSlot || IsLodMaterial( description.Materials[part.MaterialSlot] );
	}

	static bool IsLodMaterial( MeshConverter.MaterialSlot slot ) =>
		slot?.Name[(slot.Name.LastIndexOf( '/' ) + 1)..] is { } name && (name.StartsWith( "lod_", StringComparison.OrdinalIgnoreCase ) || name.Contains( "_lod", StringComparison.OrdinalIgnoreCase ));

	static IEnumerable<List<Vector3>> Slices( List<Vector3> points )
	{
		if ( points.Count == 0 ) yield break;

		var box = BBox.FromPoints( points );
		var length = box.Size.x / HullSlices;
		for ( var i = 0; i < HullSlices; i++ )
		{
			var (from, to) = (box.Mins.x + length * (i - 0.1f), box.Mins.x + length * (i + 1.1f));
			yield return points.Where( p => p.x >= from && p.x <= to ).ToList();
		}
	}

	// The furthest point in each of many directions, stretched to the cloud's box so they're as dense along its length as across it
	static List<Vector3> HullCorners( List<Vector3> points )
	{
		if ( points.Count == 0 ) return [];

		var box = BBox.FromPoints( points );
		var corners = new HashSet<Vector3>();
		for ( var i = 0; i < HullDirections; i++ )
		{
			var z = 1 - 2 * (i + 0.5f) / HullDirections;
			var around = MathF.PI * (3 - MathF.Sqrt( 5 )) * i;
			var r = MathF.Sqrt( 1 - z * z );
			var direction = new Vector3( MathF.Cos( around ) * r * box.Size.x, MathF.Sin( around ) * r * box.Size.y, z * box.Size.z );
			corners.Add( points.MaxBy( p => Vector3.Dot( p - box.Center, direction ) ) );
		}

		return corners.ToList();
	}

	static bool IsBody( VehicleMesh mesh ) => mesh.Bone?.StartsWith( "wheel_", StringComparison.Ordinal ) != true
		&& !mesh.Name.StartsWith( "window", StringComparison.Ordinal ) && !mesh.Name.StartsWith( "interior", StringComparison.Ordinal );

	static Vertex Place( Vertex vertex, Transform placement, Vector3 scale )
	{
		vertex.Position = placement.PointToWorld( vertex.Position * scale );
		vertex.Normal = (placement.Rotation * (vertex.Normal / scale)).Normal;
		var tangent = new Vector3( vertex.Tangent.x, vertex.Tangent.y, vertex.Tangent.z );
		vertex.Tangent = new Vector4( (placement.Rotation * (tangent * scale)).Normal, vertex.Tangent.w );
		return vertex;
	}

	static Material Material( GameMount mount, MeshConverter.MaterialSlot slot, bool twoSided )
	{
		if ( slot?.Description is not { } description ) return MaterialConverter.Fallback;

		try
		{
			return mount.KeepMaterial( twoSided && !description.TwoSided ? description with { TwoSided = true } : description );
		}
		catch ( Exception e )
		{
			Log.Warning( e, $"Couldn't build material {slot.Name}" );
			return MaterialConverter.Fallback;
		}
	}

	static IEnumerable<Vector3> Spun( List<Chunk> chunks, List<Bone> bones, int spin ) => chunks
		.Where( c => c.Wheel )
		.SelectMany( c => c.Vertices )
		.Where( v => v.BlendIndices.r == spin )
		.Select( v => v.Position - bones[spin].Rest.Position );

	static Vector3 SteeringAxis( VehicleTemplate template )
	{
		if ( (template.Bone( "steering_wheel_turn" ) ?? template.Bone( "steering_wheel" )) is not { } wheel ) return new Vector3( -0.94f, 0, 0.34f );

		var rotation = RedSpace.ToEngine( wheel ).Rotation;
		var axis = new[] { rotation.Forward, rotation.Left, rotation.Up }.MaxBy( a => MathF.Abs( a.x ) );
		return axis.x > 0 ? -axis : axis;
	}

	// Shines down its light's local Y axis, as the game aims it
	static Transform Headlight( VehicleTemplate template, string side, Vector3 ground, Vector3 fallback )
	{
		var light = template.SpotLights.Where( l => l.Key.StartsWith( $"head_light_{side}", StringComparison.Ordinal ) ).OrderBy( l => l.Key ).Select( l => (Transform?)l.Value ).FirstOrDefault();
		if ( light is not { } placement ) return new Transform( fallback );

		var direction = RedSpace.Direction( placement.Rotation * new Vector3( 0, 1, 0 ) );
		return new Transform( RedSpace.Position( placement.Position ) - ground, Rotation.LookAt( direction ) );
	}
}
