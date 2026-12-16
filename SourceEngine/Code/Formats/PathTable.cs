using System;
using System.Collections;

namespace Source1;

/// <summary>
/// Read-only lookup for an already deduplicated directory. Keep paths in source order
/// and store only a one-based index in each hash slot. Empty slots terminate probes.
/// </summary>
internal abstract class PathTable<T> : IReadOnlyDictionary<string, T>
{
	private readonly int[] slots;
	private readonly byte[] fingerprints;
	public int Count { get; }

	protected PathTable( string[] keys )
	{
		Count = keys.Length;
		slots = new int[checked(Count + Count / 2 + 1)];
		fingerprints = new byte[Count];
		for ( int i = 0; i < Count; i++ )
		{
			var hash = Hash( keys[i] );
			fingerprints[i] = (byte)(hash >> 24);
			var slot = (int)(hash % (uint)slots.Length);
			while ( slots[slot] != 0 ) slot = Next( slot );
			slots[slot] = i + 1;
		}
	}

	private static uint Hash( ReadOnlySpan<char> path ) => (uint)string.GetHashCode( path, StringComparison.OrdinalIgnoreCase );
	private int Next( int slot ) => slot + 1 == slots.Length ? 0 : slot + 1;

	internal int IndexOf( ReadOnlySpan<char> path )
	{
		// Reject most collisions before comparing a packed filename.
		var hash = Hash( path );
		for ( int slot = (int)(hash % (uint)slots.Length); slots[slot] != 0; slot = Next( slot ) )
		{
			var index = slots[slot] - 1;
			if ( fingerprints[index] == (byte)(hash >> 24) && Matches( index, path ) ) return index;
		}
		return -1;
	}

	internal abstract bool Matches( int index, ReadOnlySpan<char> path );
	internal abstract string KeyAt( int index );
	protected abstract T ValueAt( int index, string key );

	public bool TryGetValue( string key, out T value )
	{
		ArgumentNullException.ThrowIfNull( key );
		var index = IndexOf( key );
		value = index < 0 ? default : ValueAt( index, key );
		return index >= 0;
	}

	public bool ContainsKey( string key )
	{
		ArgumentNullException.ThrowIfNull( key );
		return IndexOf( key ) >= 0;
	}

	public T this[string key] => TryGetValue( key, out var value ) ? value : throw new KeyNotFoundException( key );
	public IEnumerable<string> Keys => Enumerable.Range( 0, Count ).Select( KeyAt );
	public IEnumerable<T> Values => this.Select( pair => pair.Value );

	public IEnumerator<KeyValuePair<string, T>> GetEnumerator()
	{
		for ( int i = 0; i < Count; i++ )
		{
			var key = KeyAt( i );
			yield return new( key, ValueAt( i, key ) );
		}
	}

	IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
