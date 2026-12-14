namespace Cyberpunk2077;

// One material per distinct MaterialDescription, freed when its last user lets go. Main thread only.
internal sealed class MaterialCache( TextureCache textures )
{
	sealed class Entry( Material material, Texture gradient )
	{
		public Material Material { get; } = material;

		public Texture Gradient { get; } = gradient;

		public int Users;
	}

	readonly Dictionary<MaterialDescription, Entry> _entries = [];

	public Material Acquire( MaterialDescription description )
	{
		lock ( _entries )
		{
			if ( !_entries.TryGetValue( description, out var entry ) )
			{
				var gradient = description.GradientPixels is { } pixels ? MaterialConverter.CreateGradient( pixels ) : null;
				try
				{
					_entries[description] = entry = new Entry( MaterialConverter.Build( textures, description, gradient ), gradient );
				}
				catch
				{
					gradient?.Dispose();
					throw;
				}
			}

			entry.Users++;
			return entry.Material;
		}
	}

	public void Release( MaterialDescription description )
	{
		lock ( _entries )
		{
			if ( !_entries.TryGetValue( description, out var entry ) || --entry.Users > 0 ) return;

			_entries.Remove( description );
			Free( description, entry );
		}
	}

	public void Clear()
	{
		lock ( _entries )
		{
			foreach ( var (description, entry) in _entries )
				Free( description, entry );

			_entries.Clear();
		}
	}

	static void Free( MaterialDescription description, Entry entry )
	{
		MaterialConverter.Unbind( entry.Material, description );
		entry.Gradient?.Dispose();
	}
}
