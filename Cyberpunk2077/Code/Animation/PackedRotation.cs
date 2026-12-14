namespace Cyberpunk2077;

// A unit quaternion with w >= 0 is stored as (x, y, z) / sqrt(1 + w): the squared length d of that is 1 - w, so w
// comes back as 1 - d and xyz by scaling with sqrt(2 - d). A negative w has its sign stored apart.
internal static class PackedRotation
{
	public static Rotation Unpack( Vector3 packed, bool negativeW = false )
	{
		var d = packed.LengthSquared;
		var scale = MathF.Sqrt( MathF.Max( 0, 2 - d ) );
		var w = 1 - d;
		return new Rotation( packed.x * scale, packed.y * scale, packed.z * scale, negativeW ? -w : w ).Normal;
	}
}
