using System.IO;

namespace UnrealEngine2.Formats;

internal enum OutputBlending : byte { Normal, Masked, Modulate, Translucent, Invisible, Brighten, Darken }

internal struct UnrealShader
{
	public int Diffuse, Opacity, Specular, SpecularityMask, SelfIllumination, SelfIlluminationMask, Detail, Fallback;
	public uint DiffuseColor;
	public bool HasDiffuseColor;
	public float DetailScale;
	public OutputBlending Blending;
	public bool TwoSided, Wireframe, ModulateStaticLighting2X, PerformLightingOnSpecularPass;

	public readonly FrameBufferBlending FrameBufferBlend => Blending switch
	{
		OutputBlending.Normal when Opacity != 0 => FrameBufferBlending.AlphaBlend,
		OutputBlending.Normal or OutputBlending.Masked => FrameBufferBlending.Overwrite,
		OutputBlending.Modulate => FrameBufferBlending.Modulate,
		OutputBlending.Translucent => FrameBufferBlending.Translucent,
		OutputBlending.Invisible => FrameBufferBlending.Invisible,
		OutputBlending.Brighten => FrameBufferBlending.Brighten,
		OutputBlending.Darken => FrameBufferBlending.Darken,
		_ => throw new InvalidDataException( "Invalid shader output blend." )
	};

	public static UnrealShader Read( Stream stream, UnrealPackage package, UnrealPackage.Export export )
	{
		using var reader = new ExportReader( stream, package, export );
		var shader = new UnrealShader();
		while ( reader.ReadTag( out var tag ) )
		{
			if ( package.IsBioshock ) ReadBioshockTag( reader, stream, ref shader, tag );
			else ReadLegacyTag( reader, stream, ref shader, tag );
			stream.Position = tag.End;
		}
		return shader;
	}

	static void ReadLegacyTag( ExportReader reader, Stream stream, ref UnrealShader shader, PropertyTag tag )
	{
		switch ( tag.Name )
		{
			case "Diffuse": shader.Diffuse = reader.ReadIndex(); break;
			case "Opacity": shader.Opacity = reader.ReadIndex(); break;
			case "Specular": shader.Specular = reader.ReadIndex(); break;
			case "SpecularityMask": shader.SpecularityMask = reader.ReadIndex(); break;
			case "SelfIllumination": shader.SelfIllumination = reader.ReadIndex(); break;
			case "SelfIlluminationMask": shader.SelfIlluminationMask = reader.ReadIndex(); break;
			case "Detail": shader.Detail = reader.ReadIndex(); break;
			case "DetailScale": shader.DetailScale = reader.ReadSingle(); break;
			case "FallbackMaterial": shader.Fallback = reader.ReadIndex(); break;
			case "OutputBlending": shader.Blending = (OutputBlending)reader.ReadByte(); break;
			case "TwoSided": shader.TwoSided = tag.BoolValue; break;
			case "Wireframe": shader.Wireframe = tag.BoolValue; break;
			case "ModulateStaticLighting2X": shader.ModulateStaticLighting2X = tag.BoolValue; break;
			case "PerformLightingOnSpecularPass": shader.PerformLightingOnSpecularPass = tag.BoolValue; break;
		}
	}

	static void ReadBioshockTag( ExportReader reader, Stream stream, ref UnrealShader shader, PropertyTag tag )
	{
		switch ( tag.Name )
		{
			// WindowShader uses Diffuse directly; PlantShader/FacingShader name their lit textures differently.
			case "Diffuse":
			case "AliveDiffuse":
			case "EdgeDiffuse":
			case "FacingDiffuse":
				shader.Diffuse = reader.ReadIndex();
				break;
			case "DiffuseColor":
				if ( tag.End - stream.Position >= 4 ) { shader.DiffuseColor = reader.ReadUInt32(); shader.HasDiffuseColor = true; }
				break;
			case "Emissive":
				if ( shader.SelfIllumination == 0 ) shader.SelfIllumination = reader.ReadIndex();
				break;
			case "OutputBlending": shader.Blending = (OutputBlending)reader.ReadByte(); break;
			case "TwoSided": shader.TwoSided = tag.BoolValue; break;
			case "Masked" or "MaskedMaterial":
				if ( tag.BoolValue ) shader.Blending = OutputBlending.Masked;
				break;
			case "Wireframe": shader.Wireframe = tag.BoolValue; break;
			case "Opacity" or "AliveOpacity" or "EdgeOpacity" or "FacingOpacity":
				// BioShock's Opacity is an FMaskMaterial: a Material reference plus the channel holding the mask.
				if ( tag.Type == 10 )
				{
					int maskMaterial = 0, channel = 0;
					while ( reader.ReadTag( tag, out var field ) )
					{
						if ( field.Name == "Material" ) maskMaterial = reader.ReadIndex();
						else if ( field.Name == "Channel" ) channel = reader.ReadByte();
						stream.Position = field.End;
					}
					// The shared surface shader reads opacity from alpha. Only use alpha masks; other channels would sample the wrong component.
					if ( channel == 0 && shader.Opacity == 0 ) shader.Opacity = maskMaterial;
				}
				else if ( tag.Name == "Opacity" ) shader.Opacity = reader.ReadIndex();
				break;
		}
	}
}
