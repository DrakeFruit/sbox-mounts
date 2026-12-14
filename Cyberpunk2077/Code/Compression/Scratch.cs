using System.Buffers;

namespace Cyberpunk2077;

// Pooled buffers for transient decode data; avoids GC stalls from megabytes of garbage per texture/mesh.
internal static class Scratch
{
	const int LargestKept = 32 * 1024 * 1024;

	const int KeptPerSize = 8;

	static readonly ArrayPool<byte> Pool = ArrayPool<byte>.Create( LargestKept, KeptPerSize );

	public static byte[] Rent( int size ) => Pool.Rent( size );

	public static void Return( byte[] array ) => Pool.Return( array );
}
