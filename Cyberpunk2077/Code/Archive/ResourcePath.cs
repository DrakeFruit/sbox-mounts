namespace Cyberpunk2077;

// Depot paths: lowercase, backslash separated, identified in archives by FNV-1a 64
internal static class ResourcePath
{
	const ulong FnvOffset = 0xCBF29CE484222325;
	const ulong FnvPrime = 0x100000001B3;

	public static string Normalize( string path ) => path.Trim().Replace( '/', '\\' ).Trim( '\\' ).ToLowerInvariant();

	public static ulong Hash( string path )
	{
		var hash = FnvOffset;
		foreach ( var b in System.Text.Encoding.UTF8.GetBytes( Normalize( path ) ) )
			hash = (hash ^ b) * FnvPrime;

		return hash;
	}

	public static string ToMountPath( string path ) => Normalize( path ).Replace( '\\', '/' );
}
