using Sandbox;
using System;
using System.Text.Json;

namespace SourceEngine2.CounterStrike2;

internal static class StaticParticleCable
{
	static readonly JsonSerializerOptions PathOptions = new() { AllowTrailingCommas = true };

	public static void Create( GameObject world, MapLoader.ObjectEntry data )
	{
		var materialPath = data.GetString( "effect_name" ) switch
		{
			"particles/entity/path_particle_cable_default.vpcf" or
			"particles/entity/path_particle_cable_static.vpcf" => "materials/cable/csgo_placeholder_cable.vmat",
			"particles/entity/path_particle_cable_static_translucent.vpcf" => "materials/cable/csgo_placeholder_cable_translucent.vmat",
			"particles/entity/path_particle_cable_tintable.vpcf" => "materials/cable/csgo_cable_tintable.vmat",
			_ => null
		};
		if ( materialPath is null || !data.GetValue( "start_active", true ) ) return;

		float[][] nodes;
		float[] scales;
		bool[] pins;
		try
		{
			nodes = JsonSerializer.Deserialize<float[][]>( data.GetString( "pathNodes", "[]" ), PathOptions );
			scales = JsonSerializer.Deserialize<float[]>( data.GetString( "pathNodeRadiusScales", "null" ), PathOptions );
			pins = JsonSerializer.Deserialize<bool[]>( data.GetString( "pathNodePinsEnabled", "null" ), PathOptions );
		}
		catch ( JsonException ) { return; }

		if ( nodes is not { Length: >= 2 } || (scales is not null && scales.Length != nodes.Length)
			|| (pins is not null && pins.Length != nodes.Length) ) return;

		float spacing = data.GetValue( "particle_spacing", 32f );
		float radius = data.GetValue( "radius", 4f );
		float slack = data.GetValue( "slack", 0.5f );
		if ( !float.IsFinite( spacing ) || spacing <= 0 || !float.IsFinite( radius ) || radius <= 0
			|| !float.IsFinite( slack ) || slack < 0 ) return;

		var spans = new int[nodes.Length - 1];
		var points = new Vector3[nodes.Length];
		int rings = 0, segments = 0;
		for ( int i = 0; i < nodes.Length; i++ )
		{
			if ( nodes[i] is not { Length: 9 } node || pins?[i] == false ) return;
			float r = radius * (scales?[i] ?? 1);
			if ( !float.IsFinite( r ) || r < 0 ) return;
			points[i] = new Vector3( node[0], node[1], node[2] );
			if ( i == 0 ) continue;

			var delta = points[i] - points[i - 1];
			var previous = nodes[i - 1];
			float length = delta.Length;
			if ( !float.IsFinite( length ) || length <= 0 || !float.IsFinite( length * slack ) ) return;
			// Pinned, linear authored spans have Bezier handles one third along the chord.
			if ( !new Vector3( previous[6], previous[7], previous[8] ).AlmostEqual( delta / 3, 0.001f )
				|| !new Vector3( node[3], node[4], node[5] ).AlmostEqual( -delta / 3, 0.001f ) ) return;
			int count = Math.Clamp( (int)MathF.Ceiling( length / spacing ), 1, 1024 );
			spans[i - 1] = count;
			rings = checked(rings + count + 1);
			segments = checked(segments + count);
		}

		var vertices = new Vertex[checked(rings * (Sides + 1))];
		var indices = new int[checked(segments * Sides * 6)];
		var bounds = new BBox( points[0], points[0] );
		int vertex = 0, index = 0;
		for ( int i = 0; i < spans.Length; i++ )
			WriteSpan( points[i], points[i + 1], spans[i], slack, radius * (scales?[i] ?? 1), radius * (scales?[i + 1] ?? 1),
				data.Transform.Scale, vertices, indices, ref vertex, ref index, ref bounds );

		var material = Material.Load( $"mount://cs2/{materialPath}" );
		if ( material is not { IsError: false } ) return;

		var mesh = new Mesh( material ) { Bounds = bounds };
		mesh.CreateVertexBuffer( vertices.Length, vertices );
		mesh.CreateIndexBuffer( indices.Length, indices );
		var go = new GameObject( false, data.TypeName ) { Parent = world, LocalTransform = data.Transform, IsStatic = true };
		var renderer = go.AddComponent<ModelRenderer>();
		renderer.Model = Model.Builder.WithName( $"source2/cs2/{world.Scene.Id}/cable_{go.Id}.vmdl" ).WithViewBounds( bounds ).AddMesh( mesh ).Create();
		renderer.Tint = data.GetValue( "color_tint", Color.White );
		go.Enabled = true;
	}

	const int Sides = 4;

	// A static span reaches equilibrium under gravity. Sample the catenary once at the
	// authored particle spacing. No particle update or render-time mesh rebuild is needed.
	static void WriteSpan( Vector3 start, Vector3 end, int segments, float slack, float r0, float r1,
		Vector3 scale, Vertex[] vertices, int[] indices, ref int vertex, ref int index, ref BBox bounds )
	{
		var delta = end - start;
		var length = delta.Length;
		double horizontal = delta.WithZ( 0 ).Length;
		double freeLength = Math.Max( length, length * slack );
		double a = 0, center = 0;
		if ( freeLength > length && horizontal > 0.001 )
		{
			double ratio = Math.Sqrt( freeLength * freeLength - (double)delta.z * delta.z ) / horizontal;
			double lo = 0, hi = 1;
			while ( Math.Sinh( hi ) / hi < ratio ) hi *= 2;
			for ( int i = 0; i < 32; i++ )
			{
				double mid = (lo + hi) / 2;
				if ( Math.Sinh( mid ) / mid < ratio ) lo = mid;
				else hi = mid;
			}
			a = horizontal / (lo + hi);
			center = horizontal / 2 - a * Math.Atanh( delta.z / freeLength );
		}

		var side = horizontal > 0.001 ? Vector3.Up.Cross( delta ).Normal : Vector3.Right;

		for ( int i = 0; i <= segments; i++ )
		{
			float t = (float)i / segments;
			var point = start + delta * t;
			var tangent = delta;
			if ( a > 0 )
			{
				double x = (t * horizontal - center) / a;
				if ( i > 0 && i < segments ) point.z = start.z + (float)(a * (Math.Cosh( x ) - Math.Cosh( center / a )));
				tangent.z = (float)(horizontal * Math.Sinh( x ));
			}
			tangent = tangent.Normal;
			var up = tangent.Cross( side );
			float radius = r0 + t * (r1 - r0);
			for ( int j = 0; j <= Sides; j++ )
			{
				float angle = MathF.Tau * j / Sides;
				var normal = side * MathF.Cos( angle ) + up * MathF.Sin( angle );
				var position = point + radius * normal;
				bounds = bounds.AddPoint( position );
				int v = vertex++;
				vertices[v] = new Vertex( position, normal, tangent, new Vector4( i * 0.25f, (float)j / Sides, 0, 0 ) )
				{
					TexCoord1 = new Vector4( radius * (scale * normal).Length, 0, 0, 0 )
				};
				if ( i == segments || j == Sides ) continue;
				int next = v + Sides + 1;
				indices[index++] = v;
				indices[index++] = next;
				indices[index++] = v + 1;
				indices[index++] = v + 1;
				indices[index++] = next;
				indices[index++] = next + 1;
			}
		}
	}
}
