using Cyberpunk2077.Red;

namespace Cyberpunk2077;

// Collision for prop meshes. Meshes carry their own authored collision (boxes, spheres, capsules and cooked PhysX hulls and
// triangle meshes), used where it can be read. Otherwise it's derived from the most detailed LOD: a convex hull body that
// moves, or the triangle mesh itself for meshes too big to move. Either way a trace mesh from that LOD lets shots hit the
// real surface; flat meshes only get the trace mesh.
internal static class PropPhysics
{
	internal abstract record Shape;

	// Box, sphere and capsule are in engine space and inches relative to the model, as are hull and mesh points
	internal sealed record BoxShape( Vector3 Extents, Transform Transform ) : Shape;

	internal sealed record SphereShape( Sphere Sphere ) : Shape;

	internal sealed record CapsuleShape( Capsule Capsule ) : Shape;

	internal sealed record HullShape( Vector3[] Points ) : Shape;

	internal sealed record MeshShape( Vector3[] Vertices, uint[] Indices ) : Shape;

	// The mesh's own render geometry as a triangle mesh
	internal sealed record RenderMeshShape : Shape;

	// Mass is in kilograms. Surface is the name of an engine surface, or null for the default. No shapes means only the trace mesh.
	internal sealed record Body( IReadOnlyList<Shape> Shapes, float Mass, string Surface );

	const int MaxHullPoints = 64;

	// A triangulated convex has at most 6V-12 half-edges; native hulls allow 256
	const int MaxUnsimplifiedHullPoints = 44;

	// Smaller than this and a mesh isn't worth a hull
	const float MinExtent = 0.5f;

	// Immovable beyond this size on any axis
	const float StaticExtent = 10f * RedSpace.MetersToInches;

	// Bounding boxes overstate how much a prop is made of
	const float KilogramsPerCubicMeter = 200f;
	const float MinMass = 0.5f;
	const float MaxMass = 1000f;

	// Authored masses range from coins to buildings
	const float MinAuthoredMass = 0.05f;
	const float MaxAuthoredMass = 50000f;

	// Snapping points together drops what a hull can't tell apart
	const float PointGrid = 0.25f;

	// Null without collidable geometry. Any thread. Authored collision that can't be read is logged and replaced by the derived one.
	public static Body Describe( RedObject mesh, string name, IReadOnlyList<MeshConverter.Part> parts, IReadOnlyList<MeshConverter.MaterialSlot> materials )
	{
		if ( !Collidable( parts, materials ).Any() ) return null;

		try
		{
			if ( Authored( mesh ) is { } authored ) return authored;
		}
		catch ( Exception e )
		{
			Log.Warning( e, $"Couldn't read the collision of {name}" );
		}

		return FromGeometry( parts, materials );
	}

	// Null if the mesh has none, or none that can be represented. Throws if its data is malformed.
	internal static Body Authored( RedObject mesh )
	{
		var bodies = mesh.Objects( "parameters" )
			.Where( p => p.Type == "meshMeshParamPhysics" )
			.SelectMany( p => p.Object( "physicsData" )?.Objects( "bodies" ) ?? [] )
			.ToList();

		// Kinematic bodies are moved by the game's scripts, and the model has a single body: one that stays put pins them all
		var movable = bodies.Count > 0 && bodies.All( b => (b.Object( "params" )?.String( "simulationType" ) ?? "Dynamic") == "Dynamic" );

		var shapes = new List<Shape>();
		var surfaces = new List<string>();
		var mass = 0f;
		foreach ( var body in bodies )
		{
			var bodyMass = body.Object( "params" )?.Float( "mass" ) ?? 0;
			if ( float.IsFinite( bodyMass ) && bodyMass > 0 ) mass += bodyMass;

			var toModel = Red( body.Object( "localToModel" ) );
			foreach ( var shape in body.Objects( "collisionShapes" ) )
			{
				var placement = RedSpace.ToEngine( toModel.ToWorld( Red( shape.Object( "localToBody" ) ) ) );
				if ( ToShape( shape, placement, movable ) is not { } converted ) continue;

				shapes.Add( converted );
				if ( SurfaceName( shape.String( "material" ) ) is { } surface ) surfaces.Add( surface );
			}
		}

		if ( shapes.Count == 0 ) return null;

		mass = mass > 0 ? Math.Clamp( mass, MinAuthoredMass, MaxAuthoredMass ) : EstimateMass( Bounds( shapes ) );
		return new Body( shapes, mass, surfaces.GroupBy( s => s ).MaxBy( g => g.Count() )?.Key );
	}

	// Derived from the mesh's most detailed LOD. Any thread.
	internal static Body FromGeometry( IReadOnlyList<MeshConverter.Part> parts, IReadOnlyList<MeshConverter.MaterialSlot> materials )
	{
		var collidable = Collidable( parts, materials ).ToList();
		if ( collidable.Count == 0 ) return null;

		var bounds = BBox.FromBoxes( collidable.Select( p => p.Bounds ) );
		var size = bounds.Size;
		if ( Math.Max( size.x, Math.Max( size.y, size.z ) ) > StaticExtent ) return new Body( [new RenderMeshShape()], MaxMass, null );

		var points = collidable.SelectMany( p => p.Indices.Select( i => p.Vertices[i].Position ) );
		return SnappedHull( points ) is { } hull
			? new Body( [hull], EstimateMass( BBox.FromPoints( hull.Points ) ), null )
			: new Body( [], 0, null );
	}

	// Main thread
	public static void Add( ModelBuilder builder, IReadOnlyList<MeshConverter.Part> parts, IReadOnlyList<MeshConverter.MaterialSlot> materials, Body body )
	{
		var (positions, indices) = Merge( Collidable( parts, materials ).ToList() );
		builder.AddTraceMesh( positions, indices );

		if ( body.Shapes.Count == 0 ) return;

		var surface = body.Surface is null ? null : Surface.FindByName( body.Surface );
		var physics = builder.AddBody( body.Mass, surface );
		foreach ( var shape in body.Shapes )
		{
			switch ( shape )
			{
				case BoxShape box:
					physics.AddBox( box.Extents, box.Transform );
					break;
				case SphereShape sphere:
					physics.AddSphere( sphere.Sphere );
					break;
				case CapsuleShape capsule:
					physics.AddCapsule( capsule.Capsule );
					break;
				case HullShape hull:
					PhysicsBodyBuilder.HullSimplify? simplify = hull.Points.Length > MaxUnsimplifiedHullPoints
						? new PhysicsBodyBuilder.HullSimplify { Method = PhysicsBodyBuilder.SimplifyMethod.IVR }
						: null;
					physics.AddHull( hull.Points, simplify: simplify );
					break;
				case MeshShape mesh:
					physics.AddMesh( mesh.Vertices, mesh.Indices, default );
					break;
				case RenderMeshShape:
					physics.AddMesh( positions, Array.ConvertAll( indices, i => (uint)i ), default );
					break;
			}
		}
	}

	// The engine surface closest to one of the game's physics materials ("metal_painted.physmat"), if it has one
	internal static string SurfaceName( string physicsMaterial )
	{
		var name = physicsMaterial ?? "";
		bool Has( params string[] words ) => words.Any( name.Contains );

		if ( Has( "glass" ) ) return "glass";
		if ( Has( "metal" ) ) return Has( "hollow", "sheet", "pipe" ) ? "metal.sheet" : "metal";
		if ( Has( "wood", "bamboo" ) ) return "wood";
		if ( Has( "plastic" ) ) return "plastic";
		if ( Has( "ceramic", "tile", "porcelain" ) ) return "ceramic";
		if ( Has( "rubber", "tire" ) ) return "rubber";
		if ( Has( "paper", "cardboard" ) ) return "cardboard";
		if ( Has( "fabric", "cloth", "carpet", "upholstery", "leather", "trash_bag" ) ) return "fabric";
		if ( Has( "dirt", "sand", "gravel", "mud" ) ) return "dirt";
		if ( Has( "grass", "foliage", "leaves" ) ) return "grass";
		if ( Has( "water" ) ) return "water";
		if ( Has( "flesh", "meat" ) ) return "flesh";
		return null;
	}

	// Null for a shape that has no volume. placement is the shape's transform in the model.
	static Shape ToShape( RedObject shape, Transform placement, bool movable )
	{
		const float Inches = RedSpace.MetersToInches;

		switch ( shape.Type )
		{
			case "physicsColliderBox":
			{
				var half = shape.Vector( "halfExtents" );
				var extents = RedSpace.Scale( half.x, half.y, half.z ) * Inches;
				return extents.x > 0 && extents.y > 0 && extents.z > 0 ? new BoxShape( extents, placement ) : null;
			}
			case "physicsColliderSphere":
			{
				var radius = shape.Float( "radius" ) * Inches;
				return radius > 0 ? new SphereShape( new Sphere( placement.Position, radius ) ) : null;
			}
			case "physicsColliderCapsule":
			{
				// The axis is local Z and the height that of the straight part
				var radius = shape.Float( "radius" ) * Inches;
				var half = shape.Float( "height" ) / 2 * Inches;
				return radius > 0 ? new CapsuleShape( new Capsule( placement.PointToWorld( new Vector3( 0, 0, -half ) ), placement.PointToWorld( new Vector3( 0, 0, half ) ), radius ) ) : null;
			}
			case "physicsColliderConvex":
				return Hull( Place( PhysXBlob.ConvexPoints( Cooked( shape ) ), placement ) );
			case "physicsColliderMesh":
			{
				var (vertices, indices) = PhysXBlob.TriangleMesh( Cooked( shape ) );
				var points = Place( vertices, placement );

				// Concave shapes can't move
				return movable ? SnappedHull( points ) : new MeshShape( points, indices );
			}
			default:
				throw new NotSupportedException( $"Shape {shape.Type} isn't supported." );
		}
	}

	static ReadOnlySpan<byte> Cooked( RedObject shape ) => shape.Buffer( "compiledGeometryBuffer" ) is { } buffer
		? buffer.Memory.Span
		: throw new InvalidDataException( $"{shape.Type} has no cooked geometry." );

	static Vector3[] Place( Vector3[] points, Transform placement )
	{
		for ( var i = 0; i < points.Length; i++ )
			points[i] = placement.PointToWorld( RedSpace.Position( points[i] ) );

		return points;
	}

	static Transform Red( RedObject transform ) => transform is null
		? Transform.Zero
		: new Transform( transform.Vector( "position" ), Orientation( transform.Object( "orientation" ) ) );

	static Rotation Orientation( RedObject q ) => q is null
		? Rotation.Identity
		: new Rotation( q.Float( "i" ), q.Float( "j" ), q.Float( "k" ), q.Float( "r", 1 ) ).Normal;

	static float EstimateMass( BBox bounds )
	{
		var size = bounds.Size;
		var volume = size.x * size.y * size.z / MathF.Pow( RedSpace.MetersToInches, 3 );
		return Math.Clamp( volume * KilogramsPerCubicMeter, MinMass, MaxMass );
	}

	internal static BBox Bounds( IEnumerable<Shape> shapes ) => BBox.FromPoints( shapes.SelectMany( Points ) );

	static IEnumerable<Vector3> Points( Shape shape )
	{
		switch ( shape )
		{
			case BoxShape box:
				for ( var i = 0; i < 8; i++ )
					yield return box.Transform.PointToWorld( box.Extents * new Vector3( (i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1 ) );
				break;
			case SphereShape sphere:
				yield return sphere.Sphere.Center - new Vector3( sphere.Sphere.Radius );
				yield return sphere.Sphere.Center + new Vector3( sphere.Sphere.Radius );
				break;
			case CapsuleShape capsule:
				yield return Vector3.Min( capsule.Capsule.CenterA, capsule.Capsule.CenterB ) - new Vector3( capsule.Capsule.Radius );
				yield return Vector3.Max( capsule.Capsule.CenterA, capsule.Capsule.CenterB ) + new Vector3( capsule.Capsule.Radius );
				break;
			case HullShape hull:
				foreach ( var point in hull.Points ) yield return point;
				break;
			case MeshShape mesh:
				foreach ( var vertex in mesh.Vertices ) yield return vertex;
				break;
		}
	}

	// The parts drawn in the mesh's most detailed LOD (Lods counts from the mesh's own first level), except hidden ones
	static IEnumerable<MeshConverter.Part> Collidable( IReadOnlyList<MeshConverter.Part> parts, IReadOnlyList<MeshConverter.MaterialSlot> materials ) =>
		parts.Where( p => p.Vertices.Length > 0 && p.Indices.Length >= 3 && (p.Lods == 0 || (p.Lods & 1) != 0) && materials[p.MaterialSlot]?.Hidden != true );

	static (Vector3[] Positions, int[] Indices) Merge( List<MeshConverter.Part> parts )
	{
		var positions = new Vector3[parts.Sum( p => p.Vertices.Length )];
		var indices = new int[parts.Sum( p => p.Indices.Length )];

		int vertexOffset = 0, indexOffset = 0;
		foreach ( var part in parts )
		{
			for ( var i = 0; i < part.Vertices.Length; i++ )
				positions[vertexOffset + i] = part.Vertices[i].Position;

			for ( var i = 0; i < part.Indices.Length; i++ )
				indices[indexOffset + i] = vertexOffset + part.Indices[i];

			vertexOffset += part.Vertices.Length;
			indexOffset += part.Indices.Length;
		}

		return (positions, indices);
	}

	// Of arbitrary geometry: snapped together, as it has many more points than it has corners
	static HullShape SnappedHull( IEnumerable<Vector3> source )
	{
		var unique = new HashSet<Vector3>();
		foreach ( var p in source )
			unique.Add( new Vector3( Snap( p.x ), Snap( p.y ), Snap( p.z ) ) );

		return Hull( unique.ToArray() );
	}

	// Up to MaxHullPoints of the points furthest out, or null if they enclose no volume
	static HullShape Hull( Vector3[] points )
	{
		if ( points.Length > MaxHullPoints ) points = Extremes( points );

		return HasVolume( points ) ? new HullShape( points ) : null;
	}

	static float Snap( float value ) => MathF.Round( value / PointGrid ) * PointGrid;

	// The point furthest along each of MaxHullPoints directions spread over a sphere
	static Vector3[] Extremes( Vector3[] points )
	{
		var extremes = new HashSet<Vector3>();
		var golden = MathF.PI * (3 - MathF.Sqrt( 5 ));
		for ( var i = 0; i < MaxHullPoints; i++ )
		{
			var z = 1 - (i + 0.5f) * 2 / MaxHullPoints;
			var ring = MathF.Sqrt( 1 - z * z );
			var direction = new Vector3( MathF.Cos( golden * i ) * ring, MathF.Sin( golden * i ) * ring, z );

			var best = points[0];
			var bestDot = Vector3.Dot( best, direction );
			foreach ( var point in points )
			{
				var dot = Vector3.Dot( point, direction );
				if ( dot <= bestDot ) continue;

				best = point;
				bestDot = dot;
			}

			extremes.Add( best );
		}

		return extremes.ToArray();
	}

	// A tetrahedron of points at least MinExtent thick: the furthest point from the first, from their line, then from their plane
	static bool HasVolume( Vector3[] points )
	{
		if ( points.Length < 4 ) return false;

		var a = points[0];
		var b = points.MaxBy( p => p.DistanceSquared( a ) );
		var edge = b - a;
		if ( edge.Length < MinExtent ) return false;

		var c = points.MaxBy( p => Vector3.Cross( edge, p - a ).LengthSquared );
		var normal = Vector3.Cross( edge, c - a );
		if ( normal.Length / edge.Length < MinExtent ) return false;

		normal = normal.Normal;
		return points.Max( p => MathF.Abs( Vector3.Dot( p - a, normal ) ) ) >= MinExtent;
	}
}
