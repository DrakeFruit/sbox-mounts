using Cyberpunk2077.Red;

namespace Cyberpunk2077;

// Runs the constraints of a deformation rig's anim graph (.animgraph) that place helper joints (forearm twist, wrist
// and knuckle muscles) which skinned meshes use but clips don't animate.
// The graph is a chain of nodes from the reference pose to the output. Between PoseLsToMs and PoseMsToLs the pose is in
// model space and a node sets only the transforms it names; children follow once a later node places them.
// StackTransformsExtender nodes add helper transforms ("_GRP"s) that exist only inside the graph.
// Constraints computed on the reference pose land within a millimeter or two of where the rig has the joints; that
// remainder is stored as _restCorrection so the reference pose comes through unchanged. SimpleBounce is evaluated as a
// still pose (stretch measured from the reference) and drives positions only. Unknown node types, or nodes naming
// transforms the rig lacks, leave the pose untouched.
internal sealed class DeformationGraph
{
	delegate void Step( Pose pose );

	sealed class Pose( int slots )
	{
		public readonly Transform[] Model = new Transform[slots];
		public readonly Dictionary<string, float> Tracks = new( StringComparer.Ordinal );
	}

	readonly AnimRig _rig;
	readonly List<Step> _steps = [];
	readonly Dictionary<string, int> _slots = new( StringComparer.Ordinal );
	readonly bool[] _driven;
	Transform[] _restCorrection;

	DeformationGraph( AnimRig rig, IReadOnlySet<string> drivenBelow )
	{
		_rig = rig;
		_driven = new bool[rig.Count];
		for ( var bone = 0; bone < rig.Count; bone++ )
		{
			_slots.TryAdd( rig.BoneNames[bone], bone );
			var parent = rig.Parents[bone];
			_driven[bone] = parent >= 0 && (_driven[parent] || drivenBelow.Contains( rig.BoneNames[parent] ));
		}
	}

	// drivenBelow: bones whose descendants take the graph's results; the rest are left as posed.
	public static DeformationGraph Read( RedObject graph, AnimRig rig, IReadOnlySet<string> drivenBelow )
	{
		if ( graph?.Type != "animAnimGraph" ) throw new InvalidDataException( $"Expected an animAnimGraph, not {graph?.Type ?? "nothing"}." );

		var chain = new List<RedObject>();
		var output = graph.Object( "rootNode" )?.Objects( "nodes" ).FirstOrDefault( n => n.Type == "animAnimNode_Output" );
		for ( var node = output?.Object( "node" )?.Object( "node" ); node is not null; node = node.Object( "inputLink" )?.Object( "node" ) )
			chain.Add( node );

		chain.Reverse();

		var deformations = new DeformationGraph( rig, drivenBelow );
		foreach ( var node in chain )
		{
			if ( deformations.Compile( node ) is { } step )
				deformations._steps.Add( step );
		}

		// Nodes take their offsets from the first pose they see, and the output on it is taken back to the reference
		var settled = rig.Reference.ToArray();
		deformations.Apply( settled );
		deformations._restCorrection = settled.Select( ( output, bone ) => output.ToLocal( rig.Reference[bone] ) ).ToArray();
		return deformations;
	}

	public void Apply( Transform[] local )
	{
		var pose = new Pose( _slots.Count );
		var model = _rig.ToModel( local );
		Array.Copy( model, pose.Model, model.Length );

		foreach ( var step in _steps )
			step( pose );

		for ( var bone = 0; bone < local.Length; bone++ )
		{
			if ( !_driven[bone] ) continue;

			var result = pose.Model[_rig.Parents[bone]].ToLocal( pose.Model[bone] );
			local[bone] = _restCorrection is null ? result : result.ToWorld( _restCorrection[bone] );
		}
	}

	Step Compile( RedObject node ) => node.Type switch
	{
		"animAnimNode_StackTransformsExtender" => Extend( node ),
		"animAnimNode_TwistConstraint" => Twist( node ),
		"animAnimNode_PointConstraint" => Point( node ),
		"animAnimNode_OrientConstraint" => Orient( node ),
		"animAnimNode_AimConstraint_ObjectUp" => Aim( node, upFromRotation: false ),
		"animAnimNode_AimConstraint_ObjectRotationUp" => Aim( node, upFromRotation: true ),
		"animAnimNode_SetBoneTransform" => SetTransforms( node ),
		"animAnimNode_SimpleBounce" => Bounce( node ),
		"animAnimNode_TranslationLimit" => Limit( node ),
		"animAnimNode_SimpleSpline" => Spline( node ),
		_ => null,
	};

	int Slot( RedObject index ) => index?.String( "name" ) is { } name ? _slots.GetValueOrDefault( name, -1 ) : -1;

	static Transform QsTransform( RedObject qs )
	{
		var rotation = qs?.Object( "Rotation" );
		return new Transform( qs?.Vector( "Translation" ) ?? Vector3.Zero, rotation is null
			? Rotation.Identity
			: new Rotation( rotation.Float( "i" ), rotation.Float( "j" ), rotation.Float( "k" ), rotation.Float( "r", 1 ) ).Normal );
	}

	Step Extend( RedObject node )
	{
		var added = new List<(int Slot, int Parent, Transform Local)>();
		foreach ( var info in node.Objects( "transformInfos" ) )
		{
			if ( info.String( "name" ) is not { } name || _slots.GetValueOrDefault( info.String( "parentName" ) ?? "", -1 ) is var parent && parent < 0 ) continue;

			if ( !_slots.TryGetValue( name, out var slot ) )
				_slots[name] = slot = _slots.Count;

			added.Add( (slot, parent, QsTransform( info.Object( "referenceTransformLs" ) )) );
		}

		return pose =>
		{
			foreach ( var (slot, parent, local) in added )
				pose.Model[slot] = pose.Model[parent].ToWorld( local );
		};
	}

	// Twists outputs about X by a share of how far B has twisted about A's X axis since the reference pose.
	Step Twist( RedObject node )
	{
		var (a, b) = (Slot( node.Object( "transformA" ) ), Slot( node.Object( "transformB" ) ));
		var outputs = node.Objects( "outputs" )
			.Select( o => (Slot: Slot( o.Object( "twistedTransform" ) ), Positive: o.Float( "positiveScale", 1 ), Negative: o.Float( "negativeScale", 1 )) )
			.Where( o => o.Slot >= 0 )
			.ToArray();

		if ( a < 0 || b < 0 || outputs.Length == 0 ) return null;

		float? rest = null;
		return pose =>
		{
			var turn = pose.Model[a].Rotation.Inverse * pose.Model[b].Rotation;
			var angle = 2 * MathF.Atan2( turn.x, turn.w );
			rest ??= angle;

			var twist = Wrap( angle - rest.Value );
			foreach ( var (slot, positive, negative) in outputs )
			{
				var share = Rotation.FromAxis( Vector3.Forward, (twist * (twist >= 0 ? positive : negative)).RadianToDegree() );
				pose.Model[slot] = pose.Model[slot].WithRotation( pose.Model[slot].Rotation * share );
			}
		};
	}

	static float Wrap( float radians ) => radians > MathF.PI ? radians - 2 * MathF.PI : radians < -MathF.PI ? radians + 2 * MathF.PI : radians;

	Step Point( RedObject node )
	{
		var target = Slot( node.Object( "transformIndex" ) );
		var inputs = node.Objects( "inputTransforms" ).Select( i => Slot( i.Object( "channel" )?.Object( "transformIndex" ) ) ).ToArray();
		var weights = Weights( node, inputs.Length );
		if ( target < 0 || inputs.Length == 0 || inputs.Contains( -1 ) ) return null;

		return pose =>
		{
			var position = Vector3.Zero;
			for ( var i = 0; i < inputs.Length; i++ )
				position += pose.Model[inputs[i]].Position * weights[i];

			pose.Model[target] = pose.Model[target].WithPosition( position );
		};
	}

	Step Orient( RedObject node )
	{
		var target = Slot( node.Object( "transformIndex" ) );
		var inputs = node.Objects( "inputTransforms" ).Select( i => Slot( i.Object( "channel" )?.Object( "transformIndex" ) ) ).ToArray();
		var weights = node.Objects( "inputTransforms" ).Select( i => i.Float( "weight", 1 ) ).ToArray();
		if ( target < 0 || inputs.Length == 0 || inputs.Contains( -1 ) ) return null;

		return pose =>
		{
			var rotation = pose.Model[inputs[0]].Rotation;
			var total = weights[0];
			for ( var i = 1; i < inputs.Length; i++ )
			{
				total += weights[i];
				if ( total > 0 ) rotation = Rotation.Slerp( rotation, pose.Model[inputs[i]].Rotation, weights[i] / total );
			}

			pose.Model[target] = pose.Model[target].WithRotation( rotation );
		};
	}

	static float[] Weights( RedObject node, int count )
	{
		var stored = node.Array( "preprocessedWeights" ).Select( w => w is float f ? f : 0 ).ToArray();
		if ( stored.Length == count ) return stored;

		var own = node.Objects( "inputTransforms" ).Select( i => i.Float( "weight", 1 ) ).ToArray();
		var total = own.Sum();
		return own.Select( w => total > 0 ? w / total : 1f / count ).ToArray();
	}

	Step Aim( RedObject node, bool upFromRotation )
	{
		var (self, target, up) = (Slot( node.Object( "transformIndex" ) ), Slot( node.Object( "targetTransform" ) ), Slot( node.Object( "upTransform" ) ));
		var forwardLs = node.Vector( "forwardAxisLS", Vector3.Forward );
		var upLs = node.Vector( "upAxisLS", new Vector3( 0, 1, 0 ) );
		if ( self < 0 || target < 0 || up < 0 ) return null;

		var frame = Rotation.LookAt( forwardLs, upLs ).Inverse;
		return pose =>
		{
			var at = pose.Model[self].Position;
			var aim = pose.Model[target].Position - at;
			var upward = upFromRotation ? pose.Model[up].Rotation * upLs : pose.Model[up].Position - at;
			if ( aim.LengthSquared < 1e-12f || upward.LengthSquared < 1e-12f ) return;

			pose.Model[self] = pose.Model[self].WithRotation( Rotation.LookAt( aim.Normal, upward.Normal ) * frame );
		};
	}

	Step SetTransforms( RedObject node )
	{
		var entries = node.Objects( "entries" )
			.Select( e => (Change: Slot( e.Object( "transformToChange" ) ), Source: Slot( e.Object( "sourceBone" ) ), Space: Slot( e.Object( "offsetSpaceBone" ) ), Offset: QsTransform( e.Object( "offset" ) )) )
			.Select( e => e with { Space = e.Space < 0 ? e.Source : e.Space } )
			.Where( e => e.Change >= 0 && e.Source >= 0 )
			.ToArray();

		if ( entries.Length == 0 ) return null;

		return pose =>
		{
			foreach ( var (change, source, space, offset) in entries )
				pose.Model[change] = pose.Model[space].ToWorld( offset ).ToWorld( pose.Model[space].ToLocal( pose.Model[source] ) );
		};
	}

	// Stretch/squash of start-end versus rest drives positions along the parents' axes, and float tracks.
	Step Bounce( RedObject node )
	{
		var (start, end) = (Slot( node.Object( "startTransform" ) ), Slot( node.Object( "endTransform" ) ));
		var stretch = node.Float( "multiplier", 1 );
		var squash = node.Float( "negativeMultiplier", 1 );
		if ( start < 0 || end < 0 ) return null;

		var outputs = node.Objects( "transformOutputs" )
			.Select( o => (Target: Slot( o.Object( "targetTransform" ) ), Parent: Slot( o.Object( "parentTransform" ) ),
				Channels: o.Objects( "channelEntries" ).Select( c => (Axis: Axis( c.String( "transformChannel" ) ?? "PosX" ), Scale: c.Float( "multiplier", 1 )) ).Where( c => c.Axis >= 0 ).ToArray()) )
			.Where( o => o.Target >= 0 && o.Parent >= 0 )
			.ToArray();

		var tracks = node.Objects( "trackOutputs" )
			.Select( t => (Name: t.Object( "targetTrack" )?.String( "name" ), Scale: t.Float( "multiplier", 1 )) )
			.Where( t => t.Name is not null )
			.ToArray();

		float? restLength = null;
		var restPositions = new Vector3[outputs.Length];
		return pose =>
		{
			var length = pose.Model[start].Position.Distance( pose.Model[end].Position );
			if ( restLength is null )
			{
				restLength = length;
				for ( var i = 0; i < outputs.Length; i++ )
					restPositions[i] = pose.Model[outputs[i].Parent].PointToLocal( pose.Model[outputs[i].Target].Position );
			}

			var change = length - restLength.Value;
			var value = change * (change >= 0 ? stretch : squash);

			for ( var i = 0; i < outputs.Length; i++ )
			{
				var (target, parent, channels) = outputs[i];
				var local = pose.Model[parent].ToLocal( pose.Model[target] );
				var position = local.Position;
				foreach ( var (axis, scale) in channels )
					position = WithAxis( position, axis, GetAxis( restPositions[i], axis ) + value * scale );

				pose.Model[target] = pose.Model[parent].ToWorld( local.WithPosition( position ) );
			}

			foreach ( var (name, scale) in tracks )
				pose.Tracks[name] = value * scale;
		};
	}

	static int Axis( string channel ) => channel switch { "PosX" => 0, "PosY" => 1, "PosZ" => 2, _ => -1 };

	static float GetAxis( Vector3 v, int axis ) => axis switch { 0 => v.x, 1 => v.y, _ => v.z };

	static Vector3 WithAxis( Vector3 v, int axis, float value ) => axis switch { 0 => v.WithX( value ), 1 => v.WithY( value ), _ => v.WithZ( value ) };

	Step Limit( RedObject node )
	{
		var (self, parent) = (Slot( node.Object( "constrainedTransform" ) ), Slot( node.Object( "parentTransform" ) ));
		var limits = new[] { node.Object( "limitOnXAxis" ), node.Object( "limitOnYAxis" ) };
		if ( self < 0 || parent < 0 ) return null;

		return pose =>
		{
			var local = pose.Model[parent].ToLocal( pose.Model[self] );
			var position = local.Position;
			for ( var axis = 0; axis < limits.Length; axis++ )
			{
				if ( limits[axis] is not { } limit ) continue;
				if ( limit.Bool( "useMin" ) ) position = WithAxis( position, axis, MathF.Max( GetAxis( position, axis ), limit.Float( "min" ) ) );
				if ( limit.Bool( "useMax" ) ) position = WithAxis( position, axis, MathF.Min( GetAxis( position, axis ), limit.Float( "max" ) ) );
			}

			pose.Model[self] = pose.Model[parent].ToWorld( local.WithPosition( position ) );
		};
	}

	Step Spline( RedObject node )
	{
		var (self, start, middle, end) = (Slot( node.Object( "constrainedTransform" ) ), Slot( node.Object( "startTransform" ) ),
			Slot( node.Object( "middleTransform" ) ), Slot( node.Object( "endTransform" ) ));
		var progress = node.Float( "defaultProgress" );
		var track = node.String( "progressMode" ) == "FloatTrack" ? node.Object( "progressTrack" )?.String( "name" ) : null;
		if ( self < 0 || start < 0 || middle < 0 || end < 0 ) return null;

		Vector3? offset = null;
		return pose =>
		{
			var t = Math.Clamp( progress + (track is not null ? pose.Tracks.GetValueOrDefault( track ) : 0), 0, 1 );
			var (a, b, c) = (pose.Model[start].Position, pose.Model[middle].Position, pose.Model[end].Position);

			var control = 2 * b - (a + c) / 2;
			var u = 1 - t;
			var point = u * u * a + 2 * u * t * control + t * t * c;

			offset ??= pose.Model[self].Position - point;
			pose.Model[self] = pose.Model[self].WithPosition( point + offset.Value );
		};
	}
}
