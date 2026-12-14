using Cyberpunk2077.Red;
using System.Collections.Concurrent;

namespace Cyberpunk2077;

// Converted resources are shared by depot path hash, and reached through the caches rather than the registered loaders,
// so resources that aren't registered under a name can still be used. They're kept until shutdown.
public sealed partial class GameMount
{
	// Resources embedded in another file (proxy meshes carry baked textures), with how many open files embed each.
	readonly ConcurrentDictionary<ulong, (RedObject Root, int Files)> _embedded = new();

	internal TextureCache Textures { get; private set; }

	internal MaterialCache Materials { get; private set; }

	internal ModelCache Models { get; private set; }

	public GameMount() => CreateAssetCaches();

	internal Cr2wFile OpenCr2w( RedResourceRef resource )
	{
		if ( resource is null || resource.IsEmpty || Archives is not { } archives ) return null;
		if ( archives.ReadSegment( resource.Hash, 0 ) is not { } head ) return null;

		return Cr2wFile.Read( head, ( offset, storedSize, size ) =>
		{
			if ( archives.FindSegment( resource.Hash, offset, storedSize ) is not { } segment || segment.Size != size ) return null;

			return new RedBuffer( segment.Size, destination => archives.Read( segment, destination.AsSpan( 0, segment.Size ) ) );
		} );
	}

	internal Cr2wFile OpenCr2w( string depotPath ) => OpenCr2w( RedResourceRef.FromPath( depotPath ) );

	internal RedObject OpenResource( RedResourceRef resource ) =>
		OpenCr2w( resource )?.Root ?? (resource is null ? null : _embedded.GetValueOrDefault( resource.Hash ).Root);

	internal void RegisterEmbedded( Cr2wFile file )
	{
		lock ( _embedded )
		{
			foreach ( var (hash, root) in file.EmbeddedFiles )
			{
				var entry = _embedded.GetValueOrDefault( hash );
				_embedded[hash] = (entry.Root ?? root, entry.Files + 1);
			}
		}
	}

	internal void UnregisterEmbedded( Cr2wFile file )
	{
		lock ( _embedded )
		{
			foreach ( var (hash, _) in file.EmbeddedFiles )
			{
				if ( !_embedded.TryGetValue( hash, out var entry ) ) continue;

				if ( entry.Files > 1 )
					_embedded[hash] = (entry.Root, entry.Files - 1);
				else
					_embedded.TryRemove( hash, out _ );
			}
		}
	}

	internal bool Exists( RedResourceRef resource ) =>
		resource is { IsEmpty: false } && Archives is { } archives && (archives.Contains( resource.Hash ) || _embedded.ContainsKey( resource.Hash ));

	internal Texture GetTexture( RedResourceRef resource ) => Textures.Acquire( resource ) ? Textures.Get( resource.Hash ) : null;

	internal Texture GetTexture( string depotPath ) => GetTexture( RedResourceRef.FromPath( depotPath ) );

	internal Material GetMaterial( RedResourceRef resource )
	{
		if ( !Exists( resource ) ) return null;

		try
		{
			return KeepMaterial( MaterialConverter.Describe( this, resource ) );
		}
		catch ( Exception e )
		{
			Log.Warning( e, $"Couldn't convert {resource}" );
			return null;
		}
	}

	internal Material GetMaterial( string depotPath ) => GetMaterial( RedResourceRef.FromPath( depotPath ) );

	internal Material KeepMaterial( MaterialDescription description )
	{
		foreach ( var texture in description.Textures() )
			Textures.Acquire( texture );

		if ( description.Multilayer?.Mask is { } mask )
			Textures.Acquire( mask );

		return Materials.Acquire( description );
	}

	internal Model GetModel( RedResourceRef resource ) => Models.Acquire( resource ) is { } asset ? Models.Build( asset ) : null;

	internal Model GetModel( string depotPath ) => GetModel( RedResourceRef.FromPath( depotPath ) );

	void ClearAssetCache()
	{
		Materials.Clear();
		Textures.Clear();
		CreateAssetCaches();

		_embedded.Clear();
		MaterialConverter.ClearCache();
	}

	void CreateAssetCaches()
	{
		Textures = new TextureCache( this );
		Materials = new MaterialCache( Textures );
		Models = new ModelCache( this, Materials, Textures );
	}
}
