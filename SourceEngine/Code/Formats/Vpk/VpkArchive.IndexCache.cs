using System;

namespace Source1;

internal sealed partial class VpkArchive
{
	// Only the directory is shared. Streams and offsets into the data section belong to each archive.
	private sealed class DirectoryIndex( Dictionary<string, DirectoryEntry> files, byte[] retainedTree )
		: PathTable<DirectoryEntry>( files.Keys.ToArray() )
	{
		private readonly DirectoryEntry[] entries = files.Values.ToArray();
		public readonly byte[] RetainedTree = retainedTree;
		protected override DirectoryEntry ValueAt( int index ) => entries[index];
	}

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
