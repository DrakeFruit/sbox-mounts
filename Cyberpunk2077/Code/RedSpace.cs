namespace Cyberpunk2077;

// REDengine is Z-up in meters with +X right and +Y forward. s&box is Z-up in inches with +X forward and +Y left.
// The two bases differ by a -90 degree yaw, so handedness and triangle winding carry over unchanged.
internal static class RedSpace
{
	public const float MetersToInches = 39.3701f;

	public static Vector3 Position( float x, float y, float z ) => new Vector3( y, -x, z ) * MetersToInches;

	public static Vector3 Position( Vector3 red ) => Position( red.x, red.y, red.z );

	public static Vector3 Direction( float x, float y, float z ) => new( y, -x, z );

	public static Vector3 Direction( Vector3 red ) => Direction( red.x, red.y, red.z );

	public static Vector3 Scale( float x, float y, float z ) => new( y, x, z );

	public static Rotation Rotation( float i, float j, float k, float r ) => new( j, -i, k, r );

	public static Transform ToEngine( Transform red ) => new( Position( red.Position ), Rotation( red.Rotation.x, red.Rotation.y, red.Rotation.z, red.Rotation.w ) );
}
