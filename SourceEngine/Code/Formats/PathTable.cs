using System;
using System.Collections;

namespace Source1;

/// <summary>
/// Read-only lookup for an already deduplicated directory. Keep paths in source order
/// and store only a one-based index in each hash slot. Empty slots terminate probes.
/// </summary>
internal abstract class PathTable<T> : IReadOnlyDictionary<string, T>
{
	protected readonly string[] paths;
	private readonly int[] slots;

	protected PathTable( string[] keys )
	{
		paths = keys;
		slots = new int[checked(keys.Length + keys.Length / 2 + 1)];
		for ( int i = 0; i < keys.Length; i++ )
			slots[Slot( keys[i] )] = i + 1;
	}

	private int Slot( ReadOnlySpan<char> path )
	{
		var slot = (int)((uint)string.GetHashCode( path, StringComparison.OrdinalIgnoreCase ) % (uint)slots.Length);
		while ( slots[slot] != 0 && !path.Equals( paths[slots[slot] - 1], StringComparison.OrdinalIgnoreCase ) )
		{
			if ( ++slot == slots.Length ) slot = 0;
		}
		return slot;
	}

	protected abstract T ValueAt( int index );

	public string FindName( ReadOnlySpan<char> path )
	{
		var id = slots[Slot( path )];
		return id == 0 ? null : paths[id - 1];
	}

	public bool TryGetValue( string key, out T value )
	{
		ArgumentNullException.ThrowIfNull( key );
		var id = slots[Slot( key )];
		value = id == 0 ? default : ValueAt( id - 1 );
		return id != 0;
	}

	public bool ContainsKey( string key )
	{
		ArgumentNullException.ThrowIfNull( key );
		return slots[Slot( key )] != 0;
	}

	public T this[string key] => TryGetValue( key, out var value ) ? value : throw new KeyNotFoundException( key );
	public int Count => paths.Length;
	public IEnumerable<string> Keys => paths;
	public IEnumerable<T> Values => Enumerable.Range( 0, Count ).Select( ValueAt );

	public IEnumerator<KeyValuePair<string, T>> GetEnumerator()
	{
		for ( int i = 0; i < paths.Length; i++ )
			yield return new( paths[i], ValueAt( i ) );
	}

	IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
}
