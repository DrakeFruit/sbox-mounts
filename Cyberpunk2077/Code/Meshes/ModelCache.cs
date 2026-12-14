using Cyberpunk2077.Red;

namespace Cyberpunk2077;

internal sealed class ModelAsset
{
	internal readonly object Lock = new();
	internal readonly List<MaterialDescription> Materials = [];
	internal MeshConverter.MeshDescription Description;
	internal bool DecodeStarted;

	public Model Model { get; internal set; }
}

// Decoding runs on any thread, Build on the main thread. Models handed out of the mount live as long as it does.
internal sealed class ModelCache( GameMount mount, MaterialCache materials, TextureCache textures )
{
	readonly Dictionary<ulong, ModelAsset> _assets = [];

	// Decodes the mesh and its textures unless that's been done. Null if the mesh isn't in the archives.
	public ModelAsset Acquire( RedResourceRef mesh )
	{
		if ( mesh is null || mesh.IsEmpty || mount.Archives?.Contains( mesh.Hash ) != true ) return null;

		ModelAsset asset;
		lock ( _assets )
		{
			if ( !_assets.TryGetValue( mesh.Hash, out asset ) )
				_assets[mesh.Hash] = asset = new ModelAsset();
		}

		Decode( asset, mesh );
		return asset;
	}

	// Main thread. Builds on first use; null if the mesh couldn't be converted or has nothing to draw.
	public Model Build( ModelAsset asset )
	{
		if ( asset.Description is not { } description ) return asset.Model;

		asset.Description = null;
		try
		{
			asset.Model = MeshConverter.Build( materials, description, asset.Materials );
		}
		catch ( Exception e )
		{
			Log.Warning( e, $"Couldn't build {description.Name}" );
		}

		if ( asset.Model is null )
		{
			foreach ( var material in asset.Materials )
				materials.Release( material );

			asset.Materials.Clear();
		}

		return asset.Model;
	}

	// Decodes once: a second caller waits for the first. A failure leaves the asset without a model, so a broken mesh
	// isn't retried for every placement of it.
	void Decode( ModelAsset asset, RedResourceRef mesh )
	{
		lock ( asset.Lock )
		{
			if ( asset.DecodeStarted ) return;
			asset.DecodeStarted = true;

			try
			{
				var file = mount.OpenCr2w( mesh ) ?? throw new FileNotFoundException( $"Mesh {mesh} isn't in the archives." );

				// Proxies embed their baked textures and masks, which can only be decoded while the mesh is open
				mount.RegisterEmbedded( file );
				try
				{
					var description = MeshConverter.Describe( mount, file.Root, mesh );
					foreach ( var texture in description.Textures )
						textures.Acquire( texture );

					foreach ( var mask in description.Masks )
						textures.Acquire( mask );

					asset.Description = description;
				}
				finally
				{
					mount.UnregisterEmbedded( file );
				}
			}
			catch ( Exception ) when ( mount.Archives is null )
			{
				// The mount shut down under a read that was still running: nothing will use what it was decoding
			}
			catch ( Exception e )
			{
				Log.Warning( e, $"Couldn't convert {mesh}" );
			}
		}
	}
}
