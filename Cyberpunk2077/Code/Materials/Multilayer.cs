using Cyberpunk2077.Red;
using System.Collections.Concurrent;

namespace Cyberpunk2077;

// A surface layer: a tiled .mltemplate with the setup's overrides applied. Levels are
// ( in scale, in offset, out scale, out offset ), applied in then out. The microblend's height (alpha) shapes the edge
// of the layer's mask and its normal adds detail where partly covered; lower contrast gives a crisper edge.
internal sealed record LayerDefinition( RedResourceRef Color, RedResourceRef Normal, RedResourceRef Roughness, RedResourceRef Metalness,
	bool ColorSrgb, Vector4 Uv, Vector3 Tint, Vector4 RoughnessLevels, Vector4 MetalnessLevels, float NormalStrength, float Opacity,
	RedResourceRef Microblend = null, Vector4 MicroblendUv = default, float MicroblendContrast = 1, float MicroblendNormalStrength = 0, int Index = 0 );

// Layers kept, base first; layer k's coverage is in mask slice k - 1. Terrain also has MacroColor, the cell's bake
// from above: mostly its colour, on some cells only its shading in grey.
internal sealed record MultilayerDescription( IReadOnlyList<LayerDefinition> Layers, MultilayerMaskTexture Mask, RedResourceRef GlobalNormal, RedResourceRef MacroColor,
	float GlobalNormalStrength = 1 );

internal static class Multilayer
{
	// Materials with more keep the base and the layers covering the most surface
	public const int MaxLayers = 8;

	const float MinCoverage = 0.001f;

	sealed record LayerTemplate( RedResourceRef Color, RedResourceRef Normal, RedResourceRef Roughness, RedResourceRef Metalness, float Tiling,
		Dictionary<string, Vector3> Colors, Dictionary<string, float> NormalStrengths,
		Dictionary<string, Vector2> RoughnessIn, Dictionary<string, Vector2> RoughnessOut,
		Dictionary<string, Vector2> MetalnessIn, Dictionary<string, Vector2> MetalnessOut );

	sealed record Selection( LayerDefinition[] Layers, MultilayerMaskTexture Mask );

	static readonly ConcurrentDictionary<ulong, LayerTemplate> Templates = new();
	static readonly ConcurrentDictionary<ulong, LayerDefinition[]> Setups = new();
	static readonly ConcurrentDictionary<(ulong Setup, ulong Mask), Lazy<Selection>> Selections = new();

	public static void ClearCache()
	{
		Templates.Clear();
		Setups.Clear();
		Selections.Clear();
	}

	public static MultilayerDescription Describe( GameMount mount, RedResourceRef setup, RedResourceRef mask, RedResourceRef globalNormal, RedResourceRef macroColor )
	{
		var layers = Setups.GetOrAdd( setup.Hash, _ => ReadSetup( mount, setup ) );
		if ( layers.Length == 0 ) return null;

		var selection = Selections.GetOrAdd( (setup.Hash, mask?.Hash ?? 0), _ => new Lazy<Selection>( () => Select( mount, setup, layers, mask ) ) ).Value;
		return new MultilayerDescription( selection.Layers, selection.Mask, globalNormal, macroColor );
	}

	static LayerDefinition[] ReadSetup( GameMount mount, RedResourceRef setup )
	{
		var layers = mount.OpenCr2w( setup )?.Root?.Objects( "layers" ).ToList() ?? [];
		var definitions = new List<LayerDefinition>( layers.Count );

		foreach ( var layer in layers )
		{
			var reference = layer.Ref( "material" );
			var template = reference is null ? null : Templates.GetOrAdd( reference.Hash, _ => ReadTemplate( mount, reference ) );

			// A layer whose template is missing still has to keep its place, or the mask slices would shift.
			if ( template is null )
			{
				definitions.Add( new LayerDefinition( null, null, null, null, false, new Vector4( 1, 1, 0, 0 ), new Vector3( 0.5f ),
					new Vector4( 1, 0, 0, 0.5f ), new Vector4( 1, 0, 0, 0 ), 0, layer.Float( "opacity", 1 ), Index: definitions.Count ) );
				continue;
			}

			var tiling = Positive( layer.Float( "matTile", 1 ) ) * template.Tiling;
			definitions.Add( new LayerDefinition(
				template.Color,
				template.Normal,
				template.Roughness,
				template.Metalness,
				template.Color is not null && TextureConverter.NeedsShaderSrgbDecode( mount, template.Color ),
				new Vector4( tiling, tiling, layer.Float( "offsetU" ), layer.Float( "offsetV" ) ),
				Lookup( template.Colors, layer.String( "colorScale" ), Vector3.One ),
				Levels( template.RoughnessIn, template.RoughnessOut, layer.String( "roughLevelsIn" ), layer.String( "roughLevelsOut" ) ),
				Levels( template.MetalnessIn, template.MetalnessOut, layer.String( "metalLevelsIn" ), layer.String( "metalLevelsOut" ) ),
				Lookup( template.NormalStrengths, layer.String( "normalStrength" ), 1f ),
				layer.Float( "opacity", 1 ),
				layer.Ref( "microblend" ) is { } microblend && mount.Exists( microblend ) ? microblend : null,
				new Vector4( Positive( layer.Float( "mbTile", 1 ) ), Positive( layer.Float( "mbTile", 1 ) ), layer.Float( "microblendOffsetU" ), layer.Float( "microblendOffsetV" ) ),
				// RED leaves out values at the class default, and Multilayer_Layer's contrast defaults to 0.5, not 1
				layer.Float( "microblendContrast", 0.5f ),
				layer.Float( "microblendNormalStrength", 1 ),
				definitions.Count ) );
		}

		return definitions.ToArray();
	}

	static LayerTemplate ReadTemplate( GameMount mount, RedResourceRef reference )
	{
		var template = mount.OpenCr2w( reference )?.Root;
		if ( template?.Type != "Multilayer_LayerTemplate" ) return null;

		var overrides = template.Object( "overrides" );
		return new LayerTemplate(
			template.Ref( "colorTexture" ),
			template.Ref( "normalTexture" ),
			template.Ref( "roughnessTexture" ),
			template.Ref( "metalnessTexture" ),
			Positive( template.Float( "tilingMultiplier", 1 ) ),
			Entries( overrides, "colorScale", Color ),
			Entries( overrides, "normalStrength", e => e.Float( "v" ) ),
			Entries( overrides, "roughLevelsIn", Range ),
			Entries( overrides, "roughLevelsOut", Range ),
			Entries( overrides, "metalLevelsIn", Range ),
			Entries( overrides, "metalLevelsOut", Range ) );
	}

	static Selection Select( GameMount mount, RedResourceRef setup, LayerDefinition[] layers, RedResourceRef mask )
	{
		using var images = ReadMask( mount, mask );
		if ( images is null ) return new Selection( [layers[0]], null );

		var covered = Enumerable.Range( 1, Math.Min( layers.Length, images.Layers.Length ) - 1 )
			.Select( i => (Index: i, Coverage: Coverage( images, i ) * layers[i].Opacity) )
			.Where( l => l.Coverage > MinCoverage )
			.OrderByDescending( l => l.Coverage )
			.Take( MaxLayers - 1 )
			.Select( l => l.Index )
			.Order()
			.ToArray();

		if ( covered.Length == 0 ) return new Selection( [layers[0]], null );

		return new Selection( [layers[0], .. covered.Select( i => layers[i] )], new MultilayerMaskTexture( mask, setup, covered, images ) );
	}

	static MultilayerMask.Images ReadMask( GameMount mount, RedResourceRef mask )
	{
		if ( mask is null || mask.IsEmpty ) return null;

		try
		{
			return MultilayerMask.Read( mount, mask );
		}
		catch ( Exception e ) when ( e is InvalidDataException or NotSupportedException )
		{
			Log.Warning( $"Couldn't read multilayer mask {mask}: {e.Message}" );
			return null;
		}
	}

	static float Coverage( MultilayerMask.Images images, int layer )
	{
		if ( images.Layers[layer] is null ) return 0;

		var image = images.Layer( layer );
		long sum = 0;
		foreach ( var value in image ) sum += value;
		return sum / (255f * image.Length);
	}

	static Vector4 Levels( Dictionary<string, Vector2> inputs, Dictionary<string, Vector2> outputs, string inName, string outName )
	{
		var input = Lookup( inputs, inName, new Vector2( 1, 0 ) );
		var output = Lookup( outputs, outName, new Vector2( 1, 0 ) );
		return new Vector4( input.x, input.y, output.x, output.y );
	}

	static T Lookup<T>( Dictionary<string, T> entries, string name, T fallback )
	{
		if ( name is not null && entries.TryGetValue( name, out var value ) ) return value;
		return entries.TryGetValue( "null", out var neutral ) ? neutral : fallback;
	}

	static Dictionary<string, T> Entries<T>( RedObject overrides, string list, Func<RedObject, T> read )
	{
		var entries = new Dictionary<string, T>( StringComparer.Ordinal );
		if ( overrides is null ) return entries;

		foreach ( var entry in overrides.Objects( list ) )
			if ( entry.String( "n" ) is { } name ) entries.TryAdd( name, read( entry ) );

		return entries;
	}

	// Levels are [scale, offset]: value * scale + offset; the neutral "null" entry is [1, 0]. RED leaves out an entry's
	// values when all zero, so an entry without them (most plastics' metalness) takes a layer's value to zero.
	static Vector2 Range( RedObject entry )
	{
		var v = Floats( entry );
		return new Vector2( v.ElementAtOrDefault( 0 ), v.ElementAtOrDefault( 1 ) );
	}

	static Vector3 Color( RedObject entry )
	{
		var v = Floats( entry );
		return new Vector3( v.ElementAtOrDefault( 0 ), v.ElementAtOrDefault( 1 ), v.ElementAtOrDefault( 2 ) );
	}

	static float[] Floats( RedObject entry ) => entry.Array( "v" ).Select( v => v switch
	{
		float f => f,
		double d => (float)d,
		_ => 0f,
	} ).ToArray();

	static float Positive( float value ) => value > 0 ? value : 1;
}

// Coverage of each layer drawn above the base, one slice per layer, stacked top to bottom in one texture (the
// material system binds no texture arrays). Materials using the same mask and setup share it through TextureCache under Key.
internal sealed class MultilayerMaskTexture
{
	readonly object _lock = new();
	readonly RedResourceRef _mask;
	readonly int[] _layers;
	DecodedTexture _decoded;

	public MultilayerMaskTexture( RedResourceRef mask, RedResourceRef setup, int[] layers, MultilayerMask.Images images )
	{
		_mask = mask;
		_layers = layers;
		// Selections may never be acquired and can outlive a cache clear, so this buffer cannot be borrowed from Scratch.
		_decoded = Pack( images, layers, pooled: false );

		Key = mask.Hash ^ (setup.Hash * 0x9E3779B97F4A7C15ul);
		Name = $"{mask}+{setup}";
	}

	public ulong Key { get; }

	public string Name { get; }

	public int Slices => _layers.Length;

	// The mask is read again if the texture was freed since it was last made; one embedded in a mesh has to be open then
	public DecodedTexture Decode( GameMount mount )
	{
		lock ( _lock )
		{
			if ( _decoded is { } decoded )
			{
				_decoded = null;
				return decoded;
			}
		}

		using var images = MultilayerMask.Read( mount, _mask ) ?? throw new FileNotFoundException( $"Multilayer mask {_mask} not found" );
		return Pack( images, _layers, pooled: true );
	}

	// Slices with box-filtered mips, stacked top to bottom: smallest mip first, each mip holding every slice's. That is
	// the engine's array layout too, read as one tall image. Mips stop before a slice's height stops halving evenly,
	// where the tall image's mips would run across slices. Largest mips are dropped per TextureDetail.
	static DecodedTexture Pack( MultilayerMask.Images images, int[] layers, bool pooled )
	{
		var (width, height) = (images.Width, images.Height);
		var slices = layers.Length;
		var mipCount = 1;
		while ( (height >> mipCount) > 0 && (height * slices) >> mipCount == (height >> mipCount) * slices ) mipCount++;

		var dropped = 0;
		while ( dropped < TextureDetail.DroppedMips && mipCount - dropped > 1
			&& Math.Min( MipSize( width, dropped + 1 ), MipSize( height, dropped + 1 ) ) >= TextureDetail.MinSize )
			dropped++;

		var mipStart = new int[mipCount];
		var total = 0;
		for ( var mip = mipCount - 1; mip >= dropped; mip-- )
		{
			mipStart[mip] = total;
			total = checked(total + MipSize( width, mip ) * MipSize( height, mip ) * slices);
		}

		var data = pooled ? Scratch.Rent( total ) : new byte[total];
		try
		{
			for ( var slice = 0; slice < slices; slice++ )
			{
				var source = images.Layer( layers[slice] );
				byte[] scratch = null;
				try
				{
					for ( var mip = 1; mip <= dropped; mip++ )
					{
						int sourceWidth = MipSize( width, mip - 1 ), sourceHeight = MipSize( height, mip - 1 );
						int mipWidth = MipSize( width, mip ), mipHeight = MipSize( height, mip );
						if ( mip == dropped )
						{
							Halve( source, sourceWidth, sourceHeight,
								data.AsSpan( mipStart[mip] + slice * mipWidth * mipHeight, mipWidth * mipHeight ), mipWidth, mipHeight );
						}
						else
						{
							var next = Scratch.Rent( checked(mipWidth * mipHeight) );
							try
							{
								Halve( source, sourceWidth, sourceHeight, next.AsSpan( 0, mipWidth * mipHeight ), mipWidth, mipHeight );
							}
							catch
							{
								Scratch.Return( next );
								throw;
							}
							if ( scratch is not null ) Scratch.Return( scratch );
							scratch = next;
							source = scratch.AsSpan( 0, mipWidth * mipHeight );
						}
					}

					if ( dropped == 0 )
						source.CopyTo( data.AsSpan( mipStart[0] + slice * width * height, width * height ) );
				}
				finally
				{
					if ( scratch is not null ) Scratch.Return( scratch );
				}

				for ( var mip = dropped + 1; mip < mipCount; mip++ )
				{
					int sourceWidth = MipSize( width, mip - 1 ), sourceHeight = MipSize( height, mip - 1 );
					int mipWidth = MipSize( width, mip ), mipHeight = MipSize( height, mip );
					var previous = data.AsSpan( mipStart[mip - 1] + slice * sourceWidth * sourceHeight, sourceWidth * sourceHeight );
					var target = data.AsSpan( mipStart[mip] + slice * mipWidth * mipHeight, mipWidth * mipHeight );
					Halve( previous, sourceWidth, sourceHeight, target, mipWidth, mipHeight );
				}
			}

			int keptWidth = MipSize( width, dropped ), keptHeight = MipSize( height, dropped );
			return new DecodedTexture( "TEXTYPE_2D", ImageFormat.I8, keptWidth, keptHeight * slices, 1, 1, mipCount - dropped, data, total, pooled );
		}
		catch
		{
			if ( pooled ) Scratch.Return( data );
			throw;
		}
	}

	static int MipSize( int size, int mip ) => Math.Max( 1, size >> mip );

	static void Halve( ReadOnlySpan<byte> source, int sourceWidth, int sourceHeight, Span<byte> target, int width, int height )
	{
		for ( var y = 0; y < height; y++ )
		{
			var top = source.Slice( Math.Min( y * 2, sourceHeight - 1 ) * sourceWidth, sourceWidth );
			var bottom = source.Slice( Math.Min( y * 2 + 1, sourceHeight - 1 ) * sourceWidth, sourceWidth );
			var row = target.Slice( y * width, width );

			for ( var x = 0; x < width; x++ )
			{
				var x0 = Math.Min( x * 2, sourceWidth - 1 );
				var x1 = Math.Min( x * 2 + 1, sourceWidth - 1 );
				row[x] = (byte)((top[x0] + top[x1] + bottom[x0] + bottom[x1] + 2) / 4);
			}
		}
	}
}
