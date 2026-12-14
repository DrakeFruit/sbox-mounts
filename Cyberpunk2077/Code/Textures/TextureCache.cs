using Cyberpunk2077.Red;

namespace Cyberpunk2077;

// Textures shared by everything drawn with them. Decoded on the thread that first asks, uploaded on the main thread
// when a material first samples them, freed when the mount shuts down.
internal sealed class TextureCache( GameMount mount )
{
	sealed class Entry( string name, Func<DecodedTexture> decode )
	{
		readonly object _lock = new();
		DecodedTexture _decoded;
		Texture _texture;
		bool _decodeStarted;
		bool _freed;

		public string Name => name;

		public void Decode()
		{
			lock ( _lock )
			{
				if ( _decodeStarted || _freed ) return;
				_decodeStarted = true;
				_decoded = decode();
			}
		}

		public Texture Upload()
		{
			lock ( _lock )
			{
				if ( _decoded is { } decoded )
				{
					_decoded = null;
					try
					{
						_texture = decoded.Upload( name );
					}
					finally
					{
						decoded.Dispose();
					}
				}

				return _texture;
			}
		}

		public void Free()
		{
			lock ( _lock )
			{
				_freed = true;
				_texture?.Dispose();
				_texture = null;
				_decoded?.Dispose();
				_decoded = null;
			}
		}
	}

	readonly Dictionary<ulong, Entry> _entries = [];
	bool _closed;

	public bool Acquire( RedResourceRef texture )
	{
		if ( texture is null || texture.IsEmpty ) return false;

		// A texture embedded in a mesh outlives the read of that mesh: once held it's there, wherever it came from
		return Acquire( texture.Hash, texture.ToString(), () => TextureConverter.Decode( mount, texture ), create: mount.Exists( texture ) );
	}

	public bool Acquire( MultilayerMaskTexture mask ) => Acquire( mask.Key, mask.Name, () => mask.Decode( mount ), create: true );

	bool Acquire( ulong key, string name, Func<DecodedTexture> decode, bool create )
	{
		Entry entry;
		lock ( _entries )
		{
			if ( _closed ) return false;
			if ( !_entries.TryGetValue( key, out entry ) )
			{
				if ( !create ) return false;

				_entries[key] = entry = new Entry( name, decode );
			}
		}

		try
		{
			entry.Decode();
		}
		catch ( Exception ) when ( mount.Archives is null )
		{
		}
		catch ( Exception e )
		{
			Log.Warning( e, $"Couldn't convert {entry.Name}" );
		}

		return true;
	}

	public Texture Get( ulong key )
	{
		Entry entry;
		lock ( _entries )
		{
			if ( !_entries.TryGetValue( key, out entry ) ) return null;
		}

		return entry.Upload();
	}

	public void Clear()
	{
		Entry[] entries;
		lock ( _entries )
		{
			_closed = true;
			entries = [.. _entries.Values];
			_entries.Clear();
		}

		foreach ( var entry in entries )
			entry.Free();
	}
}
