using System.Text;

namespace Cyberpunk2077;

// Finds depot path literals ("base\characters\foo.ent") in arbitrary bytes. Matches are only candidates;
// callers keep the ones the archives contain.
internal static class PathLiterals
{
	const int MinLength = 5;
	const int MaxLength = 512;
	const int MaxExtensionLength = 24;

	public static void Find( ReadOnlySpan<byte> data, List<string> into )
	{
		var start = -1;
		for ( var i = 0; i <= data.Length; i++ )
		{
			if ( i < data.Length && IsPathChar( data[i] ) )
			{
				if ( start < 0 ) start = i;
				continue;
			}

			if ( start < 0 ) continue;

			if ( Candidate( data[start..i] ) is { } path )
				into.Add( path );

			start = -1;
		}
	}

	static string Candidate( ReadOnlySpan<byte> run )
	{
		run = run.TrimEnd( (byte)'.' );
		if ( run.Length < MinLength || run.Length > MaxLength ) return null;

		var separator = run.LastIndexOfAny( (byte)'\\', (byte)'/' );
		var dot = run.LastIndexOf( (byte)'.' );
		if ( separator <= 0 || dot <= separator + 1 ) return null;

		var extension = run[(dot + 1)..];
		if ( extension.Length > MaxExtensionLength || extension.ContainsAnyExcept( "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789_"u8 ) ) return null;

		// Source text escapes separators: "base\\characters\\foo.ent".
		return Encoding.ASCII.GetString( run ).Replace( @"\\", @"\" ).Replace( "//", "/" );
	}

	static bool IsPathChar( byte c ) => c is >= (byte)'a' and <= (byte)'z'
		or >= (byte)'A' and <= (byte)'Z'
		or >= (byte)'0' and <= (byte)'9'
		or (byte)'_' or (byte)'-' or (byte)'.' or (byte)'\\' or (byte)'/';
}
