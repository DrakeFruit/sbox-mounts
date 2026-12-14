namespace Cyberpunk2077;

// Frames are bone transforms local to their parent, in rig bone order and game space, evenly spaced over Duration.
// Additive clips hold deltas (identity for untouched bones); others hold whole poses (rig reference for untouched bones).
internal sealed class AnimClip
{
	public static readonly Transform Identity = new( Vector3.Zero, Rotation.Identity );

	public AnimClip( string name, float duration, bool additive, Transform[][] frames )
	{
		if ( frames.Length == 0 ) throw new ArgumentException( "A clip needs at least one frame.", nameof( frames ) );

		Name = name;
		Duration = Math.Max( duration, 0 );
		IsAdditive = additive;
		Frames = frames;
	}

	public string Name { get; }

	public float Duration { get; }

	public bool IsAdditive { get; }

	public IReadOnlyList<Transform[]> Frames { get; }

	public Transform[] Sample( float time )
	{
		if ( Frames.Count == 1 || Duration <= 0 ) return Frames[0];

		var position = Math.Clamp( time / Duration, 0, 1 ) * (Frames.Count - 1);
		var index = Math.Min( (int)position, Frames.Count - 2 );
		var fraction = position - index;
		var (a, b) = (Frames[index], Frames[index + 1]);

		var pose = new Transform[a.Length];
		for ( var i = 0; i < pose.Length; i++ )
			pose[i] = new Transform( Vector3.Lerp( a[i].Position, b[i].Position, fraction ), Rotation.Slerp( a[i].Rotation, b[i].Rotation, fraction ) );

		return pose;
	}

	public static Transform[] Add( IReadOnlyList<Transform> pose, IReadOnlyList<Transform> delta )
	{
		var result = new Transform[pose.Count];
		for ( var i = 0; i < result.Length; i++ )
			result[i] = new Transform( pose[i].Position + delta[i].Position, pose[i].Rotation * delta[i].Rotation );

		return result;
	}

	public static Transform[] Blend( IReadOnlyList<Transform> from, IReadOnlyList<Transform> to, float weight )
	{
		var result = new Transform[from.Count];
		for ( var i = 0; i < result.Length; i++ )
			result[i] = new Transform( from[i].Position + (to[i].Position - from[i].Position) * weight, Rotation.Slerp( from[i].Rotation, to[i].Rotation, weight, false ) );

		return result;
	}
}
