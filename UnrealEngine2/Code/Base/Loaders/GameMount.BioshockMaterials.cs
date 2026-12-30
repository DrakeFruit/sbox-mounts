using Sandbox;
using Sandbox.Mounting;
using System;
using System.Collections.Generic;
using System.IO;
using UnrealEngine2.Formats;

namespace UnrealEngine2.Base;

public abstract partial class GameMount
{
	Material LoadBioshockMaterial( UnrealPackage package, int reference, string owner )
	{
		if ( reference <= 0 || reference > package.Exports.Length ) return null;
		return Material.Load( MaterialUri( package, reference, owner ) );
	}

	bool TryLoadBioshockTexture( UnrealPackage package, int reference, string owner, out Texture texture )
	{
		texture = null;
		var source = LoadBioshockMaterial( package, reference, owner );
		if ( source is null || source.IsError ) return false;
		texture = source.GetTexture( "g_tColor" );
		return texture is { IsError: false };
	}

	static Color BioshockColor( uint value ) => new(
		((value >> 16) & 255) / 255f, ((value >> 8) & 255) / 255f, (value & 255) / 255f, ((value >> 24) & 255) / 255f );

	static Texture BioshockFlatTexture( string path, uint color, float alpha )
	{
		uint a = (uint)Math.Clamp( (int)MathF.Round( alpha * 255f ), 0, 255 );
		uint value = (color & 0x00ffffffu) | (a << 24);
		return Texture.Create( 1, 1, ImageFormat.BGRA8888 ).WithName( path ).WithData<uint>( [value] ).WithStaticUsage().Finish();
	}

	Material CreateBioshockFlatMaterial( string path, uint color, bool translucent, bool twoSided, bool unlit )
	{
		var material = CreateSurface( path );
		material.Set( "g_tColor", BioshockFlatTexture( $"{path}/color", color, translucent ? ((color >> 24) & 255) / 255f : 1f ) );
		if ( unlit ) material.Set( "g_flIlluminationMode", 1f );
		SetSurfaceFlags( material, translucent ? FrameBufferBlending.AlphaBlend : FrameBufferBlending.Overwrite, false, twoSided );
		return material;
	}

	static uint ReadBioshockActorLightColor( Stream stream, UnrealPackage package, int reference )
	{
		if ( reference <= 0 || reference > package.Exports.Length ) return 0xffffffff;
		long saved = stream.Position;
		try
		{
			var export = package.Exports[reference - 1];
			using var reader = new ExportReader( stream, package, export );
			reader.ReadActorHeader( export );
			while ( reader.ReadTag( out var tag ) )
			{
				if ( tag.Name == "LightColor" && tag.End - stream.Position >= 4 ) return reader.ReadUInt32();
				stream.Position = tag.End;
			}
			return 0xffffffff;
		}
		finally { stream.Position = saved; }
	}

	sealed class BioshockFluidMaterial( string file, UnrealPackage package, UnrealPackage.Export export ) : ResourceLoader<GameMount>
	{
		protected override object Load()
		{
			using var stream = Host.files.OpenRead( file );
			using var reader = new ExportReader( stream, package, export );
			int diffuse = 0;
			uint baseColor = 0xff7f7f7f;
			float opacity = 0.5f;
			bool twoSided = true;
			while ( reader.ReadTag( out var tag ) )
			{
				switch ( tag.Name )
				{
					case "WaterDiffuseMap": diffuse = reader.ReadIndex(); break;
					case "BaseColor": baseColor = reader.ReadUInt32(); break;
					case "WaterOpacity": opacity = reader.ReadByte() / 255f; break;
					case "TwoSided": twoSided = tag.BoolValue; break;
				}
				stream.Position = tag.End;
			}
			string owner = System.IO.Path.GetFileNameWithoutExtension( file );
			Texture image = null;
			if ( diffuse != 0 && Host.TryLoadBioshockTexture( package, diffuse, owner, out var loaded ) ) image = loaded;
			var material = CreateSurface( Path );
			material.Set( "g_tColor", image ?? BioshockFlatTexture( $"{Path}/color", baseColor, 1f ) );
			material.Set( "g_flOpacityScale", Math.Clamp( opacity, 0f, 1f ) );
			SetSurfaceFlags( material, FrameBufferBlending.AlphaBlend, false, twoSided );
			return material;
		}
	}

	sealed class BioshockLightBeamMaterial( string file, UnrealPackage package, UnrealPackage.Export export ) : ResourceLoader<GameMount>
	{
		protected override object Load()
		{
			using var stream = Host.files.OpenRead( file );
			using var reader = new ExportReader( stream, package, export );
			int falloff = 0;
			uint color = 0xffffffff;
			float brightness = 1f;
			while ( reader.ReadTag( out var tag ) )
			{
				switch ( tag.Name )
				{
					case "FalloffMap": falloff = reader.ReadIndex(); break;
					case "BeamColor": color = reader.ReadUInt32(); break;
					case "BeamBrightness": brightness = reader.ReadSingle(); break;
				}
				stream.Position = tag.End;
			}
			string owner = System.IO.Path.GetFileNameWithoutExtension( file );
			Texture image = null;
			if ( falloff != 0 && Host.TryLoadBioshockTexture( package, falloff, owner, out var loaded ) ) image = loaded;
			var material = CreateSurface( Path );
			material.Set( "g_tColor", image ?? Texture.White );
			var c = BioshockColor( color ) * Math.Max( 0f, brightness );
			material.Set( "g_vColorTint", new Vector3( c.r, c.g, c.b ) );
			SetSurfaceFlags( material, FrameBufferBlending.AlphaBlend, false, true );
			return material;
		}
	}

	sealed class BioshockMaterialColorFromLight( string file, UnrealPackage package, UnrealPackage.Export export ) : ResourceLoader<GameMount>
	{
		protected override object Load()
		{
			int light = 0;
			using ( var stream = Host.files.OpenRead( file ) )
			using ( var reader = new ExportReader( stream, package, export ) )
			{
				while ( reader.ReadTag( out var tag ) )
				{
					if ( tag.Name == "LightActor" ) light = reader.ReadIndex();
					stream.Position = tag.End;
				}
				uint color = ReadBioshockActorLightColor( stream, package, light ) | 0xff000000u;
				return Host.CreateBioshockFlatMaterial( Path, color, false, false, true );
			}
		}
	}

	sealed class BioshockSequenceMaterial( string file, UnrealPackage package, UnrealPackage.Export export ) : ResourceLoader<GameMount>
	{
		protected override object Load()
		{
			var materials = new List<int>();
			using ( var stream = Host.files.OpenRead( file ) )
			using ( var reader = new ExportReader( stream, package, export ) )
			{
				while ( reader.ReadTag( out var tag ) )
				{
					if ( tag.Name == "SequenceItems" )
					{
						int count = reader.ReadIndex();
						if ( count is >= 0 and <= 256 )
						{
							for ( int i = 0; i < count; i++ )
							{
								while ( reader.ReadTag( tag, out var field ) )
								{
									if ( field.Name == "Material" ) materials.Add( reader.ReadIndex() );
									stream.Position = field.End;
								}
							}
						}
					}
					stream.Position = tag.End;
				}
				string owner = System.IO.Path.GetFileNameWithoutExtension( file );
				foreach ( int reference in materials )
				{
					var material = Host.LoadBioshockMaterial( package, reference, owner );
					if ( material is not { IsError: false } ) continue;
					return material.CreateCopy( Path );
				}
			}
			return Host.CreateBioshockFlatMaterial( Path, 0xff808080, false, false, false );
		}
	}

	sealed class BioshockFallbackMaterial( string file, UnrealPackage package, UnrealPackage.Export export ) : ResourceLoader<GameMount>
	{
		protected override object Load()
		{
			using var stream = Host.files.OpenRead( file );
			using var reader = new ExportReader( stream, package, export );
			int candidate = 0;
			uint color = 0xff808080;
			bool hasColor = false, twoSided = false;
			while ( reader.ReadTag( out var tag ) )
			{
				switch ( tag.Name )
				{
					case "Diffuse":
					case "Material":
					case "WaterDiffuseMap":
					case "FalloffMap":
					case "Texture":
					case "Layer1":
					case "Layer2":
						if ( tag.Type == 5 && candidate == 0 ) candidate = reader.ReadIndex();
						break;
					case "BaseColor":
					case "BeamColor":
					case "CausticColor":
					case "FacingEmissiveColor":
					case "EdgeEmissiveColor":
						if ( tag.Type == 10 && tag.End - stream.Position >= 4 ) { color = reader.ReadUInt32(); hasColor = true; }
						break;
					case "TwoSided": twoSided = tag.BoolValue; break;
				}
				stream.Position = tag.End;
			}
			string owner = System.IO.Path.GetFileNameWithoutExtension( file );
			if ( candidate != 0 )
			{
				var source = Host.LoadBioshockMaterial( package, candidate, owner );
				if ( source is { IsError: false } )
				{
					var copy = source.CreateCopy( Path );
					if ( hasColor )
					{
						var tint = BioshockColor( color );
						copy.Set( "g_vColorTint", new Vector3( tint.r, tint.g, tint.b ) );
					}
					if ( twoSided ) copy.SetFeature( "F_RENDER_BACKFACES", 1 );
					return copy;
				}
			}
			return Host.CreateBioshockFlatMaterial( Path, color, true, twoSided, false );
		}
	}
}
