using Cyberpunk2077.Red;

namespace Cyberpunk2077;

// Row-vector convention as RED stores Matrix: p' = p.x X + p.y Y + p.z Z + W.
internal readonly record struct RedMatrix( Vector3 X, Vector3 Y, Vector3 Z, Vector3 W )
{
	public static readonly RedMatrix Identity = new( new Vector3( 1, 0, 0 ), new Vector3( 0, 1, 0 ), new Vector3( 0, 0, 1 ), Vector3.Zero );

	public Vector3 TransformPoint( Vector3 p ) => X * p.x + Y * p.y + Z * p.z + W;

	public Vector3 TransformDirection( Vector3 d ) => X * d.x + Y * d.y + Z * d.z;

	public RedMatrix Then( RedMatrix next ) => new( next.TransformDirection( X ), next.TransformDirection( Y ), next.TransformDirection( Z ), next.TransformPoint( W ) );

	public static RedMatrix From( RedObject matrix ) => matrix is null ? Identity : new( matrix.Vector( "X" ), matrix.Vector( "Y" ), matrix.Vector( "Z" ), matrix.Vector( "W" ) );

	public static RedMatrix From( Transform transform ) => new(
		transform.Rotation * new Vector3( 1, 0, 0 ), transform.Rotation * new Vector3( 0, 1, 0 ), transform.Rotation * new Vector3( 0, 0, 1 ), transform.Position );
}
