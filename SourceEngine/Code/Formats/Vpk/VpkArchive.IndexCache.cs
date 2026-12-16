using System;
using System.Text;
using System.Threading;

namespace Source1;

internal sealed partial class VpkArchive
{
	// Consecutive VPK entries normally share a directory and extension. A run stores
	// one folder and the UTF-8 leaves, with an offset per file for random access.
	private sealed class NameRun
	{
		private readonly string prefix;
		private readonly int first;
		private readonly int[] offsets;
		private readonly byte[] leaves;

		public NameRun( string[] keys, int start, int end, int split )
		{
			prefix = keys[start][..split];
			first = start;
			offsets = new int[end - start + 1];
			for ( int i = start; i < end; ++i )
				offsets[i - start + 1] = checked(offsets[i - start] + Encoding.UTF8.GetByteCount( keys[i].AsSpan( split ) ));
			leaves = new byte[offsets[^1]];
			for ( int i = start; i < end; ++i )
				Encoding.UTF8.GetBytes( keys[i].AsSpan( split ), leaves.AsSpan( offsets[i - start] ) );
		}

		private ReadOnlySpan<byte> Leaf( int index )
		{
			int i = index - first;
			return leaves.AsSpan( offsets[i], offsets[i + 1] - offsets[i] );
		}

		public string Name( int index ) => CreatePath( prefix, Leaf( index ), "" );

		public bool Matches( int index, ReadOnlySpan<char> path, StringComparison comparison )
		{
			if ( !path.StartsWith( prefix, comparison ) ) return false;
			var leaf = Leaf( index );
			var suffix = path[prefix.Length..];
			if ( comparison == StringComparison.Ordinal ? Ascii.Equals( leaf, suffix ) : Ascii.EqualsIgnoreCase( leaf, suffix ) )
				return true;

			// Non-ASCII names must follow the same ordinal comparison as the hash.
			Span<char> chars = leaf.Length <= 256 ? stackalloc char[leaf.Length] : new char[leaf.Length];
			int length = Encoding.UTF8.GetChars( leaf, chars );
			return suffix.Equals( chars[..length], comparison );
		}
	}

	private sealed class DirectoryIndex : PathTable<DirectoryEntry>
	{
		private readonly DirectoryEntry[] entries;
		public readonly byte[] RetainedTree;
		private readonly WeakReference<string[]> initial;
		private readonly object[] names; // A shared NameRun or the full string held by a loader.

		public DirectoryIndex( Dictionary<string, DirectoryEntry> files, byte[] retainedTree )
			: this( files.Keys.ToArray(), files.Values.ToArray(), retainedTree ) { }

		private DirectoryIndex( string[] keys, DirectoryEntry[] values, byte[] retainedTree ) : base( keys )
		{
			entries = values;
			RetainedTree = retainedTree;
			initial = new( keys );
			names = new object[Count];
			for ( int start = 0; start < Count; )
			{
				int split = keys[start].LastIndexOf( '/' ) + 1;
				var prefix = keys[start].AsSpan( 0, split );
				int end = start + 1;
				while ( end < Count && end - start < 128 && keys[end].AsSpan().StartsWith( prefix, StringComparison.Ordinal )
					&& keys[end].LastIndexOf( '/' ) + 1 == split )
					end++;

				// A separate run costs more than a single short path.
				if ( end == start + 1 )
					names[start] = keys[start];
				else
					Array.Fill( names, new NameRun( keys, start, end, split ), start, end - start );
				start = end;
			}
		}

		public IEnumerable<string> Paths => initial.TryGetTarget( out var keys ) ? keys : Keys;

		internal override bool Matches( int index, ReadOnlySpan<char> path ) => Matches( index, path, StringComparison.OrdinalIgnoreCase );

		internal bool Matches( int index, ReadOnlySpan<char> path, StringComparison comparison )
		{
			var name = names[index];
			return name is string text ? path.Equals( text, comparison ) : ((NameRun)name).Matches( index, path, comparison );
		}

		internal override string KeyAt( int index )
		{
			var name = names[index];
			return name as string ?? ((NameRun)name).Name( index );
		}

		// Replace the run reference when a loader needs its own string. The last
		// replacement frees the packed bytes without invalidating concurrent readers.
		internal string LoaderName( int index, string existing )
		{
			var name = names[index];
			if ( name is string text ) return text;
			var path = existing ?? ((NameRun)name).Name( index );
			return Interlocked.CompareExchange( ref names[index], path, name ) as string ?? path;
		}

		protected override DirectoryEntry ValueAt( int index, string key ) => entries[index];
	}

	internal bool Matches( int index, ReadOnlySpan<char> path ) => _index.Matches( index, path );
	internal string NameAt( int index, string key = null ) =>
		key is not null && _index.Matches( index, key, StringComparison.Ordinal ) ? key : _index.KeyAt( index );
	internal string LoaderName( int index, string existing ) => _index.LoaderName( index, existing );

	private static class DirectoryIndexCache
	{
		// Embedded offsets were validated against this size. A matching filename alone is insufficient.
		private readonly record struct Key( uint Version, long EmbeddedSize, int TreeSize, string Digest );
		private const int MaxEntries = 256;
		private static readonly Dictionary<Key, WeakReference<DirectoryIndex>> Entries = [];

		public static DirectoryIndex GetOrParse( uint version, long embeddedSize, byte[] tree )
		{
			var key = new Key( version, embeddedSize, tree.Length, SourceIndexCache.Hash( tree ) );
			var existing = FindOrAdd( key, null );
			if ( existing is not null && Matches( existing, tree ) )
				return existing;

			// Parse outside the lock. If another mount finished first, reuse its index.
			var parsed = Parse( tree, embeddedSize );
			existing = FindOrAdd( key, parsed );
			return existing is not null && Matches( existing, tree ) ? existing : parsed;
		}

		private static bool Matches( DirectoryIndex index, byte[] tree ) =>
			index.RetainedTree is null || index.RetainedTree.AsSpan().SequenceEqual( tree );

		private static DirectoryIndex FindOrAdd( Key key, DirectoryIndex parsed )
		{
			lock ( Entries )
			{
				if ( Entries.TryGetValue( key, out var weak ) && weak.TryGetTarget( out var live ) )
					return live;

				if ( parsed is null ) return null;
				if ( Entries.Count >= MaxEntries )
				{
					foreach ( var pair in Entries.Where( x => !x.Value.TryGetTarget( out _ ) ).ToArray() )
						Entries.Remove( pair.Key );
				}
				if ( Entries.Count < MaxEntries )
					Entries[key] = new WeakReference<DirectoryIndex>( parsed );
				return null;
			}
		}
	}
}
